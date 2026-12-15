# 10000 Hours — Rework plan: static rounds + live vote room

Status: approved by Gil, 2026-12-13.

**How this runs:** one coordinator session in Rider (Sonnet) works through the tickets in order. It hands each ticket to a fresh subagent (`.claude/agents/ticket-haiku|sonnet|opus.md`) on the model named in that ticket, then checks the build and tests itself and merges. Progress is tracked in `docs/rework-progress.md`, so a new session can resume if usage limits interrupt a run. Gil is only needed for the steps marked **[Gil]**.

## Goal

Replace the Blazor Server game (one live server connection per player, in-memory votes, ~€12+/month Azure, breaks under load) with:

1. **Static rounds (option 1):** a GitHub Action runs every 12 h, refreshes the Tarkov catalog, and publishes the next 12 h of questions as static JSON files (one per UTC hour) plus item images to a Cloudflare R2 public bucket. The browser runs the clock, the timer and the UI. Cost: €0.
2. **Live vote room (option 2):** one Cloudflare Durable Object per game, with WebSocket hibernation. Players send their vote over the socket. At reveal time the room broadcasts the vote counts and the player count. Cost: free tier (see Budget). A live chat can be added later to the same room.

Hosting for this project moves to Cloudflare. Azure is not used for 10000 Hours: Durable Objects have no cheap Azure equivalent.

## Key rules (do not break)

- **Round math is the contract.** `round = floor(unixSeconds / 20)`. Seconds 0–14 of a round are the question phase and seconds 15–19 are the reveal. One UTC hour = 180 rounds, aligned to the hour. The generator, the client and the Durable Object must all use this.
- **A published hour file is immutable.** Never regenerate or overwrite an hour that is already published. Otherwise players on old and new files see different questions for the same round. **This binds the automated pipeline** (decided by Gil, 2026-12-14): when we work on the project, the coordinator may replace published hours by hand, so new questions show at once. Prefer hours that have not started yet. History is not important.
- **Batches.** Each run generates the hours from `coveredUntilUtc` (taken from the manifest, or from the next full hour if there is no manifest; if `coveredUntilUtc` is already in the past, from the hour running now, so an outage is never back-filled) up to `now + 24h`. In steady state that is about 12 new hours per run, published 12 h ahead. A late or failed run therefore never leaves the site without questions. `export` exits non-zero and writes nothing if more than 10% of the rounds of any hour have no question.
- **The answer key is in the hour file (v1).** This is acceptable while there are no scores. When a leaderboard is added, the key moves into the Durable Object (future ticket T9).

### Question wording (decided by Gil, 2026-12-14)

T27 introduces these rules. Every ticket that adds or changes a question follows them.

- **A question about one item does not name it.** The text says "this" or "this backpack", and the name goes in `itemName`, which the game shows above the picture. In the answers, names stay below the pictures.
- The name may not give the answer away: keep using `GetQuestionItemDisplayName`. A quest is not an item, so its name stays in the question.
- **Never show a trader's loyalty level.**
- Trader questions use exactly these texts:

| Kind | Text |
|---|---|
| Price to buy | How much does this cost from Mechanic? |
| Price to sell | How much can you sell this to Mechanic for? |
| Compare, buy | What's the most expensive item from Mechanic? / What's the cheapest item from Mechanic? |
| Compare, sell | What's the most expensive item to sell to Mechanic? / What's the cheapest item to sell to Mechanic? |

- Write "heavy bleed" and "light bleed", never "h bleed" or "l bleed". This includes the detail shown at the reveal.
- **Never ask about accuracy** (`accuracy`, `checkaccuracy`), for any kind of item.

## Target layout

```
/src/TenThousandHours.Generator/   C# console app (net10.0): importer, parser, question generator, exporter
/tests/TenThousandHours.Tests/     xUnit tests
/web/                              Cloudflare Worker (TypeScript): static app shell + GameRoom Durable Object
  wrangler.jsonc
  src/worker.ts, src/game-room.ts
  public/  index.html, game.html, app.js, app.css, favicon.png
/.github/workflows/rounds.yml      every 12 h: sync catalog → export → upload to R2
/.github/workflows/web.yml         on push to /web: wrangler deploy
/docs/rework-plan.md               this file
```

## Data contracts

**Hour file**: `rounds/{game}/{yyyyMMddHH}.json` (UTC). Cache-Control: `public, max-age=31536000, immutable`.

```json
{
  "version": 1,
  "game": "escape-from-tarkov",
  "hourStartUtc": "2026-12-14T06:00:00Z",
  "roundSeconds": 20,
  "questionSeconds": 15,
  "rounds": [
    {
      "round": 89012340,
      "question": "What is the penetration of this ammo?",
      "itemName": "M855A1",
      "image": "images/1234.png?v=1f0c9a3e",
      "answers": [
        { "label": "44", "image": null, "detail": null },
        { "label": "…",  "image": "images/987.png?v=7be2d410", "detail": "Weight: 3.1 kg" }
      ],
      "correct": 2,
      "category": "ammo"
    }
  ]
}
```

- Every hour file has exactly 180 rounds, ordered. `round` is the absolute round number.
- If no question can be made for a round, write `"question": null`. The client then shows a "no question this round" state.
- `itemName` (added by T27) is the item the question is about, shown above the picture. It is `null` when the question is not about one item. Hours published before T27 do not have the field and name the item in the question, so the client must accept both. Anything that shows or copies a question outside the game shows `itemName` with it.
- `category` (added by T21) is the question category, a key of `Questions:Weights`. It is for the `stats` command; the client ignores it. It is `null` without a question, and hours published before T21 do not have it.
- Image paths are relative to the data domain root. `?v=` (T29) is the start of the SHA-256 of the picture: the file in R2 keeps its name when its picture changes, and Cloudflare and browsers keep a copy for a day, so only a new address shows the new picture at once. R2 ignores it. Hours published before T29 do not have it.
- Image paths have two forms: `images/{pageId}.{ext}?v=…` (the item's tile) and, since T43, `images/{pageId}-clean.webp?v=…` (the item's picture without the short name printed on it, for "Name this item"). A clean picture that is missing is `null`, never the tile.
- `recipe` (added by T43) is optional: a list of at most 7 parts in feed order, `{ "label": "Pack of sugar", "count": 2, "image": "images/123.webp?v=1f0c9a3e", "tool": false }`. `count` is a whole number ≥ 1, `image` may be `null`, and `tool: true` means the item is not used up. The field is only written for a question with a recipe (crafts, barters); then the round's `image` and `itemName` are `null`. Every other round, and every hour published before T43, has no `recipe` field. The web must be live with recipe support (T44) before the first hour with a recipe is published.
- The **round number is the question ID** (T19): `#<round>` is shown with each question and `question <id>` in the generator looks it up. Published hours never change, so the ID never changes.

**Manifest**: `manifest.json`. Cache-Control: `public, max-age=60`.

```json
{ "version": 1, "games": { "escape-from-tarkov": { "coveredUntilUtc": "2026-12-15T06:00:00Z" } }, "generatedAtUtc": "…" }
```

Upload order: images, then hour files, then the manifest **last**, only after every image and hour file has uploaded.

**Report** (T20): `POST /report`, same origin only (the Origin allowlist), `Content-Type: application/json`, body at most
16 KiB: `{ "kind": "question"|"bug"|"idea"|"other", "title": 1-100 chars, "description": 1-4000 chars, "round": int|null, "website": "" }`.
`round` is the question ID (at most 4320 rounds back); `website` is a hidden trap field and must be empty. Answers: 200
`{ "url": issue link, "number": n }`; 400 (plain text, what is wrong), 403 origin, 405, 413 too big, 415, 429 (3 per 10 minutes
per visitor, 40 a day in total), 502 GitHub failed, 503 no token. Plain text only, never GitHub's error.

**WebSocket protocol** (JSON text frames; every message has a `t` field so chat can be added later). The URL is `/ws/{game}?id={page id}`. The page id (T13) is random for each page load, 16-64 characters of `A-Z a-z 0-9 _ -`, and optional. A new connection with the same id replaces the old one and takes over its vote, so a player who reconnects is counted once:

| Direction | Message | Rules |
|---|---|---|
| server→client on connect | `{ "t":"hello", "now": <ms epoch>, "players": n }` | client derives its clock offset |
| client→server | `{ "t":"vote", "r": <round>, "c": 0-3 }` | accepted only if `r` is the current round and it is in the question phase; the last vote wins; at most 10 messages per socket per round; frames over 200 bytes are ignored |
| server→client at reveal | `{ "t":"results", "r": <round>, "counts":[a,b,c,d], "players": n }` | sent by the alarm at `round*20+15` s, at most once per round. A late alarm still counts every vote of its round; one that is late by a whole round or more sends only the latest revealed round |
| client→server (T13) | `{"t":"ping"}` | exactly this text, without spaces, or it counts as an ordinary frame. Sent after the hello and then after 30 s without any message, while the page is visible. The results come every 20 s, so a working connection hardly ever pings. Does not count toward the 10 messages |
| server→client (T13) | `{"t":"pong"}` | sent by the runtime (`setWebSocketAutoResponse`) without waking the room. If nothing at all arrives within 10 s after a ping, the client drops the connection and connects again (30 s while the room has not answered a ping on this connection, for a room version without pong) |

