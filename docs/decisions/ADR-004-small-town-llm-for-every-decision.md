# ADR-004: A small town where the LLM can make every decision

- **Status:** Proposed (A); B to confirm
- **Date:** 2026-12-13
- **Deciders:** A

## Context
With 20 agents and ADR-003, the LLM was asked only at interesting moments and with a 1-hour cooldown.
Most of the time the agents followed fixed rules, so in the demo they looked robotic and the LLM was
hard to see. On the project's GPU one decision takes about 0.5–2 s once the model is loaded, and
`LlmScheduler` allows 2 calls at once and 4 new calls per tick. That budget is far too small for 20
agents if every decision goes to the LLM, but enough for a handful.

## Decision
- `seed/agents.json` keeps **4 agents** chosen for tension: Jonas (generous bakery owner), Rūta
  (gossip), Darius (grumpy, in debt) and Karolis (lazy, jobless, almost broke).
- A new optional switch **`LLM_MODE=all`** on the Agents service: every awake agent that is not
  waiting for World asks the LLM after a 2-tick cooldown (20 simulation minutes), not only at
  interesting moments. Without the switch the behavior of ADR-003 is unchanged.
- The rules stay as the fallback (timeout, budget, bad JSON), and the prompt and `Brain` guard
  against actions World would reject: `Work` outside the shift or away from the workplace, `Talk`
  with nobody nearby.

## Alternatives considered
- **Keep 20 agents and use the LLM for everything:** the queue would grow and most calls would time
  out and fall back to the rules anyway.
- **An `AGENT_COUNT` setting read by both services:** keeps the 20-agent town, but needs a change in
  `AgentTown.World` (B's area). The other 16 agents are still in git history.
- **Only lower the cooldown of ADR-003:** agents would still use the rules whenever nothing
  "interesting" happens, which is most of the day.

## Consequences
- The LLM is visible in the demo: in a 90 s test (`LLM_MODE=all`, 1 s ticks) there were about 50–70
  LLM decisions and 0 actions rejected by World.
- The town is smaller: fewer meetings, conversations and debts between different people.
- ADR-003 is still the default and still explains how the design would scale to more agents.
