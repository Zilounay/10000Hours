import { env, exports } from "cloudflare:workers";
import { createExecutionContext, waitOnExecutionContext } from "cloudflare:test";
import { describe, expect, it } from "vitest";
import { ARCHIVE_START_MS, endedHours, handleArchive, hourKey, parseHourKey } from "../src/archive";

const HOUR = 3_600_000;
const ORIGIN = "https://10000hours.meme";
const NOW = Date.UTC(2026, 11, 30, 12, 30);

const answers = [
  { label: "44", image: null, detail: null },
  { label: "58", image: "images/987.png?v=7be2d410", detail: "Weight: 3.1 kg" },
  { label: "30", image: null, detail: null },
  { label: "12", image: null, detail: null },
];

function hourFile(start: number, extra: object[] = []) {
  const first = start / 20_000;
  return {
    version: 1,
    rounds: [
      { round: first, question: "What is the penetration of this ammo?", itemName: "M855A1", image: "images/1234.png?v=1f0c9a3e", answers, correct: 1, category: "ammo" },
      // As published before itemName, category and ?v= existed.
      { round: first + 1, question: "What is the damage of BT?", image: "images/7.webp", answers, correct: 0 },
      { round: first + 2, question: null },
      ...extra,
    ],
  };
}

interface Upstream {
  fetch: (url: string) => Promise<Response>;
  calls: string[];
}

function upstream(reply: (url: string) => Response): Upstream {
  const calls: string[] = [];
  return {
    calls,
    fetch: async (url) => {
      calls.push(url);
      return reply(url);
    },
  };
}

const found = (start: number, extra?: object[]) => upstream(() => Response.json(hourFile(start, extra)));

async function get(path: string, up: Upstream = upstream(() => new Response("no", { status: 404 })), now = NOW, method = "GET") {
  const ctx = createExecutionContext();
  const response = await handleArchive(new Request(ORIGIN + path, { method }), env as Env, ctx, up.fetch, now);
  const body = await response.text();
  await waitOnExecutionContext(ctx);
  return { status: response.status, headers: response.headers, body };
}

// Each test that renders an hour takes its own, so the cache of one does not answer another.
const hourAt = (day: number, hour = 6) => Date.UTC(2026, 11, day, hour);

describe("hour keys", () => {
  it("accepts real hours only", () => {
    expect(parseHourKey("2026121506")).toBe(Date.UTC(2026, 11, 15, 6));
    for (const key of ["2026023099", "2026022900", "2026121524", "2026130100", "2026120000", "0026121406", "202612150", "20261215060", "9999123199"]) {
      expect(parseHourKey(key)).toBeNull();
    }
  });
});

