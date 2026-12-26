using System.Diagnostics;
using System.Globalization;
using Npc.Host;
using Npc.Host.World;
using Npc.Tests.Runtime;
using Npc.World;
using Npc.World.Storage;

namespace Npc.Tests.World;

/// <summary>
/// V2-401 · V2-402 — 진짜 런타임을 물린 세계. 명령과 이벤트만으로 원장과 NPC 의 주머니가 맞아야 한다.
/// </summary>
[Trait("Category", "Persistence")]
[Collection(AllocationCollection.Name)]
public sealed class WorldHostTests : IDisposable
{
    private const int People = 100;

    /// <summary>하루 720틱. 저널은 틱마다 디스크까지 내리므로 하루가 길면 시험이 디스크만 기다린다.</summary>
    private const int TimeScale = StandaloneWorld.MaxTimeScale;

    private readonly string _dir = Directory.CreateTempSubdirectory("npc-world-host-").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    [Fact]
    public async Task Run_KeepsRuntimeAndLedgerTheSame()
    {
        await using NpcHost host = Create(days: 1);
        await host.RunAsync(CancellationToken.None);

        AssertPocketsMatch(host);
        Assert.Empty(host.World!.State.CheckInvariants());
        Assert.Equal(0, host.Snapshot().TimeoutsSynthesized);
        Assert.Equal(0, host.Metrics.Snapshot().Link.EventGaps);
        Assert.True(host.World.State.Totals(1).Consumed + host.World.State.Totals(3).Consumed > 0);
    }

    [Fact]
    [Trait("Category", "Determinism")]
    public async Task Run_IsReproducible()
    {
        string[] hashes = new string[2];

        for (int i = 0; i < hashes.Length; i++)
        {
            await using NpcHost host = Create(days: 1);
            await host.RunAsync(CancellationToken.None);
            hashes[i] = host.World!.State.Hash();
        }

        Assert.Equal(hashes[0], hashes[1]);
    }

    /// <summary>
    /// 정상으로 닫고 다시 열면 런타임도 세계도 멈춘 자리에서 잇는다. 주민이 집으로 되돌아가지 않는다.
    /// </summary>
    [Fact]
    public async Task CleanRestart_ResumesBothSides()
    {
        await RunAsync(days: 1, WorldStart.Fresh);
        NpcHost second = await RunAsync(days: 1, WorldStart.Paired);

        Assert.Equal(2, second.World!.State.Epoch);
        Assert.Equal(2 * second.World.Definition.DayTicks, second.World.State.Tick);
        AssertPocketsMatch(second);
        Assert.Equal(second.World.State.Hash(), Recover(second).State.Hash());
    }

    /// <summary>런타임 스냅숏만 없어지면 둘 다 버린다. 세계의 물건은 그대로이고 주민의 주머니를 원장에 맞춘다.</summary>
    [Fact]
    public async Task MismatchedSnapshots_AreBothDropped()
    {
        NpcHost first = await RunAsync(days: 1, WorldStart.Fresh);
        long coins = Held(first.World!.State, WorldDefinition.Currency);

        foreach (string file in Directory.GetFiles(Path.Combine(_dir, "runtime"), "snapshot-*.bin"))
        {
            File.Delete(file);
        }

        NpcHost second = await RunAsync(days: 1, WorldStart.Rebuilt);

        Assert.Equal(coins, Held(second.World!.State, WorldDefinition.Currency));
        AssertPocketsMatch(second);
        Assert.Equal(0, second.Metrics.Snapshot().Link.EventGaps);
    }

    /// <summary>
    /// 밖으로 나가는 번호는 NPC id 다. 일부만 뽑은 회차에서는 안쪽 첨자와 달라, 섞이면 남의 원장을 보여 준다.
    /// </summary>
    [Fact]
    public async Task Numbers_AreNpcIds()
    {
        await using NpcHost host = Create(days: 1);
        await host.RunAsync(CancellationToken.None);
        StandaloneWorld world = host.World!;
        int resident = Enumerable.Range(0, People).First(i => world.State.Residents[i].Id != i && world.State.RelationsOf(i).Count > 0);
        int id = world.State.Residents[resident].Id;

        ResidentView view = world.Resident(world.IndexOf(id));
        Assert.Equal(id, view.Npc);
        Assert.All(view.Relations, r => Assert.Contains(world.Resident(world.IndexOf(r.Npc)).Relations, back => back.Npc == id));

        IReadOnlyList<LedgerEntryView> entries = world.Ledger(0, StandaloneWorld.MaxPage, id, kind: null).Entries;
        Assert.NotEmpty(entries);
        Assert.All(entries, e => Assert.True(e.Npc == id || e.Other == id));
        Assert.Empty(world.Ledger(0, StandaloneWorld.MaxPage, npc: 99_999, kind: null).Entries);
    }

