using System.Globalization;
using System.Text.Json.Nodes;
using Npc.Host;
using Npc.Host.World;
using Npc.MasterData;
using Npc.Tests.Runtime;
using Npc.WorldSpec.Runs;
using Npc.WorldSpec.Scenarios;

namespace Npc.Tests.World;

/// <summary>
/// 같은 마을의 세 회차. 평소, 셋째 날부터 이틀 길이 막혔다 열린 것, 막힌 채로 끝난 것.
/// 한 회차가 2초쯤이라 여기서 한 번만 돌리고 시험은 읽기 모델만 본다.
/// </summary>
public sealed class SupplyFixture : IAsyncLifetime
{
    /// <summary>길이 막힌 이튿날. 비축이 떨어져 부족이 드러나는 날이다.</summary>
    public const int Shortage = 3;

    /// <summary>길이 열린 이튿날.</summary>
    public const int After = 5;

    private const int Closes = 14_400;
    private const int Reopens = 28_800;

    internal TownDays Usual { get; private set; } = null!;

    internal TownDays Reopened { get; private set; } = null!;

    internal TownDays NeverReopened { get; private set; } = null!;

    /// <summary><see cref="Reopened"/> 와 같은 회차에서 관계만 껐다.</summary>
    internal TownDays Strangers { get; private set; } = null!;

    public async Task InitializeAsync()
    {
        const string Close = """{"at_tick": 14400, "world": "CloseRoute", "target": "farm_road" """;

        Usual = await RunAsync(null);
        Reopened = await RunAsync(string.Create(CultureInfo.InvariantCulture, $$"""{{Close}}, "until_tick": {{Reopens}}}"""));
        NeverReopened = await RunAsync(Close + "}");
        Strangers = await RunAsync(string.Create(CultureInfo.InvariantCulture, $$"""{{Close}}, "until_tick": {{Reopens}}}"""), social: false);
        Assert.Equal(Closes, 2 * Usual.DayTicks);
    }

    public Task DisposeAsync() => Task.CompletedTask;

    private static async Task<TownDays> RunAsync(string? scenario, bool social = true)
    {
        string path = Path.GetTempFileName(), sim = Path.GetTempFileName();

        try
        {
            JsonObject rules = JsonNode.Parse(File.ReadAllText(Town.SimPath))!.AsObject();
            rules["features"]!["social"] = social;
            File.WriteAllText(sim, rules.ToJsonString());
            File.WriteAllText(path, scenario ?? string.Empty);
            string[] args =
            [
                "--loopback", "--no-llm", "--max-speed", "--no-dashboard", "--npcs", "100", "--time-scale", "120", "--days", "6",
                "--masterdata", Town.MasterDataPath, "--planstore", Path.Combine(Town.Root, "planstore"),
                "--world", sim, "--scenario", path,
            ];
            Assert.True(HostOptions.TryParse(args, out HostOptions options, out string? error), error);
            Assert.True(options.TryResolvePaths(out options, out error), error);

            await using NpcHost host = NpcHost.Create(options, TextWriter.Null);
            await host.RunAsync(CancellationToken.None);

            // 규칙이 깨졌거나 이벤트가 샌 회차의 수치로 인과를 말하지 않는다.
            Assert.Empty(host.World!.State.CheckInvariants());
            Assert.Equal(0, host.Snapshot().TimeoutsSynthesized);
            Assert.Equal(0, host.Metrics.Snapshot().Link.EventGaps);

            return new TownDays(
                host.World.Definition.DayTicks, host.World.Series(), host.World.Trips(), host.World.Refusals(),
                host.World.Social(), host.World.History(0, StandaloneWorld.MaxPage, null).Entries, Decisions(host.World));
        }
        finally
        {
            File.Delete(path);
            File.Delete(sim);
        }
    }

    private static List<DecisionView> Decisions(StandaloneWorld world)
    {
        var all = new List<DecisionView>();
        DecisionPage page;
        long after = 0;

        do
        {
            page = world.Decisions(after, StandaloneWorld.MaxPage, null);
            all.AddRange(page.Decisions);
            after = page.Next;
        }
        while (after < page.Last);

        return all;
    }
}

/// <summary>한 회차의 날마다의 수치.</summary>
internal sealed record TownDays(
    long DayTicks, SeriesView Series, IReadOnlyList<TripView> Trips, IReadOnlyList<RefusalView> Refusals,
    SocialView Social, IReadOnlyList<HistoryView> History, IReadOnlyList<DecisionView> Decisions)
{
    private IEnumerable<SeriesPoint> Of(int day) => Series.Points.Where(p => (p.Tick - 1) / DayTicks == day);

    public double Price(int day, string good) => Of(day).Average(p => p.Prices[Market(good)]);

    public int LowestStock(int day, string good) => Of(day).Min(p => p.Stocks[Market(good)]);

    public long Eaten(int day, string good) => Of(day).Sum(p => p.Consumed[Series.Goods.ToList().IndexOf(good)]);

    /// <summary>NPC 가 낸 이동 명령의 수. 원장이 아니라 행동이다.</summary>
    public int TripsTo(int day, string profession, params string[] places) =>
        Trips.Where(t => t.Day == day && t.Profession == profession && places.Contains(t.Place)).Sum(t => t.Count);

    public int Refused(int day, string profession, string good) =>
        Refusals.Where(r => r.Day == day && r.Profession == profession && r.Good == good).Sum(r => r.Count);

    private int Market(string good) => Series.Markets.ToList().IndexOf($"market/{good}");
}

