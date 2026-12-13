using System.Globalization;
using AgentTown.Agents;
using AgentTown.Contracts;

// Agents service: the minds of all agents. It listens to World over NATS and sends the agents' actions.
CultureInfo.DefaultThreadCurrentCulture = CultureInfo.InvariantCulture; // 3.00, not 3,00
CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;

var map = Seed.Load<MapSeed>("map.json");
var agents = new Dictionary<Guid, AgentState>();
foreach (var seed in Seed.Load<AgentSeed[]>("agents.json"))
    agents[seed.Id] = new AgentState(seed);

// Ollama address: "Endpoint=http://host:11434" (from the dev container) or just "http://host:11434".
// Without Ollama the agents only follow the rules.
string? ollama = Environment.GetEnvironmentVariable("ConnectionStrings__ollama");
string model = Environment.GetEnvironmentVariable("LLM_MODEL") ?? "qwen2.5:7b-instruct";
OllamaLlm? ollamaClient = null;
if (!string.IsNullOrWhiteSpace(ollama))
{
    ollama = ollama.Replace("Endpoint=", "");
    ollamaClient = new OllamaLlm(new Uri(ollama), model, "nomic-embed-text");
    string mode = Moments.AllMode ? "every decision (LLM_MODE=all)" : "interesting moments only";
    Console.WriteLine($"{agents.Count} agents, LLM: {model} at {ollama}, used for {mode}");
}
else
{
    Console.WriteLine($"{agents.Count} agents, no LLM (only rules)");
}

var llm = new LlmScheduler(ollamaClient);
var bus = new Bus(Environment.GetEnvironmentVariable("ConnectionStrings__nats"));
var memory = new Memory(llm);
var relationships = new Relationships(agents);
var brain = new Brain(llm, memory, relationships, bus);
var loop = new AgentLoop(agents, map, brain, memory, relationships, llm, bus);
var gate = new SemaphoreSlim(1, 1); // ticks, results and transactions are handled one at a time
var stop = new CancellationTokenSource();
Console.CancelKeyPress += (sender, e) =>
{
    e.Cancel = true;
    stop.Cancel();
};

var tasks = new List<Task>
{
    bus.SubscribeAsync<TickOccurred>(Subjects.Tick, async tick =>
    {
        await gate.WaitAsync();
        try { await loop.OnTickAsync(tick); }
        finally { gate.Release(); }
    }, stop.Token),
    bus.SubscribeAsync<ActionResult>(Subjects.ActionResult, result => Locked(() => loop.OnActionResult(result)), stop.Token),
    bus.SubscribeAsync<TransactionCompleted>(Subjects.Transaction, tx => Locked(() => loop.OnTransaction(tx)), stop.Token),
    bus.SubscribeAsync<TownEventApplied>(Subjects.TownEvent, e => Locked(() => loop.OnTownEvent(e)), stop.Token),
};
try
{
    await Task.WhenAll(tasks);
}
catch (OperationCanceledException)
{
    Console.WriteLine("Stopped.");
}

async Task Locked(Action handle)
{
    await gate.WaitAsync();
    try { handle(); }
    finally { gate.Release(); }
}
