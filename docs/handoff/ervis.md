# Ervis (A) – Handoff

> Updated at the end of each session.

## Area
`src/AgentTown.Agents` – the minds of all agents – plus `seed/agents.json` and the two LLM prompt files.

## What I built
- `AgentState.cs` – the agent's local state and needs (Hunger, Energy, Social).
- `Planner.cs` – the rule-based daily routine (`Planner`) and the detector for interesting moments (`Moments`).
- `Llm.cs` – the Ollama client and `LlmScheduler` (concurrency 2, budget 4 calls per tick, 15 s timeout, fallback to rules).
- `Prompts.cs` – decision and conversation prompts, checking the LLM's JSON.
- `Brain.cs` – decisions (rules or LLM) and conversations between two agents.
- `Memory.cs` – memories with importance and embeddings, recall by recency + importance + relevance.
- `Relationships.cs` – affinity and debts between agents.
- `AgentLoop.cs`, `Program.cs` – the main loop and wiring to NATS.

## State
Done and working. The service builds with 0 warnings and runs with or without Ollama (without it, rules only).

## What comes next
- Help fill in `seed/demo-scenario.json` and prepare the defense demo.

## What I need from the colleague
- Nothing open.
