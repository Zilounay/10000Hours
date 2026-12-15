# 10000 Hours

Escape from Tarkov trivia at <https://10000hours.meme>. Everyone gets the same question at the same time:
a round lasts 20 seconds (15 s to answer, 5 s reveal), and the reveal shows how the other players voted.

## Architecture

```
 Tarkov Wiki + Tarkov.dev
            |
            v
 GitHub Action "Rounds" (twice a day)
   generator: sync catalog (SQLite, kept in the Actions cache) -> export
            |
            | hour files, images, manifest.json (manifest last)
            v
 Cloudflare R2 bucket tenk-data  =  https://data.10000hours.meme
            |
            | GET questions and images
            v
        Browser  <---- static pages ----  Cloudflare Worker tenk-web = https://10000hours.meme
     (runs the clock)                        |
            |                                | /ws/escape-from-tarkov
            +------ votes / results -------> GameRoom Durable Object (WebSocket hibernation)
```

- `round = floor(unixSeconds / 20)`. The generator, the client and the Durable Object all rely on this.
- A published hour file (`rounds/escape-from-tarkov/{yyyyMMddHH}.json`, UTC) is never replaced.
- Each run publishes up to 24 h ahead, so one late or failed run does not leave the site without questions.
- The answer key is in the hour file. This is fine as long as there is no leaderboard.

The file formats and the socket protocol are under "Data contracts" in [docs/rework-plan.md](docs/rework-plan.md).

| Folder | Content |
|---|---|
| `src/TenThousandHours.Generator` | C# console app: importer, question generator, exporter ([catalog notes](docs/catalog-data.md)) |
| `tests/TenThousandHours.Tests` | xUnit tests |
| `web` | Worker and `GameRoom` (TypeScript, `src`), static client (vanilla JS, `public`) |
| `.github/workflows` | `rounds.yml` (publish questions), `web.yml` (test and deploy the Worker) |

## Local development

You need the .NET 10 SDK and Node.js 22 or later.

### Web only, with the production questions

```powershell
cd web
npm ci
npm run dev   # http://localhost:8787
```

The data bucket allows `http://localhost:8787`, so this works without the generator. Votes go to a local
`GameRoom`, not the production one. Keep the port at 8787, otherwise the browser blocks the data requests.

### With your own questions

```powershell
cd src/TenThousandHours.Generator
dotnet run -- sync            # the first run imports the whole catalog and takes a few minutes
dotnet run -- sample 10       # optional: print some questions (--category ammo for one category)
dotnet run -- export --out ./out
dotnet run -- stats ./out     # optional: the number of questions per category
dotnet run -- question "#89860830"   # the question with that ID (its round number), read from the published files
npx http-server ./out -p 8788 --cors -c-1
```

In `web/public/game.html`, set the `data-origin` meta tag to `http://localhost:8788`, then run `npm run dev`
in `web`. **Do not commit that change**: a push to `main` that touches `web/` deploys it.

`export` starts at the next full hour unless told otherwise, so add `--from` with the current UTC hour
(format `yyyyMMddHH`) to get questions right away. It skips hour files that already exist in `out`.

Every question in the game shows its ID, `#<round>` (click it to copy). `question <id>` prints that question: its
text, item name, category, answers, the correct one and the image URLs. It reads the published hour file, so
`--origin <url>` points it at your own export instead (for example `http://localhost:8788`). Quote the ID in
PowerShell, where `#` starts a comment. It exits with 1 when the hour is not published yet (404). Hours published
before the item name and category were added print `(none recorded)` for them.

### Tests

```powershell
dotnet build
dotnet test      # from the repository root
cd web
npm test         # type check and Worker tests
```

## Publishing questions

`rounds.yml` runs at 05:17 and 17:17 UTC. To run it by hand:

```powershell
gh workflow run rounds.yml
gh run watch
```

It is safe to run at any time: published hours are kept, and if they already reach 24 h ahead nothing is uploaded.
A failed run shows red and GitHub sends an email.

**GitHub disables scheduled workflows in a public repository after 60 days without repository activity.** To keep the
schedule on, the last step of `rounds.yml` runs `gh workflow enable rounds.yml` after every successful publish (it needs
`actions: write`, and it is skipped when the publish failed). Whether this step resets GitHub's 60-day counter is not
documented, so do not rely on it alone. If that step itself fails, it shows a warning and the run stays green.

If GitHub disables the schedule anyway (the newest scheduled run is days old, or the Actions tab shows the workflow as
disabled), enable "Rounds" on the Actions tab (or `gh workflow enable rounds.yml`) and run it once with
`gh workflow run rounds.yml`.
Without it, the site runs out of questions within 24 h.

## Deploying the web app

A push to `main` that touches `web/` runs the tests and deploys (`web.yml`). To run it by hand:
`gh workflow run web.yml`.

Both workflows use these repository secrets: `CLOUDFLARE_ACCOUNT_ID`, `CLOUDFLARE_API_TOKEN`,
`R2_ACCESS_KEY_ID` and `R2_SECRET_ACCESS_KEY`.

## Smoke checklist (production)

