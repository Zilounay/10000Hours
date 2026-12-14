import { env, exports } from "cloudflare:workers";
import { runDurableObjectAlarm, runInDurableObject } from "cloudflare:test";
import { beforeEach, describe, expect, it } from "vitest";
import { roundAt } from "../src/game-room";
import { buildBody, buildTitle, handleReport, hourPath, MAX_DESCRIPTION, MAX_TITLE, parseReport, plainLine, quoted, resetPrecheck } from "../src/report";
import { MAX_PER_DAY, MAX_PER_VISITOR, type ReportLimiter, VISITOR_WINDOW_MS, visitorAddress } from "../src/report-limiter";

const TOKEN = "ghp_SECRET_TOKEN_VALUE_1234567890";
const ORIGIN = "https://10000hours.meme";
const NOW = Date.now();
const ROUND = roundAt(NOW) - 5;
const allow = (origin: string | null) => origin === ORIGIN;

const hourFile = {
  rounds: [
    {
      round: ROUND,
      question: "What is the penetration of this ammo?",
      itemName: "M855A1 @bob",
      answers: [{ label: "44" }, { label: "50 #12" }, { label: "58" }, { label: "61" }],
      correct: 2,
    },
  ],
};

interface Call {
  url: string;
  init?: RequestInit;
}

/** A fake fetch: the hour file and GitHub are answered by the given functions; every call is recorded. */
function fakeFetch(opts: { hour?: () => Response; github?: (n: number) => Response } = {}) {
  const calls: Call[] = [];
  let githubCalls = 0;
  const fn = async (url: string, init?: RequestInit): Promise<Response> => {
    calls.push({ url, init });
    if (url.includes("/rounds/")) return (opts.hour ?? (() => Response.json(hourFile)))();
    githubCalls++;
    return (opts.github ?? (() => Response.json({ html_url: "https://github.com/Zilounay/10000Hours/issues/7", number: 7 }, { status: 201 })))(githubCalls);
  };
  return { fn, calls, github: () => calls.filter((c) => !c.url.includes("/rounds/")) };
}

const goodBody = { kind: "question", title: "Wrong answer", description: "The answer is wrong.", round: ROUND, website: "" };

function post(body: unknown, headers: Record<string, string> = {}, raw?: BodyInit): Request {
  return new Request("https://10000hours.meme/report", {
    method: "POST",
    headers: { Origin: ORIGIN, "Content-Type": "application/json", "CF-Connecting-IP": "203.0.113.1", ...headers },
    body: raw ?? JSON.stringify(body),
  });
}

const withToken = { ...env, GITHUB_TOKEN: TOKEN } as Env;
const run = (req: Request, f = fakeFetch(), e: Env = withToken) => handleReport(req, e, allow, f.fn, NOW);
const limiter = () => env.REPORT_LIMITER.get(env.REPORT_LIMITER.idFromName("report"));

beforeEach(async () => {
  resetPrecheck();
  await runInDurableObject(limiter(), (_: ReportLimiter, state) => state.storage.deleteAll());
  await runInDurableObject(limiter(), (o: ReportLimiter) => {
    o.now = () => Date.now();
  });
});