## Budget (Workers Free plan)

- Static assets and R2 public reads: free.
- Durable Objects: incoming WebSocket messages are billed 20:1; outgoing messages are free. 100 players × 180 votes per hour ≈ 900 billed requests.
- Pings (T13): one after each connect, and then only after 30 s of silence, so next to nothing while the results come every 20 s. 100 players who vote every round around the clock ≈ 21,600 requests plus 4,320 alarms, of the 100,000 per day; the limit is reached at about 440 such players. Cloudflare says that auto-responses cost no duration, but not clearly that they are free as requests, so count them as ordinary incoming messages (checked 2026-12-14).
- Rows written: each round writes the alarm and the due round, 8,640 per day of the 100,000 free.
- Duration: one room awake 24/7 ≈ 10,800 GB-s/day, under the 13,000 GB-s/day free limit. **Stop scheduling alarms when no sockets are connected.** A second game room (WoW) would need the $5/month Workers Paid plan.

---

## Tickets

Questions batch T42–T57 (hideout, crafts, barters, trader levels, "Name this item", weights page): see `docs/plan-hideout-barters.md`.

Order: T0 can run in parallel with everything else. Then T1 → T2 → T3 → T4, and T5 → T6 → T7, and finally T8. T5 and T6 can start once T3 can produce local sample files.

### T0 — Cloudflare & GitHub setup (coordinator does it, with a few [Gil] steps)

Only secrets, accounts and logins need Gil. The coordinator does everything else and tells Gil exactly what to click when his step comes up.

1. **[Gil]** Create a free Cloudflare account and add the site `10000hours.meme` (the dashboard asks for this at signup).
2. **[Gil]** Change the domain's nameservers at the registrar to the two that Cloudflare shows. The coordinator reminds Gil of the exact values if he asks.
3. **[Gil]** Approve `npx wrangler login` in the browser when the coordinator runs it. The same goes for `gh auth login` if `gh` isn't logged in yet.
4. Coordinator: run `wrangler r2 bucket create tenk-data`. Then connect the custom domain `data.10000hours.meme` (`wrangler r2 bucket domain add`) and set CORS to allow GET from `https://10000hours.meme` and `http://localhost:8787` (`wrangler r2 bucket cors set`). If a wrangler subcommand isn't available, give Gil the one-line dashboard step instead.
5. Coordinator: `gh secret set CLOUDFLARE_ACCOUNT_ID --body <id>`. The account ID is not secret; get it from `wrangler whoami`.
6. **[Gil]** In the Cloudflare dashboard, create an R2 API token (Object Read & Write on `tenk-data`) and an API token from the "Edit Cloudflare Workers" template. Then run these in Rider's terminal, pasting each value when asked: `gh secret set CLOUDFLARE_API_TOKEN`, `gh secret set R2_ACCESS_KEY_ID`, `gh secret set R2_SECRET_ACCESS_KEY`. Secret values never go through the agent or the chat.
7. Coordinator: check `gh secret list` shows all four.

T0 is only needed before T4's live run and before T7. Start the code tickets first, and do T0 when the coordinator reaches T4.

### T1 — Restructure into a generator console app + rename (model: Haiku → Sonnet if it struggles)

- Move the code to `/src/TenThousandHours.Generator`. Use SDK `Microsoft.NET.Sdk` (not Web). Root namespace `TenThousandHours`. Remove every `5000Hours` / `_5000Hours` reference, including the DB file name (`App_Data/10000Hours.db`) and the User-Agent (`10000Hours/1.0 (+https://10000hours.meme)`).
- Delete everything Blazor: `Components/`, `wwwroot/`, `SyncClockService`, `Properties/launchSettings.json`, `appsettings.Development.json`, the `/catalog-images` endpoint.
- Turn `DailyWikiSyncService` into a plain `CatalogSyncJob` (no BackgroundService).
- CLI commands, each exiting with a non-zero code on failure:
  - `import`: full import (the current `--import-tarkov-wiki`)
  - `sync`: change monitor → pending pages → discover new → prices; if the DB is empty, run `import` instead
  - `prices`: price sync only
- Keep the EF migrations working: renaming their namespace is fine; do not change migration IDs.
- Create an empty xUnit project in `/tests/TenThousandHours.Tests` and add both projects to a `.sln`.
- **Done when:** `dotnet build` passes, `dotnet run -- sync` works on an empty DB, and nothing references Blazor or 5000Hours.

### T2 — Generator correctness fixes (model: Sonnet)

Bugs found in the code review:

1. **Item names are mangled.** `GetQuestionItemDisplayName` drops every word containing a digit and keeps 3 words, so "5.56x45mm M855A1" becomes "this item" and "Glock 17 9x19 pistol" becomes "Glock pistol". Fix: use the wiki's short name if the infobox has one; otherwise use the full name and remove only the exact answer value. Never output "this item" while an image or a name is available.
2. **Price answers can be guessed.** The correct price is never the lowest or the highest option (the offset profiles are always mixed). Fix: pick the correct answer's rank (0–3) uniformly from the seeded RNG, then build distractors around it. Add a test over 1,000 seeds asserting that each rank appears 15–35% of the time.
3. **Re-import wipes trader prices.** `ImportPagesAsync` deletes all `ItemStats` of re-imported items, including the `trader:` price rows. Fix: delete only rows with `ContextKey == ""`, and put the delete and the insert in one transaction.
4. **Image downloads can abort the whole import.** Per image, catch everything except cancellation, log it, and continue.
5. **Removed wiki items stay in the quiz.** Add `IsActive` to `CatalogItem` (with a migration). `sync`/`import` mark items no longer found in any category as inactive, and the generator ignores them.
6. Tests: parser numbers and units, the name display (the cases above), price rank distribution, and determinism (same seed and catalog → identical question).

- **Done when:** all tests pass and a sample of 50 generated questions (print them with a debug command) reads correctly.

### T3 — `export` command (model: Sonnet)

- `export --out <dir> [--from <utc hour>] [--until <utc hour>] [--manifest <path or url>]`
  - `from` defaults to the manifest's `coveredUntilUtc`, or to the next full UTC hour if there is no manifest. `until` defaults to `now + 24h`, floored to the hour. If `from >= until`, write nothing and exit 0.
  - Writes `rounds/escape-from-tarkov/{yyyyMMddHH}.json` per the contract, copies images used by the new hours to `images/{pageId}.{ext}`, and writes the updated `manifest.json`.
  - Uses the existing `QuizQuestionGenerator` per round. The output must be byte-identical when run twice on the same catalog.
- Tests: an hour file has 180 rounds with consecutive numbers; the first round is `hourStartUnix/20`; schema round-trip; a `from`/`until` clamp case.
- **Done when:** `dotnet run -- export --out ./out` produces valid files that a local static server can serve.

### T4 — Rounds pipeline: GitHub Action (model: Sonnet)

`.github/workflows/rounds.yml`:

- Triggers: `schedule: cron "17 5,17 * * *"` (twice a day, off the hour) and `workflow_dispatch`. Set `concurrency` so only one run is active at a time.
- Steps:
  1. Restore `App_Data/` (SQLite DB + images) with `actions/cache` (key `catalog-${{ github.run_id }}`, restore-keys `catalog-`).
  2. Run `sync`.
  3. Download the current manifest from `https://data.10000hours.meme/manifest.json` (a 404 is fine on the first run).
  4. Run `export --out out --manifest manifest.json`.
  5. Upload to R2 through its S3 endpoint (`https://<account>.r2.cloudflarestorage.com`) with the aws CLI or rclone: first new or changed images (`max-age=86400`), then the new hour files with immutable Cache-Control (use `--size-only`/no-overwrite so existing hours are never replaced), and **last** `manifest.json` (`max-age=60`).
  6. Save the cache.
- If the aws CLI rejects uploads with checksum errors, set `AWS_REQUEST_CHECKSUM_CALCULATION=WHEN_REQUIRED` and `AWS_RESPONSE_CHECKSUM_VALIDATION=WHEN_REQUIRED`.
- A failed run must fail the workflow (red), so GitHub emails Gil.
- **Done when:** a dispatch (`gh workflow run rounds.yml`, run by the coordinator) publishes files that load at `https://data.10000hours.meme/rounds/...`, and a second dispatch right after uploads nothing new except the manifest.

### T5 — Worker + GameRoom Durable Object (model: Opus)

In `/web`, in TypeScript, with wrangler:

- `wrangler.jsonc`: `assets.directory = "./public"`, a Durable Object binding `GAME_ROOM` → class `GameRoom`, and a migration using **`new_sqlite_classes`** (required on the Free plan). Route the custom domain `10000hours.meme`.
- `worker.ts`: `GET /ws/:game` with an `Upgrade: websocket` header → `env.GAME_ROOM.idFromName(game)` → forward. Check the `Origin` header against an allowlist. Allowed games: `escape-from-tarkov` only. Everything else goes to the static assets.
- `game-room.ts`: use the **Hibernation API**: `this.ctx.acceptWebSocket(server)`, `webSocketMessage`, `webSocketClose`, `webSocketError`.
  - Store votes in the socket attachment (`ws.serializeAttachment({ r, c, n })`). Nothing goes to storage. At reveal, count over `this.ctx.getWebSockets()`. This survives hibernation.
  - Alarm: when a socket connects and no alarm is set, schedule one for the next reveal (`round*20+15` s). In `alarm()`, broadcast `results` for that round, then schedule the next reveal only if any sockets remain.
  - Validate every message as in the protocol table and silently ignore anything invalid.
