# Rework progress

The coordinator updates this file after every ticket. Format: ticket · status (todo / done / blocked) · model used · one-line note.

- T0 · done · Gil + coordinator · R2 bucket tenk-data, data.10000hours.meme, CORS, 4 GitHub secrets
- T1 · done · haiku · generator console app (import|sync|prices), Blazor removed, renamed; build+test green
- T2 · done · sonnet · names, price ranks, re-import, image errors, IsActive + tests (28 pass)
- T3 · done · sonnet · export command + RoundExporter, 32 tests pass, output verified (23 hours, 180 rounds each)
- T4 · done · sonnet · rounds.yml; 2 live runs green, 23 hours + 2018 images published and checked, published hours never replaced
- T5 · done · opus · web/ Worker + GameRoom, 29 vitest tests, wrangler dev checked with a live vote
- T6 · done · sonnet · web/public client; two tabs checked: same question, countdown, shared percentages
- T7 · done · haiku · web.yml; deployed to 10000hours.meme (old Azure A record 51.12.73.245 deleted with Gil's OK); page and live vote checked
- T8 · done · sonnet · README, catalog docs, Azure workflow removed, curl smoke checks passed; Gil: browser/phone checks + delete the Azure App Service
- T10 · todo · Gil + coordinator · checked live in a browser: hour change, prefetch at minute 55, return after 75 s frozen, reveal without percentages. Left: Gil's two-device and phone lock checks; a scheduled "Rounds" run succeeded on 2026-12-14 22:42 UTC
- T11 · done · sonnet · publishing safety: upload order, empty catalog, no backfill; 34 tests pass (live run green)
- T12 · done · sonnet · WikiSkippedPages table + PageSkipRules; second sync offers 0 of the 54 pages; 177 tests
- T13 · done · opus · ping after 30 s of silence, a dead connection is replaced within about 40 s, a reconnected player counts once, late alarms keep the votes; 109 web tests, tried through a silent proxy
- T14 · done · haiku · actions on Node.js 24, approved install scripts, keep-alive step, .idea/ ignored; both live runs green, no deprecation warning
- T15 · done · Gil · Azure completely stopped by Gil (2026-12-14, before T10; confirmed by Gil, not checked in the portal by the coordinator)
- T16 · done · coordinator · asuid DNS record and the merged local rework branches deleted (2026-12-14); "Rounds" green afterwards. Luna-Review kept
- T17 · done · sonnet · inventory tile for 4348 items, wiki icon 268, render 146, one (page 44985) has a dead tile link; FeedItemMatcher shared with the prices; 110 tests
- T18 · done · sonnet · 246 key pages + 10 by name + 20 maps excluded, also those already in the catalog; 206 tests
- T19 · done · haiku · question ID with copy, red ✗ on a wrong choice, countdown label only at the reveal, `question <id>` command; 437 + 29 tests. copying checked live
- T20 · done · sonnet · report form, `POST /report`, `ReportLimiter` Durable Object (migration v2), issue forms; 79 web tests. labels created, one real report sent from production and closed (issue 2), the filled-in GitHub form checked
- T21 · done · opus · weights in appsettings, one source per category in Questions/Sources, spread and no repeats, `stats` command, new `category` field in the hour file; 76 tests
- T22 · done · sonnet · capacity from the feed (FeedStatTable), wiki as fallback, variants merged; secure containers share the turns of the cases; 257 tests
- T23 · done · sonnet · 506 quests from the feed (FeedQuests), six kinds, checked against the raw feed over 15 days; 303 tests
- T24 · done · sonnet · best buyer in roubles (Mechanic, Jaeger, Ragman, Therapist; Peacekeeper pool too small), checked against the raw feed; 222 tests
- T25 · done · opus · popularity tiers, four-answer rules, popularity-overrides.json; at least 2 known items in 97.9% of comparisons (was 52.6%); 409 tests. Gil still corrects the tiers on the review page
- T26 · done · sonnet · six groups from the feed, drinks now imported too; left out: painkiller duration (feed and wiki disagree), limb health after surgery (no data); 322 tests
- T27 · done · sonnet · wording rules, itemName above the picture, no level, no accuracy, bleed names; 43 + 29 tests, 24 h export clean (phone width checked with T19)
- T28 · done · sonnet · CaliberFamilies table, nearest five of the family, caliber removed from the name, tile short names stored (FeedShortName); 168 tests
- T29 · done · coordinator · old pictures came from the Cloudflare and browser cache (same file name, 24 h); image addresses now carry a content hash
- T30 · done · coordinator · a dead tile link falls back to the wiki icon or 3D render; items with only a 3D render stay in the questions (Gil)
- T31 · done, ads still off · sonnet + coordinator · side ads (Nitro), `/privacy`, `/game?ads=demo`; 119 web tests. Gil accepts the wiki licence risk. Left: Gil's Nitro account, then the site ID, `_redirects` for ads.txt and a live check

Monetization part 2 (Nitro declined, AdSense now; coordinator may merge + deploy, see the plan):
- T32 · done · sonnet · AdSense mode, right rail only, no refresh; 126 web tests; ads off until ADSENSE_SLOT is set
- T33 · done · haiku · static ads.txt and the verification meta tag; live /ads.txt and pages checked
- T34 · done · sonnet · /how-to-play, /about, /faq; 135 web tests; checked live
- T35 · done · sonnet (high) · /questions, ended hours only, from 2026-12-14 09:00 UTC (older ones break the wording rules); 168 web tests
- T36 · done · haiku · robots.txt, /sitemap.xml from the Worker, descriptions, canonical and OpenGraph tags; 184 web tests; the preview image is only the 32 px favicon
- T37 · done · haiku · privacy page for AdSense, analytics and the tip link, checked live; the analytics beacon is NOT in the live pages ([Gil])
- T38 · done · haiku · tip link (plain PayPal link) in every footer and at the end of /about; 190 web tests
- T39 · done · opus · no code bugs that block the release; Auto ads must be off before the slot goes live ([Gil]); medium: licence wording with the archive, Worker quota against scrapers
- T40 · step 1 done, rest [Gil] · coordinator · released and checked live 2026-12-15 (pages, /ads.txt, /privacy, /sitemap.xml, a vote at the reveal, archive 404 for the running hour); ads stay off. Steps below
- T41 · todo (2026-12-16) · coordinator + Gil · finish the AdSense launch and the open points; all details in the plan

[Gil] steps for T40, in this order:
1. AdSense: Sites, add 10000hours.meme, verify (meta tag), Request review.
2. AdSense: Privacy and messaging, publish the European regulations message.
3. AdSense: Ads, By site, turn Auto ads and overlay formats OFF for 10000hours.meme (the script would add its own rails and pop-ups).
4. After approval: create a 300x600 display ad unit and give the coordinator its data-ad-slot number.
5. Search Console: add the domain and submit /sitemap.xml.
6. Never click your own ads.

Also [Gil]: the analytics beacon is not in the live pages (check Web Analytics in Cloudflare, or give the site token); decide on the "CC BY-SA" footer line (the wiki says CC BY-NC-SA); add a Cloudflare rate-limiting rule on /questions* (it shares the Worker quota with voting).

Release (2026-12-14): the full review is done, main is pushed, "Web" and "Rounds" are green. The hours from 09:00 UTC that day were replaced by hand with the new questions (allowed by Gil, see "Key rules").

Next: T41 (2026-12-16). Also: Gil corrects the item tiers (popularity-overrides.json) and does the phone checks of T10.

Questions batch (hideout, crafts, barters, trader levels, Name this item, weights page), plan in `docs/plan-hideout-barters.md`, approved by Gil 2026-12-15 (no boss questions, no money requirement). The main session coordinates; agents run in git worktrees:
- Site: game page banner "10000Hours.meme", "Choose a game" moved to the bottom, no "How to play" in the /game footer · done · coordinator · 190 web tests
- T42 · done · sonnet (high) · FeedRecords + ExtraImages tables, gamedata sync, typed catalog; real DB copy stored 68 levels, 214 crafts, 888 barters, 42 trader levels; 449 tests
- T43 · done · opus · `recipe` + clean picture keys in the hour file, fixed last answer, identity fix; old hours byte-identical; 496 tests on main
- T44 · done · sonnet · show recipes in the game and the archive; 196 web tests; not deployed yet (web goes live before the first recipe hour); real 360 px phone check still open
- T45 · done · haiku · five new categories as stubs at weight 0; 439 tests
- T46 · done · sonnet · clean item pictures: 882 files, 85 MB on a DB copy, 477 tests; the next real `sync`/`images` downloads about 85 MB; name patterns are substrings ("ring" hits "Spring") - T53 to decide
- T47 · done · sonnet · hideout build questions (count, money, trader/skill requirement); 12 samples checked against the raw feed; dollar and euro costs never asked (too few values)
- T48 · done · sonnet (low) · trader level questions (reputation, player level), 21 subjects each; 455 tests; samples not compared row by row with the raw feed
- T49 · done · sonnet · craft ingredient, ingredient-count, craft-time (per station); 14 samples checked against the raw feed; durations keep seconds when not whole minutes; 511 tests
- T50 · done · opus · craft-into with invalid crafts (1 in 4, "This is not a valid craft" always answer 4); 8,241 invalid recipes brute-forced against all 214 crafts, none real; 544 tests; open: a few name leaks (Icebreaker model kit), no Intelligence Center group (under 15 usable crafts)
- T51 · done · sonnet (high) · barter-gives (recipe in question) and barter-costs, one group per trader; 60 samples checked against the raw feed; 530 tests; Skier (41 barters) comes up as often as Mechanic, see T56
- T52 · removed (no boss questions)
- T53 · done · opus · Name this item: pool 394 subjects (304 curated in item-names.json, 90 automatic), `name-candidates` command; 606 tests. [Gil] review the name-candidates output and strike lines via excludedItems; the pool is empty locally until `images` has downloaded the clean pictures (the Rounds workflow `sync` does it)
- T54 · done · haiku failed, retried on sonnet (high) · new weights (sum 48); scheduler now scores the shortfall against the wanted spread (5 within a category, 2 within a family), then evenness; fixtures for the five new categories; 24 h stats within +-1 of the table, item-names exactly 15 per hour; 606 tests. Open: RoundStats repeat check ignores picture and recipe (2 false positives); the schedule changes for all hours not yet prepared
- T55 · done · haiku · docs/catalog-data.md: five rows, sections for each new category, weights and schedule, gamedata and name-candidates; 5 statements listed as unchecked in the agent report (clean picture size, file extension, pool sizes)
- T57 · done · sonnet · /weights page ("Questions Weights" footer link on every page), a test ties the table to appsettings.json; 203 web tests; real 1920 and 360 px checks not possible (1434 px window, 360 px iframe)
- T56 · done · opus · build + 606 generator + 203 web tests green; 24 h stats match the table; every invalid craft absent from the 214 real crafts; old categories byte-identical per slot; workflow fits. Findings fixed as T58-T62 below; not fixed (LOW): Icebreaker model kit and AK-74M parts name hints, no Intelligence Center group, craft times read "2 h 36 min 40 s". [Gil] strike look-alikes that cannot be told apart from the picture via excludedItems (list in the T56 report, repeated at the end)
- T58 · done · sonnet · HIGH web: every answer reserves the same detail space (the right answer was visible during the question)
- T59 · done · sonnet · HIGH item-names: no misspelling mode for items whose picture prints the name (about 15)
- T60 · done · sonnet · MEDIUM barter-costs: no free 50/50
- T61 · done · sonnet · MEDIUM craft-into: product never inside its own recipe
- T62 · done · sonnet · MEDIUM hideout: kinds weighted 4:1:1

Release of the questions batch (2026-12-15): main pushed, "Web" deploy green (game banner, /weights, footers, recipe rendering and the detail-space fix live); then the Rounds workflow was started once by hand (green, 2m38s: gamedata 68 levels / 214 crafts / 888 barters / 42 trader levels, 894 clean pictures 86.6 MB, new hours from 2026-12-15 22:00 UTC to 2026-12-16 18:00 UTC published). Checked live: hour 2026121610 has 9 recipe rounds, 4 invalid-craft rounds with "This is not a valid craft" last, 15 Name-this-item rounds, a clean picture served with HTTP 200. Hours published before this keep the old mix; the new mix shows in full from the hours published now, nothing was replaced by hand (Gil's allowance was not needed).
Tests at release: 636 generator, 208 web. T52 removed (no boss questions).
[Gil] left: (1) strike look-alikes that cannot be told apart from the picture via `excludedItems` in item-names.json: AKM/AKMN, AKMSN/AKMS, AKS-74U/UN, AK-74N/AK-74, AK-104/102/105, AK-103/101, MP7A1/A2, NL545 GP/DI, Mk 16/Mk 17, Mk 43 Mod 1/M60E6, Glock 17/18C, HighCom ACHHC/ULACH, Gruppa 99 T30/T20, EOTech XPS3-0/EXPS3-0/XPS3-2, Flat screwdriver/(Long), the Kerman/Prapor hash-code flash drives; silly misspellings Powerbbank, Magnnet, Disposablle, Ase Utra/Urta; Cyrillic-printed Pevko and Master files; (2) phone check at a real 360 px (the banner, the recipe tiles, /weights); (3) the open LOW points: name hints "Icebreaker model kit", "AK-74M parts", no Intelligence Center craft group, craft times such as "2 h 36 min 40 s".
