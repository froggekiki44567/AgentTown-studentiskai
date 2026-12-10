using System.Text;
using NATS.Client.Core;

// Spy: prints every message that goes through NATS, so you can see the services talk to each other.
//   dotnet run --project src/AgentTown.Spy                 all messages (town.>)
//   dotnet run --project src/AgentTown.Spy -- town.actions.>   only actions
//   dotnet run --project src/AgentTown.Spy -- --no-ticks   everything except the clock
string subject = "town.>";
bool hideTicks = false;
foreach (var arg in args)
{
    if (arg == "--no-ticks")
        hideTicks = true;
    else
        subject = arg;
}

string url = Environment.GetEnvironmentVariable("ConnectionStrings__nats") ?? "nats://localhost:4222";
await using var nats = new NatsConnection(new NatsOpts { Url = url });
var stop = new CancellationTokenSource();
Console.CancelKeyPress += (sender, e) =>
{
    e.Cancel = true;
    stop.Cancel();
};

var counts = new SortedDictionary<string, int>();
Console.WriteLine($"Listening to '{subject}' on {url}. Ctrl+C stops and shows the totals.\n");
try
{
    await foreach (var msg in nats.SubscribeAsync<byte[]>(subject, cancellationToken: stop.Token))
    {
        counts[msg.Subject] = counts.GetValueOrDefault(msg.Subject) + 1;
        if (hideTicks && msg.Subject == "town.tick")
            continue;
        string json = msg.Data == null ? "" : Encoding.UTF8.GetString(msg.Data);
        if (json.Length > 220)
            json = json.Substring(0, 220) + "…";
        Console.ForegroundColor = Color(msg.Subject);
        Console.Write($"{DateTime.Now:HH:mm:ss.fff}  {msg.Subject,-30}");
        Console.ResetColor();
        Console.WriteLine(" " + json);
    }
}
catch (OperationCanceledException)
{
}

Console.WriteLine("\nMessages per subject:");
foreach (var c in counts)
    Console.WriteLine($"  {c.Key,-30} {c.Value}");

static ConsoleColor Color(string subject)
{
    if (subject == "town.tick") return ConsoleColor.DarkGray;
    if (subject.StartsWith("town.actions.requested")) return ConsoleColor.Yellow;   // Agents → World
    if (subject.StartsWith("town.actions.result")) return ConsoleColor.Green;       // World → Agents
    if (subject.StartsWith("town.transactions")) return ConsoleColor.Cyan;          // money
    if (subject.StartsWith("town.conversations") || subject.StartsWith("town.agents")) return ConsoleColor.Magenta;
    if (subject.StartsWith("town.events")) return ConsoleColor.Red;
    return ConsoleColor.White;
}