- Tests: vitest with `@cloudflare/vitest-pool-workers`, covering: vote accepted or rejected by phase and round, last vote wins, vote changes move counts, the rate limit, results counts, no alarm when empty.
- **Done when:** `npx wrangler dev` runs and the tests pass.

### T6 — Static client (model: Sonnet)

Vanilla JS (ES modules, no framework, no build step) in `/web/public`:

- `index.html`: game picker. Tarkov is active; WoW is shown as "Coming soon" (not a link).
- `game.html` + `app.js`:
  - **Clock:** `serverOffset` comes from the `hello` message; until then, use the `Date` header of the manifest fetch. All phase math uses `Date.now() + serverOffset`.
  - Load the current hour file. Prefetch the next one at minute 55. If a file returns 404, show "New questions are on their way" and retry every 60 s.
  - Question phase: show the question, image and 4 answers. Clicking sends a `vote` (the choice can change until second 15). The timer runs locally with `requestAnimationFrame` or a 250 ms interval.
  - Reveal: highlight the correct answer and show `detail`. If `results` for this round arrive, show percentages and "N players". If they haven't arrived 2 s into the reveal, show the reveal without percentages.
  - Socket: reconnect with backoff (1, 2, 5, 10, 30 s) and on `visibilitychange` back to visible. Show a small status dot.
  - Local streak and score in `localStorage` (wrapped in try/catch).
- Port the look from the old `Game.razor.css` / `Home.razor.css` (in git history).
- Footer: data from the Escape from Tarkov Wiki (CC BY-SA) and Tarkov.dev; "Not affiliated with Battlestate Games."
- **Done when:** with `wrangler dev` and a local `export` output served as the data origin (make the data base URL configurable via a `<meta>` tag), two browser tabs see the same question, the same countdown, and shared percentages.

### T7 — Web deploy workflow (model: Haiku)

- `.github/workflows/web.yml`: on push to `main` touching `web/**`, run the tests, then `cloudflare/wrangler-action` with `deploy`.
- **Done when:** a push deploys and `https://10000hours.meme` serves the game.

### T8 — End-to-end check & README (model: Sonnet)

- README: what the project is, the architecture diagram (text), local dev steps, how to trigger the rounds pipeline, and costs.
- Smoke checklist, run on production. The coordinator checks what curl can check; the **[Gil]** items need a real browser and phone: the page loads; the round matches in two browsers on two devices; votes appear in percentages; **[Gil]** locking and unlocking a phone reconnects the socket; the manifest's `coveredUntilUtc` is at least 12 h ahead.
- Once `10000hours.meme` serves from Cloudflare: delete `.github/workflows/azure-deploy.yml`, and **remind Gil to stop/delete the Azure App Service `10000hours` (Sweden Central)** so he stops paying for it.
- Delete leftovers: `docs/catalog-data.md` sections that describe the old Blazor flow (update them instead).

### T9 — (future) Hidden answer key + leaderboard

Not now. When scores arrive: hour files drop `correct`; the pipeline posts the answer keys to the room through an authenticated admin route; the room sends `correct` with `results` and validates scores.

## Follow-up tickets (after the T0–T8 rework)

Order: T10 first. Then the code tickets, one at a time because several edit the same files: T11, T27, T21, T17, T28, T12, T18, T24, T22, T23, T26, T25, T19, T20, T13, T14. Then T16. T15 is done.

- Fixed dependencies: T18 needs T12; T20 needs T19; T22, T24 and T26 need T17 and T21; T23 needs T21; T25 needs T17, T18 and T21; T19, T20 and T21 need T27; T28 needs T17, T21 and T27.
- T11 comes first because it stops a broken generator from publishing hours that can never be replaced, and T21–T26 change the generator a lot. T27 is next: it is small, players see it at once, and the later question tickets build on its wording. Then T21, because it fixes the biggest complaint (65% money questions).
- T17–T20 come from Gil's first test of the live site, T21–T26 from the second, T27 and T28 from the third (all 2026-12-14).
- Steps for Gil: check the tiers in T25, and create the token in T20. The weights in T21 are decided.
- **This run (decided by Gil, 2026-12-14):** nothing is pushed or deployed until every code ticket is merged locally and the full review is done. The coordinator does the checks that say "shows Gil" (T17, T21, T23, T25, T26, T28) and gives Gil one review page at the end. T25 ships with the proposed tiers; Gil corrects them afterwards. T10 and the live checks of T11, T14, T16 and T20 happen after the final deploy.

The "Key rules" above still apply, including: a published hour file is never replaced.

### T10 — Production acceptance (coordinator + [Gil])

1. Coordinator: the first scheduled "Rounds" run (05:17 or 17:17 UTC) is green and `coveredUntilUtc` is at least 12 h ahead.
2. **[Gil]** `https://10000hours.meme` loads and the Tarkov button opens the game.
3. **[Gil]** Two devices show the same question and countdown; after voting on both, the reveal shows percentages and "2 players".
4. **[Gil]** Lock and unlock a phone: the status dot turns green again.
5. Coordinator, in a browser (not checked during T6): the change from one UTC hour to the next, the prefetch at minute 55, returning to a hidden tab, and the reveal without percentages when no `results` arrive.

- **Done when:** every item passes. A failure gets its own ticket.

### T11 — Publishing safety (model: Sonnet)

1. **Images before hours.** `rounds.yml` uploads hour files first, so a failed image upload can leave a published hour with missing images. New order: images, then hour files, then the manifest.
2. **Never publish an empty catalog.** A sync that succeeds with an empty or broken catalog would publish permanent hours full of `"question": null`. `export` must exit non-zero and write nothing if more than 10% of the rounds of any hour have no question.
3. **No backfill after an outage.** If `coveredUntilUtc` is in the past, `export` starts at the current hour (which players need), not at `coveredUntilUtc`.
4. Update the upload order and the "Batches" rule in this file.

- **Done when:** tests cover 2 and 3, and a dispatched run is green without replacing any published hour.

### T12 — Wiki sync retries the same pages every run (model: Sonnet)

The second production run found 54 "new" pages and imported none. Pages that `ImportPagesAsync` skips (no usable infobox, not a quest page) are not recorded, so discovery likely offers them again each time.

- Confirm the cause, and log why each page is skipped.
- Record skipped pages so they are retried only when the wiki page changes. Keep transient failures retryable.
- Design the record so that T18 can reuse it for pages that are skipped on purpose (keys and maps), with the skip reason stored.
- Remove the unused `WikiSync:DailyRunHourUtc` option.
- **Done when:** tests cover skip, unchanged and changed, and a second `sync` in a row offers none of the skipped pages.

### T13 — Vote socket robustness (model: Opus)

1. **Dead connections look connected.** Add a ping/pong: `setWebSocketAutoResponse` in the room (it does not wake the object); the client pings after 30 s of silence (changed in the review from "every 30 s": the results already prove that the connection works) and reconnects if no answer arrives within 10 s. Check the request cost against "Budget" and add the messages to the protocol table.
2. **Very late alarm.** If the alarm fires after the next round has started, the previous round's results can be skipped and a socket that already sent something in the new round loses its old vote. Keep the previous round's vote until its results are sent.

- **Done when:** vitest covers both, and on `wrangler dev` a client with a silently dropped connection reconnects by itself.

### T14 — Workflow and build housekeeping (model: Haiku)

- Update the actions that GitHub reports as targeting the deprecated Node.js 20 (`actions/checkout`, `cache`, `setup-dotnet`, `setup-node`) to current major versions.
- Approve the `esbuild` and `workerd` install scripts in `web/package.json`, so npm 11 and later stop warning.
- Keep the schedule alive: GitHub disables it after 60 days without repository activity. Add a step to `rounds.yml` that re-enables the workflow (`gh workflow enable`, with `actions: write`), and update the README.
- Add `.idea/` to `.gitignore`.
- **Done when:** both workflows run green with no deprecation annotation. The push touches `web/`, so it deploys the site: tell Gil first.

### T15 — Check and stop Azure (coordinator + [Gil], after T10)

**Closed 2026-12-14:** Gil stopped Azure completely. The steps below are kept for reference.

The Azure CLI is not installed: use the Azure portal ([Gil] signs in; the coordinator can drive the browser).

1. **Check, change nothing:** list the resource group of App Service `10000hours` (Sweden Central): the App Service plan and its pricing tier, any other app on that plan, databases, storage, and the cost of the last 30 days.
2. **Check whether anything is worth keeping:** app settings, connection strings, and files on the app (for example `App_Data`). The catalog itself is rebuilt by the pipeline.
3. Report what exists, what costs money and what is safe to remove.
4. **[Gil] decides.** Then stop the app. Stopping does **not** stop billing for a paid plan.
5. After Gil confirms again, delete the app, and the plan if nothing else uses it. Deletion is permanent.

