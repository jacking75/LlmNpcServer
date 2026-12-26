using System.Globalization;
using System.Text.Json.Nodes;
using Npc.Contracts;
using Npc.Host;
using Npc.Host.World;
using Npc.Tests.Runtime;
using Npc.World;

namespace Npc.Tests.World;

/// <summary>V2-504 — 관심이 오가도 사람도 돈도 물건도 생기거나 사라지지 않는다.</summary>
[Trait("Category", "Determinism")]
[Collection(AllocationCollection.Name)]
public sealed class WorldFidelityTests : IDisposable
{
    private static readonly string[] s_zones = ["town_center", "farmlands", "riverside", "highland"];

    private readonly string _dir = Directory.CreateTempSubdirectory("npc-fidelity-").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    /// <summary>존은 도심 – 농지 – 강변 – 고지로 이어진다. 관심에서 먼 만큼 거칠어진다. 새 세계는 첫 틱부터 그렇다.</summary>
    [Fact]
    public void Tier_FollowsTheDistanceFromFocus()
    {
        Town town = Town.Open(200, Fidelity4);
        Assert.Equal(
            [Fidelity.Active, Fidelity.Local, Fidelity.Remote, Fidelity.Aggregate],
            s_zones.Select(z => TierOf(town, z)));
    }

    /// <summary>
    /// 사고팔고 먹고 만드는 와중에 관심이 이리저리 옮겨 다닌다. 등급을 바꾸는 기록은 물건을 옮기기만 하고
    /// 경계 계정(생산·소비)을 지나지 않는다.
    /// </summary>
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void MovingFocus_ConservesEverything(int seed)
    {
        Town town = Open();
        var random = new Random(seed);

        for (int round = 0; round < 24; round++)
        {
            town.Engine.Shock(ShockKind.Focus, ZoneOf(s_zones[random.Next(4)]), on: random.Next(2) == 0, town.Tick);
            town.Riot(seed + round, (int)town.Def.PeriodTicks * 2, perTick: 4);
            Assert.Empty(town.State.CheckInvariants());
        }

        WorldRecord[] moves = [.. town.Journal.Where(r => r.Kind == RecordKind.TierChanged)];
        Assert.All(moves.SelectMany(m => m.Postings), p => Assert.True(p.Account >= 0));
        Assert.Contains(moves, m => (Fidelity)m.Args[1] == Fidelity.Aggregate && !m.Postings.IsEmpty);
        Assert.Contains(moves, m => (Fidelity)m.Args[1] == Fidelity.Active && !m.Postings.IsEmpty);

        // 집계에 들지 않은 주민의 몫은 존 계정에 남아 있지 않다. 남으면 누구 것도 아닌 물건이 된다.
        foreach (string zone in s_zones.Where(z => TierOf(town, z) != Fidelity.Aggregate))
        {
            int account = town.State.ZoneAccount(ZoneOf(zone));
            Assert.All(Enumerable.Range(0, town.State.GoodCount), g => Assert.Equal(0, town.State.Balance(account, g)));
        }
    }

    /// <summary>시간이 흐르지 않은 왕복은 한 사람 한 사람의 주머니까지 그대로다. 관계도 그대로다.</summary>
    [Fact]
    public void ImmediateRoundTrip_ReturnsEachPersonsOwn()
    {
        Town town = Open();
        int zone = ZoneOf("highland");
        int[] people = PeopleOf(town, "highland");
        town.Engine.Shock(ShockKind.Focus, zone, on: true, town.Tick);

        for (int i = 0; i < people.Length; i++)
        {
            town.State.Apply(new WorldRecord
            {
                Seq = town.State.Seq + 1,
                Tick = town.Tick,
                Kind = RecordKind.Moved,
                Args = [0, 0, 0],
                Postings = [new Posting(Boundary.Produced, 1 + (i % 3), -i), new Posting(people[i], 1 + (i % 3), i)],
            });
        }

        town.Go(people[0], "temple");
        town.Go(people[1], "temple");
        town.Engine.Talk(people[0], profession: -1, town.Tick);
        town.Engine.Shock(ShockKind.Focus, zone, on: false, town.Tick);
        town.Collect();
        town.StepTo(NextPeriod(town));
        WorldRecord down = town.Journal.Last(r => r.Kind == RecordKind.TierChanged && r.Args[0] == zone);
        Assert.Equal(Fidelity.Aggregate, (Fidelity)down.Args[1]);

        town.Engine.Shock(ShockKind.Focus, zone, on: true, town.Tick);
        WorldRecord up = town.Collect().Single(r => r.Kind == RecordKind.TierChanged && r.Args[0] == zone);

        Assert.Equal(Pockets(down, people, -1), Pockets(up, people, 1));
        Assert.NotEmpty(Pockets(up, people, 1));
        Assert.True(town.State.Affinity(people[0], people[1]) > 0);
    }

