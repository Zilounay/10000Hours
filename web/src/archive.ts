import { ROUND_MS } from "./game-room";
import { normalizeRecipe } from "../public/recipe.js";
import { hourPath } from "./report";
import { absoluteUrl } from "./site";

// /questions and /questions/{yyyyMMddHH}: past hours as plain HTML (T35). An hour is rendered only when it has fully
// ended by the server clock, so no page can spoil a live round. Everything from the hour files is escaped.

const HOUR_MS = 3_600_000;
const DAY_MS = 24 * HOUR_MS;
const ROUNDS_PER_HOUR = HOUR_MS / ROUND_MS;
/** The first hour with today's wording rules (2026-12-14 09:00 UTC): older hours are not shown. */
export const ARCHIVE_START_MS = Date.UTC(2026, 11, 14, 9);
export const INDEX_DAYS = 7;

// An ended hour never changes. Failures are never cached, so a passing R2 problem does not stick to a page.
const HOUR_CACHE = "public, max-age=3600, s-maxage=86400";
const PATH = /^\/questions(?:\/([0-9]{10}))?(\/)?$/;

type Fetch = (input: string, init?: RequestInit) => Promise<Response>;

export function isArchivePath(pathname: string): boolean {
  return pathname === "/questions" || pathname.startsWith("/questions/");
}

export function hourKey(start: number): string {
  return new Date(start).toISOString().slice(0, 13).replace(/[-T]/g, "");
}

/** The start of the hour named by yyyyMMddHH, or null when that is not a real hour (2026023099). */
export function parseHourKey(key: string): number | null {
  const match = /^([0-9]{4})([0-9]{2})([0-9]{2})([0-9]{2})$/.exec(key);
  if (!match) return null;
  const start = Date.UTC(Number(match[1]), Number(match[2]) - 1, Number(match[3]), Number(match[4]));
  // Date.UTC rolls out-of-range fields over, so only a key that comes back unchanged is a date.
  return hourKey(start) === key ? start : null;
}

const hasEnded = (start: number, nowMs: number): boolean => start + HOUR_MS <= nowMs;

/** The ended hours of the last INDEX_DAYS days, newest first. */
export function endedHours(nowMs: number): number[] {
  const current = Math.floor(nowMs / HOUR_MS) * HOUR_MS;
  const oldest = Math.max(ARCHIVE_START_MS, current - INDEX_DAYS * DAY_MS);
  const hours: number[] = [];
  for (let start = current - HOUR_MS; start >= oldest; start -= HOUR_MS) hours.push(start);
  return hours;
}

export async function handleArchive(
  request: Request,
  env: Env,
  ctx: ExecutionContext,
  doFetch: Fetch = (input, init) => fetch(input, init),
  nowMs: number = Date.now(),
): Promise<Response> {
  if (request.method !== "GET" && request.method !== "HEAD") {
    return new Response("Use GET", { status: 405, headers: { Allow: "GET, HEAD" } });
  }
  const url = new URL(request.url);
  const response = await route(url, env, ctx, doFetch, nowMs);
  return request.method === "HEAD" ? new Response(null, response) : response;
}

async function route(url: URL, env: Env, ctx: ExecutionContext, doFetch: Fetch, nowMs: number): Promise<Response> {
  const match = PATH.exec(url.pathname);
  if (!match) return notFound("There is no such page.");
  const [, key, slash] = match;

  let start: number | null = null;
  if (key !== undefined) {
    start = parseHourKey(key);
    // Checked before the cache and the data: nothing about a running or future hour is ever read or shown.
    if (start === null || start < ARCHIVE_START_MS || !hasEnded(start, nowMs)) return notFound("There are no questions for that hour. An hour appears here once it is over.");
  }
  if (slash) {
    return new Response(null, { status: 301, headers: { Location: start === null ? "/questions" : `/questions/${key}` } });
  }
  return start === null ? indexPage(nowMs) : hourPage(url.origin, start, env, ctx, doFetch, nowMs);
}

