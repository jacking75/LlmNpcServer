using System.Collections.Immutable;
using System.Globalization;
using Npc.Contracts;
using Npc.Core;
using Npc.MasterData;
using Npc.MasterData.Scenarios;
using Npc.WorldSpec.Runs;

namespace Npc.WorldSpec.Scenarios;

/// <summary>기대 하나의 판정.</summary>
public enum ExpectationOutcome
{
    /// <summary>기대대로다.</summary>
    Met,

    /// <summary>기대와 다르다.</summary>
    Broken,

    /// <summary>기록으로는 알 수 없다. <b>통과가 아니다.</b></summary>
    Unjudged,
}

/// <summary>기대 하나의 판정과 근거.</summary>
/// <param name="Expectation">기대.</param>
/// <param name="Outcome">판정.</param>
/// <param name="Detail">왜 그렇게 봤는가. 근거가 된 기록의 줄과 틱을 말한다.</param>
public sealed record ExpectationVerdict(ScenarioExpectation Expectation, ExpectationOutcome Outcome, string Detail);

/// <summary>회차 하나의 채점.</summary>
/// <param name="Passed">통과인가.</param>
/// <param name="NegativeControl">기대가 깨져야 통과인 시나리오인가.</param>
/// <param name="Verdicts">기대별 판정. 파일 순서다.</param>
/// <param name="Problems">기대와 무관하게 실패시키는 이유. 회차가 비었거나 기대가 없다.</param>
public sealed record ScenarioScore(
    bool Passed, bool NegativeControl, ImmutableArray<ExpectationVerdict> Verdicts, ImmutableArray<string> Problems);

/// <summary>
/// 시나리오 채점기. 기록만 보고 판정한다.
///
/// <para>
/// <b>아무것도 안 했는데 통과하는 길을 막는 것이 이 타입의 일이다.</b> 기대가 0건이거나, 틱이나 명령이
/// 하나도 없거나, 기록으로 알 수 없는 기대가 하나라도 있으면 실패다. negative control 도 같다 —
/// 서버가 죽어서 기대가 깨진 것은 "채점기가 잡았다" 가 아니다.
/// </para>
/// </summary>
public static class ScenarioScorer
{
    /// <summary>채점한다. 기대는 회차가 겪은 시나리오의 것이다.</summary>
    public static ScenarioScore Score(RunRecord run)
    {
        ArgumentNullException.ThrowIfNull(run);
        return Score(run, run.Scenario);
    }

    /// <summary>주어진 기대로 채점한다.</summary>
    public static ScenarioScore Score(RunRecord run, ScenarioScript script)
    {
        ArgumentNullException.ThrowIfNull(run);
        ArgumentNullException.ThrowIfNull(script);

        var problems = ImmutableArray.CreateBuilder<string>();

        if (script.Expectations.IsEmpty)
        {
            problems.Add("기대가 한 줄도 없다. expect 나 expect_not 이 있어야 판정한다.");
        }

        if (run.Link.Ticks == 0)
        {
            problems.Add("틱이 한 번도 돌지 않았다.");
        }

        if (run.Link.Commands == 0)
        {
            problems.Add("명령이 한 건도 나오지 않았다.");
        }

        if (run.Manifest.ExitCode != 0)
        {
            problems.Add($"서버가 종료 코드 {run.Manifest.ExitCode} 로 끝났다.");
        }

        var evidence = new Evidence(run);
        ImmutableArray<ExpectationVerdict> verdicts = [.. script.Expectations.Select(evidence.Judge)];

        bool passed = problems.Count == 0
            && verdicts.All(v => v.Outcome != ExpectationOutcome.Unjudged)
            && (script.NegativeControl
                ? verdicts.Any(v => v.Outcome == ExpectationOutcome.Broken)
                : verdicts.All(v => v.Outcome == ExpectationOutcome.Met));

        return new ScenarioScore(passed, script.NegativeControl, verdicts, problems.ToImmutable());
    }

    private sealed class Evidence
    {
        private readonly RunRecord _run;
        private readonly HashSet<int> _roster = [];
        private readonly Dictionary<uint, LinkRow> _commands = [];

        public Evidence(RunRecord run)
        {
            _run = run;

            foreach (LinkRow row in run.Link.Rows)
            {
                if (row.IsCommand)
                {
                    _commands[row.Correlation] = row;
                }
                else if (row.Is(GameEventKind.NpcSpawned))
                {
                    _roster.Add(row.Npc);
                }
            }
        }

