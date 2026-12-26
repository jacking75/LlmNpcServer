using Npc.World;

namespace Npc.Host.World;

/// <summary>관계 한 줄. 실제로 부딪친 상대만 있다.</summary>
public sealed record RelationView(int Npc, string Profession, int Affinity, int Interactions, long LastTick);

/// <summary>기억 한 줄. <paramref name="Cause"/> 는 근거가 된 저널 순번이다.</summary>
public sealed record MemoryView(string Kind, int Npc, string? Good, int Importance, long Tick, long Cause);

/// <summary>주민 한 사람.</summary>
/// <param name="Npc">NPC id.</param>
/// <param name="Goal">지금 목표. 욕구와 가진 것에서 규칙으로 나온다.</param>
/// <param name="Urgency">배고픈 정도. 0~100.</param>
public sealed record ResidentView(
    int Npc, string Profession, string Zone, string Tier, string Goal, int GoalVersion, int Urgency,
    IReadOnlyDictionary<string, int> Holdings, IReadOnlyList<RelationView> Relations, IReadOnlyList<MemoryView> Memories);

/// <summary>관계의 크기와 날마다의 도움.</summary>
/// <param name="Relations">관계 줄의 총수. 양쪽이 한 줄씩 가진다.</param>
/// <param name="Fullest">한 주민이 가진 가장 많은 줄. 상한을 넘지 않는다.</param>
/// <param name="HelpsByDay">날마다 먹을 것을 나눈 횟수.</param>
/// <param name="Reputations">다른 세력에게 한 거래·거절·도움이 쌓인 평판. 0 인 쌍은 뺀다.</param>
public sealed record SocialView(
    int Relations, int Fullest, int MaxRelations, int Memories, IReadOnlyDictionary<int, int> HelpsByDay,
    IReadOnlyDictionary<int, int> TalksByDay, IReadOnlyList<ReputationView> Reputations);

/// <summary>한 세력이 다른 세력을 보는 눈. -100~100.</summary>
public sealed record ReputationView(string Faction, string Other, int Value);

/// <summary>관계와 기억의 읽기 모델. 쓰는 곳은 세계의 저널 하나뿐이고 여기는 읽기만 한다.</summary>
internal sealed partial class StandaloneWorld
{
    private readonly SortedDictionary<int, int> _helps = [];
    private readonly SortedDictionary<int, int> _talks = [];

    /// <summary>주민 한 사람.</summary>
    /// <param name="npc">주민의 첨자. <see cref="IndexOf(int)"/> 로 얻는다.</param>
    public ResidentView Resident(int npc)
    {
        Resident who = State.Residents[npc];

        return new ResidentView(
            who.Id, ProfessionName(who.Profession), _def.Data.Zones[who.Zone].Id, State.TierOf(npc).ToString(),
            State.GoalOf(npc).ToString(), State.GoalVersion(npc), State.Urgency(npc, State.Tick),
            Enumerable.Range(0, State.GoodCount).Where(g => State.Balance(npc, g) > 0).ToDictionary(_def.NameOf, g => State.Balance(npc, g)),
            [.. State.RelationsOf(npc).OrderByDescending(r => r.Affinity).ThenBy(r => r.Other).Select(r => new RelationView(
                State.Residents[r.Other].Id, ProfessionName(State.Residents[r.Other].Profession), r.Affinity, r.Interactions, r.LastTick))],
            [.. State.MemoriesOf(npc).Select(m => new MemoryView(
                m.Kind.ToString(), State.Residents[m.Other].Id, m.Good > 0 ? _def.NameOf(m.Good) : null, m.Importance, m.Tick, m.Cause))]);
    }

    /// <summary>관계의 크기.</summary>
    public SocialView Social() => new(
        State.RelationCount, Enumerable.Range(0, State.Residents.Length).Max(i => State.RelationsOf(i).Count),
        _def.SocialRules.MaxRelations, Enumerable.Range(0, State.Residents.Length).Sum(i => State.MemoriesOf(i).Count),
        _helps, _talks,
        [.. from a in Enumerable.Range(0, State.FactionCapacity)
            from b in Enumerable.Range(0, State.FactionCapacity)
            where State.Reputation(a, b) != 0
            select new ReputationView(FactionName(a), FactionName(b), State.Reputation(a, b))]);

    private string FactionName(int code) =>
        _def.Data.Factions?.Factions.Where(f => f.Code.Value == code).Select(f => f.Id).FirstOrDefault() ?? $"faction:{code}";
}