    /// <summary>먼 존도 산다. 먹고 만들고 돈이 돌되, 전부 생산과 소비로 센다.</summary>
    [Fact]
    public void DistantZones_KeepLiving()
    {
        Town town = Open();
        (long, long) before = (town.State.Totals(town.Good("wheat")).Produced, Eaten(town));
        town.StepTo(town.Tick + (town.Def.DayTicks * 2));

        Assert.Contains(town.Journal, r => r.Kind == RecordKind.RemoteStepped && !r.Postings.IsEmpty);
        Assert.Contains(town.Journal, r => r.Kind == RecordKind.AggregateStepped && !r.Postings.IsEmpty);
        Assert.True(town.State.Totals(town.Good("wheat")).Produced > before.Item1);
        Assert.True(Eaten(town) > before.Item2);
        Assert.Empty(town.State.CheckInvariants());
    }

    /// <summary>
    /// 먼 존들이 한 틱에 같이 셈하지 않는다. 마감에 몰려 있을 때 5만 명 세계의 그 틱이 틱 간격의 몇 배였다.
    /// </summary>
    [Fact]
    public void DistantZones_TakeTurns()
    {
        Town town = Town.Open(200, AllButTheCenterFolded);
        town.StepTo(town.Def.DayTicks);
        WorldRecord[] steps = [.. town.Journal.Where(r => r.Kind == RecordKind.AggregateStepped)];

        Assert.Equal(steps.Length, steps.Select(r => r.Tick).Distinct().Count());
        Assert.Equal(3, steps.Select(r => r.Args[0]).Distinct().Count());
        Assert.All(steps.GroupBy(r => r.Args[0]), zone => Assert.All(
            zone.Zip(zone.Skip(1)), pair => Assert.Equal(town.Def.Fidelity!.AggregateStepTicks, pair.Second.Tick - pair.First.Tick)));
    }

    /// <summary>
    /// 농지 사람들은 농지의 밭이 비었다고 관심 존의 것을 거두지 않는다. 대조군은 같은 밭이 농지에 있을 때다.
    /// </summary>
    [Theory]
    [InlineData("temple", false)]
    [InlineData("wheat_farm", true)]
    public void DistantPeople_HarvestOnlyNearby(string place, bool harvested)
    {
        Town town = Town.Open(200, json =>
        {
            AllButTheCenterFolded(json);
            JsonArray sources = json["sources"]!.AsArray();
            (sources[0]!["stock"], sources[0]!["max"], sources[0]!["perDay"]) = (1, 1, 1);
            (sources[2]!["item"], sources[2]!["places"]) = ("wheat", new JsonArray(place));
        });
        town.StepTo(town.Def.DayTicks);
        int other = town.State.SourceAccount(2);

        Assert.Equal(harvested, town.Journal.Any(
            r => r.Kind == RecordKind.AggregateStepped && r.Postings.Any(p => p.Account == other && p.Amount < 0)));
    }

    /// <summary>경계에서 관심이 흔들려도 한 주기 안에서 오르내리지 않는다. 내리는 것은 주기 마감에서만 한다.</summary>
    [Fact]
    public void FlickeringFocus_DoesNotThrash()
    {
        Town town = Open();
        int zone = ZoneOf("highland");
        town.Engine.Shock(ShockKind.Focus, zone, on: true, town.Tick);
        int from = town.Journal.Count + town.Collect().Count;

        for (int i = 0; i < 10; i++)
        {
            town.Engine.Shock(ShockKind.Focus, zone, on: i % 2 == 1, town.Tick);
            town.Step();
        }

        Assert.DoesNotContain(town.Journal.Skip(from), r => r.Kind == RecordKind.TierChanged);
        Assert.Equal(Fidelity.Active, TierOf(town, "highland"));
    }

