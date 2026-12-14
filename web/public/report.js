// "Report issue" dialog. The Worker (POST /report) turns the report into a public GitHub issue.
// The dialog is built once when the page loads and only shown or hidden afterwards, so opening it is instant.

const REPOSITORY = "Zilounay/10000Hours";
const FALLBACK_BASE = `https://github.com/${REPOSITORY}/issues/new`;
const SEND_TIMEOUT_MS = 15_000;
const MAX_TITLE = 100;
const MAX_DESCRIPTION = 4000;
const MAX_FALLBACK_DESCRIPTION = 1500; // keeps the prefilled GitHub link short enough

// template = the file in .github/ISSUE_TEMPLATE
const KINDS = {
  question: { name: "Problem with a question", template: "question-problem.yml" },
  bug: { name: "Bug", template: "bug.yml" },
  idea: { name: "Idea", template: "idea.yml" },
  other: { name: "Other", template: "other.yml" },
};

const MARKUP = `
  <form method="dialog" class="report-form" novalidate>
    <h2 id="report-heading">Report an issue</h2>
    <p class="report-notice">Your report becomes a <b>public issue on GitHub</b>. Do not write personal details in it.</p>

    <label class="report-field">Kind
      <select name="kind"></select>
    </label>
    <label class="report-field">Title
      <input name="title" type="text" maxlength="${MAX_TITLE}" autocomplete="off" required>
    </label>
    <label class="report-field">What happened?
      <textarea name="description" rows="5" maxlength="${MAX_DESCRIPTION}" required></textarea>
    </label>

    <fieldset class="report-question" hidden>
      <legend>Which question is it about?</legend>
      <label><input type="radio" name="which" value="current"> <span data-for="current"></span></label>
      <label><input type="radio" name="which" value="previous"> <span data-for="previous"></span></label>
      <label><input type="radio" name="which" value="none"> No question</label>
      <p class="report-preview" aria-live="polite"></p>
    </fieldset>

    <input class="report-trap" name="website" type="text" tabindex="-1" autocomplete="off" aria-hidden="true">

    <p class="report-status" role="status" aria-live="polite"></p>
    <div class="report-actions">
      <button type="button" class="report-cancel">Cancel</button>
      <button type="submit" class="report-send">Send</button>
    </div>
  </form>`;

/**
 * `question` is only given on the game page: { round() -> the round on screen,
 * describe(round) -> { itemName, question } | null }.
 */
