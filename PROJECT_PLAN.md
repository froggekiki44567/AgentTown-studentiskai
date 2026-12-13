# AgentTown – AI Agent Town (.NET semester project)

> **This file is the main project document.** Both humans and AI agents (Claude Code, Codex, Copilot, Cursor) read it.
> `AGENTS.md` / `CLAUDE.md` point to this file. It describes the **final, simplified version** of the project
> that is in this repository. Section 7 explains how it differs from the first plan.

---

## 0. Instructions for the AI agent (read this first)

The team has two people: **A = Ervis** and **B = Colleague**. Each person owns one area (see section 3).

**At the start of a session:**
1. Read this file, then `docs/progress.md` and `docs/handoff/<name>.md`.
2. If you don't know who is working (A or B), ask.
3. Say what you plan to do before you start.

**Working rules:**
- Work **only** in the area of the person you work for. Change the other person's project only when the task can't be done otherwise, and say so clearly.
- `AgentTown.Contracts` is the **shared contract** between the two services. Only add new fields or records. Don't rename or delete existing ones unless both people agree and it is written down in `docs/decisions/`.
- All code, identifiers, commit messages, comments and documentation are in **English** (the web UI texts are in Lithuanian).
- Always run `dotnet build` before you finish. Never push code that doesn't compile.
- No passwords or keys in code. Configuration goes through environment variables.
- Don't do anything that isn't in the task. Write problems you notice outside the task under "Known issues" in `docs/progress.md`.

**At the end of a session:**
1. Update `docs/progress.md`.
2. Update `docs/handoff/<name>.md`.
3. Suggest a commit message in the form `feat(agents): ...`, `fix(world): ...`, `docs: ...`.

---

## 1. Project summary

**AgentTown** is a virtual town with 4 LLM-driven agents (ADR-004). Each agent has a personality, a job, money, needs, memories and relationships with other agents. Agents walk around the map, work, buy and eat food, sleep, talk to each other and give each other money. The user can start a town event ("the bank collapsed", "a festival in the park", or any custom text) and watch the agents react live in the browser.

**What makes it interesting:**
- Written fully in C#/.NET 10.
- Two separate services that talk only through **NATS** messages, not one big program.
- A local LLM (Ollama) makes the interesting decisions; simple rules handle everyday life.
- Memory works like in the Stanford "Generative Agents" paper (2023). Another inspiration is a16z "AI Town".

---

## 2. Architecture

```
  Browser ◄── polls /api/state ──  AgentTown.World  ◄────────── NATS ──────────►  AgentTown.Agents
  (index.html: map, feed,          (clock, map, pathfinding,                      (needs, rules, LLM,
   town event buttons)  ──POST──►   money, shops, jobs,                            memory, relationships,
                      /api/event    checks every action)                           conversations)
                                                                                         │
                                                                                         ▼
                                                                                  Ollama (local LLM)
```

**Principle 1 – agents propose, the world decides (ADR-002).** The Agents service only *asks* for an action (`ActionRequested`). World checks it against the rules (enough money? shop open? is the target nearby?) and replies with `ActionResult`. A wrong LLM answer can never break the town.

**Principle 2 – the LLM is only used for interesting moments (ADR-003).** Sleeping, working and eating follow simple rules. The LLM is asked only when something interesting happens: a town event, a failed action, a friend or a debtor nearby, little money left. If the LLM is slow, busy or gives a bad answer, the agent follows the rules. Without Ollama the whole town still runs on rules. With `LLM_MODE=all` (ADR-004) the LLM makes almost every daytime decision and the rules are only the fallback.

### 2.1 Solution structure

