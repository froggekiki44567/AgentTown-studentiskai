# Watching NATS messages with NUI

[NUI](https://github.com/nats-nui/nui) is a free, open-source GUI for NATS. It works like Postman for NATS:
you can see every message between World and Agents live, and you can send your own messages.

NATS runs inside Docker and is not exposed to your computer (ADR-001). So NUI also runs as a Docker container,
on the same Docker network as NATS. Nothing in `.devcontainer/` has to change.

> Run these commands in your **computer's own terminal** (Docker Desktop must be running), not in the dev container.
> The dev container has no access to Docker.

## 1. Find the Docker network that NATS is on

```bash
docker network ls
```

Look for the network of the dev container. The compose project is called `agenttown`, so the network
is usually `agenttown_default` (the containers are named `agenttown-nats-1`, `agenttown-ollama-1`, ...).

## 2. Start NUI on that network

```bash
docker run -d --name nui \
  --network <network-name-from-step-1> \
  -p 127.0.0.1:31311:31311 \
  -v nui-db:/db \
  ghcr.io/nats-nui/nui:latest
```

| Part | Why |
|---|---|
| `--network` | NUI can reach NATS by its name, `nats` |
| `-p 127.0.0.1:31311:31311` | The page opens only on your own computer |
| `-v nui-db:/db` | Saved connections survive a restart |

Later: `docker stop nui` to stop it and `docker start nui` to start it again.

## 3. Connect

1. Open **http://localhost:31311**.
2. Add a connection with the server **`nats://nats:4222`**.
3. Open the connection and subscribe to **`town.>`** to see every message.

## 4. What you will see

Start both services in the dev container (see `README.md`). Then these subjects show up in NUI:

| Subject | From → To | What it is |
|---|---|---|
| `town.tick` | World → Agents | The clock: every tick is 10 simulation minutes (a lot of messages – subscribe to a narrower subject to hide them) |
| `town.actions.requested` | Agents → World | An agent asks to do something |
| `town.actions.result` | World → Agents | World accepts or rejects it (`success`, `failureReason`) |
| `town.transactions.completed` | World → Agents | Wages, purchases and transfers |
| `town.agents.thought` | Agents → World | What an agent thinks after an LLM decision |
| `town.conversations.message` | Agents → World | Lines of conversations |
| `town.events.applied` | World → Agents | A town event |

Good subscriptions for the demo:
- `town.actions.>` – requests and World's answers side by side (shows "agents propose, the world decides").
- `town.conversations.message` and `town.agents.thought` – what the agents say and think.

## 5. Sending messages

**Start a town event:** publish on `town.events.applied`:

```json
{ "description": "A big storm is coming, everyone should stay home." }
```

The agents think about it with the LLM on their next decision, and it appears in the web UI feed.

**Send an action by hand:** publish on `town.actions.requested`. Example: Jonas tries to buy bread
(`agentId` comes from `seed/agents.json`, `requestId` can be any new GUID):

```json
{
  "requestId": "11111111-2222-3333-4444-555555555555",
  "agentId": "a0000000-0000-0000-0000-000000000001",
  "type": "Buy",
  "targetId": "bakery-1",
  "itemId": "bread",
  "quantity": 1,
  "amount": 0,
  "say": null,
  "reason": "Sent by hand from NUI.",
  "source": "Rules"
}
```

World answers on `town.actions.result`. If Jonas is not in the bakery, the answer is
`"success": false, "failureReason": "You are not in that shop."` – the world rejects actions that break its rules.

## Troubleshooting

| Problem | Fix |
|---|---|
| http://localhost:31311 doesn't open | `docker logs nui`. A newer NUI version may use another port: check the [NUI project page](https://github.com/nats-nui/nui) and change the `-p` part |
| "Can't connect" to `nats://nats:4222` | NUI is on the wrong network. `docker network inspect <name>` must list the `nats` container |
| No messages | World and Agents are not running, or the subscription subject is wrong (use `town.>`) |
