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
  roundToReveal,
  type SocketState,
  tally,
} from "../src/game-room";
import { MAX_RECIPE_PARTS, normalizeRecipe } from "../public/recipe.js";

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

  it("starts fresh in a new round and keeps the vote of the round before", () => {
    let s = applyFrame({ r: R - 1, c: 2, n: 10 }, "garbage", now)!;
    expect(s).toEqual({ r: R, c: -1, n: 1, p: 2 });
    s = applyFrame(s, vote(R, 1), now)!;
    expect(s).toEqual({ r: R, c: 1, n: 2, p: 2 });
    // One round on, the older vote is gone.
    expect(applyFrame(s, vote(R + 1, 0), now + ROUND_MS)).toEqual({ r: R + 1, c: 0, n: 1, p: 1 });
  });

  it("keeps no earlier vote when there was none in the round just before", () => {
    expect(applyFrame({ r: R - 1, c: -1, n: 3, p: 2 }, vote(R, 1), now)).toEqual({ r: R, c: 1, n: 1 });
    expect(applyFrame({ r: R - 2, c: 3, n: 3 }, vote(R, 1), now)).toEqual({ r: R, c: 1, n: 1 });
  });

  it(`drops everything after ${MAX_MESSAGES_PER_ROUND} frames in a round`, () => {
    let s: SocketState | null = null;
    for (let i = 0; i < MAX_MESSAGES_PER_ROUND; i++) s = applyFrame(s, vote(R, 0), now);
    expect(s).toEqual({ r: R, c: 0, n: MAX_MESSAGES_PER_ROUND });
    expect(applyFrame(s, vote(R, 3), now)).toBeNull();
    // The limit resets with the next round.
    expect(applyFrame(s, vote(R + 1, 3), now + ROUND_MS)).toEqual({ r: R + 1, c: 3, n: 1, p: 0 });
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

  it("finds the vote for a round in sockets that are already one round further", () => {
    const states: SocketState[] = [
      { r: R + 1, c: 0, n: 1, p: 3 },
      { r: R + 1, c: 0, n: 1 },
      { r: R + 2, c: 0, n: 1, p: 1 },
      { r: R, c: 3, n: 1, p: 1 },
    ];
    expect(tally(states, R)).toEqual([0, 0, 0, 2]);
  });
});

describe("roundToReveal", () => {
  const due = revealTimeMs(R);

  it("is the due round on time, slightly early, and late until the next reveal", () => {
    for (const ms of [due, due - 1_000, due + 4_999, due + ROUND_MS - 1]) expect(roundToReveal(R, ms)).toBe(R);
  });

  it("is the latest round when the alarm is more than a round late", () => {
    expect(roundToReveal(R, due + ROUND_MS)).toBe(R + 1);
    expect(roundToReveal(R, due + 3 * ROUND_MS + 8_000)).toBe(R + 3);
  });

  it("is nothing when the alarm is too early, such as a repeated one", () => {
    expect(roundToReveal(R, due - 1_001)).toBeNull();
    expect(roundToReveal(R + 1, due + 2)).toBeNull();
  });

  it("goes by the clock when no round was stored (alarm set before T13)", () => {
    expect(roundToReveal(undefined, due)).toBe(R);
    expect(roundToReveal(undefined, due + 8_000)).toBe(R);
  });
});

describe("normalizeRecipe", () => {
  const part = (n: number, extra: object = {}) => ({ label: `Part ${n}`, count: 1, image: `images/${n}.webp?v=1f0c9a3e`, tool: false, ...extra });

  it("is empty when the round has no recipe", () => {
    for (const none of [undefined, null, "nope", 5, {}]) expect(normalizeRecipe(none)).toEqual([]);
    expect(normalizeRecipe([])).toEqual([]);
  });

  it("keeps a recipe of one part", () => {
    expect(normalizeRecipe([part(1, { count: 3, tool: true })])).toEqual([part(1, { count: 3, tool: true })]);
  });

  it("keeps all 7 parts in order and drops anything past the 7th", () => {
    const seven = [1, 2, 3, 4, 5, 6, 7].map((n) => part(n));
    expect(MAX_RECIPE_PARTS).toBe(7);
    expect(normalizeRecipe(seven).map((p) => p.label)).toEqual(seven.map((p) => p.label));
    expect(normalizeRecipe([...seven, part(8)])).toHaveLength(7);
  });

  it("skips damaged parts and repairs a bad count, image or tool flag", () => {
    const result = normalizeRecipe([null, 4, { label: "" }, { label: " Bolts ", count: 0, image: "", tool: "yes" }, { label: "Nuts", count: 2.5 }]);
    expect(result).toEqual([
      { label: "Bolts", count: 1, image: null, tool: false },
      { label: "Nuts", count: 1, image: null, tool: false },
    ]);
  });
});
