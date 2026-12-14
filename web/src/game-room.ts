import { DurableObject } from "cloudflare:workers";

// Round math is the contract shared with the generator and the client:
// round = floor(unixSeconds / 20); seconds 0-14 are the question phase, 15-19 the reveal.
export const ROUND_MS = 20_000;
export const QUESTION_MS = 15_000;
export const MAX_FRAME_BYTES = 200;
export const MAX_MESSAGES_PER_ROUND = 10;
export const CHOICES = 4;

// The client's liveness check. The runtime answers exactly PING with PONG without waking the room, so both texts
// must match public/vote-socket.js character for character.
export const PING = '{"t":"ping"}';
export const PONG = '{"t":"pong"}';

// The random id a page puts in the socket URL, so its new connection replaces the one it lost.
const PAGE_ID = /^[\w-]{16,64}$/;

// Storage key: the round that the pending alarm reveals. Every earlier round is done.
const DUE_KEY = "due";

// An alarm that fires up to this early still counts as the reveal it was set for.
const ALARM_EARLY_TOLERANCE_MS = 1_000;

export function roundAt(ms: number): number {
  return Math.floor(ms / ROUND_MS);
}

export function isQuestionPhase(ms: number): boolean {
  return ms - roundAt(ms) * ROUND_MS < QUESTION_MS;
}

export function revealTimeMs(round: number): number {
  return round * ROUND_MS + QUESTION_MS;
}

/** The first reveal time strictly after `ms`. */
export function nextRevealAfter(ms: number): number {
  const reveal = revealTimeMs(roundAt(ms));
  return reveal > ms ? reveal : reveal + ROUND_MS;
}

/** The latest round whose reveal time has been reached at `ms` (with a small early tolerance). */
export function lastRevealedRound(ms: number): number {
  return Math.floor((ms + ALARM_EARLY_TOLERANCE_MS - QUESTION_MS) / ROUND_MS);
}

/**
 * The round whose results an alarm must send at `ms`, or null if it fired much too early or that round is already
 * done. `due` is the round the alarm was set for (undefined: set before T13). An alarm that is late by more than a
 * round sends only the latest one: the older ones are no longer on any screen.
 */
export function roundToReveal(due: number | undefined, ms: number): number | null {
  if (due === undefined) return lastRevealedRound(ms);
  if (ms + ALARM_EARLY_TOLERANCE_MS < revealTimeMs(due)) return null;
  return Math.max(due, Math.floor((ms - QUESTION_MS) / ROUND_MS));
}

/**
 * Per-socket state, kept in the WebSocket attachment so it survives hibernation.
 * r = round this state belongs to, c = choice voted in round r (-1 = none),
 * n = frames received in round r, p = choice voted in round r - 1 (missing = none), kept because a late alarm can
 * still have to count it. One earlier round is enough: see roundToReveal.
 */
export interface SocketState {
  r: number;
  c: number;
  n: number;
  p?: number;
}

/** The choice this socket voted in `round`, or -1. */
export function choiceIn(state: SocketState | null, round: number): number {
  if (state === null) return -1;
  if (state.r === round) return state.c;
  return state.r === round + 1 ? (state.p ?? -1) : -1;
}

const encoder = new TextEncoder();

/** Returns the choice if `frame` is a valid vote for `round` at `now`, else null. */
export function parseVote(frame: string | ArrayBuffer, round: number, now: number): number | null {
  if (typeof frame !== "string") return null;
  if (frame.length > MAX_FRAME_BYTES || encoder.encode(frame).byteLength > MAX_FRAME_BYTES) return null;
  if (roundAt(now) !== round || !isQuestionPhase(now)) return null;

  let msg: unknown;
  try {
    msg = JSON.parse(frame);
  } catch {
    return null;
  }
  if (typeof msg !== "object" || msg === null || Array.isArray(msg)) return null;

  const { t, r, c } = msg as Record<string, unknown>;
  if (t !== "vote") return null;
  if (r !== round) return null;
  if (typeof c !== "number" || !Number.isInteger(c) || c < 0 || c >= CHOICES) return null;
  return c;
}

/**
 * Applies one incoming frame to a socket's state. Every frame counts toward the
 * per-round limit; a valid vote replaces the previous one (last vote wins).
 * Returns the new state to store, or null when the frame is dropped by the rate limit.
 */
export function applyFrame(prev: SocketState | null, frame: string | ArrayBuffer, now: number): SocketState | null {
  const round = roundAt(now);
  const state: SocketState = prev !== null && prev.r === round ? { ...prev } : { r: round, c: -1, n: 0 };
  if (prev !== null && prev.r !== round) {
    const before = choiceIn(prev, round - 1);
    if (before >= 0) state.p = before;
  }
  if (state.n >= MAX_MESSAGES_PER_ROUND) return null;
  state.n++;
  const choice = parseVote(frame, round, now);
  if (choice !== null) state.c = choice;
  return state;
}

