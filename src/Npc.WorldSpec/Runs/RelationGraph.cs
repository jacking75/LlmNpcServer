using System.Collections.Immutable;

namespace Npc.WorldSpec.Runs;

/// <summary>그래프의 점 하나.</summary>
public sealed record GraphResident(int Npc, string Profession);

/// <summary>두 사람 사이. 양쪽의 호감이 다를 수 있어 둘 다 둔다.</summary>
/// <param name="A">한 사람.</param>
/// <param name="B">다른 사람.</param>
/// <param name="FromA">A 가 B 에게 가진 호감. 그쪽 줄이 없으면 null.</param>
/// <param name="FromB">B 가 A 에게 가진 호감.</param>
/// <param name="Interactions">실제로 상대한 횟수. 더 많이 기억하는 쪽의 것이다.</param>
public sealed record GraphTie(int A, int B, int? FromA, int? FromB, int Interactions)
{
    /// <summary>둘 중 0 에서 더 먼 호감.</summary>
    public int Strength => Math.Abs(FromA ?? 0) >= Math.Abs(FromB ?? 0) ? FromA ?? 0 : FromB ?? 0;
}

/// <summary>
/// 그릴 관계. <b>실제로 상대한 사이만 있고 그것도 짙은 것부터 상한까지만 싣는다</b> — 1만 명의 관계는 8만 줄이라
/// 전부 그리면 읽을 수도 없고 화면도 멎는다. 뺀 수를 같이 말한다.
/// </summary>
/// <param name="People">선에 닿은 사람. 직업과 번호 순이다.</param>
/// <param name="Ties">짙은 순서.</param>
/// <param name="Total">상한을 두기 전의 사이의 수.</param>
public sealed record RelationGraph(ImmutableArray<GraphResident> People, ImmutableArray<GraphTie> Ties, int Total)
{
    /// <summary>한 장에 그리는 선의 상한.</summary>
    public const int MaxTies = 60;

    /// <summary>세계 전체에서 가장 짙은 사이.</summary>
    /// <param name="residents">주민들.</param>
    /// <param name="max">선의 상한.</param>
    public static RelationGraph Of(WorldResidents residents, int max = MaxTies)
    {
        ArgumentNullException.ThrowIfNull(residents);

        var ties = new Dictionary<(int, int), GraphTie>();

        foreach (ResidentState who in residents.All)
        {
            foreach (RelationState relation in who.Relations)
            {
                Add(ties, who.Npc, relation);
            }
        }

        return Cut(ties.Values, max, npc => residents.Of(npc)?.Profession);
    }

    /// <summary>한 사람의 둘레. 이웃끼리의 사이는 싣지 않는다 — 살아 있는 서버에 이웃마다 물어야 하기 때문이다.</summary>
    public static RelationGraph Around(ResidentState who, int max = MaxTies)
    {
        ArgumentNullException.ThrowIfNull(who);

        var ties = new Dictionary<(int, int), GraphTie>();
        var names = who.Relations.ToDictionary(r => r.Npc, r => r.Profession);
        names[who.Npc] = who.Profession;

        foreach (RelationState relation in who.Relations)
        {
            Add(ties, who.Npc, relation);
        }

        return Cut(ties.Values, max, npc => names.GetValueOrDefault(npc));
    }

    private static void Add(Dictionary<(int, int), GraphTie> ties, int npc, RelationState relation)
    {
        bool first = npc < relation.Npc;
        (int, int) key = first ? (npc, relation.Npc) : (relation.Npc, npc);
        GraphTie tie = ties.GetValueOrDefault(key) ?? new GraphTie(key.Item1, key.Item2, null, null, 0);

        ties[key] = (first ? tie with { FromA = relation.Affinity } : tie with { FromB = relation.Affinity }) with
        {
            Interactions = Math.Max(tie.Interactions, relation.Interactions),
        };
    }

    private static RelationGraph Cut(IReadOnlyCollection<GraphTie> all, int max, Func<int, string?> professionOf)
    {
        ImmutableArray<GraphTie> ties = [.. all.OrderByDescending(t => Math.Abs(t.Strength)).ThenByDescending(t => t.Interactions)
            .ThenBy(t => t.A).ThenBy(t => t.B).Take(max)];

        return new RelationGraph(
            [.. ties.SelectMany(t => new[] { t.A, t.B }).Distinct().Select(n => new GraphResident(n, professionOf(n) ?? string.Empty))
                .OrderBy(p => p.Profession, StringComparer.Ordinal).ThenBy(p => p.Npc)],
            ties, all.Count);
    }
}
