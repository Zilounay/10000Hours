import { env, exports } from "cloudflare:workers";
import { evictDurableObject, runDurableObjectAlarm, runInDurableObject } from "cloudflare:test";
import { afterEach, describe, expect, it, vi } from "vitest";
import { GameRoom, MAX_MESSAGES_PER_ROUND, PING, PONG, revealTimeMs, roundAt, ROUND_MS, type SocketState } from "../src/game-room";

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

async function connect(stub: Stub, id = ""): Promise<{ ws: WebSocket; messages: Msg[] }> {
  const res = await stub.fetch(`http://room/ws?id=${id}`, { headers: { Upgrade: "websocket" } });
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
    expect(await socketStates(room)).toEqual([{ r: R + 1, c: 2, n: 1, p: 1 }]);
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

describe("GameRoom ping", () => {
  const pongs = (messages: Msg[]) => messages.filter((m) => m.t === "pong").length;

  it("is answered without waking a hibernated room and does not count as a frame", async () => {
    const room = newRoom();
    await setClock(room, START + 1_000);
    const { ws, messages } = await connect(room);
    await deliver(room, 0, vote(R, 2));
    await evictDurableObject(room);

    const frames = vi.spyOn(GameRoom.prototype, "webSocketMessage");
    // The room's constructor makes this pair, so a call shows that the room woke up.
    const started = vi.spyOn(globalThis as unknown as Record<"WebSocketRequestResponsePair", () => void>, "WebSocketRequestResponsePair");
    for (let i = 1; i <= MAX_MESSAGES_PER_ROUND + 5; i++) ws.send(PING);
    await vi.waitFor(() => expect(pongs(messages)).toBe(MAX_MESSAGES_PER_ROUND + 5));
    expect(frames).not.toHaveBeenCalled();
    expect(started).not.toHaveBeenCalled();

    expect(await socketStates(room)).toEqual([{ r: R, c: 2, n: 1 }]); // this wakes it
    expect(started).toHaveBeenCalledTimes(1);
    vi.restoreAllMocks();
  });

  it("must match exactly: anything else is an ordinary frame", async () => {
    const room = newRoom();
    await setClock(room, START + 1_000);
    const { ws, messages } = await connect(room);
    ws.send('{"t": "ping"}');
    await vi.waitFor(async () => expect(await socketStates(room)).toEqual([{ r: R, c: -1, n: 1 }]));
    expect(pongs(messages)).toBe(0);
  });

  it("works on a socket that was connected before the deploy", async () => {
    const room = newRoom();
    await setClock(room, START + 1_000);
    const { ws, messages } = await connect(room);
    // What the old version leaves behind: no auto-response, and a hibernated room with an attached socket.
    await runInDurableObject(room, (_room: GameRoom, state) => state.setWebSocketAutoResponse());
    const frames = vi.spyOn(GameRoom.prototype, "webSocketMessage");
    await evictDurableObject(room);

    ws.send(PING); // wakes the new version, which answers itself
    await vi.waitFor(() => expect(pongs(messages)).toBe(1));
    expect(frames).toHaveBeenCalledTimes(1);
    ws.send(PING); // from now on the runtime answers
    await vi.waitFor(() => expect(pongs(messages)).toBe(2));
    expect(frames).toHaveBeenCalledTimes(1);
    expect(await socketStates(room)).toEqual([null]);
    vi.restoreAllMocks();
  });
});

describe("GameRoom alarm", () => {
  const results = (messages: Msg[]) => messages.filter((m) => m.t === "results");
  const fire = async (stub: Stub, ms: number) => {
    await setClock(stub, ms);
    expect(await runDurableObjectAlarm(stub)).toBe(true);
  };
  /** Waits for a pong, so every message sent before it has arrived. */
  const settled = async (c: { ws: WebSocket; messages: Msg[] }) => {
    const before = c.messages.filter((m) => m.t === "pong").length;
    c.ws.send(PING);
    await vi.waitFor(() => expect(c.messages.filter((m) => m.t === "pong").length).toBe(before + 1));
  };

  it("fired after the next round has started still counts the votes of its own round, also after hibernation", async () => {
    const room = newRoom();
    await setClock(room, START + 1_000);
    const a = await connect(room);
    await connect(room);
    await deliver(room, 0, vote(R, 2));
    await deliver(room, 1, vote(R, 3));
    await setClock(room, START + ROUND_MS + 2_000);
    await deliver(room, 0, vote(R + 1, 0));
    await evictDurableObject(room);

    // 19.2 s late: closer to the next reveal than to its own.
    await fire(room, START + ROUND_MS + 14_200);
    await settled(a);
    expect(results(a.messages)).toEqual([{ t: "results", r: R, counts: [0, 0, 1, 1], players: 2 }]);
    expect(await getAlarm(room)).toBe(revealTimeMs(R + 1));

    await fire(room, revealTimeMs(R + 1));
    await settled(a);
    expect(results(a.messages).slice(1)).toEqual([{ t: "results", r: R + 1, counts: [1, 0, 0, 0], players: 2 }]);
  });

  it("late by more than a round sends only the latest round, with all its votes", async () => {
    const room = newRoom();
    await setClock(room, START + 1_000);
    const a = await connect(room);
    for (const [round, choice] of [[R, 0], [R + 1, 1], [R + 2, 2]]) {
      await setClock(room, round * ROUND_MS + 1_000);
      await deliver(room, 0, vote(round, choice));
    }
    await fire(room, START + 2 * ROUND_MS + 3_000);
    await settled(a);
    expect(results(a.messages)).toEqual([{ t: "results", r: R + 1, counts: [0, 1, 0, 0], players: 1 }]);
    expect(await getAlarm(room)).toBe(revealTimeMs(R + 2));
  });

  it("fired slightly early sends its round once and goes on with the next", async () => {
    const room = newRoom();
    await setClock(room, START + 1_000);
    const a = await connect(room);
    await deliver(room, 0, vote(R, 1));
    await fire(room, revealTimeMs(R) - 800);
    expect(await getAlarm(room)).toBe(revealTimeMs(R + 1));
    // The same alarm again: nothing new is due.
    await fire(room, revealTimeMs(R) + 5);
    await settled(a);
    expect(results(a.messages)).toEqual([{ t: "results", r: R, counts: [0, 1, 0, 0], players: 1 }]);
    expect(await getAlarm(room)).toBe(revealTimeMs(R + 1));
  });

  it("sends nothing when the next alarm cannot be stored, so the repeated run is the only one", async () => {
    const room = newRoom();
    await setClock(room, START + 1_000);
    const a = await connect(room);
    await setClock(room, revealTimeMs(R));
    await runInDurableObject(room, async (instance: GameRoom, state) => {
      vi.spyOn(state.storage, "setAlarm").mockRejectedValueOnce(new Error("storage down"));
      await expect(instance.alarm()).rejects.toThrow("storage down");
      await state.storage.put("due", R); // the failed write is rolled back with the alarm
    });
    await settled(a);
    expect(results(a.messages)).toEqual([]);
    await fire(room, revealTimeMs(R) + 2_000);
    await settled(a);
    expect(results(a.messages)).toHaveLength(1);
  });

  it("carries on with an alarm and attachments from before the deploy", async () => {
    const room = newRoom();
    await setClock(room, START + 1_000);
    const a = await connect(room);
    await connect(room);
    await runInDurableObject(room, async (_room: GameRoom, state) => {
      await state.storage.delete("due");
      for (const ws of state.getWebSockets()) ws.serializeAttachment({ r: R, c: 3, n: 2 });
    });
    await setClock(room, START + ROUND_MS + 1_000);
    await deliver(room, 0, vote(R + 1, 0));
    await fire(room, START + ROUND_MS + 2_000);
    await settled(a);
    expect(results(a.messages)).toEqual([{ t: "results", r: R, counts: [0, 0, 0, 2], players: 2 }]);
    expect(await getAlarm(room)).toBe(revealTimeMs(R + 1));
  });
});

describe("GameRoom reconnect", () => {
  const ID = "0123456789abcdef0123456789abcdef";

  it("replaces the connection of the same page: one player, one vote", async () => {
    const room = newRoom();
    await setClock(room, START + 1_000);
    // The peer of the first socket never answers the close, like a dead connection.
    const lost = await room.fetch(`http://room/ws?id=${ID}`, { headers: { Upgrade: "websocket" } });
    lost.webSocket!.accept({ allowHalfOpen: true });
    const other = await connect(room);
    await deliver(room, 0, vote(R, 1));
    await deliver(room, 1, vote(R, 1));

    const back = await connect(room, ID);
    await vi.waitFor(() => expect(back.messages[0]).toMatchObject({ t: "hello", players: 2 }));
    back.ws.send(vote(R, 2));
    await vi.waitFor(async () => expect(await socketStates(room)).toContainEqual({ r: R, c: 2, n: 1 }));
    await evictDurableObject(room);
    const listed = await runInDurableObject(room, (_room: GameRoom, state) => state.getWebSockets().map((ws) => ws.readyState));
    expect(listed.sort()).toEqual([1, 1, 2]); // the dead one is still there, also after hibernation

    await reveal(room, R);
    await vi.waitFor(() => expect(other.messages.at(-1)).toEqual({ t: "results", r: R, counts: [0, 1, 1, 0], players: 2 }));
  });

  it("keeps the vote when the page is back too late to send it again", async () => {
    const room = newRoom();
    await setClock(room, START + 14_000);
    await connect(room, ID);
    await deliver(room, 0, vote(R, 3));
    await setClock(room, START + 15_500); // the alarm is late
    const back = await connect(room, ID);
    await reveal(room, R);
    await vi.waitFor(() => expect(back.messages.at(-1)).toEqual({ t: "results", r: R, counts: [0, 0, 0, 1], players: 1 }));
  });

  it("keeps other pages, and pages without a valid id, apart", async () => {
    const room = newRoom();
    await setClock(room, START + 1_000);
    for (const id of ["", "", "short", "short", "a b".repeat(10), ID, "x".repeat(32)]) await connect(room, id);
    const last = await connect(room, ID);
    await vi.waitFor(() => expect(last.messages[0]).toMatchObject({ players: 7 }));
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