/** Counts the votes cast for `round`. */
export function tally(states: Iterable<SocketState | null>, round: number): number[] {
  const counts = new Array<number>(CHOICES).fill(0);
  for (const s of states) {
    const choice = choiceIn(s, round);
    if (choice >= 0 && choice < CHOICES) counts[choice]++;
  }
  return counts;
}

export class GameRoom extends DurableObject<Env> {
  constructor(ctx: DurableObjectState, env: Env) {
    super(ctx, env);
    // Applies to every attached socket, also those accepted before a deploy.
    ctx.setWebSocketAutoResponse(new WebSocketRequestResponsePair(PING, PONG));
  }

  /** Current time in ms. A method so tests can pin the clock. */
  now(): number {
    return Date.now();
  }

  async fetch(request: Request): Promise<Response> {
    if (request.headers.get("Upgrade")?.toLowerCase() !== "websocket") {
      return new Response("Expected a WebSocket upgrade", { status: 426 });
    }

    const pair = new WebSocketPair();
    const [client, server] = [pair[0], pair[1]];
    const id = new URL(request.url).searchParams.get("id") ?? "";
    if (PAGE_ID.test(id)) {
      const lost = this.ctx.getWebSockets(id);
      this.ctx.acceptWebSocket(server, [id]);
      this.replace(lost, server);
    } else {
      this.ctx.acceptWebSocket(server);
    }

    const now = this.now();
    server.send(JSON.stringify({ t: "hello", now, players: this.players().length }));

    if ((await this.ctx.storage.getAlarm()) === null) await this.scheduleReveal(roundAt(nextRevealAfter(now)));

    return new Response(null, { status: 101, webSocket: client });
  }

  async webSocketMessage(ws: WebSocket, message: string | ArrayBuffer): Promise<void> {
    // Only the first ping after a deploy can get here, before the new room has set its auto-response.
    if (message === PING) {
      ws.send(PONG);
      return;
    }
    const next = applyFrame(ws.deserializeAttachment() as SocketState | null, message, this.now());
    if (next !== null) ws.serializeAttachment(next);
  }

  async webSocketClose(ws: WebSocket): Promise<void> {
    closeQuietly(ws, 1000, "closed");
  }

  async webSocketError(ws: WebSocket): Promise<void> {
    closeQuietly(ws, 1011, "error");
  }

  async alarm(): Promise<void> {
    const sockets = this.players();
    // No players: stop the alarm chain so an empty room costs nothing.
    if (sockets.length === 0) return;

    const due = await this.ctx.storage.get<number>(DUE_KEY);
    const round = roundToReveal(due, this.now());
    if (round === null) {
      await this.scheduleReveal(due!);
      return;
    }
    // Before sending: a run that is repeated after a failure then finds this round done and sends nothing twice.
    await this.scheduleReveal(round + 1);

    const counts = tally(
      sockets.map((ws) => ws.deserializeAttachment() as SocketState | null),
      round,
    );
    const results = JSON.stringify({ t: "results", r: round, counts, players: sockets.length });
    for (const ws of sockets) {
      try {
        ws.send(results);
      } catch {
        // Socket is closing; it drops out of getWebSockets() on its own.
      }
    }
  }

  /** The connected sockets. A closed one stays in getWebSockets() until the other side answers, which a dead one never does. */
  private players(): WebSocket[] {
    return this.ctx.getWebSockets().filter((ws) => ws.readyState === WebSocket.OPEN);
  }

  /** Closes the connections that a page lost and moves its vote to the new one, so it counts once. */
  private replace(lost: WebSocket[], ws: WebSocket): void {
    for (const old of lost) {
      if (old.readyState !== WebSocket.OPEN) continue;
      const state = old.deserializeAttachment() as SocketState | null;
      // The client starts counting its frames again on a new connection.
      if (state !== null) ws.serializeAttachment({ ...state, n: 0 });
      closeQuietly(old, 4000, "replaced");
    }
  }

  private async scheduleReveal(round: number): Promise<void> {
    // Not awaited separately, so both are written together or not at all.
    const due = this.ctx.storage.put(DUE_KEY, round);
    const alarm = this.ctx.storage.setAlarm(revealTimeMs(round));
    await Promise.all([due, alarm]);
  }
}

function closeQuietly(ws: WebSocket, code: number, reason: string): void {
  try {
    ws.close(code, reason);
  } catch {
    // Already closed.
  }
}