/// <summary>
/// V2-404 (P03 · P06) — 공급이 끊기면 재고·값·행동이 정한 방향으로 바뀌고, 열리면 돌아온다.
/// </summary>
[Collection(AllocationCollection.Name)]
public sealed class WorldSupplyTests(SupplyFixture runs) : IClassFixture<SupplyFixture>
{
    private static readonly string[] s_fields = ["wheat_farm", "vegetable_garden"];

    /// <summary>
    /// 농장 길만 막았다. 빵의 재고가 줄고 값이 오르고 덜 먹는다. 원장만 바뀌고 주민이 하던 대로면 실패다 —
    /// 장에 덜 가고 들에 더 나가는 것을 이동 명령으로 센다.
    /// </summary>
    [Fact]
    public void ClosedRoad_ChangesStockPriceAndWhatPeopleDo()
    {
        const int Day = SupplyFixture.Shortage;
        (TownDays usual, TownDays closed) = (runs.Usual, runs.Reopened);

        Assert.True(closed.LowestStock(Day, "bread") < usual.LowestStock(Day, "bread") / 2);
        Assert.True(closed.Price(Day, "bread") > usual.Price(Day, "bread") * 1.5);
        Assert.True(closed.Eaten(Day, "bread") < usual.Eaten(Day, "bread") / 2);
        Assert.True(closed.Eaten(Day, "vegetable") > usual.Eaten(Day, "vegetable"));

        Assert.True(closed.TripsTo(Day, "villager", s_fields) > usual.TripsTo(Day, "villager", s_fields) * 1.2);
        Assert.True(closed.TripsTo(Day, "villager", "market") < usual.TripsTo(Day, "villager", "market"));
        Assert.True(closed.Refused(Day, "villager", "bread") > usual.Refused(Day, "villager", "bread"));
    }

    /// <summary>막히기 전까지는 두 회차가 같다. 다르면 위의 차이가 길 때문이라고 말할 수 없다.</summary>
    [Fact]
    public void BeforeTheRoadCloses_NothingDiffers()
    {
        Assert.Equal(
            runs.Usual.Trips.Where(t => t.Day < SupplyFixture.Shortage - 1),
            runs.Reopened.Trips.Where(t => t.Day < SupplyFixture.Shortage - 1));
        Assert.Equal(runs.Usual.Eaten(1, "bread"), runs.Reopened.Eaten(1, "bread"));
    }

    /// <summary>
    /// 길이 열리면 돌아온다. 대조 — 열지 않은 회차는 같은 날에도 돌아오지 않았다. 그러니 저절로 나은 것이 아니다.
    /// </summary>
    [Fact]
    public void ReopenedRoad_BringsTheTownBack()
    {
        const int Day = SupplyFixture.After;
        double usualPrice = runs.Usual.Price(Day, "bread");
        int usualTrips = runs.Usual.TripsTo(Day, "villager", s_fields);
        long usualEaten = runs.Usual.Eaten(Day, "bread");

        Assert.InRange(runs.Reopened.Price(Day, "bread"), usualPrice * 0.75, usualPrice * 1.25);
        Assert.InRange(runs.Reopened.TripsTo(Day, "villager", s_fields), usualTrips * 0.9, usualTrips * 1.1);

        // 위쪽은 묶지 않는다. 막힌 동안 곳간에 쌓인 밀이 한꺼번에 구워져 며칠은 평소보다 많이 먹는다.
        Assert.True(runs.Reopened.Eaten(Day, "bread") > usualEaten * 0.75);

        Assert.True(runs.NeverReopened.Price(Day, "bread") > usualPrice * 1.5);
        Assert.True(runs.NeverReopened.TripsTo(Day, "villager", s_fields) > usualTrips * 1.2);
        Assert.True(runs.NeverReopened.Eaten(Day, "bread") < usualEaten / 2);
    }

