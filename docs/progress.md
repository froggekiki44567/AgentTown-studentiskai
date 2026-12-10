# Progress

> Updated at the end of every session.

## Current state (2026-12-10)

The project was simplified on 2026-12-11 (`01cb5eb`) to 3 projects with no database or Aspire:
`AgentTown.Contracts`, `AgentTown.World` (clock, rules, web UI at http://localhost:5000) and `AgentTown.Agents` (minds).
They talk over NATS. Memory and relationships live in memory. `PROJECT_PLAN.md` still describes the old design and must be rewritten.

## Done
- World: clock, BFS pathfinding on roads, Move/Work/Buy/Eat/Sleep/Talk/Transfer with rule checks, wages, nightly restock, bankruptcy.
- UI: canvas map, live feed, agent card, town event buttons and free text.
- Agents: needs, rule planner, interesting-moment detector, LLM scheduler (budget 4/tick, 2 at once, 15 s timeout), fallback to rules, conversations, memory (recency + importance + relevance), relationships and debts, reactions to town events.
- Spy: `src/AgentTown.Spy` prints every `town.>` NATS message live (colored by subject, totals on Ctrl+C). Checked live: ticks, action requests/results, transactions and an injected event all go through NATS.

## Left to do
1. Run World + Agents with Ollama for one simulation day and fix what breaks.
2. Rewrite `PROJECT_PLAN.md` for the 3-project design; write `docs/architecture.md`.
3. Fill `seed/demo-scenario.json` (or drop it) and write the demo script.
4. Optional: events change the world (bank collapse takes money), pause/speed control, one UI language.
5. Defense: slides, rehearsals, backup video, offline check of the demo laptop.

## Known issues
- Memory recall min-max normalizes recency, so a few hours of age cancels the whole importance bonus: an importance-9 memory 8 h old ties with fresh importance-1 memories and loses the tie-break. Could matter for "remembers yesterday's conversation" in the demo. Possible fix: don't normalize recency, or weight importance higher.
- The UI and the money lines in the feed are in Lithuanian; the project rule says English. Decide which one the defense uses.
- No `.github/` (CI) in this repo.
- Town events only reach the agents' minds; World doesn't apply any effect.
