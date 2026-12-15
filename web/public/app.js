import { planDetails } from "./detail.js";
import { normalizeRecipe } from "./recipe.js";
import { setupReport } from "./report.js";
import { createVoteSocket } from "./vote-socket.js";

// Game page. The browser runs the clock; questions come from static hour files and the
// socket only carries votes and results (see "Data contracts" in docs/rework-plan.md).

const GAME = "escape-from-tarkov";

// Round math is the contract shared with the generator and the Durable Object.
const ROUND_MS = 20_000;
const QUESTION_MS = 15_000;
const HOUR_MS = 3_600_000;

const PERCENT_WAIT_MS = 2_000;
const MAX_VOTES_PER_SOCKET_ROUND = 10;
const MISSING_RETRY_MS = 60_000;
const ERROR_RETRY_MS = 5_000;
const STORAGE_KEY = `tenk.score.${GAME}`;

const dataOrigin = document.querySelector('meta[name="data-origin"]').content.replace(/\/+$/, "");
const dataUrl = (path) => `${dataOrigin}/${path}`;

const byId = (id) => document.getElementById(id);
const ui = {
  game: byId("game"),
  phase: byId("phase"),
  dot: byId("dot"),
  score: byId("score"),
  streak: byId("streak"),
  wrong: byId("wrong"),
  accuracy: byId("accuracy"),
  questionItem: byId("question-item"),
  questionImage: byId("question-image"),
  recipe: byId("recipe"),
  question: byId("question"),
  countdownBlock: byId("countdown-block"),
  countdownLabel: byId("countdown-label"),
  questionId: byId("question-id"),
  questionIdStatus: byId("question-id-status"),
  countdown: byId("countdown"),
  info: byId("info"),
  players: byId("players"),
  answers: [...document.querySelectorAll(".answer-choice")].map((button) => ({
    button,
    image: button.querySelector(".answer-image"),
    label: button.querySelector(".answer-label"),
    detail: button.querySelector(".answer-detail"),
    detailText: button.querySelector(".answer-detail-text"),
    percent: button.querySelector(".answer-percent"),
    mark: button.querySelector(".answer-mark"),
    markIcon: button.querySelector(".answer-mark-icon"),
    markText: button.querySelector(".answer-mark-text"),
  })),
};

// ---------- DOM helpers: only touch what changed ----------

function setText(element, text) {
  if (element.textContent !== text) element.textContent = text;
}

function setHidden(element, hidden) {
  if (element.hidden !== hidden) element.hidden = hidden;
}

function setAttr(element, name, value) {
  if (element.getAttribute(name) !== value) element.setAttribute(name, value);
}

function setImage(slot, path) {
  slot.replaceChildren();
  setHidden(slot, !path);
  if (!path) return;
  const image = new Image();
  image.alt = "";
  slot.classList.add("loading");
  image.onload = () => {
    // Never larger than twice the natural size; the CSS max-width and max-height keep it inside the slot.
    image.style.width = `${image.naturalWidth * 2}px`;
    if (image.parentNode === slot) slot.classList.remove("loading");
  };
  image.onerror = () => {
    if (image.parentNode === slot) slot.classList.remove("loading");
  };
  image.src = dataUrl(path);
  slot.append(image);
}

/** Fills the recipe row: a tile for each part with a "x2" badge and a "tool" tag. Hidden when there is no recipe. */
function setRecipe(list, parts) {
  list.replaceChildren();
  setHidden(list, parts.length === 0);
  for (const part of parts) {
    const item = document.createElement("li");
    item.className = "recipe-part";
    const tile = document.createElement("span");
    tile.className = "recipe-tile";
    const picture = document.createElement("span");
    picture.className = "recipe-picture";
    setImage(picture, part.image);
    tile.append(picture);
    if (part.count > 1) {
      const badge = document.createElement("span");
      badge.className = "recipe-count";
      badge.textContent = `×${part.count}`;
      tile.append(badge);
    }
    if (part.tool) {
      const tag = document.createElement("span");
      tag.className = "recipe-tool";
      tag.textContent = "tool";
      tile.append(tag);
    }
    const label = document.createElement("span");
    label.className = "recipe-label";
    label.textContent = part.label;
    item.append(tile, label);
    list.append(item);
  }
}

