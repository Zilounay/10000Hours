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
- **A published hour file is immutable.** Never regenerate or overwrite an hour that is already published. Otherwise players on old and new files see different questions for the same round.
- **Batches.** Each run generates the hours from `coveredUntilUtc` (taken from the manifest, or from the next full hour if there is no manifest) up to `now + 24h`. In steady state that is about 12 new hours per run, published 12 h ahead. A late or failed run therefore never leaves the site without questions.
- **The answer key is in the hour file (v1).** This is acceptable while there are no scores. When a leaderboard is added, the key moves into the Durable Object (future ticket T9).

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
      "question": "What is the penetration of M855A1?",
      "image": "images/1234.png",
      "answers": [
        { "label": "44", "image": null, "detail": null },
        { "label": "…",  "image": "images/987.png", "detail": "Weight: 3.1 kg" }
      ],
      "correct": 2
    }
  ]
}
```

- Every hour file has exactly 180 rounds, ordered. `round` is the absolute round number.
- If no question can be made for a round, write `"question": null`. The client then shows a "no question this round" state.
- Image paths are relative to the data domain root.

**Manifest**: `manifest.json`. Cache-Control: `public, max-age=60`.

```json
{ "version": 1, "games": { "escape-from-tarkov": { "coveredUntilUtc": "2026-12-15T06:00:00Z" } }, "generatedAtUtc": "…" }
```

Upload the manifest **last**, only after every hour file and image has uploaded.

**WebSocket protocol** (JSON text frames; every message has a `t` field so chat can be added later):

| Direction | Message | Rules |
|---|---|---|
| server→client on connect | `{ "t":"hello", "now": <ms epoch>, "players": n }` | client derives its clock offset |
| client→server | `{ "t":"vote", "r": <round>, "c": 0-3 }` | accepted only if `r` is the current round and it is in the question phase; the last vote wins; at most 10 messages per socket per round; frames over 200 bytes are ignored |
| server→client at reveal | `{ "t":"results", "r": <round>, "counts":[a,b,c,d], "players": n }` | sent by the alarm at `round*20+15` s |

## Budget (Workers Free plan)

- Static assets and R2 public reads: free.
- Durable Objects: incoming WebSocket messages are billed 20:1; outgoing messages are free. 100 players × 180 votes per hour ≈ 900 billed requests.
- Duration: one room awake 24/7 ≈ 10,800 GB-s/day, under the 13,000 GB-s/day free limit. **Stop scheduling alarms when no sockets are connected.** A second game room (WoW) would need the $5/month Workers Paid plan.

---

## Tickets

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
  5. Upload to R2 through its S3 endpoint (`https://<account>.r2.cloudflarestorage.com`) with the aws CLI or rclone: first the new hour files with immutable Cache-Control (use `--size-only`/no-overwrite so existing hours are never replaced), then new or changed images (`max-age=86400`), and **last** `manifest.json` (`max-age=60`).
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

Order: T10 first (it gates the Azure shutdown). Then the code tickets, one at a time because several edit the same files: T17, T12, T18, T19, T20, T11, T13, T14. Fixed dependencies: T18 needs T12, and T20 needs T19. Then T15, then T16.
T17–T20 come from Gil's first test of the live site (2026-12-14).
The "Key rules" above still apply, including: a published hour file is never replaced.

### T10 — Production acceptance (coordinator + [Gil])

1. Coordinator: the first scheduled "Rounds" run (05:17 or 17:17 UTC) is green and `coveredUntilUtc` is at least 12 h ahead.
2. **[Gil]** `https://10000hours.meme` loads and the Tarkov button opens the game.
3. **[Gil]** Two devices show the same question and countdown; after voting on both, the reveal shows percentages and "2 players".
4. **[Gil]** Lock and unlock a phone: the status dot turns green again.
5. Coordinator, in a browser (not checked during T6): the change from one UTC hour to the next, the prefetch at minute 55, returning to a hidden tab, and the reveal without percentages when no `results` arrive.

- **Done when:** every item passes. A failure gets its own ticket, and T15 waits until it is fixed.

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