```
AgentTown/
├── AGENTS.md / CLAUDE.md          # point to this file
├── PROJECT_PLAN.md                # this file
├── README.md                      # how to run it
├── AgentTown.sln
├── Directory.Build.props          # net10.0, Nullable, TreatWarningsAsErrors
├── Directory.Packages.props       # package versions (NATS.Net)
├── global.json, nuget.config
├── .devcontainer/                 # secured dev container (ADR-001)
├── docs/
│   ├── architecture.md
│   ├── nats-nui.md                # watching NATS messages with NUI
│   ├── progress.md
│   ├── decisions/                 # ADR-001 … ADR-003
│   └── handoff/ervis.md, colleague.md
├── seed/
│   ├── agents.json                # 4 agents (personality, job, home, money)
│   ├── map.json                   # map size, buildings, jobs, shop stock
│   ├── prompt-decision.txt        # LLM system prompt for decisions
│   ├── prompt-conversation.txt    # LLM system prompt for conversations
│   └── demo-scenario.json         # defense demo plan (script for the presenters, not read by code)
└── src/
    ├── AgentTown.Contracts/       # messages, subjects, seed records, Bus   (generated, shared)
    ├── AgentTown.World/           # clock, town rules, web UI               (B – Colleague)
    └── AgentTown.Agents/          # the agents' minds                       (A – Ervis)
```

### 2.2 Technologies

| Purpose | Tool |
|---|---|
| Language / runtime | C#, .NET 10 |
| Messaging | NATS (`NATS.Net` v2), plain publish/subscribe |
| Web | ASP.NET Core minimal API + one static HTML page with a canvas map |
| LLM | Ollama over HTTP (`/api/generate`, `/api/embed`): `qwen2.5:7b-instruct` (or `qwen2.5:3b-instruct`), `nomic-embed-text` for embeddings |
| Storage | In memory (the town restarts fresh every time) |

### 2.3 Simulation time

- **1 tick = 10 simulation minutes.** In real time a tick lasts 1 s by default (`TICK_MS`).
- 1 simulation day = 144 ticks. The town starts on day 1 at 07:00.
- World is the **only clock**. Agents never run their own timer; they react to `town.tick`.

### 2.4 NATS subjects (`AgentTown.Contracts/Contracts.cs`, class `Subjects`)

| Subject | From → To | Record |
|---|---|---|
| `town.tick` | World → Agents | `TickOccurred` |
| `town.actions.requested` | Agents → World | `ActionRequested` |
| `town.actions.result` | World → Agents | `ActionResult` |
| `town.transactions.completed` | World → Agents | `TransactionCompleted` (Wage, Purchase, Transfer) |
| `town.agents.thought` | Agents → World (shown in the UI) | `AgentThought` |
| `town.conversations.message` | Agents → World (shown in the UI) | `ConversationMessage` |
| `town.events.applied` | World (from the UI) → Agents | `TownEventApplied` |

Actions: `Idle, Move, Work, Buy, Eat, Sleep, Talk, Transfer`.

### 2.5 LLM decision format

The LLM must answer with **JSON only** (Ollama `format: json`):

```json
{
  "action": "Buy",
  "target": "bakery-1",
  "item": "bread",
  "quantity": 2,
  "amount": 0,
  "say": null,
  "thought": "I'm hungry and the bakery is close.",
  "importance": 3
}
```

If the JSON can't be read, the action or target doesn't exist, or there is no answer within 15 s, the agent uses the rule-based action instead.

---

## 3. Who built what

| | **A – Ervis** | **B – Colleague** | **Shared** |
|---|---|---|---|
| Area | The agents' minds | The world and what the user sees | The contract between the two |
| Project | `src/AgentTown.Agents` | `src/AgentTown.World` | `src/AgentTown.Contracts` (generated) |
| Files | `AgentState.cs`, `Planner.cs`, `Brain.cs`, `Llm.cs`, `Prompts.cs`, `Memory.cs`, `Relationships.cs`, `AgentLoop.cs`, `Program.cs` | `Town.cs`, `Program.cs`, `wwwroot/index.html` | `Contracts.cs` |
| Seed data | `seed/agents.json`, `seed/prompt-decision.txt`, `seed/prompt-conversation.txt` | `seed/map.json`, `seed/demo-scenario.json` | |
| What it does | Needs (hunger, energy, social), rule-based daily routine, deciding when to ask the LLM, LLM connection with limits, prompts and answer checking, memory with recall, relationships and debts, conversations, reactions to town events, the main agent loop | The clock, the map and roads, BFS pathfinding, walking, checking every action, shops and restocking, jobs and wages, money transfers, the web page (map, feed, agent details, town event buttons) | Message records, NATS subject names, seed records, the small `Bus` class for NATS |