async function hourPage(origin: string, start: number, env: Env, ctx: ExecutionContext, doFetch: Fetch, nowMs: number): Promise<Response> {
  // Without the query string, so ?anything does not read the hour file again.
  const cacheKey = new Request(`${origin}/questions/${hourKey(start)}`);
  const cached = await caches.default.match(cacheKey);
  if (cached) return cached;

  const dataOrigin = env.DATA_ORIGIN.replace(/\/+$/, "");
  let file: unknown;
  try {
    const response = await doFetch(`${dataOrigin}/${hourPath(start / ROUND_MS)}`, { signal: AbortSignal.timeout(8_000) });
    if (response.status === 404) return notFound("There are no questions for that hour.");
    if (!response.ok) return unavailable();
    file = await response.json();
  } catch {
    return unavailable();
  }
  const rounds = roundsOfHour(file, start);
  if (rounds.length === 0) return unavailable();

  const response = html(200, renderHour(start, rounds, dataOrigin, nowMs), HOUR_CACHE);
  ctx.waitUntil(caches.default.put(cacheKey, response.clone()));
  return response;
}

type Entry = Record<string, unknown> & { round: number };

const isObject = (value: unknown): value is Record<string, unknown> => typeof value === "object" && value !== null;

/** Only rounds that belong to this hour: a wrong file must not put a later round on the page. */
function roundsOfHour(file: unknown, start: number): Entry[] {
  if (!isObject(file) || !Array.isArray(file.rounds)) return [];
  const first = start / ROUND_MS;
  return (file.rounds as unknown[])
    .filter((r): r is Entry => isObject(r) && Number.isInteger(r.round) && (r.round as number) >= first && (r.round as number) < first + ROUNDS_PER_HOUR)
    .sort((a, b) => a.round - b.round);
}

// ---------- rendering ----------

