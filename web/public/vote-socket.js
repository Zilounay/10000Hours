// The connection to the vote room: connects, reconnects with a backoff, and notices a connection that died silently
// (a phone that changed network, a router that forgot it), which a browser keeps showing as open for minutes.

// The room answers exactly this text without waking up (PING and PONG in src/game-room.ts).
export const PING = '{"t":"ping"}';
export const PONG = '{"t":"pong"}';

// The results come every 20 s and prove as much as a pong, so a working connection hardly ever needs a ping.
const PING_AFTER_SILENCE_MS = 30_000;
const ANSWER_WAIT_MS = 10_000;
// A room that has not answered a ping on this connection may be an older version that cannot. It still sends the
// results every 20 s, so it gets long enough for those to arrive.
const NO_PONG_WAIT_MS = 30_000;
// A timer this late was held back (sleep, frozen or throttled page): messages may still be waiting behind it.
const LATE_MS = 2_000;
const BACKOFF_S = [1, 2, 5, 10, 30];

/**
 * onStatus gets "connecting" or "offline"; onMessage gets the text of every message except the pong.
 * The first message on a connection is always the room's hello.
 */
export function createVoteSocket({ url, onStatus, onMessage }) {
  let socket = null;
  let attempt = 0;
  let reconnectTimer = 0;

  let greeted = false; // something arrived on this connection
  let answersPings = false; // the room answered a ping on this connection
  let checkTimer = 0; // the next ping, or the end of the wait for an answer
  let checkedAt = 0;
  let waiting = false;

  const isOpen = () => socket?.readyState === WebSocket.OPEN;

  function connect() {
    clearTimeout(reconnectTimer);
    if (socket && socket.readyState <= WebSocket.OPEN) return;
    onStatus("connecting");
    greeted = answersPings = false;
    const ws = new WebSocket(url);
    socket = ws;
    ws.onmessage = (event) => {
      if (ws === socket) receive(event.data);
    };
    ws.onclose = () => {
      if (ws === socket) lost();
    };
    check(); // connecting can hang too
  }

  function receive(data) {
    // Whatever it is, it proves that the connection is alive.
    waiting = false;
    clearTimeout(checkTimer);
    checkTimer = setTimeout(check, PING_AFTER_SILENCE_MS);
    if (data === PONG) {
      answersPings = true;
      return;
    }
    const first = !greeted;
    greeted = true;
    if (first) attempt = 0;
    onMessage(data);
    if (first) check(); // learn at once whether this room answers pings
  }

  /** Sends a ping and gives up on the connection when nothing at all arrives in time. */
  function check() {
    startCheck(false);
  }

  function startCheck(again) {
    clearTimeout(checkTimer);
    waiting = false;
    // A hidden page does not check: its timers are unreliable and nobody is looking. wake() checks when it is shown.
    if (!socket || document.visibilityState === "hidden") return;
    if (isOpen()) socket.send(PING);
    waiting = true;
    checkedAt = Date.now();
    const wait = greeted && !answersPings ? NO_PONG_WAIT_MS : ANSWER_WAIT_MS;
    checkTimer = setTimeout(() => {
      const late = Date.now() - checkedAt > wait + LATE_MS;
      if (document.visibilityState === "hidden") waiting = false;
      else if (late && !again) startCheck(true);
      else drop();
    }, wait);
  }

  /** Leaves a dead connection behind at once: its close event can take minutes. */
  function drop() {
    const dead = socket;
    socket = null;
    dead.close();
    lost();
  }

  function lost() {
    clearTimeout(checkTimer);
    waiting = false;
    socket = null;
    reconnectTimer = setTimeout(connect, BACKOFF_S[Math.min(attempt, BACKOFF_S.length - 1)] * 1_000);
    attempt++;
    onStatus("offline");
  }

  return {
    connect,
    isOpen,
    send: (text) => socket.send(text),
    /** Call when the page becomes visible: reconnects now, or checks that the connection survived. */
    wake() {
      attempt = 0;
      connect();
      if (!waiting) check();
    },
  };
}
