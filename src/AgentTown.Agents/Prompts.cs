using System.Text;
using System.Text.Json;
using AgentTown.Contracts;

namespace AgentTown.Agents;

public class Decision
{
    public ActionRequested Request;
    public int Importance;    // 1–10, how memorable the moment is
    public string? Fallback; // why the LLM was wanted but the rules were used

    public Decision(ActionRequested request, int importance)
    {
        Request = request;
        Importance = importance;
    }
}

public record ConversationReply(string Say, bool End, string? Agreement, int Tone);
public record NearbyPerson(AgentState Agent, string? Relation);
public record ConversationLine(string Name, string Text);

// Builds the LLM prompts and checks the JSON answers. A bad answer is rejected and the agent follows the rules.
// World still checks the real rules (ADR-002).
public static class Prompts
{
    // The fixed system prompts (rules, actions, JSON format) are text files in seed/, so they can be changed without rebuilding.
    public static readonly string DecisionSystem = Seed.Text("prompt-decision.txt");
    public static readonly string ConversationSystem = Seed.Text("prompt-conversation.txt");

    private static readonly JsonSerializerOptions LlmJson = new JsonSerializerOptions(JsonSerializerDefaults.Web)
    {
        AllowTrailingCommas = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
    };

    private record RawDecision(string? Action, string? Target, string? Item, int Quantity, decimal Amount, string? Say, string? Thought, int? Importance);
    private record RawReply(string? Say, bool? End, string? Agreement, double? Tone);

    public static LlmPrompt Decision(AgentState a, TickOccurred now, JobSeed? job, BuildingSeed[] buildings,
        List<NearbyPerson> nearby, List<string> knownPeople, List<string> memories, string situation)
    {
        var t = new StringBuilder();
        t.AppendLine("You are " + Describe(a));
        t.AppendLine();
        t.AppendLine($"Now: {now}.");
        t.AppendLine($"Location: {a.LocationId ?? "outside on the street"}. Home: {a.Seed.HomeId}.");
        if (job == null)
            t.AppendLine("Job: none (unemployed).");
        else
        {
            t.AppendLine($"Job: {job.Title} at {job.BuildingId}, {job.ShiftStart}:00–{job.ShiftEnd}:00.");
            // Small models don't compare times well, so say it plainly.
            if (job.IsOnShift(now.Hour) && a.IsAt(job.BuildingId))
                t.AppendLine($"You are ON SHIFT now (until {job.ShiftEnd}:00) and at your workplace. You may Work.");
            else if (job.IsOnShift(now.Hour))
                t.AppendLine($"You are ON SHIFT now (until {job.ShiftEnd}:00) but NOT at your workplace. To work, first Move to {job.BuildingId}.");
            else
                t.AppendLine($"You are NOT on shift now (your shift is {job.ShiftStart}:00–{job.ShiftEnd}:00). Do NOT choose Work.");
        }
        t.AppendLine($"Money: {a.Money:0.00} EUR.");
        t.AppendLine($"Needs: Hunger {a.Hunger:0}/100, Energy {a.Energy:0}/100, Social {a.Social:0}/100.");

        var carrying = new List<string>();
        foreach (var item in a.Inventory)
            if (item.Value > 0)
                carrying.Add($"{item.Key} x{item.Value}");
        t.AppendLine("Carrying: " + (carrying.Count == 0 ? "nothing" : string.Join(", ", carrying)) + ".");

        t.AppendLine();
        t.AppendLine("Places:");
        foreach (var b in buildings)
            t.AppendLine($"- {b.Id} ({b.Type}, {(b.IsOpen(now.Hour) ? "open" : "closed")})");
        t.AppendLine("People nearby:");
        if (nearby.Count == 0)
            t.AppendLine("- nobody (you cannot Talk or Transfer right now; Move somewhere to meet people)");
        foreach (var person in nearby)
        {
            string relation = person.Relation == null ? "" : ", " + person.Relation;
            t.AppendLine($"- {person.Agent.Name} (id {person.Agent.Id}){relation}");
        }
        AddList(t, "People you know (not here):", knownPeople);
        AddList(t, "What you remember:", memories);
        if (a.TownEvent != null)
            AddList(t, "What just happened in town:", new List<string> { a.TownEvent });

        t.AppendLine();
        t.AppendLine("Right now: " + situation);
        t.AppendLine();
        t.Append("What do you do next? Answer with the JSON object only.");
        return new LlmPrompt(DecisionSystem, t.ToString());
    }