    /// <summary>시나리오가 없는 대상을 가리키면 켜지지 않는다. 그 틱에 가서야 알고 회차 중간에 서버가 죽은 적이 있다.</summary>
    [Theory]
    [InlineData("ForgetResident", "99999")]
    [InlineData("CloseRoute", "nowhere")]
    public void DirectiveToNowhere_StopsTheStart(string directive, string target)
    {
        string scenario = Path.Combine(_dir, "bad.jsonl");
        Directory.CreateDirectory(_dir);
        File.WriteAllText(scenario, $$"""{"at_tick": 5000, "world": "{{directive}}", "target": "{{target}}"}""");
        string[] args = [.. Args(days: 1, state: null, Town.SimPath), "--scenario", scenario];
        Assert.True(HostOptions.TryParse(args, out HostOptions options, out string? error), error);
        Assert.True(options.TryResolvePaths(out options, out error), error);

        var refused = Assert.Throws<WorldDefinitionException>(() => NpcHost.Create(options, TextWriter.Null));
        Assert.Contains(target, refused.Message, StringComparison.Ordinal);
    }

    /// <summary>배속이 너무 높으면 결과가 스텝 타임아웃보다 늦게 닿는다. 조용히 어긋나는 대신 켜지지 않는다.</summary>
    [Fact]
    public void TooFastAWorld_IsRefused()
    {
        string[] args = [.. Args(days: 1, state: null, Town.SimPath), "--time-scale", "1800"];
        Assert.True(HostOptions.TryParse(args, out HostOptions options, out string? error), error);

        // 뜨다가 죽으면 호출 스택이 쏟아진다. 옵션을 볼 때 한 줄로 거절한다.
        Assert.False(options.TryResolvePaths(out _, out error));
        Assert.Contains("--time-scale", error, StringComparison.Ordinal);
    }

    /// <summary>
    /// 도는 중에 디스크가 찬다. 그 뒤로는 어떤 성공도 알리지 않고, NPC 가 아는 것은 디스크에 남은 것과 같다.
    /// </summary>
    [Fact]
    public async Task FullDisk_FreezesTheEconomyWithoutLying()
    {
        NpcHost host = Create(days: 1, _dir, path => new FullDisk(File.Create(path), 60_000));

        await host.RunAsync(CancellationToken.None);
        await host.DisposeAsync();

        StandaloneWorld world = host.World!;
        Assert.NotNull(world.Fault);
        Assert.Equal(world.Definition.DayTicks, host.Snapshot().TicksProcessed);
        Assert.Equal(0, host.Snapshot().TimeoutsSynthesized);

        WorldState onDisk = Recover(host).State;
        Assert.True(onDisk.Seq > 1 && onDisk.Seq < world.State.Seq);

        for (int i = 0; i < onDisk.Residents.Length; i++)
        {
            for (int good = 0; good < onDisk.GoodCount; good++)
            {
                Assert.Equal(onDisk.Balance(i, good), world.ToldOf(i, good));
                Assert.Equal(onDisk.Balance(i, good), Pocket(host, i, good));
            }
        }
    }