1. <https://10000hours.meme> loads and the Tarkov button opens the game.
2. Two browsers on two devices show the same question and countdown.
3. After voting on both, the reveal shows percentages and the player count.
4. Lock and unlock a phone: the status dot turns green again.
5. `https://data.10000hours.meme/manifest.json` has a `coveredUntilUtc` at least 12 h ahead.

## Report issue (GitHub issues)

The "Report issue" form on the game page and the home page footer sends `POST /report` to the Worker, which creates
an issue in `Zilounay/10000Hours`. Players need no GitHub account, and the report is public.

- **Secret `GITHUB_TOKEN`** (Worker `tenk-web`): a fine-grained token for the `10000Hours` repository only, with only
  **Issues: Read and write**. **It expires on 14 March 2027.** To renew: GitHub > Settings > Developer settings >
  Fine-grained tokens, regenerate it (same repository, same permission), then in `/web` run
  `npx wrangler secret put GITHUB_TOKEN` and paste it there (never in a chat or a file). Put the new date here. When the
  token has expired, the form shows an error, keeps the player's text and offers GitHub's own prefilled form.
- **Labels** that must exist in the repository: `bug`, `enhancement`, `question-problem`, `feedback`. If one is
  missing, the issue is still created, without a label.
- **Limits:** 40 reports a day in total and 3 per 10 minutes per visitor, counted by the `ReportLimiter` Durable Object
  (migration `v2`). The visitor is a hash of the IP address with a random key; both are deleted 10 minutes after the last
  report, and no address is stored. Every response to the browser is a plain message: no token, no GitHub error text.
- The Worker reads the question (text, item, answers, correct answer) from the published hour file at `DATA_ORIGIN`
  (`wrangler.jsonc`), not from the browser. If the file cannot be read, the issue says so.
- Issue forms for the fallback link: `.github/ISSUE_TEMPLATE/`.
- Local test without GitHub: `npx wrangler dev --var GITHUB_TOKEN:x --var GITHUB_API:http://localhost:9999` against a fake
  endpoint.

## Costs

The only fixed cost is the domain registration. Everything else is within free tiers:

| Service | Use | Free tier limit to watch |
|---|---|---|
| Cloudflare static assets | the pages | free |
| Cloudflare Durable Object | one vote room | 13,000 GB-s a day; a room that is awake all day uses about 10,800 |
| Cloudflare R2 | questions and images | 10 GB stored, 10 million reads a month |
| GitHub Actions | both workflows | free for public repositories |

- Incoming WebSocket messages are billed 20:1, so 100 players voting every round is about 900 requests an hour.
- The room stops its alarm when nobody is connected.
- A second game room (World of Warcraft) would need the Workers Paid plan ($5 a month).
- Hour files are kept forever. They add well under 1 GB a year.

## Ads

Ads are **off** until `ADSENSE_SLOT` is set. The network is AdSense (`AD_NETWORK = "adsense"` in `web/public/ads.js`).
While the slot is empty, no script is loaded, nothing is requested and no space is visible.

- Verification: every HTML page has `<meta name="google-adsense-account" content="ca-pub-3560915501153590">`, which
  verifies the site without loading any Google script. `web/public/ads.txt` holds the AdSense line and is served as
  `text/plain` (it is a static file, not a redirect).
- When `ADSENSE_SLOT` is set, the page loads AdSense's script once, after the first paint, and pushes one
  `<ins class="adsbygoogle">` into the right rail (`#ad-right`, `aside.ad-rail-right` in `game.html`). The left rail stays empty.
- Rails show from 1425 px wide (160x600) and 1705 px (300x600), when the window is also 640 px high. They are fixed,
  start 150 px from the game column and are reserved by the CSS, so nothing moves when an ad loads or stays empty.
- **No refresh:** one ad per page load, whatever the rounds do.
- **Demo:** `/game?ads=demo` shows labelled boxes of the exact sizes and loads nothing external.
- The privacy page is `/privacy`, linked from the footers.

To turn ads on:

1. Create the display ad unit in AdSense and set its number as `ADSENSE_SLOT` in `web/public/ads.js`.
2. Deploy, then open `/game` and check that one ad appears on the right at wide widths only.
3. After the deploy, open `/ads.txt` and check that it answers with the line above.

To go back to Nitro (its entry point needs about 100,000 views a month):

1. Set `AD_NETWORK = "nitro"` and `NITRO_SITE_ID` in `web/public/ads.js`. Nitro mode puts a placement on each side
   and refreshes it, as it did before T32; that code path is unchanged.
2. Nitro hosts its own `ads.txt`: delete `web/public/ads.txt` and add `web/public/_redirects` with
   `/ads.txt https://api.nitropay.com/v1/ads-<id>.txt 301`.
   Also rewrite the Ads section of `web/public/privacy.html`, which names Google AdSense.
3. In Nitro's panel, turn its consent box on.
4. Put back `<span data-ccpa-link="1"></span>` (Nitro's "Do Not Sell" element) at the end of the footer text in `web/public/index.html`, `web/public/game.html` and `web/public/privacy.html`. It is removed while AdSense is the network.

## Credits

Data from the [Escape from Tarkov Wiki](https://escapefromtarkov.fandom.com) (CC BY-SA) and
[Tarkov.dev](https://tarkov.dev). Not affiliated with Battlestate Games.