    public static LlmPrompt ConversationLine(AgentState speaker, AgentState listener, string? relation, List<ConversationLine> history,
        TickOccurred now, bool isLastLine, List<string> memories)
    {
        var t = new StringBuilder();
        t.AppendLine("Speaker: " + Describe(speaker));
        t.AppendLine();
        t.AppendLine($"Listener: {listener.Name}, {listener.Seed.Age} years old.");
        t.AppendLine($"Personality: {string.Join(", ", listener.Seed.Traits)}.");
        if (relation == null)
            t.AppendLine($"{speaker.Name} doesn't know {listener.Name} well.");
        else
            t.AppendLine($"To {speaker.Name}, {listener.Name} is {relation}.");
        t.AppendLine();
        t.AppendLine($"Now: {now}, at {speaker.LocationId ?? "the street"}.");
        AddList(t, $"What {speaker.Name} remembers:", memories);

        t.AppendLine();
        if (history.Count == 0)
            t.AppendLine($"{speaker.Name} starts the conversation.");
        else
            t.AppendLine("Conversation so far:");
        foreach (var line in history)
            t.AppendLine($"{line.Name}: {line.Text}");
        if (isLastLine)
            t.AppendLine($"This is the last line: {speaker.Name} wraps up the conversation (end = true).");
        t.AppendLine();
        t.Append($"What does {speaker.Name} say next? Answer with the JSON object only.");
        return new LlmPrompt(ConversationSystem, t.ToString());
    }

    private static string Describe(AgentState a)
    {
        return $"{a.Name}, {a.Seed.Age} years old.\nPersonality: {string.Join(", ", a.Seed.Traits)}.\n" +
               $"Goal: {a.Seed.Goal}\nSpeaking style: {a.Seed.SpeakingStyle}";
    }

    private static void AddList(StringBuilder t, string title, List<string> lines)
    {
        if (lines.Count == 0)
            return;
        t.AppendLine();
        t.AppendLine(title);
        foreach (var line in lines)
            t.AppendLine("- " + line);
    }

    // knownTargets: the building and agent ids that were written in the prompt.
    // Returns null and sets error if the answer can't be used.
    public static Decision? ParseDecision(string raw, Guid agentId, List<string> knownTargets, out string error)
    {
        error = "";
        RawDecision? d;
        try
        {
            d = JsonSerializer.Deserialize<RawDecision>(LlmScheduler.ExtractJson(raw), LlmJson);
        }
        catch (JsonException ex)
        {
            error = "Invalid JSON: " + ex.Message;
            return null;
        }
        if (d == null || !Enum.TryParse(d.Action?.Trim(), true, out ActionType action) || !Enum.IsDefined(action))
        {
            error = "Unknown action '" + d?.Action + "'.";
            return null;
        }

        string? target = Clean(d.Target, 100);
        string? item = Clean(d.Item, 100);
        string? say = Clean(d.Say, 300);
        bool needsTarget = action != ActionType.Idle && action != ActionType.Eat;
        bool needsItem = action == ActionType.Buy || action == ActionType.Eat;

        if (needsTarget && (target == null || !knownTargets.Contains(target)))
            error = $"{action} needs a known 'target', got '{target}'.";
        else if (needsItem && item == null)
            error = $"{action} needs an 'item'.";
        else if (d.Quantity < 0 || d.Amount < 0 || (action == ActionType.Transfer && d.Amount == 0))
            error = "Bad 'quantity' or 'amount'.";
        else if (action == ActionType.Talk && say == null)
            error = "Talk needs 'say'.";
        if (error != "")
            return null;

        int quantity = needsItem ? Math.Max(1, d.Quantity) : d.Quantity;
        string thought = Clean(d.Thought, 300) ?? "I decided to " + action.ToString().ToLower() + ".";
        int importance = Math.Clamp(d.Importance ?? 3, 1, 10);
        var request = new ActionRequested(Guid.NewGuid(), agentId, action, target, item, quantity, d.Amount, say, thought, DecisionSource.Llm);
        return new Decision(request, importance);
    }

    public static ConversationReply? ParseReply(string raw)
    {
        RawReply? r;
        try
        {
            r = JsonSerializer.Deserialize<RawReply>(LlmScheduler.ExtractJson(raw), LlmJson);
        }
        catch (JsonException)
        {
            return null;
        }
        string? say = Clean(r?.Say?.Trim('"'), 300);
        if (r == null || say == null)
            return null;
        int tone = (int)Math.Clamp(Math.Round(r.Tone ?? 0, MidpointRounding.AwayFromZero), -5, 5);
        return new ConversationReply(say, r.End ?? false, Clean(r.Agreement, 200), tone);
    }

    // Trims the text, cuts it to max characters and turns "", "null" and "none" into null.
    private static string? Clean(string? value, int max)
    {
        if (value == null)
            return null;
        string s = value.Trim();
        if (s == "" || s.ToLower() == "null" || s.ToLower() == "none")
            return null;
        if (s.Length > max)
            s = s.Substring(0, max);
        return s;
    }
}
