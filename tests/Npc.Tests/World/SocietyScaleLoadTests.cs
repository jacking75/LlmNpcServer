using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Npc.Host;
using Npc.Host.Metrics;
using Npc.Host.World;
using Npc.Studio.Services;
using Npc.Tests.Runtime;
using Npc.WorldSpec.Runs;

namespace Npc.Tests.World;

/// <summary>
/// V2-506 — 주민 1천·5천·1만에서 사흘 동안 실제로 무슨 일이 얼마나 있고, 그것을 들여다보는 데 얼마가 드는가.
/// <c>docs/measurements/v2/society_scale.csv</c> 와 <c>society_questions.csv</c> 를 덮어쓴다.
///
/// 질문은 드라이버 스레드가 틱 끝에 하나씩 답한다. 그래서 질문 하나가 한 틱(100ms)보다 싸야 하고, 화면이 몇이든
/// Studio 가 1초에 보내는 수의 상한을 곱한 것이 구경의 최대 비용이다.
/// </summary>
[Trait("Category", "Load")]
[Collection(AllocationCollection.Name)]
public sealed class SocietyScaleLoadTests
{
    private const int TimeScale = 120;
    private const int Asked = 30;

    /// <summary>한 틱. 질문 하나가 이것을 넘으면 세계가 밀린다.</summary>
    private const double TickMs = 100;

    private const string ScaleHeader =
        "residents,mode,active,local,remote,aggregate,ticks,npc_p99_ms,npc_over_20ms,world_p50_ms,world_p99_ms,world_max_ms,"
        + "records_per_tick,talks_per_resident,helps_per_resident,trades_per_resident,refused_per_resident,relations_per_resident,"
        + "history_rows,run_files_mb,open_people_ms";

    private const string QuestionHeader = "residents,mode,question,asked,p50_ms,max_ms,answer_kb,driver_ms_per_s_at_cap";

