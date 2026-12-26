using Npc.Contracts;
using Npc.Sdk;

namespace EmbeddedGame;

/// <summary>지도의 한 칸. 한 변이 <see cref="Village.CellMeters"/> 다.</summary>
internal readonly record struct Cell(int X, int Y);

/// <summary>게임 캐릭터. 위치와 가방의 주인은 게임이다.</summary>
internal sealed class Character(NpcInfo npc, Cell cell)
{
    public NpcInfo Npc { get; } = npc;

    public Cell Cell { get; set; } = cell;

    /// <summary>아이템별 개수.</summary>
    public Dictionary<ItemId, int> Bag { get; } = npc.Inventory.ToDictionary(s => s.Item, s => s.Count);

    /// <summary>남은 길. 뒤에서부터 꺼낸다.</summary>
    public List<Cell> Path { get; } = [];

    /// <summary>다음 칸까지 걸은 거리.</summary>
    public double Walked { get; set; }

    public int Count(ItemId item) => Bag.GetValueOrDefault(item);
}

/// <summary>
/// 게임의 규칙과 상태. NPC 런타임을 모른다 — 플레이어가 조종하는 캐릭터여도 같은 규칙을 지난다.
///
/// 강이 마을과 밭을 가르고 다리가 하나 있다. 밭의 밀은 유한하고, 시장은 밀을 사들여 빵으로 바꿔 판다.
/// </summary>
internal sealed class Village
{
    public const int CellMeters = 50;

    private const double WalkMetersPerSecond = 2.5;
    private const int StartingBread = 30;
    private const int FieldYield = 200;

    private readonly WorldCatalog _catalog;
    private readonly double _minX;
    private readonly double _minZ;
    private readonly int _riverX;
    private readonly int _bridgeY;
    private readonly int[] _cameFrom;
    private readonly Queue<int> _frontier = new();
    private readonly ItemId _wheat;
    private readonly ItemId _bread;
    private readonly ItemId _coin;

    public Village(WorldCatalog catalog)
    {
        _catalog = catalog;
        _minX = catalog.Places.Min(p => p.Position.X);
        _minZ = catalog.Places.Min(p => p.Position.Z);
        Width = (int)((catalog.Places.Max(p => p.Position.X) - _minX) / CellMeters) + 1;
        Height = (int)((catalog.Places.Max(p => p.Position.Z) - _minZ) / CellMeters) + 1;
        _cameFrom = new int[Width * Height];

        // 강은 마을과 밭의 가운데를 세로로 흐르고, 다리는 시장과 같은 줄에 있다.
        Cell market = CellOf(catalog.Places.First(p => p.Kind == "market").Position);
        Cell field = CellOf(catalog.Places.First(p => p.Kind == "field").Position);
        _riverX = (market.X + field.X) / 2;
        _bridgeY = market.Y;

        _wheat = catalog.Item("wheat").Id;
        _bread = catalog.Item("bread").Id;
        _coin = catalog.Item("coin").Id;

        Characters = catalog.Npcs.ToDictionary(n => n.Id, n => new Character(n, CellOf(catalog.Place(n.Home).Position)));
        CoinsAtStart = Characters.Values.Sum(c => c.Count(_coin)) + MarketCoins;
        BreadAtStart = Characters.Values.Sum(c => c.Count(_bread)) + MarketBread;
    }

    public int Width { get; }

    public int Height { get; }

    public Dictionary<NpcId, Character> Characters { get; }

    public bool BridgeOpen { get; set; } = true;

    /// <summary>밭에 남은 밀.</summary>
    public int FieldWheat { get; private set; } = FieldYield;

    /// <summary>시장에 남은 빵. 밀 하나를 사들이면 하나가 늘어난다.</summary>
    public int MarketBread { get; private set; } = StartingBread;

    /// <summary>시장의 돈.</summary>
    public int MarketCoins { get; private set; } = 200;

    /// <summary>지금까지 거둔 밀.</summary>
    public int Harvested { get; private set; }

    /// <summary>시장이 사들인 밀.</summary>
    public int WheatSold { get; private set; }

    /// <summary>시장이 판 빵.</summary>
    public int BreadSold { get; private set; }

    private int CoinsAtStart { get; }

    private int BreadAtStart { get; }

    /// <summary>
    /// 돈과 물건이 저절로 생기거나 사라지지 않았는가. 명령을 두 번 반영하거나 실패한 거래를 반영하면 깨진다.
    /// </summary>
    public bool LedgerBalances =>
        Characters.Values.Sum(c => c.Count(_coin)) + MarketCoins == CoinsAtStart
        && Characters.Values.Sum(c => c.Count(_wheat)) == Harvested - WheatSold
        && Characters.Values.Sum(c => c.Count(_bread)) + MarketBread == BreadAtStart + WheatSold;

    public bool IsRiver(Cell cell) => cell.X == _riverX && !(BridgeOpen && cell.Y == _bridgeY);

    public bool IsBridge(Cell cell) => cell.X == _riverX && cell.Y == _bridgeY;

    public Cell CellOf(WorldPos position) => new(
        (int)((position.X - _minX) / CellMeters), (int)((position.Z - _minZ) / CellMeters));