    /// <summary>
    /// 진짜 런타임이 붙은 채로 관심이 세 번 오간다. 내린 주민은 명령을 내지 않고, 돌아온 주민의 주머니는
    /// 원장과 한 칸도 다르지 않다. 처음 재고를 두 번 세어, 등급이 처음 바뀔 때 농부마다 돈과 빵이 생긴 적이 있다.
    /// </summary>
    [Fact]
    public async Task Runtime_FollowsTheFocus()
    {
        string sim = Path.Combine(_dir, "world.sim.json"), scenario = Path.Combine(_dir, "focus.jsonl");
        JsonObject json = JsonNode.Parse(File.ReadAllText(Town.SimPath))!.AsObject();
        Fidelity4(json);
        File.WriteAllText(sim, json.ToJsonString());
        (int From, int To)[] visits = [(400, 900), (1_500, 2_100), (2_700, 3_200)];
        File.WriteAllLines(scenario, visits.Select(v =>
            $$"""{"at_tick": {{v.From}}, "world": "FocusZone", "target": "highland", "until_tick": {{v.To}}}"""));

        await using NpcHost host = Create(sim, scenario, days: 5);
        await host.RunAsync(CancellationToken.None);
        StandaloneWorld world = host.World!;

        Assert.Empty(world.State.CheckInvariants());
        Assert.Equal(0, host.Snapshot().TimeoutsSynthesized);
        Assert.Equal(0, host.Metrics.Snapshot().Link.EventGaps);
        Assert.Equal(6, world.State.History.Count(h => h.Kind == HistoryKind.TierChanged && h.Tick > 300 && h.Target == ZoneOf("highland")));

        int away = 0;

        for (int i = 0; i < world.State.Residents.Length; i++)
        {
            if (world.State.TierOf(i) > Fidelity.Local)
            {
                away++;
                continue;
            }

            for (int good = 0; good < world.State.GoodCount; good++)
            {
                int pocket = host.Store.Inventory[(i * host.Store.InventoryStride) + world.Definition.Goods[good].Value];
                Assert.Equal(world.ToldOf(i, good), pocket);
                Assert.Equal(world.State.Balance(i, good), pocket + world.UntoldOf(i, good));
            }
        }

        Assert.True(away > 0);
    }

    // ── 도우미 ───────────────────────────────────────────────────

    private static Town Open()
    {
        Town town = Town.Open(200, Fidelity4);
        town.StepTo(town.Def.PeriodTicks);
        return town;
    }

    private static void Fidelity4(JsonObject json) => json["fidelity"] = new JsonObject
    {
        ["focusZones"] = new JsonArray("town_center"),
        ["remoteStepMinutes"] = 120,
        ["aggregateStepMinutes"] = 120,
    };

    private static void AllButTheCenterFolded(JsonObject json) => json["fidelity"] = new JsonObject
    {
        ["focusZones"] = new JsonArray("town_center"),
        ["localHops"] = 0,
        ["remoteHops"] = 0,
    };

    private static NpcHost Create(string sim, string scenario, int days)
    {
        string[] args =
        [
            "--loopback", "--no-llm", "--max-speed", "--no-dashboard", "--npcs", "200", "--time-scale", "1200",
            "--days", days.ToString(CultureInfo.InvariantCulture), "--masterdata", Town.MasterDataPath,
            "--planstore", Path.Combine(Town.Root, "planstore"), "--world", sim, "--scenario", scenario,
        ];
        Assert.True(HostOptions.TryParse(args, out HostOptions options, out string? error), error);
        Assert.True(options.TryResolvePaths(out options, out error), error);
        return NpcHost.Create(options, TextWriter.Null);
    }

    private static int ZoneOf(string id)
    {
        Assert.True(Town.Data.Zones.TryGet(id, out var zone));
        return zone.Code.Value;
    }

    private static int[] PeopleOf(Town town, string zone) =>
        [.. Enumerable.Range(0, town.State.Residents.Length).Where(i => town.State.Residents[i].Zone.Value == ZoneOf(zone))];

    private static Fidelity TierOf(Town town, string zone) => town.State.TierOf(PeopleOf(town, zone)[0]);

    private static long NextPeriod(Town town) => ((town.Tick / town.Def.PeriodTicks) + 1) * town.Def.PeriodTicks;

    private static long Eaten(Town town) =>
        town.State.Totals(town.Good("bread")).Consumed + town.State.Totals(town.Good("vegetable")).Consumed;

    private static (int, int, int)[] Pockets(WorldRecord record, int[] people, int sign) =>
        [.. record.Postings.Where(p => people.Contains(p.Account)).Select(p => (p.Account, p.Good, p.Amount * sign)).Order()];
}