    [Theory]
    [InlineData(1_000, false)]
    [InlineData(5_000, false)]
    [InlineData(10_000, false)]
    [InlineData(10_000, true)]
    public async Task WatchingTheTown_FitsInTheTick(int people, bool focused)
    {
        string root = Directory.CreateTempSubdirectory("npc-society-scale-").FullName;

        try
        {
            string masterData = people > 1_000 ? WorldCostLoadTests.Crowd(root, people) : Town.MasterDataPath;
            string rules = focused ? FocusOn(root, "highland") : Town.SimPath;
            string report = Path.Combine(root, "run", RunFiles.Simulation);
            string mode = focused ? "focus" : "all";
            string[] args =
            [
                "--loopback", "--no-llm", "--no-dashboard", "--max-speed", "--days", "3",
                "--time-scale", TimeScale.ToString(CultureInfo.InvariantCulture), "--npcs", people.ToString(CultureInfo.InvariantCulture),
                "--masterdata", masterData, "--planstore", Path.Combine(Town.Root, "planstore"), "--world", rules, "--world-report", report,
            ];
            Assert.True(HostOptions.TryParse(args, out HostOptions options, out string? error), error);
            Assert.True(options.TryResolvePaths(out options, out error), error);

            await using NpcHost host = NpcHost.Create(options, TextWriter.Null);
            await host.RunAsync(CancellationToken.None).WaitAsync(TimeSpan.FromMinutes(4));
            host.Report(TextWriter.Null);

            StandaloneWorld world = host.World!;
            TickPanel tick = host.Metrics.Snapshot().Tick;
            Assert.Equal(people, world.State.Residents.Length);

            string folder = Path.GetDirectoryName(report)!;
            WorldScale scale = WorldScale.Read(folder)!;
            var opening = Stopwatch.StartNew();
            RelationGraph graph = RelationGraph.Of(WorldResidents.Read(Path.Combine(folder, RunFiles.Residents)));
            opening.Stop();

            // 주민이 열 배여도 그리는 선은 그대로다.
            Assert.True(graph.Ties.Length <= RelationGraph.MaxTies);
            Assert.True(graph.Total > graph.Ties.Length);

            Save("society_scale.csv", ScaleHeader, $"{people},{mode},",
            [
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"{people},{mode},{Tier("Active")},{Tier("Local")},{Tier("Remote")},{Tier("Aggregate")},{tick.Ticks},{tick.P99Ms},{tick.Overruns},"
                    + $"{scale.Timing.CostP50Ms:0.###},{scale.Timing.CostP99Ms:0.###},{scale.Timing.CostMaxMs:0.###},{(double)scale.Records / scale.Ticks:0.#},"
                    + $"{Each(scale.Talks)},{Each(scale.Helps)},{Each(scale.Trades)},{Each(scale.Refused)},{Each(scale.Relations)},{scale.Facts},"
                    + $"{Directory.EnumerateFiles(folder).Sum(f => new FileInfo(f).Length) / 1e6:0.#},{opening.Elapsed.TotalMilliseconds:0}"),
            ]);

            MeasureQuestions(world, people, mode, graph);

            int Tier(string name) => scale.Tiers.GetValueOrDefault(name);
            string Each(long total) => ((double)total / people).ToString("0.##", CultureInfo.InvariantCulture);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    /// <summary>화면이 묻는 것을 끝난 세계에 다시 묻는다. 드라이버가 쓸 시간만 잰다. 직렬화와 전송은 다른 스레드의 일이다.</summary>
    private static void MeasureQuestions(StandaloneWorld world, int people, string mode, RelationGraph graph)
    {
        long last = world.State.Seq, facts = world.State.HistoryCount;
        int busiest = world.IndexOf(graph.Ties[0].A), who = graph.Ties[0].A;
        var rows = new List<string>();

        foreach ((string name, Func<object> read) in new (string, Func<object>)[]
        {
            ("status", world.Status),
            ("economy", world.Economy),
            ("series", world.Series),
            ("ledger_page", () => world.Ledger(last - 40, 40, null, null)),
            ("ledger_filter", () => world.Ledger(last - 8_192, 40, who, null)),
            ("history_first", () => world.History(Math.Max(0, facts - 500), 500, null)),
            ("history_next", () => world.History(facts, 500, null)),
            ("resident", () => world.Resident(busiest)),
            ("decisions_of_one", () => world.Decisions(last - 8_192, 500, who)),
        })
        {
            var costs = new double[Asked];
            object answer = read();

            for (int i = 0; i < Asked; i++)
            {
                long started = Stopwatch.GetTimestamp();
                answer = read();
                costs[i] = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
            }

            Array.Sort(costs);
            Assert.True(costs[^1] < TickMs, $"{people}명 · {name}: 질문 하나에 {costs[^1]:0.#}ms");
            rows.Add(string.Create(
                CultureInfo.InvariantCulture,
                $"{people},{mode},{name},{Asked},{costs[Asked / 2]:0.###},{costs[^1]:0.###},"
                + $"{JsonSerializer.SerializeToUtf8Bytes(answer, EconomyReport.Json).Length / 1024.0:0.#},{costs[Asked / 2] * LiveClient.QuestionsPerSecond:0.##}"));
        }

        Save("society_questions.csv", QuestionHeader, $"{people},{mode},", rows);
    }

    /// <summary>한 지역만 자세히 셈하는 규칙. 나머지는 거리에 따라 한 사람씩 가끔, 또는 한 덩어리로 셈한다.</summary>
    private static string FocusOn(string root, string zone)
    {
        JsonNode json = JsonNode.Parse(File.ReadAllText(Town.SimPath))!;
        json["fidelity"] = new JsonObject { ["focusZones"] = new JsonArray(zone), ["localHops"] = 0, ["remoteHops"] = 1 };
        string path = Path.Combine(root, "world.sim.json");
        File.WriteAllText(path, json.ToJsonString());
        return path;
    }

    private static void Save(string name, string header, string mine, IEnumerable<string> rows)
    {
        string path = TestPaths.At("docs", "measurements", "v2", name);
        string[] others = File.Exists(path) ? [.. File.ReadLines(path).Skip(1).Where(l => !l.StartsWith(mine, StringComparison.Ordinal))] : [];
        File.WriteAllLines(path, [header, .. others.Concat(rows)
            .OrderBy(l => int.Parse(l.AsSpan(0, l.IndexOf(',', StringComparison.Ordinal)), CultureInfo.InvariantCulture))
            .ThenBy(l => l.Split(',')[1], StringComparer.Ordinal)]);
    }
}
