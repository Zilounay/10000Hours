import { exports } from "cloudflare:workers";
import { describe, expect, it } from "vitest";
import { endedHours, hourKey } from "../src/archive";
import { sitemapXml, STATIC_PAGES } from "../src/sitemap";
import about from "../public/about.html?raw";
import faq from "../public/faq.html?raw";
import game from "../public/game.html?raw";
import howToPlay from "../public/how-to-play.html?raw";
import home from "../public/index.html?raw";
import privacy from "../public/privacy.html?raw";
import weights from "../public/weights.html?raw";
import robots from "../public/robots.txt?raw";
import wrangler from "../wrangler.jsonc?raw";

const SITE = "https://10000hours.meme";
const HOUR = 3_600_000;
const NOW = Date.UTC(2026, 11, 30, 12, 30);

const pages: Record<string, { html: string; path: string }> = {
  home: { html: home, path: "/" },
  game: { html: game, path: "/game" },
  "how-to-play": { html: howToPlay, path: "/how-to-play" },
  about: { html: about, path: "/about" },
  faq: { html: faq, path: "/faq" },
  privacy: { html: privacy, path: "/privacy" },
  weights: { html: weights, path: "/weights" },
};

const content = (html: string, name: string) => {
  const match = new RegExp(`<meta (?:name|property)="${name}" content="([^"]*)"`).exec(html);
  return match?.[1];
};

describe("pages", () => {
  it.each(Object.entries(pages))("%s has a title, a description and its canonical link", (_, { html, path }) => {
    expect(/<title>[^<]+<\/title>/.test(html)).toBe(true);
    expect(content(html, "description")).toBeTruthy();
    expect(html).toContain(`<link rel="canonical" href="${SITE}${path}">`);
  });

  it.each(["home", "game", "how-to-play", "weights"])("%s has OpenGraph and Twitter tags with an absolute image of the site", (name) => {
    const { html, path } = pages[name];
    expect(content(html, "og:title")).toBeTruthy();
    expect(content(html, "og:description")).toBe(content(html, "description"));
    expect(content(html, "og:url")).toBe(`${SITE}${path}`);
    // The site's own image: the icon every page already serves.
    const image = `${SITE}/favicon.png`;
    expect(content(html, "og:image")).toBe(image);
    expect(content(html, "twitter:image")).toBe(image);
    expect(html).toContain('<link rel="icon" type="image/png" href="/favicon.png">');
    expect(content(html, "twitter:card")).toBe("summary");
  });

  it("gives each page a different canonical link", () => {
    const links = Object.values(pages).map(({ html }) => /<link rel="canonical" href="([^"]*)"/.exec(html)![1]);
    expect(new Set(links).size).toBe(links.length);
  });
});

describe("robots.txt", () => {
  it("allows every page and points at the sitemap", () => {
    expect(robots).toMatch(/User-agent: \*\r?\nAllow: \//);
    expect(robots).toContain(`Sitemap: ${SITE}/sitemap.xml`);
  });
});

describe("sitemap", () => {
  const locs = (xml: string) => [...xml.matchAll(/<loc>([^<]*)<\/loc>/g)].map((m) => m[1]);

  it("is an XML urlset whose entries are all absolute https URLs", () => {
    const xml = sitemapXml(NOW);
    expect(xml.startsWith('<?xml version="1.0" encoding="UTF-8"?>\n<urlset xmlns="http://www.sitemaps.org/schemas/sitemap/0.9">\n')).toBe(true);
    expect(xml.trimEnd().endsWith("</urlset>")).toBe(true);
    expect(xml.match(/<url>/g)!.length).toBe(xml.match(/<\/url>/g)!.length);
    // No bare ampersand: every & in the output starts an XML entity.
    expect(xml).not.toMatch(/&(?!amp;|lt;|gt;|quot;|apos;|#\d+;)/);
    for (const loc of locs(xml)) expect(loc).toMatch(/^https:\/\/10000hours\.meme\/[^\s]*$/);
  });

  it("lists every public page and the archive hours of the last 7 days, and nothing else", () => {
    const list = locs(sitemapXml(NOW));
    for (const path of STATIC_PAGES) expect(list).toContain(`${SITE}${path}`);
    expect(list).toContain(`${SITE}/weights`);
    const hours = endedHours(NOW).map((start) => `${SITE}/questions/${hourKey(start)}`);
    expect(hours.length).toBe(7 * 24);
    expect(list).toEqual([...STATIC_PAGES.map((p) => `${SITE}${p}`), ...hours]);
  });

  it("never lists the running hour or a future hour", () => {
    const at = Date.UTC(2026, 11, 30, 12, 30);
    const list = locs(sitemapXml(at));
    expect(list).not.toContain(`${SITE}/questions/${hourKey(Date.UTC(2026, 11, 30, 12))}`);
    expect(list).toContain(`${SITE}/questions/${hourKey(Date.UTC(2026, 11, 30, 11))}`);
    // A moment before an hour ends, that hour is still running.
    const almost = locs(sitemapXml(Date.UTC(2026, 11, 30, 12, 59, 59, 999)));
    expect(almost).not.toContain(`${SITE}/questions/${hourKey(Date.UTC(2026, 11, 30, 12))}`);
    // Exactly at the end of the hour, it has ended.
    const ended = locs(sitemapXml(Date.UTC(2026, 11, 30, 13)));
    expect(ended).toContain(`${SITE}/questions/${hourKey(Date.UTC(2026, 11, 30, 12))}`);
    expect(list.some((l) => l.endsWith(`/questions/${hourKey(Date.UTC(2026, 11, 30, 13))}`))).toBe(false);
  });

  it("is served by the Worker at /sitemap.xml, and the route is listed to run the Worker first", async () => {
    const response = await exports.default.fetch(new Request(`${SITE}/sitemap.xml`));
    expect(response.status).toBe(200);
    expect(response.headers.get("Content-Type")).toBe("application/xml; charset=utf-8");
    expect(await response.text()).toContain(`<loc>${SITE}/game</loc>`);
    const head = await exports.default.fetch(new Request(`${SITE}/sitemap.xml`, { method: "HEAD" }));
    expect(await head.text()).toBe("");
    expect((await exports.default.fetch(new Request(`${SITE}/sitemap.xml`, { method: "POST" }))).status).toBe(405);
    expect(/"run_worker_first":\s*\[[^\]]*"\/sitemap\.xml"[^\]]*\]/.test(wrangler)).toBe(true);
  });
});