1. **Dead connections look connected.** Add a ping/pong: `setWebSocketAutoResponse` in the room (it does not wake the object); the client pings every 30 s and reconnects if no answer arrives within 10 s. Check the request cost against "Budget" and add the messages to the protocol table.
2. **Very late alarm.** If the alarm fires after the next round has started, the previous round's results can be skipped and a socket that already sent something in the new round loses its old vote. Keep the previous round's vote until its results are sent.

- **Done when:** vitest covers both, and on `wrangler dev` a client with a silently dropped connection reconnects by itself.

### T14 — Workflow and build housekeeping (model: Haiku)

- Update the actions that GitHub reports as targeting the deprecated Node.js 20 (`actions/checkout`, `cache`, `setup-dotnet`, `setup-node`) to current major versions.
- Approve the `esbuild` and `workerd` install scripts in `web/package.json`, so npm 11 and later stop warning.
- Keep the schedule alive: GitHub disables it after 60 days without repository activity. Add a step to `rounds.yml` that re-enables the workflow (`gh workflow enable`, with `actions: write`), and update the README.
- Add `.idea/` to `.gitignore`.
- **Done when:** both workflows run green with no deprecation annotation. The push touches `web/`, so it deploys the site: tell Gil first.

### T15 — Check and stop Azure (coordinator + [Gil], after T10)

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

1. **Tarkov.dev `gridImageLink`** from `regular/items`, which `sync` already downloads for prices. This is the inventory tile from the game: coloured background and short name. Match on `GameItemId`, then on the page title in `wikiLink` (some wiki `node` IDs are outdated). Covers 4,361 items.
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
2. **Look up an ID.** New generator command `question <id>`: downloads the hour file that contains the round and prints the question, the answers, the correct one, the image URLs and the UTC time. Document it in the README.
3. **Remove "Choose before time runs out".** Show only the number during the question. Keep "Next question in" during the reveal, and reserve its space so nothing moves.
4. **Wrong answer turns red.** At the reveal, if the player's choice is wrong, it changes from blue to red with a ✗ (so it does not depend on colour alone). The correct answer stays green with its ✓. Choosing nothing turns nothing red.

- **Done when:** checked on `wrangler dev` with a right answer, a wrong answer and no answer, on desktop and phone widths, with no layout movement between phases.

### T20 — "Report issue" form that creates a GitHub issue (model: Sonnet, after T19)

Same approach as Yeetle's Report form: see `feedback()` in `../../Yeetle/server/worker.js`. The Worker creates the issue, so players need no GitHub account and the token never reaches the browser.

**Client**

- A "Report issue" button on the game page and a link in the home page footer. It opens a `<dialog>`; the game keeps running behind it.
- Fields: kind (Problem with a question / Bug / Idea / Other), title, description. Say clearly that **the report becomes a public issue on GitHub**.
- **Keep the question the player saw.** A round lasts 20 seconds, so store the round when the dialog opens. Let the player pick that question, the one before it, or none. Show its ID and text.
- Pressing Send reacts at once ("Sending…"), then shows a link to the issue. On failure, keep the text and offer a link to GitHub's own form, already filled in.

**Worker**: `POST /report` (add the path to `run_worker_first`)

- Check the `Origin` with the existing allowlist, the body size and the field lengths. Accept only known kinds.
- Create the issue in `Zilounay/10000Hours` with a matching label (`bug`, `enhancement`, and two new ones: `question-problem`, `feedback`). Add the question ID, its text and the hour file link. The Worker reads the question from the published hour file; it does not trust the client's copy.
- Neutralise `@name` mentions as Yeetle does, so reports notify nobody.
- **Abuse limits:** 40 reports a day in total and 3 per 10 minutes per visitor. Yeetle counts in D1; here use a small separate Durable Object, not `GameRoom`. Do not store IP addresses in the clear. Add a hidden trap field for bots. Turnstile only if spam shows up.

**GitHub**

- Issue forms in `.github/ISSUE_TEMPLATE/` with the same kinds and fields. The fallback link fills them in.
- **[Gil]** Create a fine-grained token: only the `10000Hours` repository, only **Issues: Read and write**. Then run `npx wrangler secret put GITHUB_TOKEN` in `/web` and paste it there, never in the chat. It expires after at most a year: note the date in the README.

- **Done when:** vitest covers validation, both limits, mentions and a GitHub failure (with GitHub faked); one real report from production creates a correct issue, which is then closed; and the fallback link opens a filled-in form. Add `POST /report` to "Data contracts".
