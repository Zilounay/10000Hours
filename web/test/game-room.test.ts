import { env, exports } from "cloudflare:workers";
import { runDurableObjectAlarm, runInDurableObject } from "cloudflare:test";
import { afterEach, describe, expect, it, vi } from "vitest";
import { type GameRoom, MAX_MESSAGES_PER_ROUND, revealTimeMs, roundAt, ROUND_MS, type SocketState } from "../src/game-room";

type Stub = DurableObjectStub<GameRoom>;
type Msg = Record<string, unknown>;

// A round about a day ahead, so alarms the room schedules never fire on their own during a test.
const R = roundAt(Date.now()) + 5_000;
const START = R * ROUND_MS;
const vote = (r: number, c: number) => JSON.stringify({ t: "vote", r, c });

let roomSeq = 0;
const openSockets: WebSocket[] = [];

afterEach(() => {
  for (const ws of openSockets.splice(0)) {
    try {
      ws.close(1000, "test done");
    } catch {
      // already closed
    }
  }
});

function newRoom(): Stub {
  return env.GAME_ROOM.get(env.GAME_ROOM.idFromName(`test-room-${roomSeq++}`));
}

/** Pins the room's clock. Creates the instance if needed, so call it before connecting. */
function setClock(stub: Stub, ms: number): Promise<void> {
  return runInDurableObject(stub, (room: GameRoom) => {
    room.now = () => ms;
  });
}

async function connect(stub: Stub): Promise<{ ws: WebSocket; messages: Msg[] }> {
  const res = await stub.fetch("http://room/ws", { headers: { Upgrade: "websocket" } });
  expect(res.status).toBe(101);
  const ws = res.webSocket!;
  const messages: Msg[] = [];
  ws.addEventListener("message", (e) => {
    messages.push(JSON.parse(e.data as string) as Msg);
  });
  ws.accept();
  openSockets.push(ws);
  return { ws, messages };
}

/** Delivers a frame to the room's i-th server-side socket, as the runtime would. */
function deliver(stub: Stub, socket: number, frame: string): Promise<void> {
  return runInDurableObject(stub, async (room: GameRoom, state) => {
    await room.webSocketMessage(state.getWebSockets()[socket], frame);
  });
}

function socketStates(stub: Stub): Promise<(SocketState | null)[]> {
  return runInDurableObject(stub, (_room: GameRoom, state) =>
    state.getWebSockets().map((ws) => ws.deserializeAttachment() as SocketState | null),
  );
}

function getAlarm(stub: Stub): Promise<number | null> {
  return runInDurableObject(stub, (_room: GameRoom, state) => state.storage.getAlarm());
}

async function reveal(stub: Stub, round: number): Promise<void> {
  await setClock(stub, revealTimeMs(round));
  expect(await runDurableObjectAlarm(stub)).toBe(true);
}

