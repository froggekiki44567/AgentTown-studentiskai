# AgentTown

A virtual town of LLM-driven agents that work, trade, talk and react to live events. Built with C#/.NET 10, NATS and Ollama. Full description: [`PROJECT_PLAN.md`](PROJECT_PLAN.md).

## Getting started (local, Docker Desktop)

1. Install **Docker Desktop**, **VS Code** and the **Dev Containers** extension.
2. Give Docker enough memory for the LLM (about 8 GB for the 7b model):
   - **Windows:** create `C:\Users\<you>\.wslconfig` with `[wsl2]` and `memory=10GB` on the next line, then run `wsl --shutdown` and start Docker Desktop again.
   - **Mac:** Docker Desktop → Settings → Resources → Memory.
   - The `ollama` service in `.devcontainer/docker-compose.yml` uses an **NVIDIA graphics card** (needs an up-to-date NVIDIA driver on Windows). **On a Mac or a PC without NVIDIA** put a `#` before its 7 `deploy:` lines, otherwise the container won't start; Ollama then runs on the CPU and is much slower.
3. Open the repo in VS Code → **Dev Containers: Reopen in Container**. NATS, Postgres and **Ollama** start automatically next to the dev container. Download the models once, in your computer's terminal (PowerShell or Terminal):
   ```bash
   docker exec agenttown-ollama-1 ollama pull qwen2.5:7b-instruct
   docker exec agenttown-ollama-1 ollama pull nomic-embed-text
   ```
   - Weaker machine or no GPU? Pull `qwen2.5:3b-instruct` instead and start Agents with `LLM_MODEL=qwen2.5:3b-instruct`.
   - Prefer Ollama installed on your computer (it can use any GPU, also AMD and Apple Silicon)? In `.devcontainer/docker-compose.yml` set `ConnectionStrings__ollama` to `Endpoint=http://host.docker.internal:11434` and rebuild the container.
4. Inside the container terminal, sign in once: `claude`, then `codex` (choose "Sign in with ChatGPT").
5. Run the two services in two terminals:
   ```bash
   dotnet run --project src/AgentTown.World    # the clock, map, money, rules + web UI at http://localhost:5000
   dotnet run --project src/AgentTown.Agents   # the agents' minds (needs, rules, LLM, memory)
   ```
   Optional: `TICK_MS=200` speeds up time; `LLM_MODEL=qwen2.5:3b-instruct` picks a smaller model; `LLM_MODE=all` (on Agents) lets the LLM make almost every daytime decision instead of only interesting moments. Without Ollama the agents follow rules only.
   Open http://localhost:5000: the live map, the event feed, click an agent to see it, and buttons to start a town event.

## Checking the NATS messages

To watch and send the messages between World and Agents in a GUI, use NUI: see [`docs/nats-nui.md`](docs/nats-nui.md).

> **Run `claude` and `codex` only in the dev container terminal**, not in your Mac's own terminal. Inside the container they can't touch your computer; outside it they can.

## Dev container security

AI agents run with shell access inside the container, so it is locked down (details in [ADR-001](docs/decisions/ADR-001-secured-dev-container.md)):

| Protection | Where |
|---|---|
| Outbound firewall: only GitHub, NuGet, npm, Anthropic, OpenAI, VS Code, the compose services (NATS, Postgres) and Ollama on your computer | `.devcontainer/init-firewall.sh`, `allowed-domains.txt` |
| No Docker socket, not privileged | `.devcontainer/docker-compose.yml` |
| No general `sudo` for `vscode` (only the firewall script) | `.devcontainer/Dockerfile` |
| NATS and Postgres not exposed to your network | `docker-compose.yml` (no `ports:`) |
| Claude Code cannot read secrets, use curl/sudo, or edit CI/dev container; asks before push/commit | `.claude/settings.json` |
| Codex asks before acting outside the workspace | `.devcontainer/codex-config.toml` |
| Only nuget.org as a package source | `nuget.config` |
| Lock files + vulnerability audit on restore | `Directory.Build.props` |

**Need a new domain?** Add it to `.devcontainer/allowed-domains.txt` and rebuild the container. Agents cannot change the allowlist themselves.

**NuGet or VS Code extension downloads failing?** CDN IPs sometimes change. Run `sudo /usr/local/bin/init-firewall.sh` or rebuild.

**Container won't start because of the firewall?** Temporarily remove the `postStartCommand` line from `.devcontainer/devcontainer.json`, rebuild, and check the firewall log to see which domain is missing.

**What the firewall does not stop:** GitHub is allowed and VS Code passes your Git credentials into the container, so an agent could still push a branch. Branch protection and code review are the second line of defence.

## Structure

| Project | Built by | What it does |
|---|---|---|
| `AgentTown.Contracts` | Generated (shared) | NATS subjects, event records, seed records, the small `Bus` wrapper |
| `AgentTown.World` | B – Colleague | `Town`: map and BFS pathfinding, moving 1 cell per tick, jobs and wages, shops, transfers; validates every action (ADR-002). Also serves the web UI (`wwwroot/index.html`, one page with a canvas map that polls `/api/state`) |
| `AgentTown.Agents` | A – Ervis | `Planner` (rules), `Moments` (when to ask the LLM, ADR-003), `LlmScheduler` (budget, concurrency, timeout), `Prompts`, `Memory` (recency + importance + relevance), `Relationships`, `Brain` (decisions and conversations), `AgentLoop` |

Data lives in `seed/`: `agents.json`, `map.json` (buildings, jobs, shop stock) and the two LLM system prompts.

## One-time GitHub settings (do these by hand)

- [ ] **Branch protection on `main`:** require a PR and 1 approval; block force pushes and deletions.
- [ ] **Secret scanning + push protection** (Settings → Code security).
- [ ] **Dependabot alerts and security updates** on.
- [ ] **2FA** on both GitHub accounts.

> VS Code passes your Git credentials into the container, so an agent *could* push a branch. Branch protection is what keeps `main` safe – don't skip it.