// ---------- Clock ----------

let serverOffset = 0;
let synced = false;
let helloSeen = false;
const serverNow = () => Date.now() + serverOffset;

async function syncFromManifest() {
  try {
    const sent = Date.now();
    const response = await fetch(dataUrl("manifest.json"), { cache: "no-store", signal: AbortSignal.timeout(4_000) });
    const date = Date.parse(response.headers.get("Date") ?? "");
    // The header has whole seconds only, so assume the middle of that second.
    if (!helloSeen && !Number.isNaN(date)) serverOffset = date + 500 - (sent + Date.now()) / 2;
  } catch {
    // Keep the local clock until the socket says hello.
  }
  synced = true;
  tick();
}

// ---------- Hour files ----------

const hours = new Map(); // hour start (ms) -> { rounds, problem, retryAt, busy }

function hourKey(start) {
  return new Date(start).toISOString().slice(0, 13).replace(/[-T]/g, "");
}

function ensureHour(start) {
  let hour = hours.get(start);
  if (!hour) hours.set(start, (hour = { rounds: null, problem: null, retryAt: 0, busy: false }));
  if (!hour.rounds && !hour.busy && Date.now() >= hour.retryAt) loadHour(start, hour);
  return hour;
}

async function loadHour(start, hour) {
  hour.busy = true;
  try {
    const response = await fetch(dataUrl(`rounds/${GAME}/${hourKey(start)}.json`), {
      // A retry must not be answered by a cached 404.
      cache: hour.problem ? "reload" : "default",
      signal: AbortSignal.timeout(15_000),
    });
    if (response.status === 404) {
      hour.problem = "missing";
      hour.retryAt = Date.now() + MISSING_RETRY_MS;
    } else {
      if (!response.ok) throw new Error(`HTTP ${response.status}`);
      const file = await response.json();
      if (!Array.isArray(file.rounds)) throw new Error("Not an hour file");
      hour.rounds = new Map(file.rounds.map((entry) => [entry.round, entry]));
      hour.problem = null;
    }
  } catch {
    hour.problem = "error";
    hour.retryAt = Date.now() + ERROR_RETRY_MS;
  }
  hour.busy = false;
  tick();
}

/** What to show for `round`: kind is loading, missing, error, none or question. */
function viewFor(round, hour) {
  if (!synced) return { kind: "loading" };
  if (!hour.rounds) return { kind: hour.problem ?? "loading" };
  const entry = hour.rounds.get(round);
  return entry?.question && entry.answers?.length === 4 ? { kind: "question", entry } : { kind: "none" };
}

// ---------- Score ----------

let score = { score: 0, wrong: 0, streak: 0, lastRound: 0 };

function showScore() {
  setText(ui.score, String(score.score));
  setText(ui.wrong, String(score.wrong));
  setText(ui.streak, String(score.streak));
  const total = score.score + score.wrong;
  setText(ui.accuracy, total ? `${Math.round((score.score / total) * 100)}%` : "–");
}

function loadScore() {
  try {
    const stored = JSON.parse(localStorage.getItem(STORAGE_KEY));
    if (stored && [stored.score, stored.streak, stored.lastRound].every(Number.isFinite)) {
      score = { ...stored, wrong: Number.isFinite(stored.wrong) ? stored.wrong : 0 };
    }
  } catch {
    // Storage blocked or damaged: keep the values in memory.
  }
  showScore();
}