    /// <summary>
    /// 스냅숏을 한 장도 남기지 못한 회차. 세계는 멀쩡한 회차와 같고, 몇 번 실패했는지 상태와 판정에 보이고,
    /// 다시 띄우면 저널만으로 마지막 기록까지 돌아온다.
    /// </summary>
    [Fact]
    public async Task UnwritableSnapshots_AreCountedAndLoseNothing()
    {
        NpcHost healthy = await RunAsync(days: 2, WorldStart.Fresh);
        string[] names = [.. Directory.GetFiles(_dir, "world-*.snap").Select(p => Path.GetFileName(p))];
        Assert.Equal(0, healthy.World!.Status().SnapshotFailures);

        // 같은 입력이면 같은 이름이다. 그 이름의 폴더가 있으면 파일을 놓지 못한다.
        Directory.Delete(_dir, recursive: true);

        foreach (string name in names)
        {
            Directory.CreateDirectory(Path.Combine(_dir, name));
        }

        NpcHost blocked = await RunAsync(days: 2, WorldStart.Fresh);
        WorldStatusView status = blocked.World!.Status();
        int failures = names.Length + 1;   // 닫을 때 마지막 날의 것을 같은 이름으로 한 번 더 쓴다
        Assert.Null(status.Fault);
        Assert.Equal((failures, -1L), (status.SnapshotFailures, status.SnapshotTick));
        Assert.Equal(healthy.World.Status().StateHash, status.StateHash);

        var log = new StringWriter();
        blocked.Report(log);
        Assert.Contains($"스냅숏: {failures}번 남기지 못했다", log.ToString(), StringComparison.Ordinal);

        NpcHost resumed = Create(days: 3, _dir);
        Assert.Equal(WorldStart.Rebuilt, resumed.World!.Start);
        Assert.True(resumed.World.State.Seq > status.Seq);
        Assert.Equal(blocked.World.Definition.DayTicks * 2, resumed.World.StartTick);
        await resumed.DisposeAsync();
    }

    /// <summary>
    /// 10Hz 로 도는 서버가 종료 신호에 멈추고, 두 스냅숏의 틱이 맞아 그 자리에서 이어 한다.
    ///
    /// 펌프가 틱 사이에 쉬다가 취소를 예외로 받아 채널을 닫지 않고 나간 적이 있다. 세계를 켠 틱 루프는 채널이 닫혀야
    /// 끝나므로 서버가 영영 멈추지 않았다. 최대 속도 회차에는 쉬는 자리가 없어 드러나지 않았다.
    /// </summary>
    [Fact]
    public async Task PacedServer_StopsOnTheSignalAndResumes()
    {
        string[] args = [.. Args(days: 0, _dir, Town.SimPath).Where(a => a != "--max-speed")];
        Assert.True(HostOptions.TryParse(args, out HostOptions options, out string? error), error);
        Assert.True(options.TryResolvePaths(out options, out error), error);
        var log = new StringWriter();
        long stopped;

        async Task RunForASecond(NpcHost host)
        {
            using var signal = new CancellationTokenSource(TimeSpan.FromSeconds(1));
            await host.RunAsync(signal.Token, stopWeb: null, log).WaitAsync(TimeSpan.FromSeconds(20));
            AssertPocketsMatch(host);
        }

        await using (NpcHost host = NpcHost.Create(options, log))
        {
            await RunForASecond(host);
            stopped = host.Snapshot().Tick;
        }

        await using NpcHost again = NpcHost.Create(options, log);
        Assert.True(again.World!.Start == WorldStart.Paired, log.ToString());
        Assert.Equal(stopped, again.World.StartTick);
        AssertPocketsMatch(again);

        // 멈추는 틱에 확정만 되고 알리지 못한 몫이 이어 한 첫 틱에 런타임에 닿는다.
        await RunForASecond(again);
        Assert.True(again.Snapshot().Tick > stopped);
        Assert.Equal(0, again.Metrics.Snapshot().Link.EventGaps);
    }

    /// <summary>실제 프로세스를 도중에 죽인다. 확정된 것은 남고, 다시 뜨면 이어 간다.</summary>
    [Fact]
    public async Task KilledProcess_LosesNothingCommitted()
    {
        var start = new ProcessStartInfo("dotnet")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            WorkingDirectory = TestPaths.RepoRoot,
        };

        foreach (string arg in (string[])[typeof(HostOptions).Assembly.Location, .. Args(days: 0, _dir, Town.SimPath)])
        {
            start.ArgumentList.Add(arg);
        }