        public ExpectationVerdict Judge(ScenarioExpectation expectation)
        {
            if (SubjectOf(expectation.Npc) is not { } subject)
            {
                return Unjudged($"NPC 나 직업 '{expectation.Npc}' 가 이 회차에 없다.");
            }

            if (expectation.Kind == ExpectationKind.Decision && _run.Decisions is null)
            {
                return Unjudged("이 회차에는 결정 기록이 없다.");
            }

            string? found = expectation.Kind == ExpectationKind.Decision
                ? FindDecision(expectation, subject)
                : FindRow(expectation, subject);

            if (found is not null)
            {
                return new ExpectationVerdict(
                    expectation, expectation.Negated ? ExpectationOutcome.Broken : ExpectationOutcome.Met, found);
            }

            // 못 찾았다는 것이 "없었다" 가 되려면 구간을 끝까지 봤어야 한다.
            if (expectation.ToTick > _run.Link.LastTick)
            {
                return Unjudged(
                    $"회차가 {_run.Link.LastTick}틱에 끝나 {expectation.ToTick}틱까지 보지 못했다.");
            }

            if (expectation.Kind == ExpectationKind.Decision && !_run.Decisions!.Whole)
            {
                return Unjudged("결정 기록이 온전하지 않아 없었다고 말할 수 없다.");
            }

            string window = expectation.ToTick is { } to
                ? $"{expectation.FromTick}~{to}틱"
                : $"{expectation.FromTick}틱부터 끝({_run.Link.LastTick}틱)까지";

            return new ExpectationVerdict(
                expectation,
                expectation.Negated ? ExpectationOutcome.Met : ExpectationOutcome.Broken,
                $"{window} 해당하는 기록이 없다.");

            ExpectationVerdict Unjudged(string detail) => new(expectation, ExpectationOutcome.Unjudged, detail);
        }

        /// <summary>대상 NPC 집합. null = 이 회차에 없는 이름, 빈 집합 = 가리지 않는다.</summary>
        private HashSet<int>? SubjectOf(string? name)
        {
            if (name is null)
            {
                return [];
            }

            if (_run.Names.TryFind(name, out NpcInstanceDef npc))
            {
                return _roster.Contains(npc.Id) ? [npc.Id] : null;
            }

            if (!_run.Data.Archetypes.TryGet(name, out ArchetypeDef archetype))
            {
                return null;
            }

            HashSet<int> members = [.. _roster.Where(id =>
                _run.Names.TryFind(id.ToString(CultureInfo.InvariantCulture), out NpcInstanceDef member)
                && member.Archetype == archetype.Code)];

            return members.Count > 0 ? members : null;
        }

        private string? FindRow(ScenarioExpectation expectation, HashSet<int> subject)
        {
            foreach (LinkRow row in _run.Link.Rows)
            {
                if (row.Tick < expectation.FromTick
                    || row.Tick > (expectation.ToTick ?? long.MaxValue)
                    || (subject.Count > 0 && !subject.Contains(row.Npc)))
                {
                    continue;
                }

                bool matches = expectation.Kind switch
                {
                    ExpectationKind.NpcAt =>
                        (row.Is(GameEventKind.NpcArrived) || row.Is(GameEventKind.NpcSpawned)) && InPlace(expectation, row.Poi),

                    ExpectationKind.CommandTo => row.IsCommand && InPlace(expectation, row.Poi),

                    _ => row.Is(expectation.Event!.Value)
                        && (expectation.Code is not { } code || code == row.Code)
                        && (expectation.Place.IsEmpty || InPlace(expectation, PlaceOf(row))),
                };

                if (matches)
                {
                    string who = row.Npc == 0 ? string.Empty : $" · {_run.Names.Of(row.Npc)}";
                    string where = _run.PlaceOf(PlaceOf(row)) is { } place ? $" · {place}" : string.Empty;

                    return $"{RunFiles.Link} {row.Line}번째 줄 · {row.Tick}틱{who}{where}";
                }
            }

            return null;
        }

        private string? FindDecision(ScenarioExpectation expectation, HashSet<int> subject)
        {
            foreach (DecisionRow row in _run.Decisions!.Rows)
            {
                if (row.Tick >= expectation.FromTick
                    && row.Tick <= (expectation.ToTick ?? long.MaxValue)
                    && row.Kind == expectation.Decision
                    && (expectation.Cause is not { } cause || cause == row.Cause)
                    && (subject.Count == 0 || subject.Contains(row.Npc)))
                {
                    return $"결정 {row.Id} · {row.Tick}틱 · {_run.Names.Of(row.Npc)}";
                }
            }

            return null;
        }

        /// <summary>
        /// 줄의 장소. 실패 이벤트에는 장소가 없으므로 그 명령이 향하던 곳을 쓴다.
        /// </summary>
        private ushort PlaceOf(LinkRow row) =>
            row.Poi != 0 || row.IsCommand
                ? row.Poi
                : _commands.TryGetValue(row.Correlation, out LinkRow command) ? command.Poi : (ushort)0;

        private static bool InPlace(ScenarioExpectation expectation, ushort poi) =>
            poi != 0 && expectation.Place.Contains(new PoiId(poi));
    }
}