- **Done when:** the Azure cost analysis shows nothing still being billed for this project.

### T16 — Remove Azure leftovers (coordinator, after T15)

Confirm each deletion with Gil. It cannot be undone, and it ends the quick way back to Azure.

- Cloudflare DNS: the `asuid` TXT record. Keep `www` (it redirects to the site) and `data`.
- GitHub secrets: `AZURE_CLIENT_ID`, `AZURE_TENANT_ID`, `AZURE_SUBSCRIPTION_ID`.
- **[Gil]** The Azure app registration (OIDC) used by the old deploy, and its role assignment.
- Local merged `rework/*` branches. Leave `Luna-Review` alone unless Gil says otherwise.
- **Done when:** none of the above remains, the site still loads and a "Rounds" run is still green.

### T17 — Use the in-game icon for every item (model: Sonnet)

**Problem.** `WikiCatalogApiClient` asks the wiki for `pageimages`, which is Fandom's automatic guess. A survey of all 4,763 items (2026-12-14) found that it is never the icon: 4,033 items get the 3D render, 580 get an unrelated picture from the article, and 150 get nothing. Examples: reticle pictures for scopes, `Glock-17_customs.png`, `MP-133_customs.png`, `Drive-in-PC.png` for the Secure Flash drive.

**Image source, first match wins:**

1. **Tarkov.dev `gridImageLink`** from `regular/items`, which `sync` already downloads for prices. This is the inventory tile from the game: coloured background and short name. Match on `GameItemId`, then on the page title in `wikiLink` (some wiki `node` IDs are outdated). Covers 4,361 items. Put this matching in one shared class and use it for the prices too: T22, T24 and T25 reuse it.
   - **Weapons:** use the tile of `properties.defaultPreset` when there is one. The weapon's own tile shows it without its default parts.
2. **The wiki infobox `icon` field.** Weapons have no such field. Their icon is a nameless parameter: `|Glock17 icon.png     (Icon is hidden on purpose, placed here for accessibility)`. Covers 256 of the remaining 402 items.
3. **The wiki infobox `image` field** (the 3D render), for the last 146.
4. Otherwise no image. Never use `pageimages` again.

Resolve wiki file names to URLs with `prop=imageinfo`, in batches.

**Also needed:**

- **Refresh the existing catalog.** `sync` only re-imports changed wiki pages, so the images already stored would stay wrong. Compare each item's wanted source URL with `ImageSourceUrl` on every sync and download when it differs or the file is missing. The wikitext is not stored, so decide how items without a Tarkov.dev tile get their `icon`/`image` names the first time (for example, new columns filled by re-reading those pages once).
- If a download fails, keep the old file and URL so the next sync tries again.
- **Display.** Tiles are small (64 px per inventory cell). In `app.css`, keep the proportions and do not enlarge a tile beyond twice its size.
- **Decided by Gil (2026-12-14): use the inventory tile.** Tarkov.dev also has the same drawing in high resolution, without the background and short name: `image512pxLink` (`https://assets.tarkov.dev/{id}-512.webp`, about 20–110 KB) and `image8xLink` (`-8x.webp`, up to about 640 KB). Do not use them now, but leave a code comment where the tile URL is chosen, and a line in `docs/catalog-data.md`, so switching later is easy.
- Update the image paragraphs in `docs/catalog-data.md`.

- **Done when:** tests cover each source, the weapon preset, the hidden weapon icon and the refresh of an unchanged page; and the coordinator shows Gil a contact sheet with every item below plus 50 random items. Reported by Gil: MP-133 12ga pump-action shotgun, Glock 17 9x19 pistol, the five AKS-74 rifles, Secure Flash drive, Bronze lion figurine, Military COFDM Wireless Signal Transmitter, 9x18mm PM SP7 gzh (had no image), and at least 10 scopes and sights.

### T18 — Remove keys and maps from the catalog (model: Sonnet, after T12)

No question may be about a key or a map, or offer one as an answer.

- **Keys:** pages using `Infobox key` (246, keycards included), plus item pages whose name contains the word "key" or "keycard", singular or plural. The second rule catches 10 more: Car keys, Black Division encryption keys, Missam forklift key, Ariadne symbol key, Case key, Tarkov City souvenir key, TerraGroup Labs master keycard, Key to the closed premises of the Health Resort, and the two "Jacket (… key)" containers.
  - **Keep** these, which are not keys: Key tool, Key case, Keycard holder case, RFID keycard encryption device.
- **Maps:** item pages whose name contains the word "map" or "maps" (20, such as Factory plan map, Minefield map (Woods), Map piece, Topographic survey maps and Rogue intel maps).
- Put the rule in one place, with the exceptions as a short list.
- The importer skips these pages through T12's skip record. Items already in the catalog become inactive, and `SyncActiveFlagsAsync` must not reactivate them just because the wiki still lists them.
- Published hours are never replaced, so keys and maps can still appear for up to 24 h after the first run with this change. Tell Gil.
- **Done when:** tests cover both rules, the exceptions and two `sync` runs in a row; and an export of 24 hours contains no excluded item in any question or answer.

### T19 — Game screen: question ID, wrong answer, countdown label (model: Haiku)

1. **Question ID.** Show `#<round>` in small muted text on the question card. The round number already identifies one question for good, because published hours never change, so the hour files need no new field. Clicking it copies it. Say in "Data contracts" that the round number is the question ID.
2. **Look up an ID.** New generator command `question <id>`: downloads the hour file that contains the round and prints the question, the item name, the answers, the correct one, the image URLs and the UTC time. Document it in the README.
3. **Remove "Choose before time runs out".** Show only the number during the question. Keep "Next question in" during the reveal, and reserve its space so nothing moves.
4. **Wrong answer turns red.** At the reveal, if the player's choice is wrong, it changes from blue to red with a ✗ (so it does not depend on colour alone). The correct answer stays green with its ✓. Choosing nothing turns nothing red.

- **Done when:** checked on `wrangler dev` with a right answer, a wrong answer and no answer, on desktop and phone widths, with no layout movement between phases.

### T20 — "Report issue" form that creates a GitHub issue (model: Sonnet, after T19)

Same approach as Yeetle's Report form: see `feedback()` in `../../Yeetle/server/worker.js`. The Worker creates the issue, so players need no GitHub account and the token never reaches the browser.

**Client**

- A "Report issue" button on the game page and a link in the home page footer. It opens a `<dialog>`; the game keeps running behind it.
- Fields: kind (Problem with a question / Bug / Idea / Other), title, description. Say clearly that **the report becomes a public issue on GitHub**.
- **Keep the question the player saw.** A round lasts 20 seconds, so store the round when the dialog opens. Let the player pick that question, the one before it, or none. Show its ID, item name and text.
- Pressing Send reacts at once ("Sending…"), then shows a link to the issue. On failure, keep the text and offer a link to GitHub's own form, already filled in.

**Worker**: `POST /report` (add the path to `run_worker_first`)

- Check the `Origin` with the existing allowlist, the body size and the field lengths. Accept only known kinds.
- Create the issue in `Zilounay/10000Hours` with a matching label (`bug`, `enhancement`, and two new ones: `question-problem`, `feedback`). Add the question ID, its text, the item name and the hour file link. The Worker reads the question from the published hour file; it does not trust the client's copy.
- Neutralise `@name` mentions as Yeetle does, so reports notify nobody.
- **Abuse limits:** 40 reports a day in total and 3 per 10 minutes per visitor. Yeetle counts in D1; here use a small separate Durable Object, not `GameRoom`. Do not store IP addresses in the clear. Add a hidden trap field for bots. Turnstile only if spam shows up.

**GitHub**

- Issue forms in `.github/ISSUE_TEMPLATE/` with the same kinds and fields. The fallback link fills them in.
- **[Gil]** Create a fine-grained token: only the `10000Hours` repository, only **Issues: Read and write**. Then run `npx wrangler secret put GITHUB_TOKEN` in `/web` and paste it there, never in the chat. It expires after at most a year: note the date in the README.

- **Done when:** vitest covers validation, both limits, mentions and a GitHub failure (with GitHub faked); one real report from production creates a correct issue, which is then closed; and the fallback link opens a filled-in form. Add `POST /report` to "Data contracts".

## Question rework (T21–T28)

From Gil's second round of feedback (2026-12-14). Measured on the 4,320 questions published for that day:

| | Share |
|---|---|
| Money | 64.7% (a trader sells 42.7%, a trader buys 22.0%) |
| Quests | 0% (938 quests are imported, but no question uses them) |
| Ammo damage and penetration | 0.9% |
| Ergonomics and recoil of grips, stocks and muzzle devices | 1.7% |
| Slots | 0.4% |

**Cause:** there is no balance rule. The generator picks one (category, stat, context) group at random, and every trader × loyalty level × currency is its own group, so prices win by number.

Since T21 each category has its own class in `Questions/Sources`, listed in `QuestionSources.All`; `docs/catalog-data.md` describes the structure. The tickets still share helper files: run them one at a time. Change its output only for future hours; published hours stay as they are, so Gil sees a change up to 24 h after the first "Rounds" run that includes it.

