using AgentTown.Contracts;

namespace AgentTown.World;

public record Point(int X, int Y);

// One agent as World sees it (the real position, money and things).
public class Resident
{
    public AgentSeed Seed;
    public Point Pos = new Point(0, 0);
    public decimal Money;
    public AgentStatus Status = AgentStatus.Active;
    public Dictionary<string, int> Inventory = new Dictionary<string, int>();
    public Queue<Point> Route = new Queue<Point>();
    public ActionRequested? Travel; // the Move that is still on its way
    public int PaidDay;             // the last day a wage was paid

    public Resident(AgentSeed seed)
    {
        Seed = seed;
        Money = seed.Money;
    }
}

public class ShopItem
{
    public string ShopId = "";
    public string Item = "";
    public decimal Price;
    public int Quantity;
}

// A message that Program sends to NATS after the town has changed.
public record OutMessage(string Subject, object Message);

// The real state of the town: map, positions, money, things, shops and jobs.
// Every action from the Agents service is checked here (ADR-002).
public class Town
{
    private readonly MapSeed _map;
    private readonly List<ShopItem> _stock = new List<ShopItem>();
    private long _tick;

    public Dictionary<Guid, Resident> Residents = new Dictionary<Guid, Resident>();
    public List<OutMessage> Outbox = new List<OutMessage>();

    public Town(MapSeed map, AgentSeed[] agents, long startTick)
    {
        _map = map;
        _tick = startTick;
        foreach (var b in map.Buildings)
        {
            if (IsRoad(b.X, b.Y) || b.X >= map.Width || b.Y >= map.Height)
                throw new InvalidDataException(b.Id + " must be inside the map and not on a road.");
        }
        foreach (var seed in agents)
        {
            var resident = new Resident(seed);
            var home = FindBuilding(seed.HomeId);
            if (home != null)
                resident.Pos = new Point(home.X, home.Y);
            Residents[seed.Id] = resident;
        }
        Restock();
    }

    public TickOccurred Now
    {
        get { return TickOccurred.At(_tick); }
    }

    public bool IsRoad(int x, int y)
    {
        if (x < 0 || y < 0 || x >= _map.Width || y >= _map.Height)
            return false;
        return x % _map.RoadEvery == 0 || y % _map.RoadEvery == 0;
    }

    public BuildingSeed? FindBuilding(string? id)
    {
        return _map.Buildings.FirstOrDefault(b => b.Id == id);
    }

    // The building the agent is in, or null when it is on the road.
    private string? Here(Resident r)
    {
        var building = _map.Buildings.FirstOrDefault(b => b.X == r.Pos.X && b.Y == r.Pos.Y);
        return building?.Id;
    }

    public TickOccurred Advance()
    {
        _tick++;
        if (Now.Hour == 0 && Now.Minute == 0)
            Restock();

        // Agents on the way walk one cell per tick. A Move is answered when the agent arrives.
        foreach (var r in Residents.Values)
        {
            if (r.Travel == null)
                continue;
            r.Pos = r.Route.Dequeue();
            if (r.Route.Count == 0)
            {
                Reply(r, r.Travel, null);
                r.Travel = null;
            }
        }
        return Now;
    }

    public void Handle(ActionRequested request)
    {
        if (!Residents.ContainsKey(request.AgentId))
            return;
        var r = Residents[request.AgentId];
        if (r.Travel != null)
        {
            Reply(r, request, "You are still on your way.");
            return;
        }
        if (request.Type != ActionType.Sleep && r.Status == AgentStatus.Sleeping)
            r.Status = AgentStatus.Active;

        string? error = null;
        switch (request.Type)
        {
            case ActionType.Idle: break;
            case ActionType.Move: error = Move(r, request); break;
            case ActionType.Work: error = Work(r); break;
            case ActionType.Buy: error = Buy(r, request); break;
            case ActionType.Eat: error = Eat(r, request); break;
            case ActionType.Sleep: error = Sleep(r); break;
            case ActionType.Talk: error = Talk(r, request); break;
            case ActionType.Transfer: error = Transfer(r, request); break;
            default: error = request.Type + " is not supported."; break;
        }

        if (r.Travel == null) // a Move that has just started is answered later
            Reply(r, request, error);
    }

    private string? Move(Resident r, ActionRequested request)
    {
        var building = FindBuilding(request.TargetId);
        if (building == null)
            return "Unknown place.";
        var path = FindPath(r.Pos, new Point(building.X, building.Y));
        if (path == null)
            return "There is no road there.";
        if (path.Count == 0)
            return null; // already there
        r.Route = new Queue<Point>(path);
        r.Travel = request;
        return null;
    }

    private string? Work(Resident r)
    {
        var job = _map.Jobs.FirstOrDefault(j => j.Id == r.Seed.JobId);
        if (job == null)
            return "You have no job.";
        if (Here(r) != job.BuildingId)
            return "You are not at your workplace.";
        if (!job.IsOnShift(Now.Hour))
            return "It is not your shift.";
        if (r.PaidDay < Now.Day) // the wage is paid once a day
        {
            r.PaidDay = Now.Day;
            r.Money += job.Wage;
            AddTransaction(Guid.Empty, r.Seed.Id, job.Wage, "Wage", job.Title);
        }
        return null;
    }

