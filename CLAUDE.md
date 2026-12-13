# 10000 Hours

Tarkov trivia site: everyone gets the same question at the same time (20-second rounds). Static hourly question files on Cloudflare R2, plus a Cloudflare Durable Object vote room.

- The plan and all tickets are in `docs/rework-plan.md`. Read only the section for the ticket you are given, plus "Key rules" and "Data contracts".
- Tickets are implemented by the subagents in .claude/agents/, one ticket each. The coordinator tracks progress in docs/rework-progress.md. Stay inside the ticket's scope; list anything else you notice at the end instead of fixing it.
- Work on a branch named `rework/T<n>`. Build and run the tests before saying a ticket is done. Commit when done.
- C#: .NET 10, nullable enabled. Web: TypeScript in /web/src, vanilla JS in /web/public.
- Owner: Gil (C# dev). Keep summaries short: what changed, decisions made, open issues.
