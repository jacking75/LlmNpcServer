using System.Globalization;
using System.Text.Json.Nodes;
using Npc.Host;
using Npc.Host.Metrics;
using Npc.Host.World;
using Npc.MasterData.Authoring;
using Npc.Tests.Runtime;

namespace Npc.Tests.World;

/// <summary>
/// V2-406 — 경제를 켜도 NPC 틱이 그대로인가. <c>docs/measurements/v2/world_cost.csv</c> 를 덮어쓴다.
///
/// 같은 마을을 세계를 끈 채와 켠 채로 번갈아 돌린다. 한쪽을 몰아서 돌리면 기계가 달궈진 것과 세계의 비용이 섞인다.
/// NPC 틱과 경제 갱신은 다른 줄이다 — 앞은 틱 루프 스레드가, 뒤는 게임서버 자리의 드라이버가 쓴다.
///
/// 구간마다 따로 돌고 자기 줄만 바꿔 쓴다. 한 구간은 2분을 넘지 않는다.
/// </summary>
[Trait("Category", "Load")]
[Collection(AllocationCollection.Name)]
public sealed class WorldCostLoadTests
{
    private const int TimeScale = 120;

    private const string Header =
            "residents,pace,world,run,ticks,npc_p50_ms,npc_p99_ms,npc_max_ms,npc_over_20ms,npc_bytes_per_tick,"
            + "npc_alloc_total,npc_last_alloc_tick,"
            + "world_p50_ms,world_p99_ms,world_max_ms,world_bytes_per_tick,records_per_tick";

    [Theory]
    [InlineData(1_000, false, 3)]
    [InlineData(5_000, false, 3)]
    [InlineData(5_000, true, 1)]
    public async Task Economy_LeavesTheNpcTickAlone(int people, bool paced, int runs)
    {
        var rows = new List<string>();
        string big = Directory.CreateTempSubdirectory("npc-world-cost-").FullName;

        try
        {
            string masterData = people > 1_000 ? Crowd(big, people) : Town.MasterDataPath;

            for (int run = 1; run <= runs; run++)
            {
                foreach (bool world in (bool[])[false, true])
                {
                    rows.Add(await MeasureAsync(masterData, people, paced, world, run));
                }
            }
        }
        finally
        {
            Directory.Delete(big, recursive: true);
        }

        string path = TestPaths.At("docs", "measurements", "v2", "world_cost.csv");
        string mine = $"{people},{(paced ? "10hz" : "max")},";
        string[] others = File.Exists(path) ? [.. File.ReadLines(path).Skip(1).Where(l => !l.StartsWith(mine, StringComparison.Ordinal))] : [];
        File.WriteAllLines(path, [Header, .. others.Concat(rows).Order(StringComparer.Ordinal)]);
    }

    private static async Task<string> MeasureAsync(string masterData, int people, bool paced, bool world, int run)
    {
        string[] args =
        [
            "--loopback", "--no-llm", "--no-dashboard", "--time-scale", TimeScale.ToString(CultureInfo.InvariantCulture),
            "--npcs", people.ToString(CultureInfo.InvariantCulture), "--days", paced ? "0" : "1",
            "--masterdata", masterData, "--planstore", Path.Combine(Town.Root, "planstore"),
            .. paced ? Array.Empty<string>() : ["--max-speed"],
            .. world ? ["--world", Town.SimPath] : Array.Empty<string>(),
        ];
        Assert.True(HostOptions.TryParse(args, out HostOptions options, out string? error), error);
        Assert.True(options.TryResolvePaths(out options, out error), error);

        await using NpcHost host = NpcHost.Create(options, TextWriter.Null);
        using var stop = new CancellationTokenSource();

        if (paced)
        {
            // 진짜 10Hz 다. 틱 사이에 쉬므로 캐시가 식고 스레드가 깨어나는 값까지 들어간다.
            stop.CancelAfter(TimeSpan.FromSeconds(60));
        }

        try
        {
            await host.RunAsync(stop.Token).WaitAsync(TimeSpan.FromMinutes(2));
        }
        catch (OperationCanceledException) when (paced)
        {
        }

        TickPanel tick = host.Metrics.Snapshot().Tick;
        WorldStatusView? status = host.World?.Status();

        Assert.Equal(people, host.Snapshot().Npcs);
        Assert.True(tick.Ticks > 500, $"{tick.Ticks}틱만 돌았다");
        Assert.True(tick.P99Ms <= RunVerdict.TickBudgetMs, $"NPC 틱 p99 {tick.P99Ms}ms");

        // v1 의 규칙 그대로다. 누계에는 첫 실행의 비용이 한 번 섞이므로 후반부에 할당이 없는지를 본다.
        // 페이싱을 켜면 틱마다 스레드가 옮겨 다녀 새 스레드의 첫 진입 비용이 조금 섞인다(LoadMatrixTests).
        long last = host.Metrics.LastAllocatingTick;
        Assert.True(
            paced ? tick.BytesPerTick <= 8 : last * 2 < tick.Ticks,
            $"{people}명 · 세계 {world}: 틱 안의 할당 {host.Metrics.AllocatedInTicks}B, 마지막은 {last}틱");
        Assert.Empty(status?.Broken ?? []);

        return string.Create(
            CultureInfo.InvariantCulture,
            $"{people},{(paced ? "10hz" : "max")},{(world ? "on" : "off")},{run},{tick.Ticks},{tick.P50Ms},{tick.P99Ms},{tick.MaxMs},"
            + $"{tick.Overruns},{tick.BytesPerTick},{host.Metrics.AllocatedInTicks},{last},{status?.CostP50Ms:0.###},{status?.CostP99Ms:0.###},{status?.CostMaxMs:0.###},"
            + $"{status?.CostBytesPerTick},{(status is null ? null : (double)status.Seq / status.Tick):0.#}");
    }

    /// <summary>표본 마을에 사람을 더 채운다. 장소의 정원만 늘리고 규칙은 그대로다 — 경제는 인구에 맞춰 는다.</summary>
    internal static string Crowd(string root, int people)
    {
        string dir = Path.Combine(root, "masterdata");

        foreach (string file in Directory.EnumerateFiles(Town.MasterDataPath, "*", SearchOption.AllDirectories))
        {
            string target = Path.Combine(dir, Path.GetRelativePath(Town.MasterDataPath, file));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target);
        }

        foreach ((string name, string list) in ((string, string)[])[("pois.json", "pois"), ("zones.json", "zones")])
        {
            string path = Path.Combine(dir, name);
            JsonNode json = JsonNode.Parse(File.ReadAllText(path))!;

            foreach (JsonNode? row in json[list]!.AsArray())
            {
                row!["capacity"] = (int)row["capacity"]! * people / 1_000;
            }

            File.WriteAllText(path, json.ToJsonString());
        }

        GeneratedRoster roster = NpcInstanceGenerator.Generate(dir, people, NpcInstanceGenerator.DefaultSeed);
        roster.ThrowIfOverCapacity();
        File.WriteAllBytes(Path.Combine(dir, "npc_instances.json"), roster.Bytes);
        return dir;
    }
}
