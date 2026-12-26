using System.Text.Json;
using Npc.Host;
using Npc.Host.World;
using Npc.MasterData;
using Npc.Runtime;
using Npc.Tests.Runtime;

namespace Npc.Tests.World;

/// <summary>
/// V2-405 — 사람이 시계를 잡아도 세계는 같다. 화면에서 세우고 하루씩 밀며 본 수치가 쉬지 않고 돌린 회차의 보고서와
/// 달라지면, 화면을 보고 내린 판단을 시험이 뒷받침하지 못한다.
/// </summary>
[Collection(AllocationCollection.Name)]
public sealed class PlayClockTests
{
    [Fact]
    [Trait("Category", "Determinism")]
    public async Task HeldDay_ShowsTheHeadlessReport()
    {
        (string oneDay, string twoDays) = (await HeadlessAsync(days: 1), await HeadlessAsync(days: 2));

        await using NpcHost host = Create(days: 2, "--world", Town.SimPath);
        PlayClock play = host.Play!;

        // 하루를 다 쉬며 밀지 않는다. 그래도 서는 틱은 정확해야 한다.
        Assert.Null(play.Set(run: null, speed: 0, days: 1));
        Task run = host.RunAsync(CancellationToken.None);
        await Until(() => play.Held);

        Assert.Equal(host.World!.Definition.DayTicks, play.View().Tick);

        // 서 있는 동안에도 질문에 답하고, 멎은 서버로 보이지 않는다.
        Assert.Equal(oneDay, await host.World.AskAsync(() => Read(host.World), CancellationToken.None).WaitAsync(Patience));
        Assert.Equal("ok", host.Ready().Status);

        // 도중에 세우고 빠르기를 바꿔도 끝은 같다.
        Assert.Null(play.Set(run: true, speed: 50, days: null));
        await Until(() => play.View().Tick > host.World.Definition.DayTicks + 20);
        Assert.Null(play.Set(run: false, speed: null, days: null));
        await Until(() => play.Held);
        Assert.Null(play.Set(run: true, speed: 0, days: null));
        await run.WaitAsync(Patience);

        Assert.Equal(twoDays, Read(host.World));
    }

    /// <summary>
    /// 서버를 만들고 첫 틱까지 걸린 시간은 세계의 시간이 아니다. 대시보드를 켜고 5만 명을 올린 회차가
    /// 첫 틱부터 608ms 늦은 채로 시작해 그만큼을 쉬지 않고 따라잡았다.
    /// </summary>
    [Fact]
    public async Task SlowStart_IsNotCaughtUp()
    {
        await using NpcHost host = Create(days: 0);
        await Task.Delay(1_500);

        using var stop = new CancellationTokenSource(500);
        await host.RunAsync(stop.Token);

        Assert.InRange(host.Play!.Pace.WorstMs, 0, 1_000);
    }

    /// <summary>게임서버가 붙거나 기록을 재생하는 회차의 시간은 우리 것이 아니다.</summary>
    [Fact]
    public async Task Clock_ExistsOnlyWhereWeMakeTheTicks()
    {
        await using NpcHost ours = Create(days: 1);
        await using NpcHost theirs = Create(days: 1, "--link", "tcp", "--gs-host", "127.0.0.1", "--gs-port", "1");

        Assert.NotNull(ours.Play);
        Assert.Null(theirs.Play);
    }

    /// <summary>사람이 세워 둔 것은 게임서버가 틱을 멈춘 것이 아니다. 경보가 울리면 진짜 정지를 믿지 않게 된다.</summary>
    [Fact]
    public void Watchdog_DoesNotCountAHeldClock()
    {
        bool held = true;
        var alarms = new List<string>();
        using var watchdog = new TickSyncWatchdog(
            new GameClock(Town.Data.Buckets, timeScale: 60), thresholdSeconds: 5, alarms.Add, () => held);

        watchdog.Check(0);
        Assert.False(watchdog.Check(60_000));

        held = false;
        Assert.False(watchdog.Check(64_000));
        Assert.True(watchdog.Check(66_000));
        Assert.Single(alarms);
    }

    private static TimeSpan Patience => TimeSpan.FromSeconds(60);

    private static async Task<string> HeadlessAsync(int days)
    {
        await using NpcHost host = Create(days, "--world", Town.SimPath, "--max-speed");
        await host.RunAsync(CancellationToken.None);

        return Read(host.World!);
    }

    private static string Read(StandaloneWorld world) =>
        JsonSerializer.Serialize(new { world.Status().StateHash, Economy = world.Economy(), Series = world.Series() });

    private static NpcHost Create(int days, params string[] more)
    {
        string[] args =
        [
            "--loopback", "--no-llm", "--no-dashboard", "--time-scale", "1200", "--npcs", "100",
            "--days", days.ToString(System.Globalization.CultureInfo.InvariantCulture),
            "--masterdata", Town.MasterDataPath, "--planstore", Path.Combine(Town.Root, "planstore"),
            "--snapshot-interval-s", "0", .. more,
        ];
        Assert.True(HostOptions.TryParse(args, out HostOptions options, out string? error), error);
        Assert.True(options.TryResolvePaths(out options, out error), error);

        return NpcHost.Create(options, TextWriter.Null);
    }

    private static async Task Until(Func<bool> reached)
    {
        using var deadline = new CancellationTokenSource(Patience);

        while (!reached())
        {
            await Task.Delay(5, deadline.Token);
        }
    }
}
