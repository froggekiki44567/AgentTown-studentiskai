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

Latest session (2026-12-13): `seed/agents.json` cut to 4 agents (Jonas 01, Rūta 05, Darius 09, Karolis 14). Added the optional `LLM_MODE=all` switch in `Moments` (`Planner.cs`): every awake agent asks the LLM after a 2-tick cooldown; rules remain the fallback. Tested: 37 LLM decisions in 60 s, 0 fallbacks.

## What comes next
- `seed/demo-scenario.json` now holds the defense demo plan: preparation, a 10-minute script, and plan B (rules only, tested) / plan C (backup video) if Ollama fails. Next: slides and the backup video.
- Shift problem fixed (2026-12-13): the decision prompt now says "You are ON SHIFT now" / "NOT on shift, do NOT choose Work", and `Brain` uses the rules if the LLM still picks `Work` outside the shift. Shift failures in a 90 s test: 4 → 1.
- Also fixed (2026-12-13): `Work` while not at the workplace (now becomes a `Move` there), `Talk` to someone who had just left (a walking agent is now on the road, not in the old building), and `Work` sent after the shift ended while the LLM was thinking. 90 s test: 0 actions refused by World.
- Left: the LLM sometimes picks `Talk` with nobody nearby; it is rejected and the rules are used.

## What I need from the colleague
- Confirm ADR-004 (4 agents, `LLM_MODE=all`). World needs no code change, but it now shows 4 agents.
