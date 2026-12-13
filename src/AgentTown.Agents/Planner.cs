using AgentTown.Contracts;

namespace AgentTown.Agents;

// Everyday behaviour without the LLM (ADR-003). Gives one action, checked in this order:
// sleep at night → eat when hungry → rest when tired → work on shift → meet people when lonely → idle.
// A goal like "buy bread" takes a few calls: Move, then Buy, then Eat.
public static class Planner
{
    public const int SleepStart = 23;
    public const int SleepEnd = 7;
    public const double HungryBelow = 30;
    public const double TiredBelow = 20;
    public const double LonelyBelow = 40;
    public const string FoodPlace = "bakery-1";
    public const string Food = "bread";
    public const decimal FoodPrice = 3m;
    public const string SocialPlace = "park-1";

    public static bool IsNight(int hour)
    {
        return Hours.Between(hour, SleepStart, SleepEnd);
    }

    public static ActionRequested Plan(AgentState a, int hour, JobSeed? job)
    {
        if (a.Status == AgentStatus.Sleeping && (IsNight(hour) || a.Energy < TiredBelow))
            return Act(a, ActionType.Idle, "Sleeping.", null, null);
        if (IsNight(hour))
            return GoHomeAndSleep(a, "It's late, time to sleep.");

        if (a.Hunger < HungryBelow)
        {
            var eat = PlanEating(a);
            if (eat != null)
                return eat;
        }

        if (a.Energy < TiredBelow)
            return GoHomeAndSleep(a, "I'm exhausted and need to rest.");

        if (job != null && job.IsOnShift(hour))
        {
            if (a.IsAt(job.BuildingId))
                return Act(a, ActionType.Work, "It's my shift.", job.BuildingId, null);
            return Act(a, ActionType.Move, "Going to work.", job.BuildingId, null);
        }

        if (a.Social < LonelyBelow && !a.IsAt(SocialPlace))
            return Act(a, ActionType.Move, "I feel lonely, going to see people.", SocialPlace, null);
        if (job == null && a.Status == AgentStatus.Bankrupt)
            return Act(a, ActionType.Idle, "No job and no money, waiting for an opportunity.", null, null);
        return Act(a, ActionType.Idle, "Nothing to do right now.", null, null);
    }

    // Returns null if the agent can't get food (nothing to eat and no money).
    private static ActionRequested? PlanEating(AgentState a)
    {
        if (a.ItemCount(Food) > 0)
            return Act(a, ActionType.Eat, "I'm hungry, eating what I have.", null, Food);
        if (a.Status == AgentStatus.Bankrupt || a.Money < FoodPrice)
            return null;
        if (a.IsAt(FoodPlace))
            return Act(a, ActionType.Buy, "I'm hungry, buying food.", FoodPlace, Food);
        return Act(a, ActionType.Move, "I'm hungry, going to buy food.", FoodPlace, null);
    }

    private static ActionRequested GoHomeAndSleep(AgentState a, string reason)
    {
        if (a.IsAt(a.Seed.HomeId))
            return Act(a, ActionType.Sleep, reason, a.Seed.HomeId, null);
        return Act(a, ActionType.Move, reason + " Going home.", a.Seed.HomeId, null);
    }

    private static ActionRequested Act(AgentState a, ActionType type, string reason, string? target, string? item)
    {
        int quantity = item == null ? 0 : 1;
        return new ActionRequested(Guid.NewGuid(), a.Id, type, target, item, quantity, 0, null, reason, DecisionSource.Rules);
    }
}

// How the agent sees someone who is nearby. Balance > 0 means that person owes the agent money.
public record NearbyRelation(string Name, int Affinity, decimal Balance);

// Decides when an agent asks the LLM instead of following the rules (ADR-003).
// Returns why this moment is interesting (it goes into the prompt), or null for a normal moment.
// With LLM_MODE=all every awake agent asks the LLM after a short cooldown; the rules stay as the fallback.
public static class Moments
{
    public const int CooldownTicks = 6; // at least 1 simulation hour between two LLM decisions
    public const int AllModeCooldownTicks = 2; // LLM_MODE=all: 20 simulation minutes
    public static readonly bool AllMode =
        string.Equals(Environment.GetEnvironmentVariable("LLM_MODE"), "all", StringComparison.OrdinalIgnoreCase);
    public const decimal LowMoneyBelow = 20m;
    public const decimal DebtorNearbyFrom = 5m;
    public const double SocialChanceBelow = 50;
    public const double FriendSocialChanceBelow = 70;
    public const int FriendFrom = 25;

    public static string? Detect(AgentState a, long tick, bool night, int nearbyCount, List<NearbyRelation> known)
    {
        if (a.TownEvent != null) // a town event is always important, even during the cooldown
            return "Something happened in town: " + a.TownEvent;
        int cooldown = AllMode ? AllModeCooldownTicks : CooldownTicks;
        if (a.Status == AgentStatus.Sleeping || night || tick - a.LastLlmTick < cooldown)
            return null;
        if (a.LastActionFailed)
            return "Your last action did not work out. Think of something else.";

        NearbyRelation? debtor = null;
        NearbyRelation? friend = null;
        foreach (var person in known)
        {
            if (person.Balance >= DebtorNearbyFrom && (debtor == null || person.Balance > debtor.Balance))
                debtor = person;
            if (person.Affinity >= FriendFrom && (friend == null || person.Affinity > friend.Affinity))
                friend = person;
        }

        if (debtor != null)
            return $"{debtor.Name} is here and still owes you {debtor.Balance:0.00} EUR.";
        if (friend != null && a.Social < FriendSocialChanceBelow)
            return $"Your friend {friend.Name} is here.";
        if (nearbyCount > 0 && a.Social < SocialChanceBelow)
            return "There are people nearby and you would like some company.";
        if (a.Money < LowMoneyBelow)
            return $"You only have {a.Money:0.00} EUR left. What will you do about it?";
        if (AllMode)
            return "Nothing special is happening. Decide what you want to do next.";
        return null;
    }
}
