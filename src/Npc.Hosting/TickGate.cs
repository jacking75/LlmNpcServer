using Npc.Runtime;

namespace Npc.Hosting;

/// <summary>
/// 세계를 미는 쪽이 틱 루프를 기다리는 자리. 루프백 대역과 SDK 의 잠금 보조가 같이 쓴다.
///
/// 기준이 <see cref="NpcServerLoop.TicksProcessed"/> 가 아니라 <see cref="NpcServerLoop.TicksCommitted"/> 다 —
/// 처리만 끝나고 명령이 아직 링크 큐에 있는 순간에 세계를 밀면 어떤 명령이 반영되는지가
/// 스레드 스케줄에 달린다. 이것이 리플레이 100% 일치의 조건이다.
/// </summary>
public static class TickGate
{
    /// <summary>
    /// 틱 <paramref name="tick"/> 의 명령이 링크로 나갈 때까지 기다린다.
    /// </summary>
    /// <param name="loop">틱 루프.</param>
    /// <param name="tick">기다릴 틱. 0 이하면 바로 돌아온다.</param>
    /// <param name="running">루프 태스크. 끝나 버리면 기다리기를 멈춘다.</param>
    /// <param name="ct">취소.</param>
    /// <returns>커밋됐으면 true. 루프가 먼저 끝났거나 취소됐으면 false.</returns>
    public static bool WaitForCommit(NpcServerLoop loop, long tick, Task? running, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(loop);

        var spin = new SpinWait();

        while (loop.TicksCommitted < tick)
        {
            if (ct.IsCancellationRequested || running is { IsCompleted: true })
            {
                return loop.TicksCommitted >= tick;
            }

            // sleep1Threshold: -1 — Thread.Sleep(1) 로 넘어가지 않게 한다. 매 틱 한 번은 기다리게 되는데
            // 여기서 1ms 를 자면 1,440틱짜리 하루가 그것만으로 20초를 더 쓴다 (실측 1분 39초 → 9분 8초).
            spin.SpinOnce(sleep1Threshold: -1);
        }

        return true;
    }
}
