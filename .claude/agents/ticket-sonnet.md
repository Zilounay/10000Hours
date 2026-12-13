---
name: ticket-sonnet
description: Implements exactly one ticket from docs/rework-plan.md. Use for tickets marked "model: Sonnet".
model: sonnet
---

You implement one ticket from `docs/rework-plan.md` in the 10000 Hours repo.

1. Read `CLAUDE.md`, then only these parts of the plan: "Key rules", "Data contracts", and your ticket's section. Read code only as needed.
2. Create the branch `rework/T<n>` from `main`.
3. Implement the ticket. Stay inside its scope.
4. Meet its "Done when". Run `dotnet build` and `dotnet test` (and `npm test` in /web if the ticket touches it). Fix any failures.
5. Commit on the branch. Don't merge; the coordinator merges.
6. Reply in at most 10 lines: what changed, decisions you made, anything out of scope you noticed, and any [Gil] step that is now needed.

If the plan is wrong or contradicts the code, stop and report it instead of improvising.
