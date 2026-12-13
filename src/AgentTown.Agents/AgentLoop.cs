using AgentTown.Contracts;

namespace AgentTown.Agents;

// The heart of the Agents service. On every tick: update the needs and let every agent that is not waiting for World
// choose an action and send it. On every result: update the agent's copy. One action per agent at a time (ADR-002).
public class AgentLoop
{
    public const int PendingTimeoutTicks = 80; // long enough to walk across the whole map
    private readonly Dictionary<Guid, AgentState> _agents;
    private readonly MapSeed _map;
    private readonly Brain _brain;
    private readonly Memory _memory;
    private readonly Relationships _relationships;
    private readonly LlmScheduler _llm;
    private readonly Bus _bus;
    private readonly HashSet<Guid> _busy = new HashSet<Guid>(); // agents waiting for the LLM or talking
    private TickOccurred _now = TickOccurred.At(0);

    public AgentLoop(Dictionary<Guid, AgentState> agents, MapSeed map, Brain brain, Memory memory, Relationships relationships,
        LlmScheduler llm, Bus bus)
    {
        _agents = agents;
        _map = map;
        _brain = brain;
        _memory = memory;
        _relationships = relationships;
        _llm = llm;
        _bus = bus;
    }

    public async Task OnTickAsync(TickOccurred tick)
    {
        _now = tick;
        _llm.OnTick();
        Console.WriteLine($"Tick {tick.Tick} | {tick}");
        foreach (var a in _agents.Values)
        {
            a.NeedsTick();
            if (a.Pending != null && tick.Tick - a.PendingSince >= PendingTimeoutTicks) // World never answered: decide again
            {
                a.Pending = null;
                a.LastActionFailed = true;
            }
            if (a.Pending != null || !TryMakeBusy(a))
                continue;

            var nearby = _agents.Values.Where(o => o != a && a.LocationId != null && o.IsAt(a.LocationId)).ToList();
            var work = DecideAndSendAsync(a, tick, nearby);
            if (work.IsCompleted) // a rule decision is ready at once; an LLM decision keeps running in the background
                await work;
        }
    }

    private async Task DecideAndSendAsync(AgentState a, TickOccurred tick, List<AgentState> nearby)
    {
        try
        {
            var job = _map.Jobs.FirstOrDefault(j => j.Id == a.Seed.JobId);
            var decision = await _brain.DecideAsync(a, tick, job, _map.Buildings, nearby);
            var request = decision.Request;
            if (decision.Fallback != null)
                Console.WriteLine($"  {a.Name}: LLM not used ({decision.Fallback}), following rules.");
            if (request.Source == DecisionSource.Llm)
            {
                Console.WriteLine($"  🧠 {a.Name}: {request.Reason}");
                await _bus.PublishAsync(Subjects.Thought, new AgentThought(a.Id, request.Reason, request.Type, request.Source));
                string text = $"I decided to {request.Type.ToString().ToLower()}: {request.Reason}";
                await _memory.RememberAsync(a.Id, text, decision.Importance, tick.Tick);
            }
            if (request.Type == ActionType.Idle) // nothing for World to do
                return;
            if (request.Type == ActionType.Work && job != null && !job.IsOnShift(_now.Hour))
                return; // the shift ended while the LLM was thinking: decide again next tick

            a.Pending = request;
            a.PendingSince = tick.Tick;
            if (request.Type == ActionType.Move && !a.IsAt(request.TargetId))
                a.LocationId = null; // on the road until World answers, so nobody tries to talk to them at the old place
            if (request.Type != ActionType.Sleep && a.Status == AgentStatus.Sleeping)
                a.Status = AgentStatus.Active;
            if (request.Type != ActionType.Work)
                Console.WriteLine($"  {a.Name} → {request.Type} {request.TargetId} {request.ItemId}: {request.Reason}");
            await _bus.PublishAsync(Subjects.ActionRequested, request);
        }
        catch (Exception ex)
        {
            a.Pending = null; // a problem of one agent must never stop the whole town
            Console.WriteLine($"  {a.Name}: decision failed: {ex.Message}");
        }
        finally
        {
            MakeFree(a);
        }
    }

    public void OnActionResult(ActionResult result)
    {
        if (!_agents.ContainsKey(result.AgentId))
            return;
        var a = _agents[result.AgentId];
        var action = a.Pending;
        if (action == null || action.RequestId != result.RequestId)
            return; // an old answer that we don't wait for anymore

        decimal moneyBefore = a.Money;
        var statusBefore = a.Status;
        a.Pending = null;
        a.LastActionFailed = !result.Success;
        a.Apply(result.Delta);

        AgentState? target = null; // if the action was with another agent
        if (Guid.TryParse(action.TargetId, out Guid targetId) && _agents.ContainsKey(targetId))
            target = _agents[targetId];

        if (result.Success)
        {
            a.Completed(action.Type, action.ItemId, action.Quantity);
            if (action.Type == ActionType.Talk && target != null)
                StartConversation(a, target, action.Say);
        }
        else
        {
            Console.WriteLine($"  ✗ {a.Name}: {action.Type} failed: {result.FailureReason}");
        }

        _ = _memory.RememberActionAsync(a, action, result, a.Money - moneyBefore, target?.Name, _now.Tick);
        if (a.Status == AgentStatus.Bankrupt && statusBefore != AgentStatus.Bankrupt)
            _ = _memory.RememberAsync(a.Id, "I went bankrupt. I have no money left and can't buy anything until I find work.", 9, _now.Tick);
    }

    // Money the agent got without doing anything itself (a wage or a gift).
    public void OnTransaction(TransactionCompleted tx)
    {
        if (!_agents.ContainsKey(tx.ToAccount))
            return;
        _ = _memory.RememberTransactionAsync(_agents[tx.ToAccount], tx);
        if (_agents.ContainsKey(tx.FromAccount))
            _relationships.ApplyTransfer(tx);
    }

    public void OnTownEvent(TownEventApplied townEvent)
    {
        Console.WriteLine($"  📢 {townEvent.Description}");
        foreach (var a in _agents.Values)
            a.TownEvent = townEvent.Description;
    }

    private void StartConversation(AgentState initiator, AgentState partner, string? opening)
    {
        if (partner == initiator)
            return;
        lock (_busy)
        {
            if (_busy.Contains(initiator.Id) || _busy.Contains(partner.Id)) // one of them is already busy
                return;
            _busy.Add(initiator.Id);
            _busy.Add(partner.Id);
        }
        var now = _now;
        _ = Task.Run(async () =>
        {
            try
            {
                var conversation = await _brain.TalkAsync(initiator, partner, opening, now);
                if (conversation.Lines.Count == 0)
                    return;
                if (conversation.Lines.Count > 1)
                    partner.Completed(ActionType.Talk, null, 0);
                await _memory.RememberConversationAsync(conversation, initiator, partner, now.Tick);
                _relationships.ApplyConversation(conversation, now.Tick);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"  Conversation {initiator.Name} → {partner.Name} failed: {ex.Message}");
            }
            finally
            {
                MakeFree(initiator);
                MakeFree(partner);
            }
        });
    }

    private bool TryMakeBusy(AgentState a)
    {
        lock (_busy)
            return _busy.Add(a.Id);
    }

    private void MakeFree(AgentState a)
    {
        lock (_busy)
            _busy.Remove(a.Id);
    }
}
