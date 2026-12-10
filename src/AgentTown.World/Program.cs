using AgentTown.Contracts;
using AgentTown.World;

// World service: the clock of the town. Every TICK_MS it moves time forward, it checks the agents' actions
// and it serves the web page (wwwroot/index.html) at http://localhost:5000.
int tickMs = 1000;
if (Environment.GetEnvironmentVariable("TICK_MS") != null)
    tickMs = int.Parse(Environment.GetEnvironmentVariable("TICK_MS")!);

var map = Seed.Load<MapSeed>("map.json");
var town = new Town(map, Seed.Load<AgentSeed[]>("agents.json"), 7 * 6); // start on day 1 at 07:00
var feed = new List<FeedItem>(); // the newest 100 things that happened, shown on the page
var gate = new SemaphoreSlim(1, 1); // only one thing may change the town at a time
var bus = new Bus(Environment.GetEnvironmentVariable("ConnectionStrings__nats"));

var options = new WebApplicationOptions { Args = args, ContentRootPath = AppContext.BaseDirectory };
var builder = WebApplication.CreateBuilder(options);
builder.WebHost.UseUrls("http://localhost:5000");
builder.Logging.SetMinimumLevel(LogLevel.Warning); // don't log every request of the page
var app = builder.Build();
app.UseDefaultFiles();
app.UseStaticFiles();

app.MapGet("/api/state", async () =>
{
    await gate.WaitAsync();
    try
    {
        var agents = new List<AgentDto>();
        foreach (var r in town.Residents.Values)
        {
            var things = new Dictionary<string, int>();
            foreach (var item in r.Inventory)
                if (item.Value > 0)
                    things[item.Key] = item.Value;
            agents.Add(new AgentDto(r.Seed.Id, r.Seed.Name, r.Seed.Traits, r.Seed.Goal, r.Seed.JobId, r.Pos.X, r.Pos.Y,
                r.Money, r.Status.ToString(), r.Travel != null, things));
        }
        var state = new StateDto(town.Now.ToString(), map.Width, map.Height, map.RoadEvery, map.Buildings, agents, feed.ToList());
        return Results.Json(state);
    }
    finally
    {
        gate.Release();
    }
});

// World applies the effect first (e.g. a bank collapse takes money), then tells everyone what happened.
app.MapPost("/api/event", async (TownEventApplied townEvent) =>
{
    await Locked(() =>
    {
        string text = town.ApplyEvent(townEvent.Description);
        town.Outbox.Add(new OutMessage(Subjects.TownEvent, new TownEventApplied(text)));
    });
});

var stop = app.Lifetime.ApplicationStopping;
_ = bus.SubscribeAsync<ActionRequested>(Subjects.ActionRequested, r => Locked(() => town.Handle(r)), stop);
// What the agents think and say comes from the Agents service; we only show it.
_ = bus.SubscribeAsync<AgentThought>(Subjects.Thought, t => Locked(() => AddFeed("thought", t.Text, t.AgentId, null)), stop);
_ = bus.SubscribeAsync<ConversationMessage>(Subjects.Conversation, m => Locked(() => AddFeed("talk", m.Text, m.SpeakerId, m.ListenerId)), stop);
_ = bus.SubscribeAsync<TownEventApplied>(Subjects.TownEvent, e => Locked(() => AddFeed("event", e.Description, null, null)), stop);
_ = RunClock();

Console.WriteLine("AgentTown World is running. UI: http://localhost:5000");
app.Run();

async Task RunClock()
{
    var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(tickMs));
    while (await timer.WaitForNextTickAsync(stop))
    {
        await Locked(() =>
        {
            var tick = town.Advance();
            town.Outbox.Insert(0, new OutMessage(Subjects.Tick, tick));
        });
    }
}

void AddFeed(string kind, string text, Guid? agentId, Guid? otherId)
{
    int id = 1;
    if (feed.Count > 0)
        id = feed[0].Id + 1;
    feed.Insert(0, new FeedItem(id, town.Now.ToString(), kind, text, agentId, otherId));
    if (feed.Count > 100)
        feed.RemoveAt(100);
}

// Runs a change of the town and then sends everything the town wants to say to NATS.
async Task Locked(Action change)
{
    await gate.WaitAsync();
    try
    {
        change();
        foreach (var message in town.Outbox)
        {
            if (message.Message is TransactionCompleted tx)
            {
                if (tx.Kind == "Wage")
                    AddFeed("money", $"Gavo algą: {tx.Amount:0.00} €", tx.ToAccount, null);
                if (tx.Kind == "Purchase")
                    AddFeed("money", $"Nusipirko {tx.Memo} už {tx.Amount:0.00} €", tx.FromAccount, null);
                if (tx.Kind == "Transfer")
                    AddFeed("money", $"Pervedė {tx.Amount:0.00} €", tx.FromAccount, tx.ToAccount);
            }
            await bus.PublishAsync(message.Subject, message.Message);
        }
        town.Outbox.Clear();
    }
    finally
    {
        gate.Release();
    }
}

record FeedItem(int Id, string Time, string Kind, string Text, Guid? AgentId, Guid? OtherId);

record AgentDto(Guid Id, string Name, string[] Traits, string Goal, string? JobId, int X, int Y, decimal Money,
    string Status, bool Travelling, Dictionary<string, int> Inventory);

record StateDto(string Time, int Width, int Height, int RoadEvery, BuildingSeed[] Buildings, List<AgentDto> Agents, List<FeedItem> Feed);
