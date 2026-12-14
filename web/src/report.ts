import { roundAt, ROUND_MS } from "./game-room";

// POST /report: the "Report issue" form. The Worker creates the GitHub issue, so players need no account and the
// token never reaches the browser. Everything from the client is untrusted; see docs/rework-plan.md (T20).

export const REPOSITORY = "Zilounay/10000Hours";
export const GAME = "escape-from-tarkov";
export const MAX_BODY_BYTES = 16 * 1024;
export const MAX_TITLE = 100;
export const MAX_DESCRIPTION = 4000;
/** How many rounds back a report may point at (one day). */
export const MAX_ROUNDS_BACK = 4320;
export const MAX_ROUNDS_AHEAD = 3;
const HOUR_MS = 3_600_000;
// Invisible characters are built from code points so the source stays plain ASCII.
const ZWSP = String.fromCharCode(0x200b); // zero width space: breaks @name, #123 and fences without changing how they look
const LINE_SEPARATORS = String.fromCharCode(0x2028, 0x2029);
const CONTROL_RUN = new RegExp(`[\\x00-\\x1f\\x7f${LINE_SEPARATORS}]+`, "g");
const CONTROL_KEEP_NEWLINE = new RegExp(`[\\x00-\\x09\\x0b-\\x1f\\x7f${LINE_SEPARATORS}]`, "g");

export const KINDS = {
  question: { name: "Problem with a question", label: "question-problem" },
  bug: { name: "Bug", label: "bug" },
  idea: { name: "Idea", label: "enhancement" },
  other: { name: "Other", label: "feedback" },
} as const;
export type Kind = keyof typeof KINDS;

type Fetch = (input: string, init?: RequestInit) => Promise<Response>;
const text = (status: number, message: string, headers?: HeadersInit): Response => new Response(message, { status, headers });

// ---------- neutralising ----------

