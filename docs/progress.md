# Progress

> Updated at the end of every session.

## Current state: final version, working

The project is the simplified final version described in `PROJECT_PLAN.md`: two services (World and Agents) that talk over NATS, plus a shared contract. It builds with 0 warnings and 0 errors.

| Area | Owner | Status |
|---|---|---|
| `AgentTown.Agents` – the agents' minds | A – Ervis | ✅ Done |
| `AgentTown.World` – clock, town rules, web UI | B – Colleague | ✅ Done |
| `AgentTown.Contracts` – messages, subjects, `Bus` | Generated, shared | ✅ Done |
| Seed data (`agents.json`, `map.json`, LLM prompts) | A: agents + prompts, B: map | ✅ Done |
| Demo scenario (`seed/demo-scenario.json`) | Both | ✅ Done |

## Done

### A – Ervis: `AgentTown.Agents`
- `AgentState`: the agent's local copy (money, location, inventory) and its needs. Hunger, Energy and Social go down every tick and recover after actions.
- `Planner`: the everyday routine without the LLM (sleep at night → eat when hungry → rest when tired → work on shift → go to the park when lonely → idle).
- `Moments`: decides when an agent asks the LLM (town event, failed action, debtor or friend nearby, people nearby when lonely, little money), with a 1-hour cooldown.
- `Llm` (`OllamaLlm`, `LlmScheduler`): calls Ollama for decisions and embeddings; at most 2 calls at once, 4 new calls per tick, 15 s timeout; never throws, so the agent falls back to rules.
- `Prompts`: builds the decision and conversation prompts and checks the LLM's JSON (unknown action or target is rejected).
- `Brain`: rules or LLM for every decision with a fallback, and conversations of 2–4 lines where the two agents take turns.
- `Memory`: first-person memories with importance 1–10 and embeddings; recall by recency + importance + relevance (Stanford "Generative Agents"), top 5 into the prompt.
- `Relationships`: one-way affinity (−100…100) from conversation tone and gifts, debts, and text labels for the prompts ("a good friend who owes you 20.00 EUR").
- `AgentLoop` + `Program`: on every tick updates needs and sends each free agent's action; handles results, wages, transfers and town events.
- `seed/agents.json` (4 agents: Jonas, Rūta, Darius, Karolis; cut down from 20 so each one gets enough LLM time), `seed/prompt-decision.txt`, `seed/prompt-conversation.txt`.
- `LLM_MODE=all` (optional, Agents service): every awake agent asks the LLM after a 2-tick cooldown, not only in interesting moments; the rules stay as the fallback. Default behavior is unchanged. Test run with 4 agents: 37 LLM decisions in 60 s, 0 fallbacks.
- Fewer refused actions: the decision prompt says whether the agent is on shift and at its workplace, and that it can only Talk to people nearby. `Brain` turns `Work` elsewhere into `Move` to the workplace and drops `Work` outside the shift; `AgentLoop` checks the shift again before sending, and marks an agent as on the road (`LocationId = null`) when it starts a Move, so others no longer try to talk to it at the place it left. 90 s test: refused actions 13 → 0.

### B – Colleague: `AgentTown.World`
- `Town`: the real state of the town. Map with roads, BFS pathfinding, walking one cell per tick, and a check for every action (Move, Work, Buy, Eat, Sleep, Talk, Transfer). Shops with stock that is refilled every night, jobs with a daily wage, transfers between agents.
- `Program`: the clock (`TICK_MS`), NATS subscriptions, the `/api/state` and `/api/event` endpoints and the event feed.
- `wwwroot/index.html`: the live map, the event feed, agent details on click, and buttons to start town events.
- `seed/map.json`.

### Shared
- `AgentTown.Contracts` (generated): NATS subjects, message records, seed records, time helpers and the `Bus` class.
- `docs/nats-nui.md`: how to watch and send NATS messages with NUI.
- `docs/api.http`: ready requests for the World HTTP API (`/api/state`, `/api/event`) for Visual Studio, VS Code REST Client or Postman.
- ADR-001 (secured dev container), ADR-002 (agents propose, the world decides), ADR-003 (LLM only for interesting moments), ADR-004 (4 agents, optional `LLM_MODE=all`; proposed by A, B to confirm).

## Next
- Prepare the defense slides and record the backup video of the demo (`seed/demo-scenario.json`, `backupVideo`).

## Known issues
- Everything is kept in memory: memories, relationships and money are lost when a service restarts.
- Conversation lines are published together when the conversation ends; the UI shows them in the feed in that order.
- There is no automated test project and no CI (`.github/` is not in the repo).
- `packages.lock.json` files are not committed yet.
- With `LLM_MODE=all` the LLM sometimes answers `Talk` with an empty target when nobody is nearby (mostly Rūta); the answer is rejected and the rules are used. Harmless.