    private string? Buy(Resident r, ActionRequested request)
    {
        var shop = FindBuilding(request.TargetId);
        if (shop == null || Here(r) != shop.Id)
            return "You are not in that shop.";
        if (!shop.IsOpen(Now.Hour))
            return "The shop is closed.";
        int quantity = Math.Max(1, request.Quantity);
        var stock = _stock.FirstOrDefault(s => s.ShopId == shop.Id && s.Item == request.ItemId);
        if (stock == null || stock.Quantity < quantity)
            return "Out of stock.";
        decimal price = stock.Price * quantity;
        if (r.Money < price)
            return "Not enough money.";

        r.Money -= price;
        stock.Quantity -= quantity;
        r.Inventory[stock.Item] = r.Inventory.GetValueOrDefault(stock.Item) + quantity;
        AddTransaction(r.Seed.Id, Guid.Empty, price, "Purchase", quantity + " " + stock.Item);
        return null;
    }

    private string? Eat(Resident r, ActionRequested request)
    {
        int quantity = Math.Max(1, request.Quantity);
        if (request.ItemId == null || r.Inventory.GetValueOrDefault(request.ItemId) < quantity)
            return "You don't have that.";
        r.Inventory[request.ItemId] -= quantity;
        return null;
    }

    private string? Sleep(Resident r)
    {
        if (Here(r) != r.Seed.HomeId)
            return "You can only sleep at home.";
        r.Status = AgentStatus.Sleeping;
        return null;
    }

    private string? Talk(Resident r, ActionRequested request)
    {
        var other = FindResident(request.TargetId);
        if (other == null || other.Pos != r.Pos)
            return "That person is not here.";
        return null;
    }

    private string? Transfer(Resident r, ActionRequested request)
    {
        var other = FindResident(request.TargetId);
        if (other == null || other == r)
            return "Unknown person.";
        if (request.Amount <= 0 || r.Money < request.Amount)
            return "Not enough money.";
        r.Money -= request.Amount;
        other.Money += request.Amount;
        AddTransaction(r.Seed.Id, other.Seed.Id, request.Amount, "Transfer", request.Say);
        return null;
    }

    private Resident? FindResident(string? id)
    {
        if (Guid.TryParse(id, out Guid guid) && Residents.ContainsKey(guid))
            return Residents[guid];
        return null;
    }

    // A town event from the web page. Some events change the world; the agents get the text with the effect.
    public string ApplyEvent(string description)
    {
        string text = description.ToLower();
        bool bank = text.Contains("bank") && (text.Contains("collaps") || text.Contains("crash") || text.Contains("bankrut"));
        if (!bank)
            return description;

        // Everyone loses 30% of their money (we have no bank accounts, so it comes out of their savings).
        foreach (var r in Residents.Values)
        {
            decimal lost = Math.Round(r.Money * 0.3m, 2);
            if (lost <= 0)
                continue;
            r.Money -= lost;
            AddTransaction(r.Seed.Id, Guid.Empty, lost, "BankLoss", "bank collapse");
        }
        return description + " Everyone lost 30% of their savings.";
    }

    // Every night the shops get their goods back.
    private void Restock()
    {
        _stock.Clear();
        foreach (var s in _map.Stock)
            _stock.Add(new ShopItem { ShopId = s.BuildingId, Item = s.Item, Price = s.Price, Quantity = s.Quantity });
    }

    private void Reply(Resident r, ActionRequested request, string? error)
    {
        if (r.Money <= 0)
            r.Status = AgentStatus.Bankrupt;
        else if (r.Status == AgentStatus.Bankrupt)
            r.Status = AgentStatus.Active;
        var delta = new AgentStateDelta(r.Money, r.Pos.X, r.Pos.Y, Here(r), r.Status);
        var result = new ActionResult(r.Seed.Id, request.RequestId, error == null, error, delta);
        Outbox.Add(new OutMessage(Subjects.ActionResult, result));
    }

    private void AddTransaction(Guid from, Guid to, decimal amount, string kind, string? memo)
    {
        var tx = new TransactionCompleted(Guid.NewGuid(), from, to, amount, kind, memo, _tick);
        Outbox.Add(new OutMessage(Subjects.Transaction, tx));
    }

    // Shortest way along the roads (breadth-first search). Start and end can be buildings.
    // Returns the cells to walk through (without the start), or null if there is no way.
    public List<Point>? FindPath(Point start, Point end)
    {
        var cameFrom = new Dictionary<Point, Point>();
        var queue = new Queue<Point>();
        cameFrom[start] = start;
        queue.Enqueue(start);
        int[] dx = { 0, 1, 0, -1 };
        int[] dy = { 1, 0, -1, 0 };

        while (queue.Count > 0)
        {
            var current = queue.Dequeue();
            if (current == end)
            {
                var path = new List<Point>();
                while (current != start)
                {
                    path.Insert(0, current);
                    current = cameFrom[current];
                }
                return path;
            }
            for (int i = 0; i < 4; i++)
            {
                var next = new Point(current.X + dx[i], current.Y + dy[i]);
                bool canGo = next == end || IsRoad(next.X, next.Y); // only roads, but we may enter the target
                if (canGo && !cameFrom.ContainsKey(next))
                {
                    cameFrom[next] = current;
                    queue.Enqueue(next);
                }
            }
        }
        return null;
    }
}