describe("GameRoom", () => {
  it("says hello with the server time and player count", async () => {
    const room = newRoom();
    await setClock(room, START + 1_000);
    const a = await connect(room);
    const b = await connect(room);
    await vi.waitFor(() => expect(b.messages).toHaveLength(1));
    expect(a.messages[0]).toEqual({ t: "hello", now: START + 1_000, players: 1 });
    expect(b.messages[0]).toEqual({ t: "hello", now: START + 1_000, players: 2 });
  });

  it("accepts a vote for the current round in the question phase", async () => {
    const room = newRoom();
    await setClock(room, START + 3_000);
    await connect(room);
    await deliver(room, 0, vote(R, 2));
    expect(await socketStates(room)).toEqual([{ r: R, c: 2, n: 1 }]);
  });

  it("rejects votes in the reveal phase and for other rounds", async () => {
    const room = newRoom();
    await setClock(room, START + 3_000);
    await connect(room);
    await deliver(room, 0, vote(R - 1, 1));
    await deliver(room, 0, vote(R + 1, 1));
    await setClock(room, START + 15_000);
    await deliver(room, 0, vote(R, 1));
    expect(await socketStates(room)).toEqual([{ r: R, c: -1, n: 3 }]);
  });

  it("last vote wins and a changed vote moves the counts", async () => {
    const room = newRoom();
    await setClock(room, START + 2_000);
    const a = await connect(room);
    await connect(room);
    await deliver(room, 0, vote(R, 0));
    await deliver(room, 1, vote(R, 0));
    await deliver(room, 0, vote(R, 3));

    await reveal(room, R);
    await vi.waitFor(() => expect(a.messages.at(-1)?.t).toBe("results"));
    expect(a.messages.at(-1)).toEqual({ t: "results", r: R, counts: [1, 0, 0, 1], players: 2 });
  });

  it(`ignores frames past ${MAX_MESSAGES_PER_ROUND} per socket per round`, async () => {
    const room = newRoom();
    await setClock(room, START + 1_000);
    await connect(room);
    for (let i = 0; i < MAX_MESSAGES_PER_ROUND; i++) await deliver(room, 0, vote(R, 1));
    await deliver(room, 0, vote(R, 2));
    expect(await socketStates(room)).toEqual([{ r: R, c: 1, n: MAX_MESSAGES_PER_ROUND }]);

    // Next round the socket may vote again.
    await setClock(room, START + ROUND_MS + 1_000);
    await deliver(room, 0, vote(R + 1, 2));
    expect(await socketStates(room)).toEqual([{ r: R + 1, c: 2, n: 1 }]);
  });

  it("broadcasts results counts to every socket at reveal and schedules the next reveal", async () => {
    const room = newRoom();
    await setClock(room, START + 1_000);
    const sockets = [await connect(room), await connect(room), await connect(room), await connect(room)];
    expect(await getAlarm(room)).toBe(revealTimeMs(R));
    await deliver(room, 0, vote(R, 1));
    await deliver(room, 1, vote(R, 1));
    await deliver(room, 2, vote(R, 3));
    // Socket 3 does not vote.

    await reveal(room, R);
    const expected = { t: "results", r: R, counts: [0, 2, 0, 1], players: 4 };
    for (const s of sockets) await vi.waitFor(() => expect(s.messages.at(-1)).toEqual(expected));
    expect(await getAlarm(room)).toBe(revealTimeMs(R + 1));

    // Votes from round R do not leak into round R + 1.
    await reveal(room, R + 1);
    for (const s of sockets) {
      await vi.waitFor(() => expect(s.messages.at(-1)).toEqual({ t: "results", r: R + 1, counts: [0, 0, 0, 0], players: 4 }));
    }
  });

  it("counts a vote sent over a real socket", async () => {
    const room = newRoom();
    await setClock(room, START + 4_000);
    const { ws, messages } = await connect(room);
    ws.send(vote(R, 2));
    await vi.waitFor(async () => expect(await socketStates(room)).toEqual([{ r: R, c: 2, n: 1 }]));
    await reveal(room, R);
    await vi.waitFor(() => expect(messages.at(-1)).toEqual({ t: "results", r: R, counts: [0, 0, 1, 0], players: 1 }));
  });

  it("schedules a connect-time alarm for the next reveal, even mid-reveal", async () => {
    const room = newRoom();
    await setClock(room, START + 17_000);
    await connect(room);
    expect(await getAlarm(room)).toBe(revealTimeMs(R + 1));
  });

  it("sets no alarm while empty and stops the alarm chain when everyone leaves", async () => {
    const room = newRoom();
    await setClock(room, START + 1_000);
    expect(await getAlarm(room)).toBeNull();

    const { ws } = await connect(room);
    expect(await getAlarm(room)).toBe(revealTimeMs(R));
    ws.close(1000, "bye");
    await vi.waitFor(async () => expect(await socketStates(room)).toEqual([]));

    await reveal(room, R);
    expect(await getAlarm(room)).toBeNull();
  });
});

describe("worker", () => {
  const origin = "http://example.com";
  const wsUrl = `${origin}/ws/escape-from-tarkov`;

  async function open(url: string, headers: Record<string, string>): Promise<Response> {
    const res = await exports.default.fetch(url, { headers });
    if (res.webSocket) {
      res.webSocket.accept();
      openSockets.push(res.webSocket);
    }
    return res;
  }

  it("forwards a same-origin WebSocket upgrade to the game room", async () => {
    const res = await open(wsUrl, { Upgrade: "websocket", Origin: origin });
    expect(res.status).toBe(101);
    const ws = res.webSocket!;
    const hello = await new Promise<Msg>((resolve) =>
      ws.addEventListener("message", (e) => resolve(JSON.parse(e.data as string) as Msg)),
    );
    expect(hello.t).toBe("hello");
  });

  it("allows the production origin", async () => {
    const res = await open(wsUrl, { Upgrade: "websocket", Origin: "https://10000hours.meme" });
    expect(res.status).toBe(101);
  });

  it("rejects other or missing origins", async () => {
    expect((await open(wsUrl, { Upgrade: "websocket", Origin: "https://evil.example" })).status).toBe(403);
    expect((await open(wsUrl, { Upgrade: "websocket" })).status).toBe(403);
  });

  it("rejects unknown games and non-upgrade requests", async () => {
    expect((await open(`${origin}/ws/world-of-warcraft`, { Upgrade: "websocket", Origin: origin })).status).toBe(404);
    expect((await open(wsUrl, { Origin: origin })).status).toBe(426);
  });

  it("serves everything else from the static assets", async () => {
    const res = await exports.default.fetch(`${origin}/`);
    expect(res.status).toBe(200);
    expect(await res.text()).toContain("10000 Hours");
  });
});
