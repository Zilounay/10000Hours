import { describe, expect, it } from "vitest";
import {
  applyFrame,
  isQuestionPhase,
  lastRevealedRound,
  MAX_MESSAGES_PER_ROUND,
  nextRevealAfter,
  parseVote,
  revealTimeMs,
  roundAt,
  ROUND_MS,
  type SocketState,
  tally,
} from "../src/game-room";

const R = 89_012_340;
const START = R * ROUND_MS;
const vote = (r: number, c: unknown) => JSON.stringify({ t: "vote", r, c });

describe("round math", () => {
  it("follows round = floor(unixSeconds / 20)", () => {
    expect(roundAt(START)).toBe(R);
    expect(roundAt(START + 19_999)).toBe(R);
    expect(roundAt(START + 20_000)).toBe(R + 1);
  });

  it("has a 15 s question phase then a 5 s reveal", () => {
    expect(isQuestionPhase(START)).toBe(true);
    expect(isQuestionPhase(START + 14_999)).toBe(true);
    expect(isQuestionPhase(START + 15_000)).toBe(false);
    expect(isQuestionPhase(START + 19_999)).toBe(false);
    expect(revealTimeMs(R)).toBe((R * 20 + 15) * 1000);
  });

  it("schedules the next reveal strictly in the future", () => {
    expect(nextRevealAfter(START)).toBe(revealTimeMs(R));
    expect(nextRevealAfter(START + 14_999)).toBe(revealTimeMs(R));
    expect(nextRevealAfter(START + 15_000)).toBe(revealTimeMs(R + 1));
    expect(nextRevealAfter(START + 19_999)).toBe(revealTimeMs(R + 1));
  });

  it("maps an alarm to the round it reveals, even if slightly early or late", () => {
    expect(lastRevealedRound(revealTimeMs(R))).toBe(R);
    expect(lastRevealedRound(revealTimeMs(R) - 500)).toBe(R);
    expect(lastRevealedRound(revealTimeMs(R) + 4_000)).toBe(R);
  });
});

describe("parseVote", () => {
  const now = START + 5_000;

  it("accepts a vote for the current round in the question phase", () => {
    for (const c of [0, 1, 2, 3]) expect(parseVote(vote(R, c), R, now)).toBe(c);
  });

  it("rejects votes during the reveal", () => {
    expect(parseVote(vote(R, 1), R, START + 15_000)).toBeNull();
    expect(parseVote(vote(R, 1), R, START + 19_000)).toBeNull();
  });

  it("rejects votes for another round", () => {
    expect(parseVote(vote(R - 1, 1), R, now)).toBeNull();
    expect(parseVote(vote(R + 1, 1), R, now)).toBeNull();
    expect(parseVote(vote(String(R) as unknown as number, 1), R, now)).toBeNull();
  });

  it("rejects bad choices", () => {
    for (const c of [-1, 4, 1.5, "1", null, undefined]) expect(parseVote(vote(R, c), R, now)).toBeNull();
  });

  it("rejects malformed and non-vote frames", () => {
    expect(parseVote("not json", R, now)).toBeNull();
    expect(parseVote("null", R, now)).toBeNull();
    expect(parseVote("[1,2]", R, now)).toBeNull();
    expect(parseVote(JSON.stringify({ t: "chat", r: R, c: 1 }), R, now)).toBeNull();
    expect(parseVote(new TextEncoder().encode(vote(R, 1)).buffer as ArrayBuffer, R, now)).toBeNull();
  });

  it("ignores frames over 200 bytes", () => {
    const padded = (len: number) => {
      const base = JSON.stringify({ t: "vote", r: R, c: 1, p: "" });
      return JSON.stringify({ t: "vote", r: R, c: 1, p: "x".repeat(len - base.length) });
    };
    expect(padded(200)).toHaveLength(200);
    expect(parseVote(padded(200), R, now)).toBe(1);
    expect(parseVote(padded(201), R, now)).toBeNull();
    // 200 characters but more than 200 bytes in UTF-8.
    const multibyte = JSON.stringify({ t: "vote", r: R, c: 1, p: "é".repeat(150) });
    expect(parseVote(multibyte, R, now)).toBeNull();
  });
});

describe("applyFrame", () => {
  const now = START + 5_000;

  it("last vote wins", () => {
    let s = applyFrame(null, vote(R, 1), now)!;
    s = applyFrame(s, vote(R, 3), now)!;
    expect(s).toEqual({ r: R, c: 3, n: 2 });
  });

  it("keeps the previous vote when a later frame is invalid", () => {
    let s = applyFrame(null, vote(R, 2), now)!;
    s = applyFrame(s, "garbage", now)!;
    s = applyFrame(s, vote(R, 1), START + 16_000)!;
    expect(s).toEqual({ r: R, c: 2, n: 3 });
  });

  it("starts fresh in a new round", () => {
    const s = applyFrame({ r: R - 1, c: 2, n: 10 }, "garbage", now)!;
    expect(s).toEqual({ r: R, c: -1, n: 1 });
  });

  it(`drops everything after ${MAX_MESSAGES_PER_ROUND} frames in a round`, () => {
    let s: SocketState | null = null;
    for (let i = 0; i < MAX_MESSAGES_PER_ROUND; i++) s = applyFrame(s, vote(R, 0), now);
    expect(s).toEqual({ r: R, c: 0, n: MAX_MESSAGES_PER_ROUND });
    expect(applyFrame(s, vote(R, 3), now)).toBeNull();
    // The limit resets with the next round.
    expect(applyFrame(s, vote(R + 1, 3), now + ROUND_MS)).toEqual({ r: R + 1, c: 3, n: 1 });
  });
});

describe("tally", () => {
  it("counts only votes cast for the given round", () => {
    const states: (SocketState | null)[] = [
      { r: R, c: 0, n: 1 },
      { r: R, c: 2, n: 1 },
      { r: R, c: 2, n: 4 },
      { r: R, c: -1, n: 1 },
      { r: R - 1, c: 3, n: 1 },
      null,
    ];
    expect(tally(states, R)).toEqual([1, 0, 2, 0]);
  });
});
