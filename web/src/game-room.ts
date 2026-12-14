import { DurableObject } from "cloudflare:workers";

// Round math is the contract shared with the generator and the client:
// round = floor(unixSeconds / 20); seconds 0-14 are the question phase, 15-19 the reveal.
export const ROUND_MS = 20_000;
export const QUESTION_MS = 15_000;
export const MAX_FRAME_BYTES = 200;
export const MAX_MESSAGES_PER_ROUND = 10;
export const CHOICES = 4;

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
 * Per-socket state, kept in the WebSocket attachment so it survives hibernation.
 * r = round this state belongs to, c = choice voted in round r (-1 = none),
 * n = frames received in round r.
 */
export interface SocketState {
  r: number;
  c: number;
  n: number;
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
    if (s !== null && s.r === round && s.c >= 0 && s.c < CHOICES) counts[s.c]++;
  }
  return counts;
}

export class GameRoom extends DurableObject<Env> {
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
    this.ctx.acceptWebSocket(server);

    const now = this.now();
    server.send(JSON.stringify({ t: "hello", now, players: this.ctx.getWebSockets().length }));

    if ((await this.ctx.storage.getAlarm()) === null) {
      await this.ctx.storage.setAlarm(nextRevealAfter(now));
    }

    return new Response(null, { status: 101, webSocket: client });
  }

  async webSocketMessage(ws: WebSocket, message: string | ArrayBuffer): Promise<void> {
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
    const sockets = this.ctx.getWebSockets();
    // No players: stop the alarm chain so an empty room costs nothing.
    if (sockets.length === 0) return;

    const round = lastRevealedRound(this.now());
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

    await this.ctx.storage.setAlarm(revealTimeMs(round + 1));
  }
}

function closeQuietly(ws: WebSocket, code: number, reason: string): void {
  try {
    ws.close(code, reason);
  } catch {
    // Already closed.
  }
}
