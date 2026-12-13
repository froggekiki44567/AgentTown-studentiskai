using AgentTown.Contracts;

namespace AgentTown.Agents;

public record ConversationOutcome(Guid InitiatorId, Guid PartnerId, List<ConversationMessage> Lines,
    string? Agreement, double InitiatorTone, double PartnerTone);

// Chooses the next action of an agent and runs conversations. In normal moments the Planner decides,
// in interesting moments the LLM. If the LLM has a problem (budget, timeout, error, bad JSON) the rules are used.
public class Brain
{
    public const int MinLines = 2;
    public const int MaxLines = 4;
    private readonly LlmScheduler _llm;
    private readonly Memory _memory;
    private readonly Relationships _relationships;
    private readonly Bus _bus;

    public Brain(LlmScheduler llm, Memory memory, Relationships relationships, Bus bus)
    {
        _llm = llm;
        _memory = memory;
        _relationships = relationships;
        _bus = bus;
    }

    public async Task<Decision> DecideAsync(AgentState a, TickOccurred now, JobSeed? job, BuildingSeed[] buildings, List<AgentState> nearby)
    {
        var rules = new Decision(Planner.Plan(a, now.Hour, job), 1);

        // What does the agent think about the people around?
        var nearbyKnown = new List<NearbyRelation>();
        var people = new List<NearbyPerson>();
        foreach (var other in nearby)
        {
            var r = _relationships.Get(a.Id, other.Id);
            if (r != null)
                nearbyKnown.Add(new NearbyRelation(other.Name, r.Affinity, r.Balance));
            people.Add(new NearbyPerson(other, r == null ? null : Relationships.Describe(r, null)));
        }

        string? moment = Moments.Detect(a, now.Tick, Planner.IsNight(now.Hour), nearby.Count, nearbyKnown);
        if (moment == null || !_llm.Enabled)
            return rules;
        if (!_llm.TryReserve())
        {
            rules.Fallback = "BudgetExceeded";
            return rules;
        }

        string query = $"{moment} At {a.LocationId ?? "the street"}.";
        if (nearby.Count > 0)
            query += " With " + string.Join(", ", nearby.Select(n => n.Name)) + ".";
        var memories = await _memory.RecallAsync(a.Id, query, now.Tick);
        var knownPeople = _relationships.KnownPeople(a.Id, nearby.Select(n => n.Id).ToList());
        var prompt = Prompts.Decision(a, now, job, buildings, people, knownPeople, memories, moment);
        a.TownEvent = null; // the agent has now thought about it

        var result = await _llm.RunReservedAsync(prompt);
        if (result.Text == null)
        {
            rules.Fallback = result.Failure;
            return rules;
        }

        var targets = buildings.Select(b => b.Id).ToList();
        foreach (var other in nearby)
            targets.Add(other.Id.ToString());
        var decision = Prompts.ParseDecision(result.Text, a.Id, targets, out string error);
        if (decision == null)
        {
            rules.Fallback = "InvalidResponse: " + error;
            return rules;
        }
        if (decision.Request.Type == ActionType.Work && (job == null || !job.IsOnShift(now.Hour))) // World would reject it
        {
            rules.Fallback = "InvalidResponse: Work outside the shift.";
            a.LastLlmTick = now.Tick; // don't ask again at once with the same situation
            return rules;
        }
        if (decision.Request.Type == ActionType.Work && !a.IsAt(job!.BuildingId)) // on shift but elsewhere: walk there first
            decision.Request = decision.Request with { Type = ActionType.Move, TargetId = job.BuildingId };
        a.LastLlmTick = now.Tick;
        return decision;
    }

    // 2–4 lines, the two agents take turns. Every line is written by the LLM from the speaker's side and uses
    // one call from the budget. If the LLM fails, the conversation ends with the lines it already has.
    public async Task<ConversationOutcome> TalkAsync(AgentState initiator, AgentState partner, string? opening, TickOccurred now)
    {
        var history = new List<ConversationLine>();
        var speakers = new List<AgentState>();
        var initiatorTones = new List<int>();
        var partnerTones = new List<int>();
        string? agreement = null;
        if (!string.IsNullOrWhiteSpace(opening))
        {
            history.Add(new ConversationLine(initiator.Name, opening.Trim()));
            speakers.Add(initiator);
        }

        while (history.Count < MaxLines)
        {
            var speaker = history.Count % 2 == 0 ? initiator : partner;
            var listener = speaker == initiator ? partner : initiator;
            var r = _relationships.Get(speaker.Id, listener.Id);
            string? relation = r == null ? null : Relationships.Describe(r, speaker.Name);
            var memories = await _memory.RecallAsync(speaker.Id, "talking with " + listener.Name, now.Tick);
            bool isLastLine = history.Count == MaxLines - 1;
            var prompt = Prompts.ConversationLine(speaker, listener, relation, history, now, isLastLine, memories);

            var result = await _llm.RequestAsync(prompt);
            ConversationReply? reply = null;
            if (result.Text != null)
                reply = Prompts.ParseReply(result.Text);
            if (reply == null)
            {
                Console.WriteLine($"  Conversation {initiator.Name} → {partner.Name} stopped after {history.Count} lines: {result.Failure ?? "InvalidResponse"}");
                break;
            }

            history.Add(new ConversationLine(speaker.Name, reply.Say));
            speakers.Add(speaker);
            if (speaker == initiator)
                initiatorTones.Add(reply.Tone);
            else
                partnerTones.Add(reply.Tone);
            if (reply.Agreement != null)
                agreement = reply.Agreement;
            if (reply.End && history.Count >= MinLines)
                break;
        }

        var conversationId = Guid.NewGuid();
        var messages = new List<ConversationMessage>();
        for (int i = 0; i < history.Count; i++)
        {
            var listener = speakers[i] == initiator ? partner : initiator;
            var message = new ConversationMessage(conversationId, speakers[i].Id, listener.Id, history[i].Text, i, i == history.Count - 1);
            messages.Add(message);
            Console.WriteLine($"  💬 {speakers[i].Name}: {message.Text}");
            await _bus.PublishAsync(Subjects.Conversation, message);
        }
        return new ConversationOutcome(initiator.Id, partner.Id, messages, agreement, Average(initiatorTones), Average(partnerTones));
    }

    private static double Average(List<int> values)
    {
        if (values.Count == 0)
            return 0;
        return values.Average();
    }
}