/** Counts a vote once its round is revealed. A skipped round does not break the streak. */
function settle(vote) {
  vote.settled = true;
  loadScore(); // another tab may have counted this round already
  if (vote.round <= score.lastRound) return;
  const right = vote.choice === vote.correct;
  score = { score: score.score + (right ? 1 : 0), wrong: score.wrong + (right ? 0 : 1), streak: right ? score.streak + 1 : 0, lastRound: vote.round };
  try {
    localStorage.setItem(STORAGE_KEY, JSON.stringify(score));
  } catch {
    // Not persisted.
  }
  showScore();
}

// ---------- Socket ----------

let vote = null; // { round, choice, correct, sent, settled }
let results = null; // { r, counts, players }
let playerCount = null; // from "hello" and every "results"; null until the room has said

function setStatus(state, label) {
  if (ui.dot.dataset.state === state) return;
  ui.dot.dataset.state = state;
  ui.dot.title = label;
  ui.dot.setAttribute("aria-label", label);
}

// Random for each page load and never stored. When this page reconnects, the room closes the connection it had
// before, so one player is never counted twice.
const pageId = Array.from(crypto.getRandomValues(new Uint8Array(16)), (byte) => byte.toString(16).padStart(2, "0")).join("");

const room = createVoteSocket({
  url: `${location.protocol === "https:" ? "wss" : "ws"}://${location.host}/ws/${GAME}?id=${pageId}`,
  onStatus(state) {
    if (state === "connecting") return setStatus("connecting", "Connecting");
    setStatus("offline", "Disconnected, reconnecting");
    tick();
  },
  onMessage,
});

function onMessage(data) {
  let message;
  try {
    message = JSON.parse(data);
  } catch {
    return;
  }
  if (message?.t === "hello" && Number.isFinite(message.now)) {
    serverOffset = message.now - Date.now();
    synced = helloSeen = true;
    if (Number.isFinite(message.players)) playerCount = message.players;
    setStatus("connected", "Connected");
    // A new socket has no vote yet: send the current one again.
    if (vote) {
      vote.sent = 0;
      sendVote();
    }
  } else if (message?.t === "results" && Array.isArray(message.counts)) {
    results = message;
    if (Number.isFinite(message.players)) playerCount = message.players;
  } else {
    return;
  }
  tick();
}

function sendVote() {
  const now = serverNow();
  if (!room.isOpen() || vote.round !== Math.floor(now / ROUND_MS) || now % ROUND_MS >= QUESTION_MS) return;
  room.send(JSON.stringify({ t: "vote", r: vote.round, c: vote.choice }));
  vote.sent++;
}

function choose(choice) {
  const now = serverNow();
  const round = Math.floor(now / ROUND_MS);
  if (shown.round !== round || shown.view.kind !== "question" || now % ROUND_MS >= QUESTION_MS) return;
  if (vote?.round !== round) {
    vote = { round, choice: -1, correct: shown.view.entry.correct, sent: 0, settled: false };
  }
  // The room drops frames past its limit, so stop there to keep the screen and the count in step.
  if (vote.choice === choice || vote.sent >= MAX_VOTES_PER_SOCKET_ROUND) return;
  vote.choice = choice;
  sendVote();
  tick();
}

// ---------- Rendering ----------

const MESSAGES = {
  missing: "New questions are on their way",
  error: "Can't reach the questions. Trying again…",
  none: "No question this round",
};

// Starts as "loading": the markup already is that state.
let shown = { key: "loading", round: 0, view: { kind: "loading" } };
let preloadedRound = 0;