const ESCAPES: Record<string, string> = { "&": "&amp;", "<": "&lt;", ">": "&gt;", '"': "&quot;", "'": "&#39;" };
export const escapeHtml = (value: string): string => value.replace(/[&<>"']/g, (c) => ESCAPES[c]);

const str = (value: unknown): string => (typeof value === "string" ? value.trim() : "");

// The names used on /how-to-play.
const CATEGORIES: Record<string, string> = {
  ammo: "Ammo damage and penetration",
  "ammo-other": "Other ammo stats",
  parts: "Weapon parts",
  "parts-other": "Weapon parts",
  weapons: "Weapons",
  caliber: "Caliber",
  armor: "Armor",
  slots: "Slots",
  supplies: "Meds, food and grenades",
  "trader-buys": "Buying from traders",
  "trader-sells": "Selling to traders",
  quests: "Quests",
  weight: "Item weight",
  "loot-xp": "Loot XP",
};

const dayFormat = new Intl.DateTimeFormat("en-GB", { weekday: "long", day: "numeric", month: "long", year: "numeric", timeZone: "UTC" });
const dateFormat = new Intl.DateTimeFormat("en-GB", { day: "numeric", month: "long", year: "numeric", timeZone: "UTC" });
const clock = (ms: number): string => new Date(ms).toISOString().slice(11, 16);

/** The box has a fixed size, so a picture that loads late moves nothing. */
function picture(dataOrigin: string, path: unknown, alt: string): string {
  const file = str(path);
  if (!file) return "";
  return `<span class="past-picture"><img src="${escapeHtml(`${dataOrigin}/${file}`)}" alt="${escapeHtml(alt)}" loading="lazy" decoding="async"></span>`;
}

/** The parts of a craft as a row of small tiles: "x2" badge, "tool" tag, and the name under each picture. */
function renderRecipe(raw: unknown, dataOrigin: string): string {
  const parts = normalizeRecipe(raw);
  if (parts.length === 0) return "";
  const items = parts.map((part) =>
    [
      '<li class="past-recipe-part">',
      picture(dataOrigin, part.image, part.label),
      part.count > 1 ? `<span class="past-recipe-count">&times;${part.count}</span>` : "",
      part.tool ? '<span class="past-recipe-tool">tool</span>' : "",
      `<span class="past-recipe-label">${escapeHtml(part.label)}</span>`,
      "</li>",
    ].join(""),
  );
  return `<ul class="past-recipe">${items.join("")}</ul>`;
}

function renderRound(entry: Entry, dataOrigin: string): string {
  const time = new Date(entry.round * ROUND_MS).toISOString().slice(11, 19);
  const question = str(entry.question);
  const answers = Array.isArray(entry.answers) ? (entry.answers as unknown[]) : [];
  const open = `<article class="past-round" id="q${entry.round}">`;
  // As in the game, a round without four answers has no question.
  if (!question || answers.length !== 4) {
    return `${open}<p class="past-meta">${time} UTC &middot; #${entry.round}</p><h2>No question this round</h2></article>`;
  }

  const key = str(entry.category);
  const category = Object.hasOwn(CATEGORIES, key) ? CATEGORIES[key] : key;
  const item = str(entry.itemName);
  const list = answers.map((value, index) => {
    const answer = isObject(value) ? value : {};
    const label = str(answer.label);
    const detail = str(answer.detail);
    const right = entry.correct === index;
    return [
      right ? '<li class="is-correct">' : "<li>",
      picture(dataOrigin, answer.image, label),
      `<span class="past-label">${escapeHtml(label)}</span>`,
      detail ? `<span class="past-detail">${escapeHtml(detail)}</span>` : "",
      right ? '<strong class="past-correct">&#10003; Correct answer</strong>' : "",
      "</li>",
    ].join("");
  });
  return [
    open,
    `<p class="past-meta">${time} UTC &middot; ${category ? `${escapeHtml(category)} &middot; ` : ""}#${entry.round}</p>`,
    item ? `<p class="past-item">${escapeHtml(item)}</p>` : "",
    picture(dataOrigin, entry.image, item || question),
    renderRecipe(entry.recipe, dataOrigin),
    `<h2>${escapeHtml(question)}</h2>`,
    `<ol class="past-answers">${list.join("")}</ol>`,
    "</article>",
  ].join("");
}

function renderHour(start: number, rounds: Entry[], dataOrigin: string, nowMs: number): string {
  const date = dateFormat.format(start);
  const span = `${clock(start)} to ${clock(start + HOUR_MS)} UTC`;
  const link = (at: number, label: string): string => `<a href="/questions/${hourKey(at)}">${label}</a>`;
  const nav = [
    start - HOUR_MS >= ARCHIVE_START_MS ? link(start - HOUR_MS, "Previous hour") : "",
    '<a href="/questions">All past questions</a>',
    hasEnded(start + HOUR_MS, nowMs) ? link(start + HOUR_MS, "Next hour") : "",
  ].filter(Boolean);
  const pager = `<p class="past-nav">${nav.join(" &middot; ")}</p>`;
  return page(
    `Tarkov quiz answers, ${date}, ${clock(start)} UTC - 10000 Hours`,
    `Questions and answers of the live Escape from Tarkov quiz on ${date}, ${span}: ammo, weapons, armor, traders and quests.`,
    [
      `<h1>Past questions: ${date}, ${clock(start)} UTC</h1>`,
      `<p>The rounds of the live Escape from Tarkov quiz from ${span} on ${dayFormat.format(start)}, with the correct answers. Values are as they were when the questions were made, so a later game patch may have changed them.</p>`,
      pager,
      ...rounds.map((entry) => renderRound(entry, dataOrigin)),
      pager,
    ].join("\n"),
    absoluteUrl(`/questions/${hourKey(start)}`),
  );
}

function indexPage(nowMs: number): Response {
  const days = new Map<string, string[]>();
  for (const start of endedHours(nowMs)) {
    const day = dayFormat.format(start);
    let links = days.get(day);
    if (!links) days.set(day, (links = []));
    links.push(`<li><a href="/questions/${hourKey(start)}">${clock(start)}</a></li>`);
  }
  const lists = [...days].map(([day, links]) => `<h2>${day}</h2>\n<ul class="hour-list">${links.join("")}</ul>`);
  const body = page(
    "Past questions - 10000 Hours",
    "Questions and answers of the live Escape from Tarkov quiz, hour by hour, for the last 7 days.",
    [
      "<h1>Past questions</h1>",
      `<p>The hours of the live Escape from Tarkov quiz from the last ${INDEX_DAYS} days, newest first. Pick one to read its questions and the correct answers. Times are in UTC. An hour appears once it is over, so nothing here spoils a live round.</p>`,
      lists.length ? lists.join("\n") : "<p>No hour has finished yet.</p>",
      '<p><a href="/game">Play the live quiz</a></p>',
    ].join("\n"),
    absoluteUrl("/questions"),
  );
  // Kept until the next hour ends, when the list gets one more entry.
  const left = Math.max(1, Math.floor((HOUR_MS - (nowMs % HOUR_MS)) / 1_000));
  return html(200, body, `public, max-age=${Math.min(60, left)}, s-maxage=${left}`);
}

/** Error pages pass no canonical: they are not pages to index. */
function page(title: string, description: string, content: string, canonical?: string): string {
  const link = canonical === undefined ? "" : `\n  <link rel="canonical" href="${escapeHtml(canonical)}">`;
  return `<!doctype html>
<html lang="en">
<head>
  <meta charset="utf-8">
  <meta name="viewport" content="width=device-width, initial-scale=1">
  <meta name="google-adsense-account" content="ca-pub-3560915501153590">
  <title>${escapeHtml(title)}</title>
  <meta name="description" content="${escapeHtml(description)}">${link}
  <link rel="icon" type="image/png" href="/favicon.png">
  <link rel="stylesheet" href="/app.css">
</head>
<body>
  <main class="text-page">
    <a class="back-link" href="/">Back to 10000 Hours</a>
${content}
  </main>
  <footer class="site-footer">
    <p>Data from the <a href="https://escapefromtarkov.fandom.com" rel="noopener">Escape from Tarkov Wiki</a> (CC BY-SA) and <a href="https://tarkov.dev" rel="noopener">Tarkov.dev</a>.</p>
    <p>Not affiliated with Battlestate Games.</p>
    <p><a href="/how-to-play">How to play</a> &middot; <a href="/questions">Past questions</a> &middot; <a href="/about">About</a> &middot; <a href="/faq">FAQ</a> &middot; <a href="/privacy">Privacy</a> &middot; <a href="/weights">Questions Weights</a></p>
    <p><a href="https://www.paypal.com/ncp/payment/WZ79TNCZDBWEY" target="_blank" rel="noopener">Toss the dev a few roubles ☕</a></p>
  </footer>
</body>
</html>
`;
}

function html(status: number, body: string, cacheControl: string, headers: Record<string, string> = {}): Response {
  return new Response(body, {
    status,
    headers: { "Content-Type": "text/html; charset=utf-8", "Cache-Control": cacheControl, "X-Content-Type-Options": "nosniff", ...headers },
  });
}

function errorPage(status: number, heading: string, message: string, headers?: Record<string, string>): Response {
  const body = page(`${heading} - 10000 Hours`, message, `<h1>${heading}</h1>\n<p>${message}</p>\n<p><a href="/questions">All past questions</a></p>`);
  return html(status, body, "no-store", headers);
}

const notFound = (message: string): Response => errorPage(404, "Page not found", message);

const unavailable = (): Response =>
  errorPage(503, "Not available right now", "The questions of this hour could not be read. Try again in a minute.", { "Retry-After": "60" });
