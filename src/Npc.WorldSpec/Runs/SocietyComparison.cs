using System.Collections.Immutable;

namespace Npc.WorldSpec.Runs;

/// <summary>한쪽 회차에만 있는 사건.</summary>
/// <param name="Tick">틱.</param>
/// <param name="Day">0 부터 센다.</param>
/// <param name="Kind">종류.</param>
/// <param name="Npc">당사자의 이름.</param>
/// <param name="Other">상대의 이름.</param>
/// <param name="Place">장소.</param>
/// <param name="What">무엇의 일인가.</param>
/// <param name="Cause">그 회차의 원장에서 근거가 된 순번.</param>
public sealed record SocietyFact(
    long Tick, int Day, string Kind, string? Npc, string? Other, string? Place, string What, long Cause);

/// <summary>한 사람이 다른 사람에게 가진 호감이 다르다. 모르는 사이면 null 이다.</summary>
public sealed record BondDifference(string Npc, string Other, int? Left, int? Right);

/// <summary>
/// 두 회차의 사회가 어떻게 다른가. <b>세계가 남긴 사실만 견준다.</b> 하나라도 기록이 없으면 비교 자체가 없다.
/// </summary>
/// <param name="Left">왼쪽 회차의 관계의 크기.</param>
/// <param name="Right">오른쪽 회차의 관계의 크기.</param>
/// <param name="Reasons">고른 까닭마다의 횟수. 이름은 <c>Bought/Friend</c> 꼴이다. 많이 달라진 순서다.</param>
/// <param name="Facts">사건의 종류마다의 횟수. 많이 달라진 순서다.</param>
/// <param name="OnlyLeft">왼쪽에만 있는 사건. 일어난 순서로 앞의 것만 싣는다.</param>
/// <param name="OnlyRight">오른쪽에만 있는 사건. 일어난 순서로 앞의 것만 싣는다.</param>
/// <param name="BondsChanged">달라진 관계 줄의 수.</param>
/// <param name="Bonds">가장 많이 달라진 관계.</param>
/// <param name="LeftProposals">왼쪽 회차가 모델에게 물은 것. 기록하지 않은 회차면 null.</param>
/// <param name="RightProposals">오른쪽 회차가 모델에게 물은 것.</param>
public sealed record SocietyComparison(
    SocialState Left,
    SocialState Right,
    ImmutableArray<CountDifference> Reasons,
    ImmutableArray<CountDifference> Facts,
    ImmutableArray<SocietyFact> OnlyLeft,
    ImmutableArray<SocietyFact> OnlyRight,
    int BondsChanged,
    ImmutableArray<BondDifference> Bonds,
    ProposalState? LeftProposals,
    ProposalState? RightProposals)
{
    /// <summary>한쪽에만 있는 사건과 관계를 몇 줄까지 싣는가. 센 수는 전부다.</summary>
    public const int Shown = 40;

    /// <summary>견준다. 둘 다 사회를 기록한 회차가 아니면 null.</summary>
    public static SocietyComparison? Of(RunRecord left, RunRecord right)
    {
        ArgumentNullException.ThrowIfNull(left);
        ArgumentNullException.ThrowIfNull(right);

        if (left is not { Economy.Social: { } a, History: { } leftHistory, Choices: { } leftChoices, Residents: { } leftPeople }
            || right is not { Economy.Social: { } b, History: { } rightHistory, Choices: { } rightChoices, Residents: { } rightPeople })
        {
            return null;
        }

        BondDifference[] bonds = [.. BondsOf()];

        return new SocietyComparison(
            a, b,
            Counts(leftChoices.Rows, rightChoices.Rows, c => $"{c.Outcome}/{c.Because}"),
            Counts(leftHistory.Facts, rightHistory.Facts, f => f.Kind),
            OnlyIn(left, leftHistory, right, rightHistory),
            OnlyIn(right, rightHistory, left, leftHistory),
            bonds.Length,
            [.. bonds.OrderByDescending(d => Math.Abs((d.Left ?? 0) - (d.Right ?? 0)))
                .ThenBy(d => d.Npc, StringComparer.Ordinal).ThenBy(d => d.Other, StringComparer.Ordinal).Take(Shown)],
            left.Economy.Proposals, right.Economy.Proposals);

        // 인원을 바꾸면 뒤 직업의 번호가 밀린다. 번호가 아니라 이름으로 짝을 짓는다.
        IEnumerable<BondDifference> BondsOf()
        {
            Dictionary<(string, string), int> here = Flatten(left, leftPeople), there = Flatten(right, rightPeople);

            foreach ((string npc, string other) in here.Keys.Union(there.Keys))
            {
                int? x = here.TryGetValue((npc, other), out int l) ? l : null, y = there.TryGetValue((npc, other), out int r) ? r : null;

                if (x != y)
                {
                    yield return new BondDifference(npc, other, x, y);
                }
            }
        }

        static Dictionary<(string, string), int> Flatten(RunRecord run, WorldResidents people) => people.All
            .SelectMany(p => p.Relations.Select(r => (Key: (run.Names.Of(p.Npc), run.Names.Of(r.Npc)), r.Affinity)))
            .ToDictionary(x => x.Key, x => x.Affinity);
    }

    /// <summary>
    /// 때는 보지 않는다. 같은 두 사람이 한 시간 늦게 가까워진 것은 한쪽에만 있는 사건이 아니다. 하루의 마감은 사건이 아니라 뺀다.
    /// 서로 가까워지면 두 줄이 생기지만 한 사건이다.
    /// </summary>
    private static ImmutableArray<SocietyFact> OnlyIn(RunRecord run, WorldHistory here, RunRecord other, WorldHistory there)
    {
        var rest = there.Facts.GroupBy(f => Key(other, f)).ToDictionary(g => g.Key, g => g.Count());
        var only = ImmutableArray.CreateBuilder<SocietyFact>();

        foreach (HistoryFact fact in here.Facts.Where(f => f.Kind != "DayPassed"))
        {
            if (rest.GetValueOrDefault(Key(run, fact)) is > 0 and int left)
            {
                rest[Key(run, fact)] = left - 1;
            }
            else if (only.Count < Shown
                && !only.Any(o => o.Cause == fact.Cause && o.Kind == fact.Kind && o.Npc == Name(run, fact.Other) && o.Other == Name(run, fact.Npc)))
            {
                only.Add(new SocietyFact(
                    fact.Tick, fact.Day, fact.Kind, Name(run, fact.Npc), Name(run, fact.Other), fact.Place, fact.What, fact.Cause));
            }
        }

        return only.ToImmutable();

        static string? Name(RunRecord run, int? npc) => npc is { } id ? run.Names.Of(id) : null;
        static (string, string?, string?, string) Key(RunRecord run, HistoryFact f) => (f.Kind, Name(run, f.Npc), Name(run, f.Other), f.What);
    }

    private static ImmutableArray<CountDifference> Counts<T>(ImmutableArray<T> left, ImmutableArray<T> right, Func<T, string> name)
    {
        var a = left.GroupBy(name).ToDictionary(g => g.Key, g => g.LongCount());
        var b = right.GroupBy(name).ToDictionary(g => g.Key, g => g.LongCount());

        return [.. a.Keys.Union(b.Keys).Select(k => new CountDifference(null, k, a.GetValueOrDefault(k), b.GetValueOrDefault(k)))
            .Where(d => d.Left != d.Right).OrderByDescending(d => Math.Abs(d.Left - d.Right)).ThenBy(d => d.Name, StringComparer.Ordinal)];
    }
}
