using AgentTown.Contracts;

namespace AgentTown.Agents;

public class MemoryRecord
{
    public long Tick;
    public string Text = "";
    public int Importance;      // 1 (not important) … 10 (life-changing)
    public float[]? Embedding;  // null if the LLM could not make one
    public long LastAccessedTick;
    public double Score;        // filled in when memories are recalled
}

// First-person memories of the agents. They are recalled like in the Stanford "Generative Agents" paper:
// score = recency + importance + relevance, each scaled to 0–1 over all memories of the agent.
public class Memory
{
    public const int TopK = 5;           // how many memories go into a prompt
    public const int MaxPerAgent = 500;
    public const double RecencyDecayPerHour = 0.995;
    private readonly LlmScheduler _llm;
    private readonly Dictionary<Guid, List<MemoryRecord>> _store = new Dictionary<Guid, List<MemoryRecord>>();

    public Memory(LlmScheduler llm)
    {
        _llm = llm;
    }

    public async Task RememberAsync(Guid agentId, string text, int importance, long tick)
    {
        if (importance <= 0)
            return;
        var memory = new MemoryRecord
        {
            Tick = tick,
            Text = text,
            Importance = Math.Clamp(importance, 1, 10),
            Embedding = await _llm.TryEmbedAsync(text),
            LastAccessedTick = tick,
        };
        lock (_store)
        {
            if (!_store.ContainsKey(agentId))
                _store[agentId] = new List<MemoryRecord>();
            var list = _store[agentId];
            list.Add(memory);
            if (list.Count > MaxPerAgent) // forget the least important, oldest memory
                list.Remove(list.OrderBy(m => m.Importance).ThenBy(m => m.Tick).First());
        }
    }

    // Move, Work, Sleep and Talk are everyday things and are not remembered.
    // (Wages come as transactions and conversations are remembered separately.)
    public async Task RememberActionAsync(AgentState a, ActionRequested action, ActionResult result, decimal moneyChange, string? targetName, long tick)
    {
        string target = targetName ?? action.TargetId ?? "somewhere";
        if (!result.Success)
        {
            int importance = action.Type == ActionType.Move ? 2 : 3;
            string what = action.ItemId ?? target;
            await RememberAsync(a.Id, $"I tried to {action.Type.ToString().ToLower()} {what} but it failed: {result.FailureReason}.", importance, tick);
            return;
        }
        if (action.Type == ActionType.Buy)
            await RememberAsync(a.Id, $"I bought {action.Quantity} {action.ItemId} at {target} for {-moneyChange:0.00} EUR.", 2, tick);
        if (action.Type == ActionType.Eat)
            await RememberAsync(a.Id, $"I ate {action.ItemId}.", 1, tick);
        if (action.Type == ActionType.Transfer)
            await RememberAsync(a.Id, $"I gave {target} {action.Amount:0.00} EUR.", 3, tick);
    }

    // Both people remember the conversation from their own side.
    public async Task RememberConversationAsync(ConversationOutcome conversation, AgentState initiator, AgentState partner, long tick)
    {
        await RememberConversationFor(conversation, initiator, partner, tick);
        await RememberConversationFor(conversation, partner, initiator, tick);
    }

    private async Task RememberConversationFor(ConversationOutcome conversation, AgentState me, AgentState other, long tick)
    {
        string text = $"I talked with {other.Name}.";
        foreach (var line in conversation.Lines)
        {
            string who = line.SpeakerId == me.Id ? "I" : other.Name;
            text += $" {who}: \"{line.Text}\"";
        }
        int importance = 4;
        if (conversation.Agreement != null)
        {
            text += $" We agreed: {conversation.Agreement}.";
            importance = 5;
        }
        await RememberAsync(me.Id, text, importance, tick);
    }

    // Money the agent got without its own action (its own Buy and Transfer are remembered as actions).
    public async Task RememberTransactionAsync(AgentState a, TransactionCompleted tx)
    {
        if (tx.Kind == "Wage")
            await RememberAsync(a.Id, $"I got paid {tx.Amount:0.00} EUR for my work.", 2, tx.Tick);
        if (tx.Kind == "Transfer")
            await RememberAsync(a.Id, $"Someone sent me {tx.Amount:0.00} EUR. ({tx.Memo})", 3, tx.Tick);
    }

    // The best memories for a situation as prompt lines ("day 1, 09:00: I bought bread ..."), oldest first.
    public async Task<List<string>> RecallAsync(Guid agentId, string query, long now)
    {
        List<MemoryRecord> all;
        lock (_store)
        {
            if (!_store.ContainsKey(agentId))
                return new List<string>();
            all = _store[agentId].ToList();
        }
        float[]? queryEmbedding = await _llm.TryEmbedAsync(query);

        var recency = new double[all.Count];
        var importance = new double[all.Count];
        var relevance = new double[all.Count];
        for (int i = 0; i < all.Count; i++)
        {
            double hoursAgo = (now - all[i].LastAccessedTick) * TickOccurred.MinutesPerTick / 60.0;
            recency[i] = Math.Pow(RecencyDecayPerHour, hoursAgo);
            importance[i] = all[i].Importance / 10.0;
            relevance[i] = Cosine(queryEmbedding, all[i].Embedding);
        }
        Normalize(recency);
        Normalize(importance);
        Normalize(relevance);
        for (int i = 0; i < all.Count; i++)
            all[i].Score = recency[i] + importance[i] + relevance[i];

        var best = all.OrderByDescending(m => m.Score).ThenByDescending(m => m.Tick).Take(TopK).OrderBy(m => m.Tick);
        var lines = new List<string>();
        foreach (var m in best)
        {
            m.LastAccessedTick = now; // a recalled memory is fresh again
            lines.Add($"{TickOccurred.At(m.Tick)}: {m.Text}");
        }
        return lines;
    }

    // Cosine similarity of two vectors (1 = same meaning, 0 = nothing in common).
    public static double Cosine(float[]? a, float[]? b)
    {
        if (a == null || b == null || a.Length != b.Length)
            return 0;
        double dot = 0, lengthA = 0, lengthB = 0;
        for (int i = 0; i < a.Length; i++)
        {
            dot += a[i] * b[i];
            lengthA += a[i] * a[i];
            lengthB += b[i] * b[i];
        }
        if (lengthA == 0 || lengthB == 0)
            return 0;
        return dot / Math.Sqrt(lengthA * lengthB);
    }

    // Scales the values to 0–1. If all values are the same they can't rank anything, so they all become 0.
    private static void Normalize(double[] values)
    {
        double min = values.Min();
        double max = values.Max();
        for (int i = 0; i < values.Length; i++)
            values[i] = max - min < 1e-12 ? 0 : (values[i] - min) / (max - min);
    }
}