/** Fills the question and answers. Runs only when the round or what is known about it changes. */
function renderRound(view) {
  ui.game.dataset.view = view.kind;
  // While loading, keep the placeholders (first load) or swap them back in.
  const entry = view.entry;
  // The item name (hours from T27 on; null or missing for older hours) is set with the question, as plain text.
  const itemName = view.kind === "question" && typeof entry.itemName === "string" ? entry.itemName.trim() : "";
  ui.questionItem.textContent = itemName;
  setHidden(ui.questionItem, !itemName);
  setImage(ui.questionImage, entry?.image);
  setRecipe(ui.recipe, view.kind === "question" ? normalizeRecipe(entry.recipe) : []);
  if (view.kind === "loading") ui.question.replaceChildren(bar(), bar("short"));
  else ui.question.textContent = entry ? entry.question : MESSAGES[view.kind];

  const details = planDetails(entry?.answers);
  ui.answers.forEach((answer, index) => {
    const data = entry?.answers[index];
    setImage(answer.image, data?.image);
    answer.button.classList.toggle("has-image", Boolean(data?.image));
    if (view.kind === "loading") answer.label.replaceChildren(bar());
    else answer.label.textContent = data?.label ?? "";
    // Never hidden: every answer keeps the same space for the detail line (see detail.js).
    answer.detailText.textContent = details[index]?.text ?? "";
    answer.detail.dataset.sizer = details[index]?.sizer ?? "";
  });
}

function bar(extra) {
  const span = document.createElement("span");
  span.className = extra ? `bar ${extra}` : "bar";
  return span;
}

/** Cheap per-tick patching: countdown, phase, selection, percentages. */
function renderPhase(view, round, elapsed) {
  const reveal = view.kind !== "loading" && elapsed >= QUESTION_MS;
  const question = view.kind === "question";
  ui.game.dataset.phase = reveal ? "reveal" : "question";
  setText(ui.phase, reveal && question ? "Results" : "Question");

  const counting = question || view.kind === "none";
  ui.countdownBlock.classList.toggle("idle", !counting);
  const toQuestionEnd = question && !reveal;
  // The label keeps its place during the question, so the countdown does not move when the reveal starts.
  ui.countdownLabel.classList.toggle("is-hidden", toQuestionEnd);
  setText(ui.countdown, counting ? String(Math.ceil(((toQuestionEnd ? QUESTION_MS : ROUND_MS) - elapsed) / 1_000)) : "–");

  const choice = vote?.round === round ? vote.choice : -1;
  const counts = question && reveal && results?.r === round ? results.counts : null;
  const total = counts ? counts.reduce((sum, n) => sum + n, 0) : 0;
  const waiting = question && reveal && !counts && room.isOpen() && elapsed < QUESTION_MS + PERCENT_WAIT_MS;

  const copyShowing = copyFeedback && Date.now() < copyFeedback.until;
  setText(ui.questionId, copyShowing ? copyFeedback.text : `#${round}`);
  setAttr(ui.questionId, "aria-label", `Copy question ID ${round}`);
  if (!copyShowing && ui.questionIdStatus.textContent) ui.questionIdStatus.textContent = "";

  // At the reveal, the correct answer gets a tick and a wrong choice of the player a cross (text for screen readers).
  ui.answers.forEach(({ button, percent, mark, markIcon, markText }, index) => {
    const disabled = !toQuestionEnd;
    if (button.disabled !== disabled) button.disabled = disabled;
    button.classList.toggle("is-selected", choice === index);
    button.classList.toggle("is-correct", question && reveal && view.entry.correct === index);
    const kind = !question || !reveal ? null : view.entry.correct === index ? "correct" : choice === index ? "wrong" : null;
    button.classList.toggle("is-wrong", kind === "wrong");
    setHidden(mark, !kind);
    if (kind) {
      setText(markIcon, kind === "correct" ? "\u2713" : "\u2717");
      setText(markText, kind === "correct" ? "Correct answer" : "Your answer, wrong");
    }
    const pressed = String(choice === index);
    if (button.getAttribute("aria-pressed") !== pressed) button.setAttribute("aria-pressed", pressed);
    percent.classList.toggle("pending", waiting);
    setHidden(percent, !counts && !waiting);
    setText(percent, counts ? `${total ? Math.round((counts[index] / total) * 100) : 0}%` : "");
  });

  let info = "";
  if (ui.dot.dataset.state === "offline") info = "Reconnecting to the vote room…";
  setText(ui.info, info);
  const online = ui.dot.dataset.state === "connected" && playerCount !== null;
  setText(ui.players, online ? (playerCount === 1 ? "1 player" : `${playerCount} players`) : "– players");
}