### T21 — Question categories with weights (model: Opus)

**1. A fixed loop instead of a random pick.** Each category has a weight. One cycle contains each category exactly that many times, then the cycle repeats.

- The weights live in `appsettings.json` (`Questions:Weights`), so changing them needs no code. A weight of 0 turns a category off.
- `slot = round % (sum of weights)`. Everything must still follow from the round number and the catalog alone: no stored state.
- **Spread each category over the cycle**, never in a block. The two money categories count as one family, and so do the two ammo categories. With the weights below, at least 5 other questions fit between two of the same category and at least 2 between two of the same family (checked with a prototype: smooth weighted round-robin, trying several start offsets and keeping the best spread). The spread must also hold where one cycle meets the next.
- The cycle follows the absolute round number and runs on across hours, so its length does not have to divide 180. Hours differ slightly in their mix; every full cycle is exact.
- Refuse to start on an unknown category name, a negative weight or a sum of 0.

**Weights — decided by Gil (2026-12-14).** Sum 34: one cycle lasts 11 min 20 s.

| Key | Questions | Share before | Weight | Share | Per hour (average) |
|---|---|---|---|---|---|
| `ammo` | Damage and penetration | 0.9% | 5 | 14.7% | 26.5 |
| `parts` | Ergonomics and recoil: foregrips, pistol grips, stocks, muzzle devices | 1.7% | 5 | 14.7% | 26.5 |
| `quests` | Quests (T23) | 0% | 3 | 8.8% | 15.9 |
| `armor` | Armor class, durability, ricochet | 3.4% | 3 | 8.8% | 15.9 |
| `trader-buys` | What a trader pays you (T24) | 22.0% | 3 | 8.8% | 15.9 |
| `trader-sells` | What a trader charges you | 42.7% | 3 | 8.8% | 15.9 |
| `slots` | Slots inside backpacks, rigs, armored rigs and cases (T22) | 0.4% | 2 | 5.9% | 10.6 |
| `weapons` | Weapon ergonomics, rate of fire, range | 2.8% with grenades | 2 | 5.9% | 10.6 |
| `caliber` | Caliber of weapons and magazines | 7.5% | 2 | 5.9% | 10.6 |
| `supplies` | Meds, food and grenades (T26) | 1.0% without grenades | 2 | 5.9% | 10.6 |
| `ammo-other` | Velocity, armor damage, bleed chance, fragmentation | 4.8% | 2 | 5.9% | 10.6 |
| `weight` | Item weight | 3.7% | 1 | 2.9% | 5.3 |
| `loot-xp` | Loot XP | 2.6% | 1 | 2.9% | 5.3 |
| `parts-other` | Heat, magazine capacity and load modifier, refresh rate, zeroing… | about 6% | 0 | 0% | 0 |

- Until T22, T23 and T26 are merged, `slots` and `supplies` use the few questions that exist today and `quests` is skipped: leave a category without a question source out of the cycle and log it once.
- If a category cannot make a question for its slot, try the others in a seeded order. Write `null` only when all fail.

**2. The category comes from the item's type, not its name.** The wiki's `type` stat is reliable; the current name patterns drop every pistol grip and mix stocks, magazines and mounts into "gear".

- `parts` covers the types Foregrip (41 items), Pistol grip (112), Stock (245), Chassis (15), Flash hider/muzzle brake (167), Suppressor (84) and Muzzle adapter (57). All other part types go to `parts-other`.
- Compare only items of the same type (a stock with stocks), and group assault rifles, SMGs, pistols and so on separately.
- Which stats a category may ask is an explicit list. It replaces `ExcludedStatKeys`, so an unknown wiki field (`checkaccuracy`, `mods`, `penalties`, all live today) can never become a question.
- **Never ask about the recoil of ammunition**, in any category. Accuracy is banned too (see "Question wording").
- Do not ask the recoil of a part whose value is 0.

**3. Variety inside a category.**

- The same equal rotation applies to the kinds within a category: `ammo` alternates damage and penetration; `parts` alternates ergonomics and recoil, and the four part groups.
- Walk through a seeded shuffle of the pool instead of drawing at random, so an item is not the subject again before the rest of its pool has been used.
- No identical question twice in one hour file. Compare the text together with `itemName`: since T27, "How much does this cost from Mechanic?" is the same text for many items. For a comparison, compare the text and the set of answers.

**4. Wording.** Follow "Question wording" in the Key rules. Name the type, and make recoil unambiguous (its values are negative): "Which foregrip reduces recoil the most?", "Which stock has the highest ergonomics?", "What is the ergonomics of this foregrip?".

- Extend `sample` with `--category <key>`, and add a `stats` command that prints the count per category for an exported folder.
- Update the "Questions" section of `docs/catalog-data.md`.
- **Done when:** tests cover the exact count per cycle, the spread (also across the cycle boundary and between families), the fallback, invalid weights, determinism, every part type, and no ammo recoil over 24 hours; and the coordinator shows Gil the `stats` output of a 24-hour export and 10 samples per category.

### T22 — Slot questions (model: Sonnet, after T17 and T21)

"How many slots does this backpack have?" and "Which backpack has the most slots?". This means the space **inside** the item, not the cells it takes in the stash.

- **Why it hardly happens today:** the parser only reads "20 Slots" (rigs). Backpacks and secure containers say `4x5 grid (20 slots)`, and cases only mention it in their effect text.
- **Source:** `properties.capacity` in Tarkov.dev's `regular/items`, which `sync` already downloads. It covers 47 backpacks, 102 rigs and 43 containers of the catalog. Store it as a stat `capacity_slots`, with T17's item matching. If the feed has no value, parse the wiki text.
- Groups, never mixed in one comparison: backpacks, chest rigs, armored chest rigs, cases and secure containers.
- Wrong answers for "How many slots" are capacities that exist in the same group, close to the right one.
- Colour variants are one item here (Camelbak Tri-Zip in Foliage and MultiCam): never two in one question.
- When the name or the picture shows the answer, skip the item.
- **Done when:** tests cover the three wiki formats, the feed value winning over the wiki, the groups and the variants; and the coordinator checks 20 samples against the wiki.

### T23 — Quest questions (model: Sonnet, after T21)

- **Source:** Tarkov.dev's `regular/tasks` and `regular/tasks_en`, synced like the prices. It holds the 506 quests that are in the game now. The wiki list has 938, with 441 that are not in the feed (old events, Arena and renamed quests), so never ask about a quest that is only on the wiki.
- **Leave out Ref's quests** (Arena) and quests whose text has no English translation.
- Kinds, rotated equally:

| Question | Answers |
|---|---|
| Which trader gives the quest "X"? | 4 traders |
| Which quest asks you to "objective"? | 4 quests, of the same trader when possible |
| What do you have to do in "X"? | 4 objectives |
| On which map is "X"? | 4 maps (258 quests have one) |
| Which quest do you unlock by finishing "X"? | 4 quests of the same trader |
| Which of these is a reward for "X"? | 4 items, with images |

- **Do not give the answer away:** skip the pair when the question contains the answer (a trader, map or quest name inside the objective). Skip optional objectives, and "Hand over the found item" and others too vague to identify a quest: an objective must belong to one quest only.
- **Only one right answer.** When a quest is available from two traders, has several maps or opens several quests, the other right ones may not appear as wrong answers.
- Keep objectives to about 90 characters and check the longest on a phone width.
- T18 bans questions about key and map *items*. An objective that mentions a key is fine; a key as a reward answer is not.
- A failed quest download keeps the stored quests, as with prices.
- **Done when:** tests cover each kind, the leak rule, the single right answer, a wiki-only quest and Ref; and the coordinator shows Gil 30 samples.

### T24 — Ask about the trader who pays the most (model: Sonnet, after T17 and T21)

Applies to `trader-buys` only: "What's the most expensive item to sell to X?", "What's the cheapest item to sell to X?" and "How much can you sell this to X for?".

- **Trader choice:** for each item, the trader with the highest offer in roubles. A question uses four items that share the same best trader and are of the same type. That trader is the one in the question.
- **Never Ref, Fence, Prapor or Skier.** Remove them before looking for the highest offer. They are 46% of these questions today.
- **Dollar rate: the game's own value, 123 ₽**, which is `priceRUB` in the feed. Store it next to the price; do not hard-code the rate.
  - Do not use 168 ₽, what Peacekeeper charges to buy a dollar. With that rate Peacekeeper becomes the "best" buyer of 2,041 gun parts and Mechanic of only 117. With 123 the result matches the game: Mechanic for gun parts, Jaeger, Ragman and Therapist for the rest.
  - Consequence: Peacekeeper is the best buyer of only 6 items, so he practically disappears from this category. He stays in `trader-sells`.
- A question still shows the price in the currency the trader pays.
- Rotate the traders equally, or Mechanic (2,061 items) would take over.
- `trader-sells` keeps all its traders: their stock is what makes it interesting. Rotate the traders there too. The question no longer shows the loyalty level (T27), so put all levels of a trader in one pool.
- **Done when:** tests cover the conversion, the four excluded traders, the shared best trader and a tie; and an export of 24 hours contains no `trader-buys` question with an excluded trader or with a better offer elsewhere.

