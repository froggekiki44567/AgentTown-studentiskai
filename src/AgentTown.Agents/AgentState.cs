using AgentTown.Contracts;

namespace AgentTown.Agents;

// The Agents service's copy of one agent. World has the real state and sends it back after every action.
// Needs go from 0 to 100, where 100 means full, rested and not lonely.
public class AgentState
{
    public AgentSeed Seed;
    public Guid Id;
    public string Name;

    public decimal Money;
    public string? LocationId; // the building the agent is in, null = on the road
    public AgentStatus Status = AgentStatus.Active;
    public double Hunger = 100;
    public double Energy = 100;
    public double Social = 100;
    public Dictionary<string, int> Inventory = new Dictionary<string, int>();

    public ActionRequested? Pending; // the action sent to World that has no answer yet (only one at a time)
    public long PendingSince;
    public long LastLlmTick = -1000; // for the LLM cooldown
    public bool LastActionFailed;
    public string? TownEvent;        // an event the agent has not thought about yet

    public AgentState(AgentSeed seed)
    {
        Seed = seed;
        Id = seed.Id;
        Name = seed.Name;
        Money = seed.Money;
        LocationId = seed.HomeId;
    }

    public bool IsAt(string? buildingId)
    {
        return buildingId != null && LocationId == buildingId;
    }

    public int ItemCount(string item)
    {
        return Inventory.GetValueOrDefault(item);
    }

    public void Apply(AgentStateDelta delta)
    {
        Money = delta.Money;
        Status = delta.Status;
        if (delta.LocationId != null)
            LocationId = delta.LocationId;
    }

    // Needs drop every tick (10 min): hunger 100 → 30 in about 8 h, energy 100 → 20 in about 16 h awake.
    public void NeedsTick()
    {
        Hunger = Clamp(Hunger - 1.5);
        Social = Clamp(Social - 0.5);
        if (Status == AgentStatus.Sleeping)
            Energy = Clamp(Energy + 2.1);
        else
            Energy = Clamp(Energy - 0.8);
    }

    // Called when World says that an action worked. Buy and Eat also change what the agent carries.
    public void Completed(ActionType action, string? item, int quantity)
    {
        if (action == ActionType.Eat)
            Hunger = Clamp(Hunger + 50);
        if (action == ActionType.Talk)
            Social = Clamp(Social + 25);
        if (action == ActionType.Work)
            Energy = Clamp(Energy - 2); // working is tiring
        if (action == ActionType.Sleep)
            Status = AgentStatus.Sleeping;

        if (item != null && action == ActionType.Buy)
            Inventory[item] = ItemCount(item) + quantity;
        if (item != null && action == ActionType.Eat)
            Inventory[item] = Math.Max(0, ItemCount(item) - quantity);
    }

    private static double Clamp(double need)
    {
        return Math.Clamp(need, 0, 100);
    }
}