describe("validation", () => {
  it("accepts a good report and creates the issue with the right headers and label", async () => {
    const f = fakeFetch();
    const res = await run(post(goodBody), f);
    expect(res.status).toBe(200);
    expect(await res.json()).toEqual({ url: "https://github.com/Zilounay/10000Hours/issues/7", number: 7 });
    const [gh] = f.github();
    expect(gh.url).toBe("https://api.github.com/repos/Zilounay/10000Hours/issues");
    expect((gh.init!.headers as Record<string, string>).Authorization).toBe(`Bearer ${TOKEN}`);
    const sent = JSON.parse(gh.init!.body as string);
    expect(sent.labels).toEqual(["question-problem"]);
    expect(sent.title).toBe(`[Question ${ROUND}] Wrong answer`);
  });

  it("only takes POST", async () => {
    const res = await run(new Request("https://10000hours.meme/report", { method: "GET", headers: { Origin: ORIGIN } }));
    expect(res.status).toBe(405);
  });

  it("refuses a missing or foreign Origin", async () => {
    const f = fakeFetch();
    const none = new Request("https://10000hours.meme/report", { method: "POST", headers: { "Content-Type": "application/json" }, body: "{}" });
    expect((await run(none, f)).status).toBe(403);
    expect((await run(post(goodBody, { Origin: "https://evil.example" }), f)).status).toBe(403);
    expect(f.calls).toHaveLength(0);
  });

  it("refuses another content type", async () => {
    expect((await run(post(goodBody, { "Content-Type": "text/plain" }))).status).toBe(415);
    expect((await run(post(goodBody, { "Content-Type": "application/x-www-form-urlencoded" }))).status).toBe(415);
  });

  it("refuses a body that is too big by Content-Length", async () => {
    expect((await run(post(goodBody, { "Content-Length": "999999" }))).status).toBe(413);
  });

  it("stops reading a body that is too big even without Content-Length", async () => {
    let pulled = 0;
    const stream = new ReadableStream<Uint8Array>({
      pull(controller) {
        pulled++;
        controller.enqueue(new Uint8Array(8 * 1024).fill(97));
        if (pulled > 100) controller.close();
      },
    });
    const req = new Request("https://10000hours.meme/report", {
      method: "POST",
      headers: { Origin: ORIGIN, "Content-Type": "application/json" },
      body: stream,
      duplex: "half",
    } as RequestInit);
    const res = await run(req);
    expect(res.status).toBe(413);
    expect(pulled).toBeLessThan(10);
  });

  it.each([
    ["not JSON", "{nope"],
    ["an array", "[]"],
    ["a string", '"x"'],
  ])("refuses a body that is %s", async (_name, raw) => {
    expect((await run(post(null, {}, raw))).status).toBe(400);
  });

  it.each([
    ["unknown kind", { ...goodBody, kind: "hack" }],
    ["kind from the prototype", { ...goodBody, kind: "constructor" }],
    ["no title", { ...goodBody, title: "   " }],
    ["title not a string", { ...goodBody, title: 5 }],
    ["title too long", { ...goodBody, title: "x".repeat(MAX_TITLE + 1) }],
    ["no description", { ...goodBody, description: "" }],
    ["description too long", { ...goodBody, description: "x".repeat(MAX_DESCRIPTION + 1) }],
    ["round as text", { ...goodBody, round: String(ROUND) }],
    ["round with decimals", { ...goodBody, round: ROUND + 0.5 }],
    ["round far in the past", { ...goodBody, round: roundAt(NOW) - 100_000 }],
    ["round in the future", { ...goodBody, round: roundAt(NOW) + 1000 }],
    ["negative round", { ...goodBody, round: -1 }],
    ["trap field of the wrong type", { ...goodBody, website: 5 }],
  ])("answers 400 for %s", async (_name, body) => {
    const f = fakeFetch();
    const res = await run(post(body), f);
    expect(res.status).toBe(400);
    expect(f.calls).toHaveLength(0);
  });

  it("accepts a report without a question", async () => {
    const f = fakeFetch();
    const res = await run(post({ ...goodBody, kind: "bug", round: null }), f);
    expect(res.status).toBe(200);
    expect(f.calls.filter((c) => c.url.includes("/rounds/"))).toHaveLength(0);
    expect(JSON.parse(f.github()[0].init!.body as string).labels).toEqual(["bug"]);
  });

  it("answers a filled trap field as if it worked, and makes nothing", async () => {
    const f = fakeFetch();
    const res = await run(post({ ...goodBody, website: "http://spam" }), f);
    expect(res.status).toBe(200);
    expect(f.calls).toHaveLength(0);
  });

  it("uses the labels for each kind", () => {
    const labels = (kind: string) => parseReport({ ...goodBody, kind, round: null }, NOW).kind;
    expect(["question", "bug", "idea", "other"].map(labels)).toEqual(["question", "bug", "idea", "other"]);
  });
});