describe("spoilers", () => {
  const start = Date.UTC(2026, 11, 30, 12);

  it("answers 404 for the running hour and future hours without reading the data", async () => {
    const up = found(start);
    for (const key of ["2026123012", "2026123013", "2026123100", "2027010100", "9999123123"]) {
      for (const path of [`/questions/${key}`, `/questions/${key}/`]) {
        const res = await get(path, up);
        expect(res.status).toBe(404);
        expect(res.headers.get("Cache-Control")).toBe("no-store");
        expect(res.body).not.toContain("penetration");
      }
    }
    expect(up.calls).toEqual([]);
  });

  it("shows an hour only from the moment it has ended", async () => {
    const up = found(start);
    expect((await get("/questions/2026123012", up, start + HOUR - 1)).status).toBe(404);
    expect((await get("/questions/2026123012", up, start + HOUR)).status).toBe(200);
  });

  it("checks the clock before the cache", async () => {
    const at = hourAt(29);
    expect((await get("/questions/2026122906", found(at))).status).toBe(200);
    expect((await get("/questions/2026122906", found(at), at + 1)).status).toBe(404);
  });

  it.each([
    "/questions/2026023099",
    "/questions/2026121524",
    "/questions/%32026121506",
    "/questions/2026121506%2F",
    "/questions/2026121506.json",
    "/questions/2026121506/1",
    "/questions//2026121506",
    "/questions/2026121506//",
    "/questions//",
    "/questions/latest",
    "/questions/-026121406",
  ])("answers 404 for %s without reading the data", async (path) => {
    const up = found(start);
    expect((await get(path, up)).status).toBe(404);
    expect(up.calls).toEqual([]);
  });

  it("drops rounds that are not of the asked hour", async () => {
    const at = hourAt(28);
    const later = { round: at / 20_000 + 180, question: "SPOILER", answers, correct: 0 };
    const res = await get("/questions/2026122806", found(at, [later, { round: "x", question: "SPOILER" }]));
    expect(res.status).toBe(200);
    expect(res.body).not.toContain("SPOILER");
  });

  it("lists only ended hours of the last 7 days, newest first", async () => {
    const res = await get("/questions");
    expect(res.status).toBe(200);
    const keys = [...res.body.matchAll(/href="\/questions\/(\d{10})"/g)].map((m) => m[1]);
    expect(keys).toHaveLength(7 * 24);
    expect(keys[0]).toBe("2026123011");
    expect(keys.at(-1)).toBe("2026122312");
    expect([...keys].sort().reverse()).toEqual(keys);
    expect(res.body).toMatch(/<h2>Wednesday,? 30 December 2026<\/h2>/);
    expect(res.headers.get("Cache-Control")).toBe("public, max-age=60, s-maxage=1800");
  });

  it("does not keep the list past the end of the running hour", async () => {
    const res = await get("/questions", undefined, Date.UTC(2026, 11, 30, 12, 59, 59, 500));
    expect(res.headers.get("Cache-Control")).toBe("public, max-age=1, s-maxage=1");
  });

  it("links nothing before the first published hour", () => {
    expect(endedHours(ARCHIVE_START_MS + 2 * HOUR + 5).map(hourKey)).toEqual(["2026121410", "2026121409"]);
    expect(endedHours(ARCHIVE_START_MS)).toEqual([]);
  });
});

