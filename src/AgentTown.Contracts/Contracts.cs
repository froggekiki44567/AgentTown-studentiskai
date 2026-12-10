using System.Text.Json;
using System.Text.Json.Serialization;
using NATS.Client.Core;

namespace AgentTown.Contracts;

// NATS subjects. World owns time and the real state; Agents only propose actions (ADR-002).
public static class Subjects
{
    public const string Tick = "town.tick";                          // World → Agents
    public const string ActionRequested = "town.actions.requested";  // Agents → World
    public const string ActionResult = "town.actions.result";        // World → Agents
    public const string Transaction = "town.transactions.completed"; // World → Agents
    public const string Thought = "town.agents.thought";             // Agents → World (UI)
    public const string Conversation = "town.conversations.message"; // Agents → World (UI)
    public const string TownEvent = "town.events.applied";           // UI → Agents
}

public enum ActionType { Idle, Move, Work, Buy, Eat, Sleep, Talk, Transfer }
public enum DecisionSource { Rules, Llm }
public enum AgentStatus { Active, Sleeping, Bankrupt }

// 1 tick = 10 simulation minutes. Tick 0 = day 1, 00:00.
public record TickOccurred(long Tick, int Day, int Hour, int Minute)
{
    public const int MinutesPerTick = 10;

    public static TickOccurred At(long tick)
    {
        long minutes = tick * MinutesPerTick;
        int day = (int)(minutes / (24 * 60)) + 1;
        int hour = (int)(minutes / 60 % 24);
        int minute = (int)(minutes % 60);
        return new TickOccurred(tick, day, hour, minute);
    }

    public override string ToString()
    {
        return $"day {Day}, {Hour:00}:{Minute:00}";
    }
}

public record ActionRequested(Guid RequestId, Guid AgentId, ActionType Type, string? TargetId, string? ItemId,
    int Quantity, decimal Amount, string? Say, string Reason, DecisionSource Source);

// The agent's state after an action, as World sees it.
public record AgentStateDelta(decimal Money, int X, int Y, string? LocationId, AgentStatus Status);

public record ActionResult(Guid AgentId, Guid RequestId, bool Success, string? FailureReason, AgentStateDelta Delta);

// Kind is "Wage", "Purchase", "Transfer" or "BankLoss". Guid.Empty means the town (employer or shop).
public record TransactionCompleted(Guid TxId, Guid FromAccount, Guid ToAccount, decimal Amount, string Kind, string? Memo, long Tick);

public record ConversationMessage(Guid ConversationId, Guid SpeakerId, Guid ListenerId, string Text, int LineIndex, bool IsFinal);

public record AgentThought(Guid AgentId, string Text, ActionType Action, DecisionSource Source);

public record TownEventApplied(string Description);

// ---- Data from the seed folder (agents.json, map.json), used by both services ----

public record AgentSeed(Guid Id, string Name, int Age, string[] Traits, string Goal, string SpeakingStyle,
    string? JobId, string HomeId, decimal Money);

public record BuildingSeed(string Id, string Type, string Name, int X, int Y, int OpenHour, int CloseHour)
{
    public bool IsOpen(int hour)
    {
        return Hours.Between(hour, OpenHour, CloseHour);
    }
}

public record JobSeed(string Id, string BuildingId, string Title, decimal Wage, int ShiftStart, int ShiftEnd)
{
    public bool IsOnShift(int hour)
    {
        return Hours.Between(hour, ShiftStart, ShiftEnd);
    }
}

public record StockSeed(string BuildingId, string Item, decimal Price, int Quantity);

// Roads go along every row and column that divides by RoadEvery.
public record MapSeed(int Width, int Height, int RoadEvery, BuildingSeed[] Buildings, JobSeed[] Jobs, StockSeed[] Stock);

public static class Hours
{
    // Is hour in [from, to)? The time can go over midnight (22 → 6). from == to means always.
    public static bool Between(int hour, int from, int to)
    {
        if (from == to)
            return true;
        if (from < to)
            return hour >= from && hour < to;
        return hour >= from || hour < to;
    }
}

public static class Seed
{
    public static T Load<T>(string file)
    {
        T? data = JsonSerializer.Deserialize<T>(Text(file), Bus.Json);
        if (data == null)
            throw new InvalidDataException(file + " is empty.");
        return data;
    }

    // Reads seed/<file> from the current folder or from a parent folder.
    public static string Text(string file)
    {
        DirectoryInfo? dir = new DirectoryInfo(Directory.GetCurrentDirectory());
        while (dir != null)
        {
            string path = Path.Combine(dir.FullName, "seed", file);
            if (File.Exists(path))
                return File.ReadAllText(path);
            dir = dir.Parent;
        }
        throw new FileNotFoundException("seed/" + file + " not found.");
    }
}

// Sends and receives our messages as JSON over NATS.
public class Bus : IAsyncDisposable
{
    public static readonly JsonSerializerOptions Json = new JsonSerializerOptions(JsonSerializerDefaults.Web);
    private readonly NatsConnection _nats;

    static Bus()
    {
        Json.Converters.Add(new JsonStringEnumConverter());
    }

    public Bus(string? url)
    {
        _nats = new NatsConnection(new NatsOpts { Url = url ?? "nats://localhost:4222" });
    }

    public async Task PublishAsync<T>(string subject, T message)
    {
        byte[] data = JsonSerializer.SerializeToUtf8Bytes(message, Json);
        await _nats.PublishAsync(subject, data);
    }

    // Calls handler for every message on the subject, one message at a time, until the token is cancelled.
    public async Task SubscribeAsync<T>(string subject, Func<T, Task> handler, CancellationToken token)
    {
        await foreach (var msg in _nats.SubscribeAsync<byte[]>(subject, cancellationToken: token))
        {
            try
            {
                T message = JsonSerializer.Deserialize<T>(msg.Data!, Json)!;
                await handler(message);
            }
            catch (Exception ex)
            {
                Console.WriteLine("Error on " + subject + ": " + ex.Message);
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        await _nats.DisposeAsync();
    }
}