**Why this split:** the two areas only meet through the contract and NATS, so the two people almost never edit the same file.

---

## 4. Status

| Area | Status |
|---|---|
| Agents (A) | ✅ Done |
| World + web UI (B) | ✅ Done |
| Contracts (shared) | ✅ Done |
| Builds with 0 warnings | ✅ |
| Demo scenario (`seed/demo-scenario.json`) | ✅ Done |

---

## 5. Definition of Done

- Builds with no warnings (`TreatWarningsAsErrors`).
- Works when both services are run (`README.md`).
- New NATS records are in `AgentTown.Contracts` and listed in section 2.4.
- `docs/progress.md` and the handoff file are updated.

---

## 6. Dev environment

Full instructions are in `README.md`. Short version:

1. Docker Desktop (with about 8 GB of memory), VS Code and the Dev Containers extension. Open the repo → "Reopen in Container". NATS and Ollama start next to the dev container.
2. Download the models once: `docker exec agenttown-ollama-1 ollama pull qwen2.5:7b-instruct` and `docker exec agenttown-ollama-1 ollama pull nomic-embed-text`. The `ollama` service uses an NVIDIA GPU; on a computer without NVIDIA, comment out its `deploy:` part in `.devcontainer/docker-compose.yml`.
3. Two terminals:
   ```bash
   dotnet run --project src/AgentTown.World    # http://localhost:5000
   dotnet run --project src/AgentTown.Agents
   ```

The dev container is locked down for AI agents (ADR-001). New outbound domains go into `.devcontainer/allowed-domains.txt` and need a rebuild.

---

## 7. From the first plan to the final version

The first plan was a bigger system. We simplified it so that it runs reliably and is easy to explain:

| First plan | Final version | Why |
|---|---|---|
| .NET Aspire orchestration (AppHost, ServiceDefaults) | Two `dotnet run` commands | Less setup, works the same inside the dev container |
| Separate `Llm`, `Messaging`, `Persistence`, `Api`, `Web` projects | Three projects: `Contracts`, `World`, `Agents` | Fewer moving parts; the split between the two people stays the same |
| NATS JetStream with a stored stream | Plain NATS publish/subscribe | The town starts fresh every time, so nothing needs to be replayed |
| PostgreSQL + pgvector for memories and relationships | In-memory stores | Same recall algorithm, no database to run |
| OllamaSharp library | Direct HTTP calls to Ollama | Two small calls, no extra package |
| Blazor + SignalR UI | One HTML page that polls `/api/state` | Simple and fast enough for the town |
| 20 agents, LLM only at interesting moments | 4 agents, optional `LLM_MODE=all` (ADR-004) | Each agent gets enough LLM time, so the LLM is visible in the demo |
| Bank, loans, dynamic prices | Shops, wages and transfers between agents | Enough economy for the demo |

---

## 8. Likely defense questions

- **Why NATS instead of direct calls?** The two services don't know about each other, only about the messages. Either side can be restarted or replaced, and a new listener can be added without changing the others.
- **What if the LLM picks a forbidden action?** Agents checks the JSON first. If it still breaks a rule, World rejects it (`ActionResult.Success = false`) and the agent tries something else. The town state is never corrupted.
- **How does one computer run agents with an LLM?** By default rules handle routine life and the LLM is used only for interesting moments (ADR-003): at most 4 new calls per tick, 2 at the same time, 15 s timeout, and a 1-hour cooldown per agent. That is how the design scales to more agents.
- **Why only 4 agents?** So that every agent can use the LLM for almost every decision (`LLM_MODE=all`, ADR-004). With 20 agents most calls would time out. Test: about 50–70 LLM decisions in 90 s, 0 actions rejected by World.
- **How does memory work?** Every memory has an importance (1–10) and an embedding. Recall scores each memory by recency + importance + relevance (cosine similarity with the situation), each scaled to 0–1, and the best 5 go into the prompt.
- **How do relationships work?** Each agent has a one-way affinity (−100…100) towards others. It changes after conversations (tone × 2) and when money is given. Gifts are also tracked as debts.
- **Who did what?** See section 3.