        using (Process process = Process.Start(start)!)
        {
            process.OutputDataReceived += (_, _) => { };
            process.ErrorDataReceived += (_, _) => { };
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();

            var waited = Stopwatch.StartNew();

            // 하루치 스냅숏이 하나는 생기고 저널이 그보다 앞서 나간 뒤에 죽인다.
            while (Directory.GetFiles(_dir, "world-*.snap").Length == 0)
            {
                Assert.False(process.HasExited, "세계가 죽이기 전에 끝났다");
                Assert.True(waited.Elapsed < TimeSpan.FromSeconds(90), "세계가 하루를 넘기지 못했다");
                await Task.Delay(20);
            }

            await Task.Delay(100);
            process.Kill(entireProcessTree: true);
            await process.WaitForExitAsync();
        }

        NpcHost resumed = await RunAsync(days: 1, WorldStart.Rebuilt);

        Assert.Equal(2, resumed.World!.State.Epoch);
        Assert.True(resumed.World.StartTick > resumed.World.Definition.DayTicks);
        Assert.Empty(resumed.World.State.CheckInvariants());
        AssertPocketsMatch(resumed);

        // 스냅숏에 기대지 않고 저널 전체를 재생해도 같은 세계다.
        Assert.Equal(resumed.World.State.Hash(), Recover(resumed).State.Hash());
    }

    // ── 도우미 ───────────────────────────────────────────────────

    private static string[] Args(int days, string? state, string sim) =>
    [
        "--loopback", "--no-llm", "--max-speed", "--no-dashboard", "--time-scale", TimeScale.ToString(CultureInfo.InvariantCulture),
        "--npcs", People.ToString(CultureInfo.InvariantCulture),
        "--days", days.ToString(CultureInfo.InvariantCulture),
        "--masterdata", Town.MasterDataPath,
        "--planstore", Path.Combine(Town.Root, "planstore"),
        "--world", sim,
        "--snapshot-interval-s", "0",
        .. state is null ? Array.Empty<string>() : ["--world-state", state],
    ];

    private static NpcHost Create(int days, string? state = null, Func<string, Stream>? journal = null)
    {
        Assert.True(HostOptions.TryParse(Args(days, state, Town.SimPath), out HostOptions options, out string? error), error);
        Assert.True(options.TryResolvePaths(out options, out error), error);

        // 진짜 fsync 는 저장소 시험과 강제 종료 시험이 본다.
        StandaloneWorld.JournalOpener.Value = journal ?? (path => new Unsynced(path));

        try
        {
            return NpcHost.Create(options, TextWriter.Null);
        }
        finally
        {
            StandaloneWorld.JournalOpener.Value = null;
        }
    }

    /// <summary>상태 폴더 위에서 한 회차를 돌리고 닫는다. 닫힌 뒤에도 상태는 읽을 수 있다.</summary>
    private async Task<NpcHost> RunAsync(int days, WorldStart expected)
    {
        NpcHost host = Create(days, _dir);
        Assert.Equal(expected, host.World!.Start);

        await host.RunAsync(CancellationToken.None);
        await host.DisposeAsync();
        return host;
    }

    private WorldRecovery Recover(NpcHost host)
    {
        StandaloneWorld world = host.World!;
        return FileWorldStore.Recover(
            _dir, world.Definition, world.State.Residents,
            world.Definition.IdentityOf(world.State.Residents, TimeScale), ignoreSnapshots: true);
    }

    /// <summary>NPC 런타임이 아는 소지량.</summary>
    private static int Pocket(NpcHost host, int resident, int good) =>
        host.Store.Inventory[(resident * host.Store.InventoryStride) + host.World!.Definition.Goods[good].Value];

    private static long Held(WorldState state, int good) =>
        Enumerable.Range(0, state.AccountCount).Sum(a => (long)state.Balance(a, good));

    /// <summary>
    /// 런타임이 아는 주머니와 원장이 한 칸도 다르지 않다. 마지막 틱에 확정된 것은 아직 알리기 전이라
    /// 그 틱의 기록만큼은 뺀다.
    /// </summary>
    private static void AssertPocketsMatch(NpcHost host)
    {
        StandaloneWorld world = host.World!;

        for (int i = 0; i < world.State.Residents.Length; i++)
        {
            for (int good = 0; good < world.State.GoodCount; good++)
            {
                Assert.Equal(world.ToldOf(i, good), Pocket(host, i, good));
                Assert.Equal(world.State.Balance(i, good), world.ToldOf(i, good) + world.UntoldOf(i, good));
            }
        }
    }
}