export function setupReport(question = null) {
  const triggers = [...document.querySelectorAll("[data-report]")];
  if (!triggers.length) return;

  const dialog = document.createElement("dialog");
  dialog.className = "report-dialog";
  dialog.setAttribute("aria-labelledby", "report-heading");
  dialog.innerHTML = MARKUP;
  document.body.append(dialog);

  const form = dialog.querySelector("form");
  const fields = form.elements;
  const kindSelect = fields.kind;
  const statusEl = dialog.querySelector(".report-status");
  const sendButton = dialog.querySelector(".report-send");
  const cancelButton = dialog.querySelector(".report-cancel");
  const fieldset = dialog.querySelector(".report-question");
  const preview = dialog.querySelector(".report-preview");

  for (const [value, { name }] of Object.entries(KINDS)) kindSelect.add(new Option(name, value));
  if (!question) kindSelect.value = "bug";
  else fieldset.hidden = false;

  let opener = null;
  let roundAtOpen = 0;
  let state = "idle"; // idle | sending | sent
  let unseen = false; // the answer came while the dialog was closed; the button that opens it says so

  const wanted = () => fields.which.value;
  const hasText = () => Boolean(fields.title.value.trim() || fields.description.value.trim());
  const labels = new Map(triggers.map((trigger) => [trigger, trigger.textContent]));
  const roundFor = (which) => (which === "current" ? roundAtOpen : which === "previous" ? roundAtOpen - 1 : null);

  function describeRound(round) {
    const info = question.describe(round);
    const parts = [`#${round}`];
    if (info?.itemName) parts.push(info.itemName);
    return { head: parts.join(" - "), text: info?.question ?? "" };
  }

  function showPreview() {
    const round = roundFor(wanted());
    if (round === null) {
      preview.textContent = "";
      return;
    }
    const { head, text } = describeRound(round);
    preview.textContent = text ? `${head}: ${text}` : head;
  }

  function setStatus(message, link) {
    statusEl.replaceChildren(message);
    if (link) statusEl.append(" ", link);
  }

  function anchor(href, label) {
    const a = document.createElement("a");
    a.href = href;
    a.textContent = label;
    a.target = "_blank";
    a.rel = "noopener";
    return a;
  }

  function fallbackUrl() {
    const params = new URLSearchParams({
      template: KINDS[kindSelect.value].template,
      title: fields.title.value.trim().slice(0, MAX_TITLE),
      description: fields.description.value.trim().slice(0, MAX_FALLBACK_DESCRIPTION),
    });
    const round = question ? roundFor(wanted()) : null;
    if (round !== null && kindSelect.value === "question") params.set("question_id", String(round));
    return `${FALLBACK_BASE}?${params}`;
  }

  function setBusy(busy) {
    for (const el of [...form.elements]) if (el !== cancelButton && el !== sendButton) el.disabled = busy || state === "sent";
    sendButton.disabled = busy || state === "sent";
    cancelButton.textContent = busy || state === "sent" ? "Close" : "Cancel";
    sendButton.setAttribute("aria-busy", String(busy));
    sendButton.textContent = busy ? "Sending…" : state === "sent" ? "Sent" : "Send";
  }

  function open(trigger) {
    if (dialog.open) return;
    opener = trigger;
    if (state === "sent" && !unseen) {
      // A new report starts empty; an unsent or failed one keeps its text.
      state = "idle";
      form.reset();
      kindSelect.value = question ? "question" : "bug";
      setStatus("");
      setBusy(false);
    }
    // A report that was started keeps its question too: the text is about that one, not about the one on screen now.
    if (question && state === "idle" && !hasText()) {
      roundAtOpen = question.round();
      dialog.querySelector('[data-for="current"]').textContent = `This question (#${roundAtOpen})`;
      dialog.querySelector('[data-for="previous"]').textContent = `The one before (#${roundAtOpen - 1})`;
      if (!wanted()) fields.which.value = kindSelect.value === "question" ? "current" : "none";
      showPreview();
    }
    unseen = false;
    for (const [button, label] of labels) button.textContent = label;
    dialog.showModal();
    (state === "idle" ? fields.kind : cancelButton).focus();
  }

  async function send() {
    if (state !== "idle") return;
    const title = fields.title.value.trim();
    const description = fields.description.value.trim();
    if (!title || !description) {
      setStatus(!title ? "Please write a title." : "Please describe what happened.");
      (!title ? fields.title : fields.description).focus();
      return;
    }
    const round = question ? roundFor(wanted()) : null;
    state = "sending";
    setBusy(true);
    setStatus("");
    try {
      const response = await fetch("/report", {
        method: "POST",
        headers: { "Content-Type": "application/json" },
        body: JSON.stringify({ kind: kindSelect.value, title, description, round, website: fields.website.value }),
        signal: AbortSignal.timeout(SEND_TIMEOUT_MS),
      });
      if (response.ok) {
        const result = await response.json();
        state = "sent";
        setBusy(false);
        const url = typeof result.url === "string" && result.url.startsWith("https://") ? result.url : null;
        setStatus("Thank you! Your report is public: ", url ? anchor(url, "see the issue") : undefined);
        if (dialog.open) cancelButton.focus();
        else announce("Report sent");
        return;
      }
      const message = response.status === 400 || response.status === 413 || response.status === 429 ? (await response.text()).slice(0, 200) : "";
      fail(message || "The report could not be sent.");
    } catch {
      fail("The report could not be sent. Check your connection.");
    }
  }

  function fail(message) {
    state = "idle";
    setBusy(false);
    setStatus(`${message} Your text is kept. `, anchor(fallbackUrl(), "Open GitHub's own form instead"));
    if (dialog.open) sendButton.focus();
    else announce("Report not sent");
  }

  /** The dialog was closed while sending: the button that opens it shows how it ended, until it is opened again. */
  function announce(message) {
    unseen = true;
    for (const trigger of triggers) trigger.textContent = message;
  }

  for (const trigger of triggers) {
    trigger.addEventListener("click", (event) => {
      event.preventDefault(); // without JavaScript a link goes to GitHub's form
      open(trigger);
    });
  }
  form.addEventListener("submit", (event) => {
    event.preventDefault();
    send();
  });
  cancelButton.addEventListener("click", () => dialog.close());
  // Closing never waits for the server: the report goes on, and the game is there again at once.
  dialog.addEventListener("close", () => {
    if (opener?.isConnected) opener.focus();
  });
  fields.which?.forEach?.((radio) => radio.addEventListener("change", showPreview));
  kindSelect.addEventListener("change", () => {
    if (!question) return;
    if (kindSelect.value === "question" && wanted() === "none") fields.which.value = "current";
    showPreview();
  });
}