// ---------- Question ID ----------

const COPY_FEEDBACK_MS = 1_500;
let copyFeedback = null; // { text, until } while "Copied" or "Copy failed" is shown in place of the ID

/** Copies "#<round>". The text changes in place, so nothing around it moves. */
async function copyQuestionId() {
  const text = `#${shown.round}`;
  let copied = true;
  try {
    await navigator.clipboard.writeText(text);
  } catch {
    // No clipboard here (insecure page, permission refused): say so instead of failing silently.
    copied = false;
  }
  copyFeedback = { text: copied ? "Copied" : "Copy failed", until: Date.now() + COPY_FEEDBACK_MS };
  ui.questionIdStatus.textContent = copied ? `Copied question ID ${text}` : "Could not copy the question ID";
  tick();
}

/** Fetches the next round's images during the reveal so they appear with the question. */
function preload(round) {
  if (preloadedRound === round) return;
  const start = Math.floor((round * ROUND_MS) / HOUR_MS) * HOUR_MS;
  const entry = hours.get(start)?.rounds?.get(round);
  if (!entry) return;
  preloadedRound = round;
  const parts = normalizeRecipe(entry.recipe).map((part) => part.image);
  for (const path of [entry.image, ...parts, ...(entry.answers ?? []).map((answer) => answer.image)]) {
    if (path) new Image().src = dataUrl(path);
  }
}

let timer = 0;

function tick() {
  clearTimeout(timer);
  const now = serverNow();
  const round = Math.floor(now / ROUND_MS);
  const elapsed = now - round * ROUND_MS;
  const hourStart = Math.floor(now / HOUR_MS) * HOUR_MS;

  const hour = ensureHour(hourStart);
  if (now - hourStart >= 55 * 60_000) ensureHour(hourStart + HOUR_MS);
  for (const start of hours.keys()) if (start < hourStart) hours.delete(start);

  if (vote && !vote.settled && now >= vote.round * ROUND_MS + QUESTION_MS) settle(vote);

  const view = viewFor(round, hour);
  // The placeholders do not depend on the round, so they are not rebuilt while loading.
  const key = view.kind === "loading" ? "loading" : `${round}:${view.kind}`;
  if (key !== shown.key) renderRound(view);
  shown = { key, round, view };
  renderPhase(view, round, elapsed);
  if (elapsed >= QUESTION_MS) preload(round + 1);

  // Wake on the next quarter second of server time, so every tab changes digits together.
  timer = setTimeout(tick, 250 - (Math.floor(serverNow()) % 250) + 5);
}

// ---------- Start ----------

ui.answers.forEach(({ button }, index) => button.addEventListener("click", () => choose(index)));
ui.questionId.addEventListener("click", copyQuestionId);
addEventListener("storage", (event) => {
  if (event.key === STORAGE_KEY) loadScore();
});
document.addEventListener("visibilitychange", () => {
  if (document.visibilityState !== "visible") return;
  room.wake();
  tick();
});

setupReport({
  // The round on screen when the dialog opens; a round lasts 20 seconds, so the dialog keeps this one.
  round: () => Math.floor(serverNow() / ROUND_MS),
  describe: (round) => {
    const entry = hours.get(Math.floor((round * ROUND_MS) / HOUR_MS) * HOUR_MS)?.rounds?.get(round);
    return entry?.question ? { itemName: typeof entry.itemName === "string" ? entry.itemName.trim() : "", question: entry.question } : null;
  },
});

loadScore();
syncFromManifest();
room.connect();
tick();