    /// <summary>
    /// V2-502 — 값이 같으면 시장보다 아는 장사꾼에게 산다. 대조 — 관계만 끈 같은 회차에는 그런 결정이 하나도 없고,
    /// 첫 그런 결정이 나오기 전까지 두 회차의 결정은 똑같다. 갈라진 까닭이 관계뿐이라는 뜻이다. 둘 다 LLM 없이 돌았다.
    /// </summary>
    [Fact]
    public void Friendship_DecidesWhoToBuyFrom()
    {
        static bool Friendly(DecisionView d) => d.Because == "Friend";
        static (long, int, string?, string?, string) Choice(DecisionView d) => (d.Tick, d.Npc, d.Got, d.From, d.Outcome);

        DecisionView[] friendly = [.. runs.Reopened.Decisions.Where(Friendly)];
        Assert.NotEmpty(friendly);
        Assert.All(friendly, d => Assert.True(
            d.Affinities[d.Candidates.ToList().FindIndex(c => c.Seller == d.From && c.Good == d.Got)] > 0));

        Assert.DoesNotContain(runs.Strangers.Decisions, Friendly);
        Assert.Equal(0, runs.Strangers.Social.Relations);
        Assert.InRange(runs.Reopened.Social.Fullest, 1, runs.Reopened.Social.MaxRelations);

        long parted = friendly[0].Tick;
        Assert.Equal(
            runs.Strangers.Decisions.Where(d => d.Tick < parted).Select(Choice),
            runs.Reopened.Decisions.Where(d => d.Tick < parted).Select(Choice));
    }

    /// <summary>
    /// V2-502 — 결정 보고서가 까닭을 댄다. 길이 막힌 뒤의 빵 거절과 갈아타기는 막힌 길까지 거슬러 올라가고,
    /// 막히기 전의 것과 막히지 않은 회차의 것은 그 길을 대지 않는다.
    /// </summary>
    [Fact]
    public void Decisions_NameTheClosedRoad()
    {
        static bool Blames(DecisionView d) => d.Upstream.Any(u => u.What == "route:farm_road");
        long closes = runs.Reopened.DayTicks * 2, reopens = runs.Reopened.DayTicks * 4;

        DecisionView[] during = [.. runs.Reopened.Decisions.Where(d => d.Tick > closes && d.Tick <= reopens && d.Wanted == "bread")];
        Assert.Contains(during, d => d.Outcome == "Refused");
        Assert.Contains(during, d => d.Because == "Substitute");
        Assert.All(during.Where(d => d.Because != "Usual"), d => Assert.True(Blames(d)));
        Assert.DoesNotContain(runs.Reopened.Decisions, d => (d.Tick < closes || d.Tick > reopens + 1) && Blames(d));
        Assert.DoesNotContain(runs.Usual.Decisions, Blames);
    }

    /// <summary>V2-503 — 역사에 원인과 결과가 순서대로 남는다. 막히지 않은 회차의 역사에는 그 길이 없다.</summary>
    [Fact]
    public void History_TellsTheClosureInOrder()
    {
        long Id(string kind, string what) => runs.Reopened.History.First(h => h.Kind == kind && h.What == what).Id;

        long closed = Id("Stopped", "route:farm_road"), dear = Id("PriceHigh", "market/bread");
        long opened = Id("Resumed", "route:farm_road"), normal = Id("PriceNormal", "market/bread");
        Assert.True(closed < dear && dear < opened && opened < normal);
        Assert.DoesNotContain(runs.Usual.History, h => h.What == "route:farm_road");
        Assert.DoesNotContain(runs.NeverReopened.History, h => h.Kind == "Resumed");
    }

    /// <summary>
    /// 표본에 딸린 시나리오가 <c>npc world test</c> 의 길로 통과하고 대조군은 기대가 깨진다.
    /// 회차가 규칙 파일을 안 넘기면 세계 지시가 갈 곳이 없어 서버가 실패한다.
    /// </summary>
    [Theory]
    [InlineData("road-closed", false)]
    [InlineData("road-closed-negative", true)]
    public async Task SampleScenario_PassesThroughTheRunner(string name, bool control)
    {
        string output = Directory.CreateTempSubdirectory("npc-supply-").FullName;

        try
        {
            RunTarget target = RunTarget.Open(Town.MasterDataPath);
            RunRecord run = await WorldRunner.RunAsync(
                new RunRequest
                {
                    Target = target,
                    Output = output,
                    Server = ServerLocator.Find(null, null, AppContext.BaseDirectory),
                    Scenario = ScenarioFile.Load(
                        Path.Combine(Town.Root, "scenarios", $"{name}.jsonl"), Town.Root, MasterDataLoader.Load(target.Masterdata)),
                    Npcs = 40,
                    Days = 6,
                },
                CancellationToken.None);

            ScenarioScore score = ScenarioScorer.Score(run);
            Assert.Equal(control, score.NegativeControl);
            Assert.True(score.Passed, string.Join('\n', score.Verdicts.Select(v => $"{v.Outcome} {v.Expectation.Text}")));
            Assert.True(File.Exists(Path.Combine(output, RunFiles.Simulation)));
        }
        finally
        {
            Directory.Delete(output, recursive: true);
        }
    }
}
