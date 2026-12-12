# Architecture

AgentTown has two services that never call each other directly. They only exchange messages over NATS.
The messages are defined in the shared project `AgentTown.Contracts`.

```
  Browser ◄── /api/state ──  AgentTown.World  ◄──── NATS ────►  AgentTown.Agents ──► Ollama
          ──── /api/event ─►  (B – Colleague)                   (A – Ervis)
```

## One tick, step by step

1. **World** moves time forward by 10 minutes and publishes `town.tick`. Walking agents move one cell.
2. **Agents** lowers every agent's needs. For each agent that is not waiting for an answer:
   - `Moments.Detect` checks if this is an interesting moment.
   - No → `Planner.Plan` picks the action from the rules.
   - Yes → `Brain` recalls 5 memories, builds a prompt and asks the LLM. A bad or slow answer falls back to the rules.
3. **Agents** publishes `town.actions.requested`.
4. **World** checks the action against the real state (place, money, opening hours, shift, stock) and publishes `town.actions.result`, plus `town.transactions.completed` when money moved.
5. **Agents** updates its copy of the agent, writes a memory, and for an accepted `Talk` starts a conversation in the background. The lines go out on `town.conversations.message`, then both agents remember the conversation and their relationship changes.
6. The **browser** polls `/api/state` twice a second and draws the map and the feed. A town event button posts to `/api/event`. World publishes it on `town.events.applied`, and every agent thinks about it with the LLM on its next decision.

## Who owns what

| Project | Owner |
|---|---|
| `AgentTown.Agents` | A – Ervis |
| `AgentTown.World` | B – Colleague |
| `AgentTown.Contracts` | Generated, shared |

Design decisions: `docs/decisions/ADR-002-agents-propose-world-decides.md`, `ADR-003-llm-only-for-interesting-moments.md`.
