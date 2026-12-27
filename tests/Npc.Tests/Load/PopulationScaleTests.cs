using System.Diagnostics;
using System.Text.Json;
using Npc.Contracts;
using Npc.Host;
using Npc.Host.Metrics;
using Npc.Hosting;
using Npc.Llm;
using Npc.MasterData;
using Npc.Runtime;
using Npc.Tests.Runtime;

namespace Npc.Tests.Load;

/// <summary>원본 인스턴스의 직업과 집 분포를 반복한 밀집 부하. 전역 ID는 모두 다르다.</summary>
[Collection(AllocationCollection.Name)]
public sealed class PopulationScaleTests
{
    private const int Ticks = 300;

    [Fact]
    [Trait("Category", "Load")]
    public async Task PopulationScale_RealLoopback()
    {
        string? csv = Environment.GetEnvironmentVariable("NPC_POPULATION_CSV");
        using var output = csv is null ? null : new StreamWriter(csv);
        output?.WriteLine("run,npcs,workers,ticks,tick_p50_ms,tick_p99_ms,tick_max_ms,overruns,bytes_per_tick,last_alloc_tick,commands,events,drops,gaps,queue_dropped,elapsed_s,cpu_s,managed_mb,state_hash,offloaded_steps,worker_bytes");
        MasterDataSet data = MasterDataLoader.Load(TestPaths.MasterData);
        int repeats = Environment.GetEnvironmentVariable("NPC_POPULATION_REPEATS") is { } value
            ? int.Parse(value, System.Globalization.CultureInfo.InvariantCulture) : 1;
        Assert.InRange(repeats, 1, 10);
        int[] degrees = [1, 2, 4, 8];
        foreach (int count in new[] { 10_000, 30_000, 50_000, 100_000 })
        {
            NpcInstanceTable table = Population(data, count);
            RosterPlan roster = RosterPlan.Select(new RosterRequest { Npcs = count }, data, table, TextWriter.Null);
            Assert.Equal(count, roster.Count);
            (ulong State, long Commands, long Events, long Dropped)? baseline = null;
            for (int run = 0; run < repeats; run++)
            {
                for (int w = 0; w < degrees.Length; w++)
                {
                    // 첫 회차에서만 단일 작성자를 먼저 재고 이후 순서를 회전한다.
                    int workers = degrees[(w + run) % degrees.Length];
                    var result = await Run(data, roster, workers, Ticks);
                    output?.WriteLine($"{run + 1},{result.Row}");
                    output?.Flush();
                    Assert.Equal(0, result.Drops);
                    Assert.Equal(0, result.Gaps);
                    baseline ??= result.Signature;
                    Assert.Equal(baseline.Value, result.Signature);
                }
            }
        }
    }

    // 시험 전용 입력만 임시 파일에서 로드한다. 저장소의 생성물·정원·프롬프트에 손대지 않는다.
    private static NpcInstanceTable Population(MasterDataSet data, int count)
    {
        DirectoryInfo folder = Directory.CreateTempSubdirectory("npc-population-");
        string file = Path.Combine(folder.FullName, "npc_instances.json");
        try
        {
            using JsonDocument source = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(TestPaths.MasterData, "npc_instances.json")));
            JsonElement[] templates = [.. source.RootElement.GetProperty("npcs").EnumerateArray()];
            using (var stream = File.Create(file))
            using (var json = new Utf8JsonWriter(stream))
            {
                json.WriteStartObject();
                json.WriteNumber("version", source.RootElement.GetProperty("version").GetInt32());
                json.WriteNumber("seed", source.RootElement.GetProperty("seed").GetInt32());
                json.WriteStartArray("npcs");
                for (int i = 0; i < count; i++)
                {
                    json.WriteStartObject();
                    json.WriteNumber("id", i + 1);
                    foreach (JsonProperty field in templates[i % templates.Length].EnumerateObject())
                    {
                        if (!field.NameEquals("id")) field.WriteTo(json);
                    }

                    json.WriteEndObject();
                }

                json.WriteEndArray();
                json.WriteEndObject();
            }

            return NpcInstanceTable.Load(file, data);
        }
        finally
        {
            File.Delete(file);
            folder.Delete();
        }
    }

    private static async Task<(string Row, long Drops, long Gaps,
        (ulong State, long Commands, long Events, long Dropped) Signature)> Run(
        MasterDataSet data, RosterPlan roster, int workers, int ticks)
    {
        var options = new HostOptions { Npcs = roster.Count, TimeScale = 600, PlayerBots = 20 };
        string sha = PromptPrefix.Build(data, TestPaths.MasterData).Sha256;
        PlanStoreBoot boot = PlanStoreBoot.Load(new PlanStoreRequest
        {
            Root = TestPaths.At("planstore"),
            PlanStoreSha = sha[..8],
            NoLlm = true,
        }, data, TextWriter.Null);
        NpcRuntimeCore core = NpcRuntimeCore.Build(data, roster, boot, new RuntimeCoreOptions { TimeScale = options.TimeScale, NpcWorkers = workers });
        await using SimDriver driver = SimDriver.Create(options, data, roster.Roster.Npcs);
        NpcServerLoop loop = core.Connect(driver.Link, ticks);
        using var meter = new NpcMeter(core.Store, core.Bands, core.Plans, core.ReplanQueue, core.Cognition,
            core.Interrupts, driver.Link, loop, core.Clock, data);
        loop.Observer = meter;
        loop.Phases = meter;
        Assert.Equal(roster.Count, core.Store.OccupiedSlots());
        using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(3));
        using var process = Process.GetCurrentProcess();
        // 직전 회차의 미회수 배열이 다음 조합의 힙 크기에 섞이지 않게 측정 밖에서 정리한다.
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        TimeSpan cpu = process.TotalProcessorTime;
        var timer = Stopwatch.StartNew();
        Task running = loop.RunAsync(deadline.Token);
        try
        {
            for (int t = 1; t <= ticks; t++)
            {
                driver.Tick(new Tick(t));
                if (!TickGate.WaitForCommit(loop, t, running, deadline.Token)) break;
            }
        }
        finally
        {
            if (loop.TicksCommitted != ticks) await deadline.CancelAsync();
            await running;
        }

        timer.Stop();
        double seconds = (process.TotalProcessorTime - cpu).TotalSeconds;
        MetricsSnapshot m = meter.Snapshot();
        Assert.Equal(ticks, m.Tick.Ticks);
        Assert.Equal(roster.Count, core.Store.OccupiedSlots());
        Assert.True(m.Link.CommandsEnqueued >= roster.Count);
        long drops = m.Link.CommandsDropped + driver.CommandsDropped;
        Assert.Equal(workers > 1, loop.OffloadedSteps > 0);
        ulong state = core.Store.StateHash();
        string row = FormattableString.Invariant(
            $"{roster.Count},{workers},{m.Tick.Ticks},{m.Tick.P50Ms},{m.Tick.P99Ms},{m.Tick.MaxMs},{m.Tick.Overruns},{m.Tick.BytesPerTick},{meter.LastAllocatingTick},{m.Link.CommandsEnqueued},{m.Link.EventsDrained},{drops},{m.Link.EventGaps},{m.Replan.QueueDropped},{timer.Elapsed.TotalSeconds:F3},{seconds:F3},{m.Tick.ManagedHeapMb},{state:x16},{loop.OffloadedSteps},{loop.WorkerAllocatedBytes}");
        return (row, drops, m.Link.EventGaps, (state, m.Link.CommandsEnqueued, m.Link.EventsDrained, m.Replan.QueueDropped));
    }
}
