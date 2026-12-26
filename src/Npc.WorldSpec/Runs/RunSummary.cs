using System.Collections.Immutable;
using Npc.Contracts;
using Npc.MasterData;

namespace Npc.WorldSpec.Runs;

/// <summary>회차에서 센 것 하나.</summary>
/// <param name="Name">이름.</param>
/// <param name="Count">횟수.</param>
public sealed record RunCount(string Name, long Count);

/// <summary>직업 하나가 하루 동안 한 일.</summary>
/// <param name="Profession">직업 id.</param>
/// <param name="Npcs">스폰된 수.</param>
/// <param name="Arrivals">장소별 도착 횟수. 많은 순서다.</param>
/// <param name="Actions">명령별 완료 횟수. 많은 순서다.</param>
/// <param name="Failures">사유별 실패 횟수. 많은 순서다.</param>
public sealed record ProfessionSummary(
    string Profession,
    int Npcs,
    ImmutableArray<RunCount> Arrivals,
    ImmutableArray<RunCount> Actions,
    ImmutableArray<RunCount> Failures);

/// <summary>
/// 회차 요약. <b>기록에서 센 것만 담는다</b> — 정의에서 예측한 값은 여기 없다.
/// </summary>
/// <param name="Professions">직업 id 순서.</param>
/// <param name="Commands">명령 수.</param>
/// <param name="Completed">완료된 행동 수.</param>
/// <param name="Failed">실패한 행동 수.</param>
/// <param name="Decisions">결정 수. 결정 기록이 없으면 null.</param>
public sealed record RunSummary(
    ImmutableArray<ProfessionSummary> Professions, long Commands, long Completed, long Failed, long? Decisions)
{
    /// <summary>기록에서 센다.</summary>
    public static RunSummary Of(RunRecord run)
    {
        ArgumentNullException.ThrowIfNull(run);

        var commands = new Dictionary<uint, byte>();
        var tallies = new SortedDictionary<string, Tally>(StringComparer.Ordinal);
        long completed = 0;
        long failed = 0;

        foreach (LinkRow row in run.Link.Rows)
        {
            if (row.IsCommand)
            {
                commands[row.Correlation] = row.Kind;
                continue;
            }

            if (row.Npc == 0)
            {
                continue;
            }

            string profession = run.ProfessionOf(row.Npc);

            if (!tallies.TryGetValue(profession, out Tally? tally))
            {
                tallies[profession] = tally = new Tally();
            }

            switch ((GameEventKind)row.Kind)
            {
                case GameEventKind.NpcSpawned:
                    tally.Npcs.Add(row.Npc);
                    break;

                case GameEventKind.NpcArrived when run.PlaceOf(row.Poi) is { } place:
                    Count(tally.Arrivals, place);
                    break;

                case GameEventKind.NpcActionCompleted:
                    completed++;

                    if (commands.TryGetValue(row.Correlation, out byte kind))
                    {
                        Count(tally.Actions, ((NpcCommandKind)kind).ToString());
                    }

                    break;

                case GameEventKind.NpcActionFailed:
                    failed++;
                    Count(tally.Failures, ((ActionFailReason)row.Code).ToString());
                    break;
            }
        }

        return new RunSummary(
            [.. tallies.Select(t => new ProfessionSummary(
                t.Key, t.Value.Npcs.Count, Ranked(t.Value.Arrivals), Ranked(t.Value.Actions), Ranked(t.Value.Failures)))],
            run.Link.Commands,
            completed,
            failed,
            run.Decisions?.Rows.Length);
    }

    private static void Count(Dictionary<string, long> counts, string name) =>
        counts[name] = counts.GetValueOrDefault(name) + 1;

    private static ImmutableArray<RunCount> Ranked(Dictionary<string, long> counts) =>
        [.. counts
            .OrderByDescending(c => c.Value)
            .ThenBy(c => c.Key, StringComparer.Ordinal)
            .Select(c => new RunCount(c.Key, c.Value))];

    private sealed class Tally
    {
        public HashSet<int> Npcs { get; } = [];

        public Dictionary<string, long> Arrivals { get; } = new(StringComparer.Ordinal);

        public Dictionary<string, long> Actions { get; } = new(StringComparer.Ordinal);

        public Dictionary<string, long> Failures { get; } = new(StringComparer.Ordinal);
    }
}