describe("an ended hour", () => {
  it("renders the questions, the marked answer and the pictures, with one read", async () => {
    const at = hourAt(15);
    const up = found(at);
    const res = await get("/questions/2026121506", up);
    expect(res.status).toBe(200);
    expect(res.headers.get("Content-Type")).toBe("text/html; charset=utf-8");
    expect(res.headers.get("Cache-Control")).toBe("public, max-age=3600, s-maxage=86400");
    expect(up.calls).toEqual(["https://data.10000hours.meme/rounds/escape-from-tarkov/2026121506.json"]);
    for (const text of ["What is the penetration of this ammo?", "M855A1", "Ammo damage and penetration", "06:00:00 UTC", "06:00:20 UTC", "Weight: 3.1 kg", "What is the damage of BT?", "No question this round"]) {
      expect(res.body).toContain(text);
    }
    expect(res.body).toContain('<li class="is-correct"><span class="past-picture"><img src="https://data.10000hours.meme/images/987.png?v=7be2d410" alt="58" loading="lazy" decoding="async"></span><span class="past-label">58</span>');
    expect(res.body).toContain('src="https://data.10000hours.meme/images/1234.png?v=1f0c9a3e" alt="M855A1" loading="lazy"');
    expect(res.body).toContain('src="https://data.10000hours.meme/images/7.webp" alt="What is the damage of BT?"');
    expect(res.body.match(/Correct answer/g)).toHaveLength(2);
    expect(res.body).not.toMatch(/undefined|\[object/);
    expect(res.body).not.toContain("<script");
  });

  it("escapes everything that comes from the hour file", async () => {
    const at = hourAt(27);
    const bad = `<script>x</script>"'&`;
    const nasty = {
      round: at / 20_000 + 3,
      question: bad,
      itemName: bad,
      image: `a.png"><script>`,
      answers: [{ label: bad, image: `b.png" onerror="x`, detail: bad }, null, 5, {}],
      correct: 0,
      category: bad,
    };
    const res = await get("/questions/2026122706", found(at, [nasty, { round: at / 20_000 + 4, question: "q", answers, correct: 0, category: "constructor" }]));
    expect(res.status).toBe(200);
    expect(res.body).not.toContain("<script");
    expect(res.body).not.toContain('" onerror="');
    expect(res.body).toContain("&lt;script&gt;x&lt;/script&gt;&quot;&#39;&amp;");
    expect(res.body).toContain("constructor &middot;");
    expect(res.body).not.toContain("native code");
  });

  it("renders a recipe as tiles with a count badge and a tool tag, and a picture-less answer beside one with a picture", async () => {
    const at = hourAt(28, 9);
    const first = at / 20_000;
    const part = (n: number, extra: object = {}) => ({ label: `Part ${n}`, count: 1, image: `images/${n}.webp?v=ab12`, tool: false, ...extra });
    const craft = {
      round: first + 3,
      question: "What do these components craft into?",
      itemName: null,
      image: null,
      recipe: [part(1, { count: 2 }), part(2), part(3, { tool: true }), part(4), part(5), part(6), part(7)],
      answers: [{ label: "This is not a valid craft", image: null, detail: null }, ...answers.slice(1)],
      correct: 0,
      category: "crafts",
    };
    const single = { round: first + 4, question: "What do these components craft into?", recipe: [part(9)], answers, correct: 1 };
    const res = await get("/questions/2026122809", found(at, [craft, single]));
    expect(res.status).toBe(200);
    expect(res.body.match(/<ul class="past-recipe">/g)).toHaveLength(2);
    expect(res.body.match(/class="past-recipe-part"/g)).toHaveLength(8);
    expect(res.body).toContain('<span class="past-recipe-count">&times;2</span>');
    expect(res.body.match(/past-recipe-tool/g)).toHaveLength(1);
    expect(res.body).toContain('src="https://data.10000hours.meme/images/7.webp?v=ab12" alt="Part 7"');
    expect(res.body).toContain('<span class="past-label">This is not a valid craft</span>');
    // The rounds without a recipe have none.
    expect(res.body.match(/class="past-round"/g)!.length).toBeGreaterThan(2);
  });

  it("escapes the labels and ignores a recipe that is not a list", async () => {
    const at = hourAt(28, 8);
    const first = at / 20_000;
    const bad = { round: first + 3, question: "q", recipe: [{ label: "<b>x</b>", count: 2, image: 'a.png" onerror="x' }, null, 4], answers, correct: 0 };
    const odd = { round: first + 4, question: "q", recipe: "nope", answers, correct: 0 };
    const res = await get("/questions/2026122808", found(at, [bad, odd]));
    expect(res.body).not.toContain("<b>x</b>");
    expect(res.body).toContain("&lt;b&gt;x&lt;/b&gt;");
    expect(res.body).not.toContain('" onerror="');
    expect(res.body.match(/<ul class="past-recipe">/g)).toHaveLength(1);
  });

  it("gives each page its own title and description, the AdSense tag and the footer", async () => {
    const pages = [await get("/questions"), await get("/questions/2026121606", found(hourAt(16))), await get("/questions/2026121607", found(hourAt(16, 7)))];
    for (const { body } of pages) {
      expect(body).toContain('<meta name="google-adsense-account" content="ca-pub-3560915501153590">');
      expect(body).toContain('<link rel="stylesheet" href="/app.css">');
      const footer = /<footer[\s\S]*<\/footer>/.exec(body)![0];
      for (const path of ["/how-to-play", "/questions", "/about", "/faq", "/privacy", "/weights"]) expect(footer).toContain(`href="${path}"`);
      expect(footer).toContain('href="https://www.paypal.com/ncp/payment/WZ79TNCZDBWEY" target="_blank" rel="noopener">Toss the dev a few roubles ☕</a>');
    }
    expect(new Set(pages.map((p) => /<title>(.*)<\/title>/.exec(p.body)![1])).size).toBe(3);
    expect(new Set(pages.map((p) => /name="description" content="([^"]*)"/.exec(p.body)![1])).size).toBe(3);
  });

  it("gives the list and each hour a canonical link, and the error pages none", async () => {
    // 2026123006 and 2026123005 are not used by the other tests, so caches.default does not answer for them.
    const hour = await get("/questions/2026123006", found(hourAt(30)));
    expect(hour.body).toContain('<link rel="canonical" href="https://10000hours.meme/questions/2026123006">');
    const list = await get("/questions");
    expect(list.body).toContain('<link rel="canonical" href="https://10000hours.meme/questions">');
    const missing = await get("/questions/2026123106");
    expect(missing.status).toBe(404);
    expect(missing.body).not.toContain("rel=\"canonical\"");
    const broken = await get("/questions/2026123005", upstream(() => new Response("oops", { status: 500 })));
    expect(broken.status).toBe(503);
    expect(broken.body).not.toContain("rel=\"canonical\"");
  });

  it("links the next hour only once it is over", async () => {
    const at = hourAt(17);
    expect((await get("/questions/2026121706", found(at), at + HOUR)).body).not.toContain("/questions/2026121707");
    const before = hourAt(18);
    expect((await get("/questions/2026121806", found(before))).body).toContain("/questions/2026121807");
  });

  it("is read once and then served from the cache, whatever the query", async () => {
    const up = found(hourAt(19));
    await get("/questions/2026121906", up);
    const again = await get("/questions/2026121906?x=1", up);
    expect(again.status).toBe(200);
    expect(again.body).toContain("M855A1");
    expect(up.calls).toHaveLength(1);
  });

  it("answers HEAD without a body and refuses other methods", async () => {
    const head = await get("/questions/2026122006", found(hourAt(20)), NOW, "HEAD");
    expect(head.status).toBe(200);
    expect(head.body).toBe("");
    expect((await get("/questions", undefined, NOW, "POST")).status).toBe(405);
  });

  it("redirects a trailing slash", async () => {
    const list = await get("/questions/");
    expect([list.status, list.headers.get("Location")]).toEqual([301, "/questions"]);
    const hour = await get("/questions/2026121506/");
    expect([hour.status, hour.headers.get("Location")]).toEqual([301, "/questions/2026121506"]);
  });
});

describe("data failures", () => {
  it("answers 404 for a missing file and does not keep it", async () => {
    const res = await get("/questions/2026122106");
    expect(res.status).toBe(404);
    expect(res.headers.get("Cache-Control")).toBe("no-store");
    expect((await get("/questions/2026122106", found(hourAt(21)))).status).toBe(200);
  });

  it.each<[string, number, () => Response]>([
    ["a server error", 22, () => new Response("x", { status: 500 })],
    ["not JSON", 23, () => new Response("<html>")],
    ["no rounds", 24, () => Response.json({ rounds: [] })],
    ["null", 25, () => Response.json(null)],
    [
      "a network error",
      26,
      () => {
        throw new TypeError("down");
      },
    ],
  ])("answers 503 for %s and reads again next time", async (_name, day, reply) => {
    const path = `/questions/202612${day}06`;
    const res = await get(path, upstream(reply));
    expect(res.status).toBe(503);
    expect(res.headers.get("Cache-Control")).toBe("no-store");
    expect((await get(path, found(hourAt(day)))).status).toBe(200);
  });
});

describe("routing", () => {
  it("serves /questions from the Worker", async () => {
    const list = await exports.default.fetch(new Request(`${ORIGIN}/questions`));
    expect(list.status).toBe(200);
    expect(await list.text()).toContain("<h1>Past questions</h1>");
    const running = await exports.default.fetch(new Request(`${ORIGIN}/questions/${hourKey(Date.now())}`));
    expect(running.status).toBe(404);
    expect(await running.text()).toContain("Page not found");
  });
});