### T25 — Prefer well-known items (model: Opus + [Gil], after T17, T18, T21)

Four unknown items in one question are boring. One next to known items is fine.

**1. Types that are never used** as subject or answer: quest items, notes, audio tapes, posters, weapon camouflage, armbands, vanity helmet mods, extraction intel, BattlePass documents and all loot containers (about 600 items). Put the list next to T18's rule.

**2. A popularity score per item**, from data in the feeds (`regular/items`, `tasks`, `barters`, `crafts`, `hideout`):

- number of flea market offers (`lastOfferCount`);
- number of quests, barters, crafts and hideout levels that use it;
- number of weapon presets that contain it;
- whether a trader sells it.

A prototype ranks well within a type: M4A1, M855A1, M80, RK-1 and Graphics card at the top; `.50 BMG M903 SLAP` and `SR-3M polymer foregrip` at the bottom. Two things it taught:

- **One score across all types is too lenient.** It calls "FAL original handguard" known, and finds only 5% of today's comparisons without a known item. Rank within the type, and make a type count too (a rifle is better known than a gas block).
- Match items as in T17 (game ID, then page title). Otherwise HK 416A5, SCAR-L and AUG A3 score 0.

Split the items into **known**, **familiar** and **obscure**. Store the tier in the catalog. Smooth it or add a margin, so an item does not change tier at every sync because of its offer count.

**3. Rules**

