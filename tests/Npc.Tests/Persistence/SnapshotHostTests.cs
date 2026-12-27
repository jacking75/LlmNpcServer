using System.Text.Json;
using Npc.Host;
using Npc.Host.Persistence;

namespace Npc.Tests.Persistence;

/// <summary>
/// A-01 완료 조건 — 프로세스를 다시 띄웠을 때 NPC 가 같은 자리에서 같은 스텝을 이어 간다.
///
/// 실제 <c>kill</c> 대신 호스트를 두 번 조립한다. 두 번째 조립이 스냅샷을 읽어 상태를 얹으면
/// "재기동 복구" 의 코드 경로는 전부 지난 것이다 — 남은 것은 프로세스 수명뿐이고 그것은 G-02 가 잰다.
/// </summary>
public sealed class SnapshotHostTests : IDisposable
{
    private readonly string _dir = Path.Combine(
        Path.GetTempPath(), "npc-host-snap-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_dir))
        {
            Directory.Delete(_dir, recursive: true);
        }
    }

    [Fact]
    public async Task Restart_ContinuesFromSnapshot()
    {
        HostOptions options = Options();

        long snapshotTick;
        long finalTick;

        // 무제한으로 돌리다가 도중에 한 장 뜬다. --days 1 회차는 --max-speed 에서 1초도 안 걸려
        // 주기 스냅샷이 뜰 창이 없다 — "동작 중에" 뜨는 것이 이 기능의 전부이므로 그 창을 만든다.
        using var run = new CancellationTokenSource();

        await using (NpcHost first = NpcHost.Create(options with { Days = 0 }, TextWriter.Null))
        {
            Task loop = first.RunAsync(run.Token);

            while (first.Loop.TicksProcessed < 200)
            {
                await Task.Delay(10, CancellationToken.None);
            }

            SnapshotWriteResult written = await first.Snapshots!.CaptureNowAsync(
                TimeSpan.FromSeconds(10), CancellationToken.None);

            Assert.Null(written.Error);
            Assert.True(written.Bytes > 0);

            snapshotTick = written.Tick;

            await run.CancelAsync();

            try
            {
                await loop;
            }
            catch (OperationCanceledException)
            {
                // 취소로 끝난다. 정상이다.
            }

            // 정상 종료 시퀀스가 마지막 한 장을 더 쓴다 (A-02 2단계) — 그것이 최신이다.
            finalTick = first.Snapshots.LastTick;
        }

        Assert.True(snapshotTick > 0, "스냅샷 틱이 0 이다");
        Assert.True(finalTick >= snapshotTick, $"종료 스냅샷 {finalTick} 이 중간 스냅샷 {snapshotTick} 보다 오래됐다");

        await using NpcHost second = NpcHost.Create(options with { Days = 0 }, TextWriter.Null);

        Assert.True(second.Restore.Restored, second.RestoreDetail);
        Assert.Equal(finalTick, second.Restore.Tick);

        // 시계까지 이어진다 — 재기동해도 게임 시각이 새벽 6시로 돌아가지 않는다.
        Assert.Equal(finalTick, second.Clock.Current.Value);

        // 진행 중이던 스텝은 재발행 대기로 돌아간다 (N7 — MoveTo 재발행은 멱등이다).
        Assert.DoesNotContain(
            second.Store.StepStatus.Take(second.Npcs),
            status => status == (byte)Npc.Runtime.StepStatus.Waiting);
    }

    /// <summary>
    /// 되살린 회차는 그 자리에서 <c>--days</c> 만큼 더 돌고 끝난다. 세계를 미는 쪽이 틱 0 부터 다시 세어 첫 틱도 못 가고
    /// 영영 멈춘 적이 있다. 끝나기만 해서는 모자란다 — 대역이 이벤트 번호를 1 부터 다시 매기면 런타임이 답을 전부
    /// 옛것으로 버리고 타임아웃만 합성한다.
    /// </summary>
    [Fact]
    public async Task RestoredRun_GoesOnForItsDaysAndEnds()
    {
        HostOptions options = Options() with { ReportPath = Path.Combine(_dir, "summary.json") };
        long day;

        await using (NpcHost first = NpcHost.Create(options, TextWriter.Null))
        {
            await first.RunAsync(CancellationToken.None);
            day = first.Snapshot().Tick;
        }

        await using NpcHost second = NpcHost.Create(options, TextWriter.Null);
        Assert.Equal(day, second.Restore.Tick);

        await second.RunAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(30));
        second.Report(TextWriter.Null);

        Assert.Equal((day * 2, day), (second.Snapshot().Tick, second.Loop.TicksProcessed));
        Assert.Equal(0, second.Snapshot().TimeoutsSynthesized);
        Assert.Equal(0, second.Metrics.Snapshot().Link.EventGaps);

        // 회차 기록이 처음부터 돈 것과 갈리는 자리다 (npc world compare).
        using JsonDocument summary = JsonDocument.Parse(File.ReadAllBytes(options.ReportPath!));
        Assert.Equal(day, summary.RootElement.GetProperty("conditions").GetProperty("startTick").GetInt64());
    }

    [Fact]
    public async Task Restore_None_SeedsFromScratch()
    {
        HostOptions options = Options() with { Restore = RestoreMode.None };

        await using NpcHost host = NpcHost.Create(options, TextWriter.Null);

        Assert.False(host.Restore.Restored);
        Assert.Contains("--restore none", host.RestoreDetail, StringComparison.Ordinal);
    }

    [Fact]
    public async Task DynamicRoster_PreservesLastSlotAcrossRestart()
    {
        HostOptions options = Options() with { DynamicRoster = true };
        await using (NpcHost first = NpcHost.Create(options, TextWriter.Null))
        {
            int last = first.Store.Count - 1;
            int id = first.Store.GlobalOf(1);
            first.Store.ClearSlot(1);
            Assert.True(first.Store.Bind(last, id));
            first.Store.InventoryOf(last)[1] = 7;
            Assert.Null(first.Snapshots!.WriteFinal(42, 42).Error);

            await using NpcHost second = NpcHost.Create(options, TextWriter.Null);
            Assert.True(second.Restore.Restored, second.RestoreDetail);
            Assert.Equal(last, second.Store.SlotOf(id));
            Assert.Equal(0, second.Store.GlobalOf(1));
            Assert.Equal(7, second.Store.InventoryOf(last)[1]);
        }
    }

    private HostOptions Options()
    {
        Assert.True(
            HostOptions.TryParse(
                [
                    "--loopback", "--npcs", "60", "--time-scale", "600", "--days", "1",
                    "--max-speed", "--no-dashboard",
                    "--snapshot-dir", _dir, "--snapshot-interval-s", "1",
                ],
                out HostOptions options,
                out string? error),
            error);

        return options with { MasterData = TestPaths.MasterData };
    }
}