/** One line of plain text that cannot notify anybody: no @mentions, no #123 or GH-123 references. */
export function plainLine(value: string): string {
  return value
    .replace(CONTROL_RUN, " ")
    .replace(/\s+/g, " ")
    .replace(/@(?=[\w-])/g, `@${ZWSP}`)
    .replace(/#(?=\d)/g, `#${ZWSP}`)
    .replace(/\bGH-(?=\d)/gi, (m) => `${m}${ZWSP}`)
    .trim();
}

/** Free text as a quoted block: no mentions or references, no HTML, no fences, no images, no headings that fake our own sections. */
export function quoted(value: string): string {
  const safe = value
    .replace(/\r\n?/g, "\n")
    .replace(CONTROL_KEEP_NEWLINE, "")
    .replace(/&/g, "&amp;")
    .replace(/</g, "&lt;")
    .replace(/>/g, "&gt;")
    .replace(/`{3,}/g, (m) => [...m].join(ZWSP))
    .replace(/~{3,}/g, (m) => [...m].join(ZWSP))
    .replace(/!\[/g, `!${ZWSP}[`)
    .replace(/@(?=[\w-])/g, `@${ZWSP}`)
    .replace(/#(?=\d)/g, `#${ZWSP}`)
    .replace(/\bGH-(?=\d)/gi, (m) => `${m}${ZWSP}`);
  return safe
    .split("\n")
    .map((line) => (line.trim() ? `> ${line}` : ">"))
    .join("\n");
}

// ---------- validation ----------

export interface Report {
  kind: Kind;
  title: string;
  description: string;
  round: number | null;
  trap: boolean;
}

export class BadRequest extends Error {}

export function parseReport(value: unknown, nowMs: number): Report {
  if (typeof value !== "object" || value === null || Array.isArray(value)) throw new BadRequest("Expected a JSON object");
  const f = value as Record<string, unknown>;
  if (typeof f.kind !== "string" || !Object.hasOwn(KINDS, f.kind)) throw new BadRequest("Unknown kind");
  if (typeof f.title !== "string") throw new BadRequest("Title is missing");
  if (typeof f.description !== "string") throw new BadRequest("Description is missing");
  if (f.title.length > MAX_TITLE * 3) throw new BadRequest(`Title is too long (at most ${MAX_TITLE} characters)`);
  const title = plainLine(f.title);
  if (!title) throw new BadRequest("Title is missing");
  if (title.length > MAX_TITLE) throw new BadRequest(`Title is too long (at most ${MAX_TITLE} characters)`);
  const description = f.description.trim();
  if (!description) throw new BadRequest("Description is missing");
  if (description.length > MAX_DESCRIPTION) throw new BadRequest(`Description is too long (at most ${MAX_DESCRIPTION} characters)`);

  let round: number | null = null;
  if (f.round !== null && f.round !== undefined) {
    const now = roundAt(nowMs);
    if (typeof f.round !== "number" || !Number.isSafeInteger(f.round) || f.round < now - MAX_ROUNDS_BACK || f.round > now + MAX_ROUNDS_AHEAD) {
      throw new BadRequest("Round is out of range");
    }
    round = f.round;
  }
  if (f.website !== undefined && typeof f.website !== "string") throw new BadRequest("Bad field");
  return { kind: f.kind as Kind, title, description, round, trap: typeof f.website === "string" && f.website.trim() !== "" };
}

/** Reads at most `limit` bytes of the body, stopping as soon as it is more (Content-Length can lie or be missing). */
export async function readLimited(request: Request, limit: number): Promise<string | null> {
  if (!request.body) return "";
  const reader = request.body.getReader();
  const chunks: Uint8Array[] = [];
  let size = 0;
  for (;;) {
    const { done, value } = await reader.read();
    if (done) break;
    size += value.byteLength;
    if (size > limit) {
      await reader.cancel();
      return null;
    }
    chunks.push(value);
  }
  const all = new Uint8Array(size);
  let at = 0;
  for (const chunk of chunks) {
    all.set(chunk, at);
    at += chunk.byteLength;
  }
  return new TextDecoder("utf-8", { fatal: true, ignoreBOM: false }).decode(all);
}

// ---------- the question, from the published hour file ----------

export function hourPath(round: number): string {
  const start = new Date(Math.floor((round * ROUND_MS) / HOUR_MS) * HOUR_MS);
  return `rounds/${GAME}/${start.toISOString().slice(0, 13).replace(/[-T]/g, "")}.json`;
}

type Found = { status: "found"; entry: Record<string, unknown> } | { status: "failed" };

async function findQuestion(round: number, env: Env, doFetch: Fetch): Promise<{ url: string; found: Found }> {
  const url = `${env.DATA_ORIGIN.replace(/\/+$/, "")}/${hourPath(round)}`;
  try {
    const response = await doFetch(url, { signal: AbortSignal.timeout(4_000) });
    if (!response.ok) return { url, found: { status: "failed" } };
    const file = (await response.json()) as { rounds?: unknown };
    const entry = Array.isArray(file.rounds) ? file.rounds.find((r) => typeof r === "object" && r !== null && (r as { round?: unknown }).round === round) : undefined;
    return { url, found: entry ? { status: "found", entry: entry as Record<string, unknown> } : { status: "failed" } };
  } catch {
    return { url, found: { status: "failed" } };
  }
}

const str = (v: unknown): string => (typeof v === "string" ? v : "");

function describeQuestion(round: number, url: string, found: Found): string {
  const lines = [`**Question ID:** \`${round}\``, `**Time (UTC):** ${new Date(round * ROUND_MS).toISOString()}`, `**Hour file:** ${url}`];
  if (found.status === "failed") {
    lines.push("", "_The question could not be read from the hour file, so its text is not included here. The ID above identifies it._");
    return lines.join("\n");
  }
  const entry = found.entry;
  const question = str(entry.question);
  if (!question) return [...lines, "", "_No question was published for this round._"].join("\n");
  const item = plainLine(str(entry.itemName));
  if (item) lines.push(`**Item:** ${item}`);
  lines.push(`**Question:** ${plainLine(question)}`);
  const answers = Array.isArray(entry.answers) ? entry.answers.slice(0, 4) : [];
  answers.forEach((a, i) => {
    const label = plainLine(str((a as { label?: unknown } | null)?.label));
    lines.push(`${i + 1}. ${label}${entry.correct === i ? " (correct answer)" : ""}`);
  });
  return lines.join("\n");
}

// ---------- GitHub ----------

export function buildTitle(report: Report): string {
  const prefix = report.kind === "question" ? (report.round === null ? "[Question]" : `[Question ${report.round}]`) : `[${KINDS[report.kind].name}]`;
  return `${prefix} ${report.title}`;
}

export function buildBody(report: Report, question: string | null): string {
  const parts = [`**Kind:** ${KINDS[report.kind].name}`];
  if (question) parts.push(question);
  parts.push("**Report:**", quoted(report.description), "---", "_Sent from the Report form on 10000hours.meme._");
  return parts.join("\n\n");
}

async function createIssue(report: Report, body: string, env: Env, doFetch: Fetch): Promise<{ url: string; number: number } | null> {
  const api = (env.GITHUB_API ?? "https://api.github.com").replace(/\/+$/, "");
  const send = async (labels: string[]): Promise<Response> =>
    doFetch(`${api}/repos/${REPOSITORY}/issues`, {
      method: "POST",
      headers: {
        Authorization: `Bearer ${env.GITHUB_TOKEN}`,
        Accept: "application/vnd.github+json",
        "X-GitHub-Api-Version": "2022-11-28",
        "Content-Type": "application/json",
        "User-Agent": "10000hours-report",
      },
      body: JSON.stringify({ title: buildTitle(report), body, labels }),
      signal: AbortSignal.timeout(8_000),
    });
  try {
    let response = await send([KINDS[report.kind].label]);
    // A label problem (422) must not lose the report: try once more without the label.
    if (response.status === 422) response = await send([]);
    if (!response.ok) {
      console.error("report: GitHub answered", response.status);
      return null;
    }
    const issue = (await response.json()) as { html_url?: unknown; number?: unknown };
    if (typeof issue.html_url !== "string" || typeof issue.number !== "number") return null;
    return { url: issue.html_url, number: issue.number };
  } catch {
    console.error("report: GitHub could not be reached");
    return null;
  }
}

// ---------- the endpoint ----------

const recentCalls = new Map<string, number[]>(); // per isolate, in memory only: stops a flood before it reaches the Durable Object
const PRECHECK_CALLS = 12;
const PRECHECK_WINDOW_MS = 10 * 60_000;

function tooMany(ip: string, now: number): boolean {
  if (recentCalls.size > 2_000) recentCalls.clear();
  const calls = (recentCalls.get(ip) ?? []).filter((t) => now - t < PRECHECK_WINDOW_MS);
  if (calls.length >= PRECHECK_CALLS) {
    recentCalls.set(ip, calls);
    return true;
  }
  calls.push(now);
  recentCalls.set(ip, calls);
  return false;
}

export function resetPrecheck(): void {
  recentCalls.clear();
}

export async function handleReport(
  request: Request,
  env: Env,
  isAllowedOrigin: (origin: string | null) => boolean,
  doFetch: Fetch = (input, init) => fetch(input, init),
  nowMs: number = Date.now(),
): Promise<Response> {
  if (request.method !== "POST") return text(405, "Use POST", { Allow: "POST" });
  if (!isAllowedOrigin(request.headers.get("Origin"))) return text(403, "Origin not allowed");
  const type = request.headers.get("Content-Type") ?? "";
  if (!/^application\/json\s*(;|$)/i.test(type)) return text(415, "Send application/json");
  const declared = request.headers.get("Content-Length");
  if (declared !== null && Number(declared) > MAX_BODY_BYTES) return text(413, "Report is too big");

  let raw: string | null;
  try {
    raw = await readLimited(request, MAX_BODY_BYTES);
  } catch {
    return text(400, "Bad request: unreadable body");
  }
  if (raw === null) return text(413, "Report is too big");

  let report: Report;
  try {
    report = parseReport(JSON.parse(raw), nowMs);
  } catch (error) {
    return text(400, error instanceof BadRequest ? `Bad request: ${error.message}` : "Bad request: not valid JSON");
  }
  // A bot that fills the hidden field is told it worked and nothing is made.
  if (report.trap) return Response.json({ url: `https://github.com/${REPOSITORY}/issues`, number: 0 });

  if (!env.GITHUB_TOKEN) {
    console.error("report: GITHUB_TOKEN is not set");
    return text(503, "Reports do not work right now");
  }

  const ip = request.headers.get("CF-Connecting-IP") ?? "unknown";
  if (tooMany(ip, nowMs)) return text(429, "Too many reports. Try again later.", { "Retry-After": "600" });
  const limiter = env.REPORT_LIMITER.get(env.REPORT_LIMITER.idFromName("report"));
  const verdict = await limiter.take(ip);
  if (verdict === "visitor") return text(429, "Too many reports from you. Try again in 10 minutes.", { "Retry-After": "600" });
  if (verdict === "day") return text(429, "Too many reports today. Try again tomorrow.", { "Retry-After": "3600" });

  let question: string | null = null;
  if (report.round !== null) {
    const { url, found } = await findQuestion(report.round, env, doFetch);
    question = describeQuestion(report.round, url, found);
  }
  const issue = await createIssue(report, buildBody(report, question), env, doFetch);
  if (!issue) {
    await limiter.refundDay();
    return text(502, "Reports do not work right now");
  }
  return Response.json({ url: issue.url, number: issue.number });
}