describe("neutralising", () => {
  it("breaks @mentions and #123 references in one-line text", () => {
    const line = plainLine("hi @octocat and @org/team fix #123 GH-45 line\nbreak");
    expect(line).not.toMatch(/@[\w-]/);
    expect(line).not.toMatch(/#\d/);
    expect(line).not.toMatch(/GH-\d/i);
    expect(line).not.toContain("\n");
  });

  it("keeps the title on one line and builds it on the server", () => {
    const r = parseReport({ ...goodBody, kind: "bug", round: null, title: "a\r\n\n# Heading @bob \t #9" }, NOW);
    expect(r.title).not.toMatch(/[\r\n\t]/);
    expect(buildTitle(r)).toMatch(/^\[Bug\] a # Heading/);
    expect(buildTitle(r)).not.toMatch(/@[\w]|#\d/);
  });

  it("makes free text inert: no mentions, references, HTML, fences or images", () => {
    const out = quoted("@octocat closes #1\n<script>alert(1)</script> <img src=x>\n```\ncode\n```\n~~~\n![x](http://t)\n# Big\n---\n\n&amp;");
    expect(out).not.toMatch(/@[\w]/);
    expect(out).not.toMatch(/#\d/);
    expect(out.replace(/^> ?/gm, "")).not.toMatch(/[<>]/);
    expect(out).not.toContain("```");
    expect(out).not.toContain("~~~");
    expect(out).not.toContain("![");
    for (const line of out.split("\n")) expect(line).toMatch(/^>/);
  });

  it("is what ends up in the issue", async () => {
    const f = fakeFetch();
    await run(post({ ...goodBody, title: "@maintainer please #5", description: "ping @someone <b>x</b>\n```\nbreak out\n```" }), f);
    const sent = JSON.parse(f.github()[0].init!.body as string);
    expect(sent.title).not.toMatch(/@[\w]|#\d/);
    expect(sent.body).not.toMatch(/@someone|<b>|```/);
    // what the Worker read from the hour file is neutralised too
    expect(sent.body).not.toMatch(/@bob|#12/);
  });

  it("puts the question from the hour file in the issue, not what the client says", async () => {
    const f = fakeFetch();
    await run(post({ ...goodBody, question: "FAKE FROM CLIENT", itemName: "FAKE" }), f);
    const body = JSON.parse(f.github()[0].init!.body as string).body as string;
    expect(body).toContain("What is the penetration of this ammo?");
    expect(body).toContain("3. 58 (correct answer)");
    expect(body).toContain(hourPath(ROUND));
    expect(body).not.toContain("FAKE");
    expect(f.calls[0].url).toBe(`https://data.10000hours.meme/${hourPath(ROUND)}`);
  });

  it("builds the hour file path from the round", () => {
    expect(hourPath(Date.UTC(2026, 11, 14, 6, 0, 0) / 20_000 + 179)).toBe("rounds/escape-from-tarkov/2026121406.json");
    expect(buildBody(parseReport({ ...goodBody, round: null }, NOW), null)).toContain("> The answer is wrong.");
  });
});

describe("rate limit", () => {
  it("allows 3 per visitor, then answers 429, while another visitor is fine", async () => {
    const f = fakeFetch();
    for (let i = 0; i < MAX_PER_VISITOR; i++) expect((await run(post(goodBody), f)).status).toBe(200);
    const fourth = await run(post(goodBody), f);
    expect(fourth.status).toBe(429);
    expect(fourth.headers.get("Retry-After")).toBeTruthy();
    expect((await run(post(goodBody, { "CF-Connecting-IP": "203.0.113.99" }), f)).status).toBe(200);
    expect(f.github()).toHaveLength(MAX_PER_VISITOR + 1);
  });

  it("lets the visitor in again after 10 minutes", async () => {
    for (let i = 0; i < MAX_PER_VISITOR; i++) await run(post(goodBody));
    expect((await run(post(goodBody))).status).toBe(429);
    await runInDurableObject(limiter(), (o: ReportLimiter) => {
      o.now = () => Date.now() + VISITOR_WINDOW_MS + 1_000;
    });
    expect((await run(post(goodBody))).status).toBe(200);
  });

  it("caps all reports together per day", async () => {
    const f = fakeFetch();
    for (let i = 0; i < MAX_PER_DAY; i++) {
      resetPrecheck();
      expect((await run(post(goodBody, { "CF-Connecting-IP": `198.51.100.${i}` }), f)).status).toBe(200);
    }
    const over = await run(post(goodBody, { "CF-Connecting-IP": "192.0.2.77" }), f);
    expect(over.status).toBe(429);
    expect(await over.text()).toContain("today");
    expect(f.github()).toHaveLength(MAX_PER_DAY);
  });

  it("does not store the IP address", async () => {
    await run(post(goodBody));
    const dump = await runInDurableObject(limiter(), async (_: ReportLimiter, state) => JSON.stringify([...(await state.storage.list()).entries()]));
    expect(dump).toContain("v:");
    expect(dump).not.toContain("203.0.113.1");
  });

  it("forgets the visitors, but not the day's total, once nobody is limited any more", async () => {
    await run(post(goodBody));
    expect(await runDurableObjectAlarm(limiter())).toBe(true);
    const keys = await runInDurableObject(limiter(), async (_: ReportLimiter, state) => [...(await state.storage.list()).keys()]);
    expect(keys).toEqual(["day"]);
  });

  it("holds the limit when reports arrive at the same moment", async () => {
    const results = await Promise.all(Array.from({ length: 10 }, () => limiter().take("203.0.113.1")));
    expect(results.filter((r) => r === "ok")).toHaveLength(MAX_PER_VISITOR);
  });

  it("counts a whole IPv6 network as one visitor", () => {
    expect(visitorAddress("203.0.113.1")).toBe("203.0.113.1");
    expect(visitorAddress("2001:db8:1:2:3:4:5:6")).toBe("2001:db8:1:2");
    expect(visitorAddress("2001:0DB8:1:2::9")).toBe("2001:db8:1:2");
    expect(visitorAddress("2001:db8::9")).toBe("2001:db8:0:0");
    expect(visitorAddress("::1")).toBe("0:0:0:0");
  });

  it("stops a flood from one address in the Worker before the Durable Object", async () => {
    const f = fakeFetch({ github: () => new Response("x", { status: 500 }) });
    const statuses: number[] = [];
    for (let i = 0; i < 14; i++) statuses.push((await run(post(goodBody), f)).status);
    expect(statuses.slice(-2)).toEqual([429, 429]);
  });
});

describe("GitHub failure", () => {
  it("says so without detail, keeps the daily slot free, and never leaks the token", async () => {
    const f = fakeFetch({ github: () => new Response(`Bad credentials ${TOKEN} secret detail`, { status: 401 }) });
    const res = await run(post(goodBody), f);
    expect(res.status).toBe(502);
    const text = await res.text();
    expect(text).not.toContain(TOKEN);
    expect(text).not.toMatch(/credentials|secret detail|github/i);
    const stored = await runInDurableObject(limiter(), (_: ReportLimiter, state) => state.storage.get<{ count: number }>("day"));
    expect(stored?.count).toBe(0);
  });

  it("answers 502 when GitHub cannot be reached", async () => {
    const f = fakeFetch({
      github: () => {
        throw new TypeError("network down");
      },
    });
    expect((await run(post(goodBody), f)).status).toBe(502);
  });

  it("answers 502 when GitHub's answer has no link", async () => {
    const f = fakeFetch({ github: () => Response.json({ message: "weird" }, { status: 201 }) });
    expect((await run(post(goodBody), f)).status).toBe(502);
  });

  it("tries again without the label when GitHub refuses the label (422), so the report is not lost", async () => {
    const f = fakeFetch({
      github: (n) => (n === 1 ? new Response("{}", { status: 422 }) : Response.json({ html_url: "https://github.com/Zilounay/10000Hours/issues/8", number: 8 }, { status: 201 })),
    });
    const res = await run(post(goodBody), f);
    expect(res.status).toBe(200);
    expect(JSON.parse(f.github()[0].init!.body as string).labels).toEqual(["question-problem"]);
    expect(JSON.parse(f.github()[1].init!.body as string).labels).toEqual([]);
  });

  it("answers 503 without using the limit when the secret is missing", async () => {
    const f = fakeFetch();
    const res = await run(post(goodBody), f, { ...env } as Env);
    expect(res.status).toBe(503);
    expect(await res.text()).not.toContain("GITHUB_TOKEN");
    expect(f.calls).toHaveLength(0);
    const stored = await runInDurableObject(limiter(), (_: ReportLimiter, state) => state.storage.get("day"));
    expect(stored).toBeUndefined();
  });
});

describe("hour file failure", () => {
  const cases: [string, () => Response][] = [
    ["404", () => new Response("no", { status: 404 })],
    ["not JSON", () => new Response("<html>")],
    ["no such round", () => Response.json({ rounds: [] })],
    [
      "network error",
      () => {
        throw new TypeError("down");
      },
    ],
  ];
  it.each(cases)("still creates the issue and says the question could not be read (%s)", async (_name, hour) => {
    const f = fakeFetch({ hour });
    const res = await run(post(goodBody), f);
    expect(res.status).toBe(200);
    const body = JSON.parse(f.github()[0].init!.body as string).body as string;
    expect(body).toContain(`\`${ROUND}\``);
    expect(body).toContain("could not be read");
    expect(body).toContain("> The answer is wrong.");
  });

  it("says when no question was published for the round", async () => {
    const f = fakeFetch({ hour: () => Response.json({ rounds: [{ round: ROUND, question: null }] }) });
    await run(post(goodBody), f);
    expect(JSON.parse(f.github()[0].init!.body as string).body).toContain("No question was published");
  });
});

describe("routing", () => {
  it("serves /report from the Worker and refuses a foreign Origin there", async () => {
    const res = await exports.default.fetch(
      new Request("https://10000hours.meme/report", { method: "POST", headers: { Origin: "https://evil.example", "Content-Type": "application/json" }, body: "{}" }),
    );
    expect(res.status).toBe(403);
  });
});
