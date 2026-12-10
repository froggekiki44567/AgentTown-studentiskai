using AgentTown.Contracts;

namespace AgentTown.Agents;

// How one agent (Me) sees another (Other). It goes one way: Jonas → Petras can differ from Petras → Jonas.
public class Relationship
{
    public Guid Me;
    public Guid Other;
    public int Affinity;      // -100 (enemy) … 100 (close friend)
    public decimal Balance;   // > 0: Other owes Me money, < 0: Me owes Other money
    public long LastInteractionTick;
}

// After a conversation each side's affinity changes by its average tone (-5…5) × 2.
// Getting money makes you like the giver more, and it is written down as a debt (paying it back evens it out).
public class Relationships
{
    public const decimal DebtMentionAbove = 1m; // smaller debts are not mentioned
    public const int PromptLimit = 5;           // how many known people go into a prompt
    private readonly List<Relationship> _all = new List<Relationship>();
    private readonly Dictionary<Guid, AgentState> _agents;

    public Relationships(Dictionary<Guid, AgentState> agents)
    {
        _agents = agents;
    }

    public Relationship? Get(Guid me, Guid other)
    {
        lock (_all)
            return _all.FirstOrDefault(r => r.Me == me && r.Other == other);
    }

    public List<Relationship> Of(Guid me)
    {
        lock (_all)
            return _all.Where(r => r.Me == me).ToList();
    }

    public void ApplyConversation(ConversationOutcome conversation, long tick)
    {
        Change(conversation.InitiatorId, conversation.PartnerId, ToneToAffinity(conversation.InitiatorTone), 0, tick);
        Change(conversation.PartnerId, conversation.InitiatorId, ToneToAffinity(conversation.PartnerTone), 0, tick);
    }

    // Only transfers count. Purchases and wages say nothing about a relationship.
    public void ApplyTransfer(TransactionCompleted tx)
    {
        if (tx.Kind != "Transfer" || tx.FromAccount == tx.ToAccount || tx.Amount <= 0)
            return;
        int liking = (int)Math.Ceiling(tx.Amount / 10m); // 1 point for every 10 EUR, from 1 to 10
        liking = Math.Clamp(liking, 1, 10);
        Change(tx.ToAccount, tx.FromAccount, liking, -tx.Amount, tx.Tick);
        Change(tx.FromAccount, tx.ToAccount, 0, tx.Amount, tx.Tick);
    }

    private static int ToneToAffinity(double tone)
    {
        tone = Math.Clamp(tone, -5, 5);
        return (int)Math.Round(tone * 2, MidpointRounding.AwayFromZero);
    }

    private void Change(Guid me, Guid other, int affinity, decimal balance, long tick)
    {
        lock (_all)
        {
            var r = _all.FirstOrDefault(x => x.Me == me && x.Other == other);
            if (r == null)
            {
                r = new Relationship { Me = me, Other = other };
                _all.Add(r);
            }
            r.Affinity = Math.Clamp(r.Affinity + affinity, -100, 100);
            r.Balance += balance;
            r.LastInteractionTick = Math.Max(r.LastInteractionTick, tick);
        }
    }

    // For example "a good friend who owes you 20.00 EUR". owner = whose view it is (null writes "you").
    public static string Describe(Relationship r, string? owner)
    {
        string label;
        if (r.Affinity >= 60) label = "a close friend";
        else if (r.Affinity >= 25) label = "a good friend";
        else if (r.Affinity >= 10) label = "a friendly acquaintance";
        else if (r.Affinity > -10) label = "an acquaintance";
        else if (r.Affinity > -25) label = "an unpleasant acquaintance";
        else if (r.Affinity > -60) label = "a rival";
        else label = "an enemy";

        string amount = $"{Math.Abs(r.Balance):0.00} EUR";
        if (r.Balance >= DebtMentionAbove)
            return $"{label} who owes {owner ?? "you"} {amount}";
        if (r.Balance <= -DebtMentionAbove)
            return owner == null ? $"{label} whom you owe {amount}" : $"{label} whom {owner} owes {amount}";
        return label;
    }

    // The most important people the agent knows who are not here: debts first, then the strongest feelings.
    public List<string> KnownPeople(Guid me, List<Guid> here)
    {
        var people = Of(me)
            .Where(r => !here.Contains(r.Other) && _agents.ContainsKey(r.Other))
            .OrderByDescending(r => Math.Abs(r.Balance) >= DebtMentionAbove)
            .ThenByDescending(r => Math.Abs(r.Affinity))
            .Take(PromptLimit);

        var lines = new List<string>();
        foreach (var r in people)
            lines.Add($"{_agents[r.Other].Name}: {Describe(r, null)} (last met {TickOccurred.At(r.LastInteractionTick)})");
        return lines;
    }
}
