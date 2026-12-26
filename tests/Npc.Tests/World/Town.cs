using System.Collections.Immutable;
using System.Text.Json.Nodes;
using Npc.Contracts;
using Npc.MasterData;
using Npc.World;

namespace Npc.Tests.World;

/// <summary>
/// <c>samples/worlds/market-town</c> 을 엔진에 바로 물린 시험대. 이동은 시험이 정한다 —
/// 세계의 규칙만 볼 때 대역과 런타임을 띄우지 않으려는 것이다.
/// </summary>
internal sealed class Town : IWorldPresence
{
    public const int TimeScale = 600;

    private readonly PoiId[] _place;
    private readonly bool[] _present;
    private readonly uint[] _correlation;

    private Town(WorldState state)
    {
        State = state;
        Engine = new WorldEngine(state, this);
        _place = [.. state.Residents.Select(r => r.Home)];
        _present = [.. state.Residents.Select(_ => true)];
        _correlation = new uint[state.Residents.Length];
    }

    public static string Root { get; } = TestPaths.At("samples", "worlds", "market-town");

    public static string MasterDataPath => Path.Combine(Root, "masterdata");

    public static string SimPath => Path.Combine(Root, "world.sim.json");

    public static MasterDataSet Data { get; } = MasterDataLoader.Load(MasterDataPath);

    private static NpcInstanceTable Instances { get; } =
        NpcInstanceTable.Load(Path.Combine(MasterDataPath, "npc_instances.json"), Data);

    public WorldEngine Engine { get; }

    public WorldState State { get; }

    public WorldDefinition Def => State.Definition;

    public List<WorldRecord> Journal { get; } = [];

    public long Tick { get; private set; }

    public static ImmutableArray<Resident> People(int count) =>
        [.. NpcRoster.Select(Instances, count).Npcs.Select(
            n => new Resident(n.Id, n.Archetype.Value, n.Faction.Value, n.Home, n.Workplace, n.Zone))];

    /// <summary>표본 정의를 고쳐 읽는다.</summary>
    public static WorldDefinition Define(int population, Action<JsonObject>? edit = null)
    {
        JsonObject json = JsonNode.Parse(File.ReadAllText(SimPath))!.AsObject();
        edit?.Invoke(json);
        return WorldDefinitionParser.Parse(json.ToJsonString(), Data, population, TimeScale);
    }

    public static Town Open(int population = 100, Action<JsonObject>? edit = null) =>
        Resume(new WorldState(Define(population, edit), People(population)));

    public static Town Resume(WorldState state)
    {
        var town = new Town(state) { Tick = state.Tick };
        town.Engine.Open(state.Tick);
        town.Collect();
        return town;
    }

    public PoiId PlaceOf(int resident) => _place[resident];

    public bool IsPresent(int resident) => _present[resident];

    public static PoiId Poi(string id) => Data.Pois.TryGet(id, out PoiDef poi) ? poi.Code : throw new KeyNotFoundException(id);

    public static ItemId Item(string id) => Data.Items.TryGet(id, out ItemDef item) ? item.Code : throw new KeyNotFoundException(id);

    public int Good(string id) => Def.GoodOf(Item(id));

    public int Account(string id)
    {
        for (int i = 0; i < Def.Accounts.Length; i++)
        {
            if (Def.Accounts[i].Id == id)
            {
                return State.DeclaredAccount(i);
            }
        }

        throw new KeyNotFoundException(id);
    }

    /// <summary>그 직업의 n 번째 주민.</summary>
    public int Who(string profession, int n = 0)
    {
        Assert.True(Data.Archetypes.TryGet(profession, out ArchetypeDef archetype));

        for (int i = 0; i < State.Residents.Length; i++)
        {
            if (State.Residents[i].Profession == archetype.Code.Value && n-- == 0)
            {
                return i;
            }
        }

        throw new KeyNotFoundException(profession);
    }

    public void Go(int resident, string poi) => _place[resident] = Poi(poi);

    public void Go(int resident, PoiId poi) => _place[resident] = poi;

    /// <summary>다음 상관 ID 로 재고 변경 명령을 낸다. 쓴 상관 ID 를 돌려준다.</summary>
    public uint Change(int resident, string item, int amount)
    {
        uint correlation = ++_correlation[resident];
        Engine.Change(resident, correlation, Item(item), amount, Tick);
        return correlation;
    }

    public uint Begin(int resident, string item, int batches, out int granted)
    {
        uint correlation = ++_correlation[resident];
        granted = Engine.BeginWork(resident, correlation, Item(item), batches, Tick);
        return correlation;
    }

    /// <summary>한 틱을 닫는다. 그 틱에 만든 기록을 돌려준다.</summary>
    public IReadOnlyList<WorldRecord> Step()
    {
        Tick++;
        Engine.Step(Tick);
        return Collect();
    }

    public void StepTo(long tick)
    {
        while (Tick < tick)
        {
            Step();
        }
    }

    public IReadOnlyList<WorldRecord> Collect()
    {
        IReadOnlyList<WorldRecord> batch = Engine.Drain();
        Journal.AddRange(batch);
        return batch;
    }

    /// <summary>
    /// 사람들이 아무 데나 가서 아무거나 한다. 시드가 같으면 같은 회차다.
    /// 규칙이 지켜지는지 볼 때 쓴다 — 그럴듯한 행동일 필요가 없다.
    /// </summary>
    public void Riot(int seed, int ticks, int perTick = 12)
    {
        var random = new Random(seed);
        ImmutableArray<PoiDef> pois = Data.Pois.Pois;

        for (long end = Tick + ticks; Tick < end;)
        {
            for (int n = 0; n < perTick; n++)
            {
                int who = random.Next(State.Residents.Length);
                ItemId item = Def.Goods[random.Next(Def.Goods.Length)];

                switch (random.Next(8))
                {
                    case 0:
                        _place[who] = pois[random.Next(pois.Length)].Code;
                        break;
                    case 1:
                        Engine.BeginWork(who, ++_correlation[who], item, random.Next(1, 12), Tick);
                        break;
                    case 2:
                        // 가끔은 이미 지난 상관 ID 다. 늦게 온 완료와 되풀이가 섞인다.
                        Engine.FinishWork(who, _correlation[who] - (uint)random.Next(2), Tick);
                        break;
                    case 3:
                        Engine.Change(who, ++_correlation[who], item, -random.Next(1, 4), Tick);
                        break;
                    case 4 or 5:
                        Engine.Change(who, ++_correlation[who], item, random.Next(1, 20), Tick);
                        break;
                    case 6:
                        Engine.Change(who, _correlation[who], item, random.Next(-3, 20), Tick);
                        break;
                    default:
                        Engine.Talk(who, random.Next(Data.Archetypes.Count), Tick);
                        break;
                }
            }

            if (random.Next(200) == 0)
            {
                Engine.Shock((ShockKind)random.Next(1, 4), 0, random.Next(2) == 0, Tick);
            }

            Step();
        }
    }
}