    public WorldPos PositionOf(Cell cell) => new(
        (float)(_minX + ((cell.X + 0.5) * CellMeters)), 0, (float)(_minZ + ((cell.Y + 0.5) * CellMeters)));

    /// <summary>새벽에 밭이 다시 자란다.</summary>
    public void Regrow() => FieldWheat = FieldYield;

    /// <summary>길을 찾아 걷기 시작한다. 갈 수 없으면 거짓이고 제자리에 있다.</summary>
    public bool TryWalkTo(Character who, Cell target)
    {
        who.Path.Clear();
        who.Walked = 0;

        if (who.Cell == target)
        {
            return true;
        }

        Array.Fill(_cameFrom, -1);
        _frontier.Clear();
        _frontier.Enqueue(IndexOf(who.Cell));
        _cameFrom[IndexOf(who.Cell)] = IndexOf(who.Cell);

        while (_frontier.TryDequeue(out int index) && _cameFrom[IndexOf(target)] < 0)
        {
            var cell = new Cell(index % Width, index / Width);

            Visit(index, cell with { X = cell.X + 1 });
            Visit(index, cell with { X = cell.X - 1 });
            Visit(index, cell with { Y = cell.Y + 1 });
            Visit(index, cell with { Y = cell.Y - 1 });
        }

        if (_cameFrom[IndexOf(target)] < 0)
        {
            return false;
        }

        for (int at = IndexOf(target); at != IndexOf(who.Cell); at = _cameFrom[at])
        {
            who.Path.Add(new Cell(at % Width, at / Width));
        }

        return true;
    }

    /// <summary>한 틱 걷는다.</summary>
    /// <param name="who">걷는 캐릭터.</param>
    /// <param name="seconds">이 틱에 흐른 게임 초.</param>
    /// <param name="running">뛰는가.</param>
    /// <returns>도착했으면 true, 아직이면 false, 길이 막혔으면 null.</returns>
    public bool? Walk(Character who, double seconds, bool running)
    {
        who.Walked += seconds * WalkMetersPerSecond * (running ? 2 : 1);

        while (who.Path.Count > 0 && who.Walked >= CellMeters)
        {
            Cell next = who.Path[^1];

            if (IsRiver(next))
            {
                who.Path.Clear();
                return null;
            }

            who.Path.RemoveAt(who.Path.Count - 1);
            who.Walked -= CellMeters;
            who.Cell = next;
        }

        return who.Path.Count == 0;
    }

    /// <summary>지금 서 있는 칸에 그 종류의 장소가 있는가.</summary>
    public bool IsAt(Character who, string kind)
    {
        foreach (PlaceInfo place in _catalog.Places)
        {
            if (place.Kind == kind && CellOf(place.Position) == who.Cell)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>밭에서 거둔다. 성공하면 가방이 늘고 밭이 준다.</summary>
    public ActionFailReason Harvest(Character who, ItemId item, int count)
    {
        if (item != _wheat || !IsAt(who, "field"))
        {
            return ActionFailReason.PreconditionFailed;
        }

        if (FieldWheat < count)
        {
            return ActionFailReason.InsufficientResource;
        }

        FieldWheat -= count;
        Harvested += count;
        Add(who, item, count);
        return ActionFailReason.None;
    }

    /// <summary>
    /// 시장에서 거래한다. 시장은 밀을 사들이고 빵을 판다 — 값은 하나에 동전 하나다.
    /// </summary>
    /// <param name="who">거래하는 캐릭터.</param>
    /// <param name="item">물건.</param>
    /// <param name="count">개수.</param>
    /// <param name="change">가방에서 실제로 바뀐 개수. 팔았으면 음수다.</param>
    public ActionFailReason Trade(Character who, ItemId item, int count, out int change)
    {
        change = 0;

        if (!IsAt(who, "market"))
        {
            return ActionFailReason.PreconditionFailed;
        }

        if (item == _wheat)
        {
            if (who.Count(_wheat) < count || MarketCoins < count)
            {
                return ActionFailReason.InsufficientResource;
            }

            change = -count;
            WheatSold += count;
            MarketBread += count;
        }
        else if (item == _bread)
        {
            if (MarketBread < count || who.Count(_coin) < count)
            {
                return ActionFailReason.InsufficientResource;
            }

            change = count;
            BreadSold += count;
            MarketBread -= count;
        }
        else
        {
            return ActionFailReason.Rejected;
        }

        MarketCoins += change;
        Add(who, item, change);
        Add(who, _coin, -change);
        return ActionFailReason.None;
    }

    /// <summary>거래에 쓰는 돈.</summary>
    public ItemId Coin => _coin;

    private static void Add(Character who, ItemId item, int count) => who.Bag[item] = who.Count(item) + count;

    private int IndexOf(Cell cell) => (cell.Y * Width) + cell.X;

    private void Visit(int from, Cell to)
    {
        if (to.X < 0 || to.Y < 0 || to.X >= Width || to.Y >= Height || IsRiver(to) || _cameFrom[IndexOf(to)] >= 0)
        {
            return;
        }

        _cameFrom[IndexOf(to)] = from;
        _frontier.Enqueue(IndexOf(to));
    }
}
