using System.Collections.Immutable;
using Npc.Contracts;

namespace Npc.WorldSpec.Runs;

/// <summary>기록에서 본 하루의 한 토막. NPC 서버가 낸 명령 하나와 그 결과다.</summary>
/// <param name="Tick">명령을 낸 틱.</param>
/// <param name="EndTick">결과가 돌아온 틱. 회차가 먼저 끝났거나 결과가 없는 명령이면 null.</param>
/// <param name="Command">명령의 종류.</param>
/// <param name="Place">대상 장소.</param>
/// <param name="Failure">실패 사유. 실패하지 않았으면 null.</param>
public sealed record TimelineStep(long Tick, long? EndTick, string Command, string? Place, string? Failure);

/// <summary>
/// 회차에서 한 NPC 의 하루를 뽑는다. <b>기록에 있는 것만 늘어놓는다</b> — 정의에서 셈한 예상이 아니다.
/// </summary>
public static class RunTimeline
{
    /// <summary>뽑는다. 낸 순서다.</summary>
    /// <param name="run">회차.</param>
    /// <param name="npc">전역 NPC id.</param>
    public static ImmutableArray<TimelineStep> Of(RunRecord run, int npc)
    {
        ArgumentNullException.ThrowIfNull(run);

        var results = new Dictionary<uint, LinkRow>();
        var commands = new List<LinkRow>();

        foreach (LinkRow row in run.Link.Rows)
        {
            if (row.Npc != npc)
            {
                continue;
            }

            if (row.IsCommand)
            {
                commands.Add(row);
            }
            else if (row.Correlation != 0
                && (row.Is(GameEventKind.NpcArrived)
                    || row.Is(GameEventKind.NpcActionCompleted)
                    || row.Is(GameEventKind.NpcActionFailed)))
            {
                // 같은 명령에 두 번 답하면 엔진은 앞의 것만 듣는다.
                results.TryAdd(row.Correlation, row);
            }
        }

        return [.. commands.Select(command =>
        {
            LinkRow? result = results.TryGetValue(command.Correlation, out LinkRow found) ? found : null;

            return new TimelineStep(
                command.Tick,
                result?.Tick,
                ((NpcCommandKind)command.Kind).ToString(),
                run.PlaceOf(command.Poi),
                result is { } row && row.Is(GameEventKind.NpcActionFailed)
                    ? ((ActionFailReason)row.Code).ToString()
                    : null);
        })];
    }

    /// <summary>게임 하루의 틱 수.</summary>
    public static long TicksPerDay(RunManifest manifest)
    {
        ArgumentNullException.ThrowIfNull(manifest);

        return 24L * 60 * 60 * 10 / manifest.TimeScale;
    }

    /// <summary>그 틱의 게임 시각.</summary>
    /// <param name="manifest">회차의 조건.</param>
    /// <param name="tick">틱.</param>
    /// <returns>1 부터 세는 날과 그날의 초.</returns>
    public static (long Day, int SecondOfDay) ClockOf(RunManifest manifest, long tick)
    {
        ArgumentNullException.ThrowIfNull(manifest);

        return ClockOf(manifest.StartHour, manifest.TimeScale, tick);
    }

    /// <summary>그 틱의 게임 시각. 돌고 있는 서버처럼 회차의 조건이 아직 없을 때 쓴다.</summary>
    /// <param name="startHour">틱 0 의 게임 시각.</param>
    /// <param name="timeScale">배속.</param>
    /// <param name="tick">틱.</param>
    /// <returns>1 부터 세는 날과 그날의 초.</returns>
    public static (long Day, int SecondOfDay) ClockOf(int startHour, int timeScale, long tick)
    {
        const int DaySeconds = 24 * 60 * 60;
        long seconds = (startHour * 3_600L) + (tick * timeScale / 10);

        return ((seconds / DaySeconds) + 1, (int)(seconds % DaySeconds));
    }
}