- Four items as answers: at least 2 known, at most 1 obscure.
- One item as the subject: known or familiar; obscure in about 1 of 15 questions.
- If a pool cannot satisfy this, relax it step by step instead of making no question.
- Never two colour variants of the same item in one question (reuse T22's rule).

**4. [Gil] calibrates.** `popularity-overrides.json` in the repo forces a tier for an item or a name pattern, and always wins. The coordinator gives Gil a page with about 120 items (image, name, proposed tier), mostly near the borders; Gil corrects the tiers. Corrections go into the file, and a pattern in them goes into the score.

- **Done when:** tests cover the score, the rules, the relaxing and the overrides; Gil has checked the page; and an export of 24 hours has no question with 4 obscure items and prints the share with at least 2 known ones.

### T26 — Meds, food and grenade questions (model: Sonnet, after T17 and T21)

Fills the `supplies` category. Today it only asks about use time, uses and fuze time.

**Source:** `properties` in Tarkov.dev's `regular/items`, with T17's item matching. Store each value as a stat during the price sync.

| Items | What to ask |
|---|---|
| Medkits (6) | Total HP ("durability"), most HP healed per use, use time, HP cost to stop a light or heavy bleed, "Which medkit can stop a heavy bleed?" |
| Bandages, splints, tourniquets (8), surgical kits (2) | Number of uses, use time, what it treats, limb health left after surgery |
| Painkillers (5) | Painkiller duration, number of uses, energy and hydration cost |
| Stimulants (22) | "Which injector gives this effect?" and "What does this injector do?", from `stimEffects`. Skip injectors with no effects |
| Food and drink (46) | Energy, hydration, "Which drink gives the most hydration?" |
| Grenades (13) | Fuse time, fragments, explosion radius, contusion radius |

- Rotate the six groups equally, then the kinds within a group. Compare only items of the same group; a medkit's HP is never compared with a bandage's uses.
- Small groups have few distinct values. For a value question, take the wrong answers from the same group first, then plausible steps. Ask "highest" or "lowest" only when four items have different values. A question such as "Which can stop a heavy bleed?" needs exactly one right item among the four.
- Energy and hydration can be negative. Word them clearly ("How much hydration does this cost you?").
- Leave out values of 0 that mean "not applicable", such as the fragments of a smoke grenade.
- The implementer may add other good questions from the same data; list them in the report with two samples each.
- **Done when:** tests cover each group, negative values, zero values and the single right answer; and the coordinator shows Gil 5 samples per group.

### T27 — Question wording and item name above the picture (model: Sonnet, after T11)

From Gil's third round of feedback (2026-12-14). The rules are in "Question wording" under "Key rules"; this ticket applies them to the questions that exist today. Counts are from the 4,320 questions published for that day.

**Generator**

1. **Item name out of the question.** Add `itemName` to the generated question and to the hour file ("Data contracts"), and fill it for every question about one item: prices (1,296), caliber (322) and stats.

   | Today | New |
   |---|---|
   | How much does WI-FI Camera cost from Mechanic (level 1)? | How much does this cost from Mechanic? |
   | How much can you sell 7.62x51mm BCP FMJ to Mechanic for? | How much can you sell this to Mechanic for? |
   | What caliber is HK UMP submachine gun? | What caliber is this? |
   | What is the weight of Grizzly medical kit? | What is the weight of this item? |

   - An item without a picture works the same way: the name stands alone above the question.
   - T21 replaces "this item" with the type ("this foregrip").
2. **Remove "(level X)"** from all trader questions (1,845). Without the level, an item that one trader sells at two different prices has two right answers: leave it out of that trader's questions. Today this is one item (page 13734, Therapist: 94,520 ₽ at level 2 and 208,500 ₽ at level 3). The same price at two levels is fine.
3. **New texts for the trader comparisons** (1,499), as in the wording table. They replace "charge the most/least for" and "pay the most/least for".
4. **No accuracy questions** (66): exclude `accuracy` and `checkaccuracy`. The stats stay in storage.
5. **"heavy bleed chance" and "light bleed chance"** (45) for `h_bleed_chance` and `l_bleed_chance`, in the question and in the reveal detail.
6. `sample` prints the item name.

**Client** (`web/public`)

- Show `itemName` as a heading above the picture in the question card, smaller than the question text. The answers keep their name below the picture.
- Hours without the field show no heading and no empty space.
- Set the name together with the question, so the old name never stands next to a new picture. Check the longest names at phone width.

**Order of release:** the client must be live before the first hour with `itemName` starts, or players see "How much does this cost from Mechanic?" without a name. New hours start about 12 h after they are published, so one merge is enough, but the coordinator checks that the "Web" deploy is green and reminds Gil that the new texts appear up to 24 h later.

- Update the "Questions" section of `docs/catalog-data.md`.
- **Done when:** tests cover every text in the wording table, no "(level" and no accuracy question over 24 hours, both bleed names, the item with two prices, `itemName` in the hour file (filled and `null`), and that no question with an `itemName` still contains that name; and on `wrangler dev` an old and a new hour file both look right on desktop and phone widths.

### T28 — Caliber questions with similar rounds (model: Sonnet, after T17, T21 and T27)

**Problem.** The wrong answers are random calibers, so many questions answer themselves: a Lebedev PL-15 pistol with 5.45x39mm and 20/70, or an AK-103 with 26x75mm and 30x29mm. The 322 caliber questions published for 2026-12-14 also showed two bugs:

- **64 names give the caliber away:** "SVD 7.62x54R 20-round magazine", "MP-153 12ga 6-shell magazine", "Stechkin APS 9x18PM machine pistol".
- **19 questions have two right answers:** "7.62x51mm NATO" next to "7.62x51mm NATO, 6.8x51mm".

**1. Wrong answers come from the same family.** Families, each in order of bullet size:

| Family | Calibers |
|---|---|
| Pistol and SMG | 4.6x30mm HK, 5.7x28mm FN, 7.62x25mm Tokarev, 9x18mm Makarov, 9x19mm Parabellum, 9x21mm Gyurza, .357 Magnum, .45 ACP, .50 Action Express |
| Assault rifle | 5.45x39mm, 5.56x45mm NATO, 5.8x42mm, .300 Blackout, 7.62x39mm, 9x39mm, .366 TKM |
| Large rifle | 6.8x51mm, 7.62x51mm NATO, .308 Marlin Express, 7.62x54mmR, .338 Lapua Magnum, 9.3x64mm, 12.7x55mm, .50 BMG, 12.7x108mm |
| Shotgun | 20/70, 16/70, 12/70, 23x75mmR |
| Launcher | 26x75mm, 30x29mm, 40x46mm, 40x53mm, 72.5mm |

- Pick the 3 wrong answers from the 5 nearest in the list, so 9x19mm gets 9x18mm, 9x21mm or .45 ACP rather than 4.6x30mm or .50 Action Express. Never fill up from another family.
- The family follows from the caliber, not from the weapon type: a pistol in a rifle caliber gets rifle rounds.
- **Decided by Gil (2026-12-14): keep shotguns, with 16/70.** It is a real shotgun gauge that is not in the game. It is there only as a wrong answer, because the game has just three shotgun calibers.
- Keep the table in one place. A caliber that is not in it (new in the game, or the toy gun's 20x1mm) is never asked or offered; log it once.

**2. One caliber per answer.** Many magazines list two ("5.56x45mm NATO, .300 Blackout"). The answer is the first one; the others the item accepts may not appear as wrong answers.

**3. The name does not show the caliber.** `GetCaliberQuestionItemName` misses the short forms. Give each caliber its aliases (12ga, 20ga, 9x18PM, 9x18PMM, 7.62x54R, .338 LM, .308 ME, .50 AE, 40mm…) and remove them from `itemName`. If one is part of a longer word ("Saiga-308/AK-308"), skip the item. Skip it too when the short name on the picture (T17) shows the caliber.

- Update the "Questions" section of `docs/catalog-data.md`.
- **Done when:** tests cover each family, the nearest-5 rule, a magazine with two calibers and an unknown caliber; a test over every weapon and magazine of a sample catalog finds no alias in `itemName`; an export of 24 hours has no caliber question with answers from two families or with two right answers; and the coordinator shows Gil 20 samples.

## Monetization

### T31 — Side ads on the game page (model: Sonnet)

**Goal.** One large ad on each side of the game on desktop, earning as much as possible without risking the ad account. Network: **Nitro** (nitropay.com, gaming sites). AdSense is not used: it forbids sticky units that the publisher places on both sides, and any automatic refresh.

**Ads stay off in this ticket.** There is no Nitro account yet. While the site ID is empty, no third-party script loads, nothing is requested and no space is visible.

> **Licence (found 2026-12-14).** The wiki's API (`action=query&meta=siteinfo&siprop=rightsinfo`) says **CC BY-NC-SA**: non-commercial. Our footer says CC BY-SA. Most categories use wiki values or item types, and about 410 items use a wiki picture. Decided by Gil, 2026-12-14: he accepts this risk, the content stays as it is and ads may be turned on.

**1. `web/public/ads.js`** (ES module, no dependency), loaded by `game.html`, `index.html` and the privacy page:

- One constant at the top: `NITRO_SITE_ID = ""`. Empty means off.
- When it is set: install Nitro's queue stub and add `https://s.nitropay.com/ads-<id>.js` as an async script with `data-cfasync="false"`. Never proxy or bundle that script. It starts after the first paint and can never delay or break the game: a blocked or failed script leaves the page as it was, without an error in the console from our code.
- Stub (from Nitro's docs): `window.nitroAds=window.nitroAds||{createAd:function(){return new Promise(e=>{window.nitroAds.queue.push(["createAd",arguments,e])})},addUserToken:function(){window.nitroAds.queue.push(["addUserToken",arguments])},queue:[]}`
- Create the two placements only where the rails exist (the game page). Per side: `format: "display"`, `sizes` as below, `refreshTime: 30`, `refreshVisibleOnly: true`, `refreshLimit: 240` (two hours), `report: { enabled: true, icon: true, wording: "Report Ad", position: "top-right" }`, and a `mediaQuery` equal to the CSS breakpoint of that size. Never refresh faster than 30 s, and do not tie the refresh to the rounds. Options: <https://api-docs.nitropay.com/interfaces/options.NitroAdOptions.html>.
- `/game?ads=demo` shows plain labelled boxes of the exact size in the rails, without loading anything from Nitro, so the layout can be checked without an account.

**2. Layout** (`game.html`, `app.css`)

| Window (and at least 640 px high) | Each side |
|---|---|
| below 1425 px wide | nothing |
| from 1425 px | 160x600 |
| from 1705 px | 300x600 (160x600 may fill it too) |

- The rails are fixed, centred vertically, and start **150 px from the game column** (Google's recommended distance beside games; ad exchanges punish accidental clicks). They never cover the game, the footer text or the report dialog, and never cause a horizontal scrollbar.
- The size of a rail is reserved by the CSS, so an ad that loads, refreshes or stays empty moves nothing. An empty rail is invisible. A small "Advertisement" label shows only when there is an ad (or the demo box).
- The rails come after the game in the DOM and are `aside` elements with a label for screen readers.

**3. Privacy page** (`web/public/privacy.html`, served at `/privacy`, linked in every footer). Ad networks require one. Plain English and only true statements; check each against the code: the score in `localStorage`, the random page id and votes, the report form (public GitHub issue, hashed address for 10 minutes), Cloudflare as host, and the ads: if ads are shown, Nitro and its partners may use cookies, and visitors in the EU/UK are asked for consent first. Contact: the GitHub issues link. No name or email address. Put Nitro's "Do Not Sell" element `<span data-ccpa-link="1"></span>` there and in the home page footer.

**4. README**, section "Ads": how it works, the demo address, and the steps to turn ads on: set `NITRO_SITE_ID`; add `web/public/_redirects` with `/ads.txt https://api.nitropay.com/v1/ads-<id>.txt 301`; Nitro's consent box must be on in its panel; after the deploy, check `/ads.txt`. Do not create the redirect now.

- Tests for the logic of `ads.js` (off without an ID, the placements and their options, demo mode loads nothing external).
- **Done when:** `npm test` passes; on `wrangler dev`, `/game` looks the same as before and requests nothing from Nitro, and `/game?ads=demo` is right at 1366, 1440, 1920 and 2560 px wide and at phone width, with no overlap and no horizontal scrollbar.

## Monetization, part 2 — AdSense, content for the review, tip link (T32–T40)

Decided by Gil, 2026-12-15:

- **Nitro declined the site** (its entry point is about 100,000 views a month). **AdSense is the network for now**; apply to Nitro again once traffic gets there. Keep the Nitro code path from T31: switching back must be a one-constant change.
- AdSense publisher ID: `pub-3560915501153590` (public; it is in ads.txt anyway).
- **The coordinator may merge to `main` and deploy** for these tickets, without asking. Merge only when the build and tests are green. After every deploy, check the live site: home, `/game` (a vote shows up at the reveal), `/privacy`, `/ads.txt`. If anything is broken, revert the merge at once, then report.
- Analytics: **Cloudflare Web Analytics, "Automatic Setup"** is already on for 10000hours.meme (Gil). It is cookieless, so it needs no consent.

**AdSense rules that change T31** (Google's policy pages, checked 2026-12-15):
- Sticky ads are allowed only up to 300 px wide, and **only one sticky ad may be visible at a time. Mirrored units on both sides are not allowed.**
- **No automatic refresh** of any ad, for any reason.
- An ad may be labelled only "Advertisements" or "Sponsored Links".
- Never encourage clicks, and never place ads near buttons or controls.

### T32 — AdSense mode in ads.js (model: Sonnet)

- Add the constants `AD_NETWORK` (`"adsense"` | `"nitro"`), `ADSENSE_CLIENT = "ca-pub-3560915501153590"` and `ADSENSE_SLOT = ""`. Ads stay **off** while the constant of the chosen network is empty (`ADSENSE_SLOT` for AdSense), exactly as T31 does for Nitro: no script, no request, no visible space.
- AdSense mode, when `ADSENSE_SLOT` is set: one rail only, on the **right**. The left rail stays empty and invisible. Same breakpoints, the same 150 px from the game column, and the same reserved size (160x600, or 300x600 from 1705 px). Load `https://pagead2.googlesyndication.com/pagead/js/adsbygoogle.js?client=ca-pub-…` once, async and after the first paint, then push one `<ins class="adsbygoogle">` with a fixed size. **No refresh**: one ad per page load. It must not depend on the rounds. Change the label to "Advertisements".
- Demo mode (`?ads=demo`) shows the AdSense layout when `AD_NETWORK` is `"adsense"`.
- Tests: off without a slot; AdSense mode makes one placement and never two; demo loads nothing external; Nitro mode is unchanged.
- **Done when:** `npm test` passes, and on `wrangler dev`, `/game?ads=demo` is right at 1366, 1440, 1920, 2560 px and phone width.

### T33 — ads.txt and site verification (model: Haiku, after T32)

- `web/public/ads.txt`, a static file with the single line: `google.com, pub-3560915501153590, DIRECT, f08c47fec0942fa0`. It must not be a redirect.
- In the `<head>` of every HTML page (including the pages from T34–T35): `<meta name="google-adsense-account" content="ca-pub-3560915501153590">`. This verifies the site **without loading any Google script**.
- Update the README "Ads" section: AdSense is now the network, how to turn it on (`ADSENSE_SLOT`), and how to go back to Nitro.
- **Done when:** after the deploy, `curl -i https://10000hours.meme/ads.txt` returns 200, `text/plain` and the line above, and the meta tag is in the live HTML of every page.

### T34 — Pages with real text: how to play, about, FAQ (model: Sonnet)

The AdSense review rejects pages with almost no text, and `/game` is filled in by JavaScript. Add static pages in `web/public` so the review (and search engines) find original text:

- `/how-to-play`: rounds (20 s: 15 s question, 5 s reveal), everyone gets the same question at the same time, score and streak, the reveal with live percentages, new questions every hour, the question categories (T21) with an example of each, and the report button.
- `/about`: what the site is, who makes it (Gil: a Tarkov player and dev, no surname), where the data comes from (wiki, tarkov.dev, with the licence line from the footer), not affiliated with Battlestate Games, the planned WoW game.
- `/faq`: 8–12 real questions (why a question was wrong or outdated → Report, why percentages vary, when questions change, does it cost anything, ads and privacy, how to suggest an idea).
- The home page gets a short paragraph (2–3 sentences) under the title saying what the game is, and links to these pages. Every footer links How to play · About · FAQ · Privacy.
- Same look as the site (app.css), plain English, only true statements: check each against the code and docs. No "click the ads" or "support us" wording anywhere.
- **Done when:** each page has 300+ words of original text, works without JavaScript and links back home; `npm test` passes.

### T35 — Past questions archive (model: Sonnet, effort high, after T34)

The biggest gain for the review and for search traffic: each past hour becomes a real page.

- The Worker renders `/questions` (the last 7 days of **ended** hours, newest first, grouped by day) and `/questions/{yyyyMMddHH}` (all the rounds of that hour: the time, category, question text, `itemName`, the answers with the right one marked, and the reveal detail). Read the hour files from `DATA_ORIGIN`. Add `/questions*` to `run_worker_first`.
- **Never show an hour that hasn't ended** (the current one or a future one): return 404. It would spoil live rounds.
- Server-rendered HTML only (no client JS needed). Images lazy-load from the data origin with `alt` text. A unique `<title>` and meta description per page. Cache the response (`s-maxage`, at least 1 day for an ended hour). Respect the Workers Free budget (see "Budget"): one R2 fetch per page and no Durable Object calls.
- A "Past questions" link in every footer and on the game page under the game.
- Tests: the 404 for the current or a future hour, the render of a sample hour file, a missing file → 404.
- **Done when:** tests pass; `curl` of an ended hour on `wrangler dev` shows the question text in the raw HTML; the current hour gives 404.

### T36 — SEO basics (model: Haiku, after T35)

- `robots.txt` (allow all, link to the sitemap) and `/sitemap.xml` (static pages plus the archive hours of the last 7 days, generated by the Worker).
- A `<title>`, meta description and canonical link on every page. OpenGraph and Twitter card tags (title, description, `og:image` = an existing site image) on the home, game and how-to-play pages, so a shared link shows a preview.
- **Done when:** the sitemap validates and lists every public page; `npm test` passes.

### T37 — Privacy page and analytics check (model: Haiku, after T32–T36)

- `/privacy`: ads now come from **Google AdSense** and its partners (cookies). Visitors in the EU/UK see Google's consent message first. Link to Google's "How Google uses information from sites that use our services". Keep a short line that Nitro may be used later. Add **Cloudflare Web Analytics** (cookieless, counts visits without identifying anyone) and the **PayPal tip link** (an external PayPal page: nothing is shared before you click). Keep everything else that is true.
- Remove `<span data-ccpa-link="1">` (a Nitro-only element) while the network is AdSense. Put it back in the Nitro switch steps of the README.
- Check that the analytics beacon (`static.cloudflareinsights.com/beacon.min.js`) is in the **live** HTML of each page. If it isn't, report it as a [Gil] step (Gil gets the site token; the snippet then goes in every page).
- **Done when:** every statement on the privacy page matches the code, and the beacon check is reported.

### T38 — Playful tip link (model: Haiku)

Same spirit as Yeetle's README ("buy me a coffee on PayPal"), never "DONATE" or "Support us".

- Link: `https://www.paypal.com/ncp/payment/WZ79TNCZDBWEY` as a **plain link** (`target="_blank" rel="noopener"`). **Do not use PayPal's JS button (the SDK).** It would load PayPal scripts and cookies on every page (consent and speed) and isn't needed.
- Text, in Tarkov flavour: **"Toss the dev a few roubles ☕"** (Gil may swap it for "Buy the dev a Hot Rod ⚡" or "Fund my next 10,000 hours"). In every footer, plus one line at the end of `/about`.
- Never next to the answer buttons or an ad, never a pop-up, never in the game panel.
- **Done when:** the link is in every footer and works on a phone, with no layout shift.

### T39 — Monetization review (model: Opus)

A **read-only** review of everything T32–T38 changed. Use `ticket-opus` with this section as its ticket, but don't let it edit or commit. It reports findings in 15 lines or fewer, ranked by severity with file:line:
- the AdSense rules above (one sticky ad, no refresh, label, distance from controls, no click wording);
- no spoilers in the archive; the Workers Free budget; every statement on the privacy page against the code.

The coordinator fixes high-severity findings (as small tickets on a Sonnet agent) before the release.

### T40 — Release and AdSense review (coordinator + [Gil])

1. Coordinator: merge and deploy, run the live checks above, and record the results in `docs/rework-progress.md`.
2. **[Gil]** AdSense → Sites → add `10000hours.meme` → verify (meta tag) → **Request review**.
3. **[Gil]** AdSense → Privacy & messaging → **European regulations message**: create and publish it (Google's own consent box, free).
4. **[Gil]** AdSense → Ads → By ad unit → **Display ad**, fixed size 300x600 → give the coordinator the `data-ad-slot` number. Coordinator: set `ADSENSE_SLOT`, deploy, check one real ad at 1920 px. *Only after Google approves the site.*
5. **[Gil]** Search Console: add the domain (DNS TXT in Cloudflare) and submit `/sitemap.xml`.
6. **[Gil] Never click your own ads, and don't ask anyone to.** That is the fastest way to lose the account.

### T41 — Todo for 2026-12-16: finish the AdSense launch and the open points (coordinator + [Gil])

**Where things stand (2026-12-15).** T32–T39 are done, merged and live, and step 1 of T40 (release checks) passed: pages, `/ads.txt`, `/privacy`, `/sitemap.xml`, a vote showing at the reveal, 404 for the running hour in the archive. Ads are still off (`ADSENSE_SLOT` is empty). Live now: AdSense mode (one right rail, no refresh), `ads.txt` and the verification meta tag, `/how-to-play`, `/about`, `/faq`, `/questions`, `robots.txt`, the sitemap, the updated privacy page, the tip link.

**Start the session** by asking Gil which of the [Gil] steps are done and for the decisions below. Don't wait on them for the coordinator's part.

**[Gil] steps, in this order:**

1. AdSense → Sites → add `10000hours.meme` → verify (meta tag) → **Request review**.
2. AdSense → Privacy & messaging → create and publish the **European regulations message**.
3. AdSense → Ads → By site → turn **Auto ads and overlay formats off** for `10000hours.meme`. Otherwise the same script adds its own side rails and pop-ups, which breaks the one-sticky-ad rule.
4. After Google approves the site: create a **300x600 display ad unit** and give the coordinator its `data-ad-slot` number.
5. Search Console: add the domain (DNS TXT in Cloudflare) and submit `/sitemap.xml`.
6. Never click your own ads, and don't ask anyone to.

**Coordinator, when the slot number is there:** steps 1–3 must be done first. Set `ADSENSE_SLOT`, merge, deploy, run the live checks, check one real ad at 1920 px.

**Open issues (Gil decides or does):**

- **Analytics:** no live page contains the Cloudflare beacon (checked with curl and headless Chrome from an EU machine), although Automatic Setup is on. Gil checks whether Web Analytics skips EU visitors, or gives the site token (the snippet then goes in every page, the archive template included). Until then the privacy page says "may use"; reword to "uses" once it runs.
- **Licence wording:** the footers, `/about` and the README say the wiki is CC BY-SA, but the wiki says CC BY-NC-SA (non-commercial). Gil accepted the risk for the questions; the archive now republishes much more of the data. Question for Gil: should the footer say NC, or stay as it is?
- **Traffic limit:** `/questions*` and `/sitemap.xml` share the free daily Worker quota with voting and reports, so a scraper could stop votes for the rest of a day. Gil adds the free Cloudflare rate-limiting rule on `/questions*`.
- **Link preview:** `og:image` is the 32 px favicon. A larger site image from Gil would look better (then use the large Twitter card).

**Small findings from the review, not fixed (only if Gil wants them):**

- A resize below the breakpoints hides an ad that already loaded (`display: none` in `app.css`), a grey area under AdSense rules.
- The "Next hour" link of an archive page is fixed when the page is rendered and cached for a day, so the newest hour can lack it for up to a day.
- Nitro mode loads its script on the home and privacy pages too.

**Decisions already made (for information):**

- The archive starts at 2026-12-14 09:00 UTC: older hours show trader levels and accuracy questions, which the wording rules forbid.
- Pushes to `main` bypass GitHub's require-pull-request rule (allowed for Gil's account).
- Git Bash rewrites arguments that start with `/` (use `MSYS_NO_PATHCONV=1`), and test output piped through `grep` hides the exit status: in T35 a failing test reached `main` that way (the deploy workflow blocked it; fixed). Check the exit status before merging or pushing.
- `src/TenThousandHours.Generator/Data/CatalogDbContext.cs` had an uncommitted blank line that is Gil's: leave it alone.

**Also still open from before:** Gil corrects the item tiers (`popularity-overrides.json`) and does the two-device and phone lock checks of T10.

**Done when:** one real ad shows at 1920 px on the live game page (or Google has not approved the site yet, and that is recorded), and each open issue is done or declined by Gil.

## IDEA: "Guess the mods" game (not scheduled)

Another section of the Tarkov game, raised by Gil on 2026-12-16. Two variants to weigh:
1. Show a screenshot of a gun and guess which mods are on it.
2. Show the gun's stats with the interactive modding screen visible, but only part names, no stats; the player has to work out the build.

Open points: where the screenshots/builds come from (default presets from the feed, ItemImageSync preset-tile), how to score a partial match, how it fits next to the 20-second shared rounds.
