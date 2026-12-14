import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { createVoteSocket, PING as CLIENT_PING, PONG as CLIENT_PONG } from "../public/vote-socket.js";
import { PING, PONG } from "../src/game-room";

/** A browser socket whose close() hangs in CLOSING, as it does on a dead connection. */
class FakeSocket {
  static readonly OPEN = 1;
  static all: FakeSocket[] = [];
  readyState = 0;
  sent: string[] = [];
  onmessage: ((event: { data: string }) => void) | null = null;
  onclose: (() => void) | null = null;

  constructor(readonly url: string) {
    FakeSocket.all.push(this);
  }
  send(text: string): void {
    this.sent.push(text);
  }
  close(): void {
    this.readyState = 2;
  }
  message(data: string): void {
    this.onmessage!({ data });
  }
  hello(): void {
    this.readyState = 1;
    this.message(HELLO);
  }
  closed(): void {
    this.readyState = 3;
    this.onclose!();
  }
}

const HELLO = '{"t":"hello","now":1,"players":1}';
const RESULTS = '{"t":"results","r":1,"counts":[0,0,0,0],"players":1}';

const page = { visibilityState: "visible" };
let statuses: string[];
let received: string[];
let room: ReturnType<typeof createVoteSocket>;

const sockets = () => FakeSocket.all;
const last = () => FakeSocket.all.at(-1)!;
const pings = (ws: FakeSocket) => ws.sent.filter((text) => text === PING).length;
const wait = (seconds: number) => vi.advanceTimersByTime(seconds * 1_000);

beforeEach(() => {
  vi.useFakeTimers();
  vi.stubGlobal("WebSocket", FakeSocket);
  vi.stubGlobal("document", page);
  page.visibilityState = "visible";
  FakeSocket.all = [];
  statuses = [];
  received = [];
  room = createVoteSocket({
    url: "ws://test/ws",
    onStatus: (status: string) => statuses.push(status),
    onMessage: (text: string) => received.push(text),
  });
  room.connect();
});

afterEach(() => {
  vi.useRealTimers();
  vi.unstubAllGlobals();
});

/** Connected to a room that answered the first ping. */
function connected(): FakeSocket {
  last().hello();
  last().message(PONG);
  return last();
}

describe("vote socket", () => {
  it("uses the texts that the room answers", () => {
    expect([CLIENT_PING, CLIENT_PONG]).toEqual([PING, PONG]);
  });

  it("pings after the hello and then after every 30 s of silence, and keeps the pongs to itself", () => {
    const ws = connected();
    expect(pings(ws)).toBe(1);
    for (let n = 2; n <= 5; n++) {
      wait(29);
      expect(pings(ws)).toBe(n - 1);
      wait(1);
      expect(pings(ws)).toBe(n);
      ws.message(PONG);
    }
    expect(sockets()).toHaveLength(1);
    expect(received).toEqual([HELLO]);
  });

  it("leaves a dead connection 10 s after the ping and connects again 1 s later", () => {
    const dead = connected();
    wait(30);
    wait(9.9);
    expect(sockets()).toHaveLength(1);
    wait(0.1);
    expect(dead.readyState).toBe(2);
    expect(statuses.at(-1)).toBe("offline");
    expect(room.isOpen()).toBe(false);
    wait(1);
    expect(sockets()).toHaveLength(2);
    last().hello();
    expect(room.isOpen()).toBe(true);
    expect(received).toEqual([HELLO, HELLO]);

    // Whatever the old socket still does is ignored.
    dead.message(RESULTS);
    dead.closed();
    wait(5);
    expect(received).toEqual([HELLO, HELLO]);
    expect(sockets()).toHaveLength(2);
    expect(statuses.at(-1)).toBe("connecting");
  });

  it("takes any message as proof of life", () => {
    const ws = connected();
    for (let n = 2; n <= 10; n++) {
      wait(30);
      expect(pings(ws)).toBe(n);
      wait(9.9);
      ws.message(RESULTS);
    }
    expect(sockets()).toHaveLength(1);
  });

  it("sends no ping while the results keep coming", () => {
    const ws = connected();
    for (let n = 0; n < 30; n++) {
      wait(20);
      ws.message(RESULTS);
    }
    expect(pings(ws)).toBe(1);
    expect(sockets()).toHaveLength(1);
  });

  it("stays connected to an older room that never answers a ping", () => {
    last().hello();
    const ws = last();
    for (let n = 0; n < 30; n++) {
      wait(20);
      ws.message(RESULTS);
    }
    expect(sockets()).toHaveLength(1);
    // But not when the results stop too.
    wait(61);
    expect(sockets()).toHaveLength(2);
  });

  it("gives up on a connection that never opens, with the growing delays", () => {
    for (const delay of [1, 2, 5, 10, 30, 30]) {
      const count = sockets().length;
      wait(10);
      expect(last().readyState).toBe(2);
      wait(delay - 0.1);
      expect(sockets()).toHaveLength(count);
      wait(0.1);
      expect(sockets()).toHaveLength(count + 1);
    }
    // A hello starts the delays again.
    connected();
    last().closed();
    const count = sockets().length;
    wait(1);
    expect(sockets()).toHaveLength(count + 1);
  });

  it("reconnects as before when the connection closes normally", () => {
    connected().closed();
    expect(statuses.at(-1)).toBe("offline");
    wait(1);
    expect(sockets()).toHaveLength(2);
  });

  it("sends no ping from a hidden page and checks at once when it is shown again", () => {
    const ws = connected();
    page.visibilityState = "hidden";
    wait(600);
    expect(pings(ws)).toBe(1);
    expect(sockets()).toHaveLength(1);

    page.visibilityState = "visible";
    room.wake();
    expect(pings(ws)).toBe(2);
    wait(10);
    expect(ws.readyState).toBe(2);
    wait(1);
    expect(sockets()).toHaveLength(2);
  });

  it("does not judge while hidden, even when the page was hidden during the wait", () => {
    const ws = connected();
    wait(30);
    page.visibilityState = "hidden";
    wait(60);
    expect(ws.readyState).toBe(1);
    page.visibilityState = "visible";
    room.wake();
    ws.message(PONG);
    wait(29);
    expect(sockets()).toHaveLength(1);
  });

  it("asks once more when its own timer was held back", () => {
    const ws = connected();
    wait(30);
    expect(pings(ws)).toBe(2);
    // The computer slept: the clock jumps, and the timer runs before the waiting messages are delivered.
    vi.setSystemTime(Date.now() + 3_600_000);
    wait(10);
    expect(ws.readyState).toBe(1);
    expect(pings(ws)).toBe(3);
    ws.message(PONG);
    wait(20);
    expect(sockets()).toHaveLength(1);
  });

  it("gives up after that second question", () => {
    const ws = connected();
    wait(30);
    vi.setSystemTime(Date.now() + 3_600_000);
    wait(10);
    vi.setSystemTime(Date.now() + 3_600_000);
    wait(10);
    expect(ws.readyState).toBe(2);
    wait(1);
    expect(sockets()).toHaveLength(2);
  });

  it("wake() does not restart a check that is running, and skips the delay when disconnected", () => {
    const ws = connected();
    wait(30);
    wait(6);
    room.wake();
    wait(4);
    expect(ws.readyState).toBe(2);
    room.wake();
    expect(sockets()).toHaveLength(2);
    wait(5);
    expect(sockets()).toHaveLength(2);
  });
});
