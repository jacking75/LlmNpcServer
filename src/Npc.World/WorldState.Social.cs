using System.Collections.Immutable;

namespace Npc.World;

/// <summary>관계·기억·평판과 역사. 저널에 있는 사실에서만 나온다.</summary>
public sealed partial class WorldState
{
    private readonly List<Relation>?[] _relations;
    private readonly List<Memory>?[] _memories;
    private readonly int[] _reputation;
    private readonly Queue<HistoryEntry> _history = new();
    private readonly List<OpenDecision> _decisions = [];

    /// <summary>세력 code 상한 + 1.</summary>
    public int FactionCapacity { get; }

    /// <summary>적은 역사의 수. 버린 것도 센다.</summary>
    public long HistoryCount { get; private set; }

    /// <summary>역사 전체의 연쇄 해시. 버린 줄도 들어 있다.</summary>
    public ulong HistoryHash { get; private set; } = 14_695_981_039_346_656_037UL;

    /// <summary>다음 결정 요청의 번호.</summary>
    public int NextRequest { get; private set; } = 1;

    /// <summary>들고 있는 역사.</summary>
    public IReadOnlyCollection<HistoryEntry> History => _history;

    /// <summary>답을 기다리는 결정.</summary>
    public IReadOnlyList<OpenDecision> Decisions => _decisions;

    /// <summary>한 주민의 관계. 상대 번호 오름차순이다.</summary>
    public IReadOnlyList<Relation> RelationsOf(int resident) => _relations[resident] ?? [];

    /// <summary>한 주민의 기억. 오래된 것부터다.</summary>
    public IReadOnlyList<Memory> MemoriesOf(int resident) => _memories[resident] ?? [];

    /// <summary>두 세력의 평판. -100~100.</summary>
    public int Reputation(int faction, int other) => _reputation[(faction * FactionCapacity) + other];

    /// <summary>관계 줄의 총수.</summary>
    public int RelationCount => _relations.Sum(r => r?.Count ?? 0);

    /// <summary>호감. 모르는 사이면 0.</summary>
    public int Affinity(int resident, int other) =>
        TryRelation(resident, other, out Relation relation) ? relation.Affinity : 0;

    /// <summary>관계를 찾는다.</summary>
    public bool TryRelation(int resident, int other, out Relation relation)
    {
        foreach (Relation r in _relations[resident] ?? [])
        {
            if (r.Other == other)
            {
                relation = r;
                return true;
            }
        }

        relation = default;
        return false;
    }

    private void OnTraded(WorldRecord record)
    {
        if (record.Subject < 0)
        {
            return;
        }

        Relate(record, record.Actor, record.Subject, Definition.SocialRules.TradeDelta);
        Relate(record, record.Subject, record.Actor, Definition.SocialRules.TradeDelta);
        Remember(record, record.Actor, MemoryKind.Traded, record.Subject, record.Args[0], 20);
        Remember(record, record.Subject, MemoryKind.Traded, record.Actor, record.Args[0], 20);
    }

    private void OnRefused(WorldRecord record)
    {
        if (record.Subject < 0)
        {
            return;
        }

        Relate(record, record.Actor, record.Subject, Definition.SocialRules.RefusedDelta);
        Remember(record, record.Actor, MemoryKind.Refused, record.Subject, record.Args[0], 50);
    }

    private void OnTalked(WorldRecord record)
    {
        Relate(record, record.Actor, record.Subject, Definition.SocialRules.TalkDelta, talked: true);
        Relate(record, record.Subject, record.Actor, Definition.SocialRules.TalkDelta, talked: true);
        Remember(record, record.Actor, MemoryKind.Talked, record.Subject, 0, 10);
        Remember(record, record.Subject, MemoryKind.Talked, record.Actor, 0, 10);
    }

    /// <summary>Actor 가 준 쪽, Subject 가 받은 쪽이다.</summary>
    private void OnHelped(WorldRecord record)
    {
        Relate(record, record.Subject, record.Actor, Definition.SocialRules.HelpDelta);
        Relate(record, record.Actor, record.Subject, Definition.SocialRules.HelpDelta / 2);
        Remember(record, record.Subject, MemoryKind.WasHelped, record.Actor, record.Args[0], 80);
        Remember(record, record.Actor, MemoryKind.GaveHelp, record.Subject, record.Args[0], 60);
        Write(record, HistoryKind.Helped, record.Args[0], 0, record.Args[1]);
    }

    private void Relate(WorldRecord record, int from, int to, int delta, bool talked = false)
    {
        if (!Definition.Social || from == to)
        {
            return;
        }

        List<Relation> edges = _relations[from] ??= [];
        int at = edges.FindIndex(r => r.Other == to);

        if (at < 0)
        {
            if (edges.Count >= Definition.SocialRules.MaxRelations)
            {
                edges.RemoveAt(WeakestOf(edges));
            }

            at = edges.FindIndex(r => r.Other > to);
            at = at < 0 ? edges.Count : at;
            edges.Insert(at, new Relation(to, 0, 0, 0, 0));
        }

        Relation before = edges[at];
        int affinity = Math.Clamp(before.Affinity + delta, -100, 100);

        edges[at] = new Relation(
            to, affinity, before.Interactions + 1, record.Tick, talked ? record.Tick : before.LastTalkTick);

        int threshold = Definition.SocialRules.HelpThreshold;

        if (before.Affinity < threshold && affinity >= threshold)
        {
            Write(record, HistoryKind.Befriended, 0, before.Affinity, affinity, from, to);
        }

        int mine = Residents[from].Faction, theirs = Residents[to].Faction;

        if (mine != theirs && !talked)
        {
            ref int reputation = ref _reputation[(mine * FactionCapacity) + theirs];
            reputation = Math.Clamp(reputation + Math.Sign(delta), -100, 100);
        }
    }

    /// <summary>호감의 크기가 가장 작은 줄. 같으면 오래된 쪽이다.</summary>
    private static int WeakestOf(List<Relation> edges)
    {
        int weakest = 0;

        for (int i = 1; i < edges.Count; i++)
        {
            (int, long) candidate = (Math.Abs(edges[i].Affinity), edges[i].LastTick);

            if (candidate.CompareTo((Math.Abs(edges[weakest].Affinity), edges[weakest].LastTick)) < 0)
            {
                weakest = i;
            }
        }

        return weakest;
    }

    private void Remember(WorldRecord record, int resident, MemoryKind kind, int other, int good, int importance)
    {
        if (!Definition.Social)
        {
            return;
        }

        List<Memory> memories = _memories[resident] ??= [];

        if (memories.Count >= Definition.SocialRules.MemoryCapacity)
        {
            int least = 0;

            for (int i = 1; i < memories.Count; i++)
            {
                if (memories[i].Importance < memories[least].Importance)
                {
                    least = i;
                }
            }

            memories.RemoveAt(least);
        }

        memories.Add(new Memory(kind, other, good, importance, record.Tick, record.Seq));
    }

    private void Expire(long tick)
    {
        long relationCutoff = tick - (Definition.SocialRules.RelationTtlDays * Definition.DayTicks);
        long memoryCutoff = tick - (Definition.SocialRules.MemoryTtlDays * Definition.DayTicks);

        for (int i = 0; i < Residents.Length; i++)
        {
            _relations[i]?.RemoveAll(r => r.LastTick < relationCutoff);
            _memories[i]?.RemoveAll(m => m.Tick < memoryCutoff);
        }
    }

    /// <summary>한 주민과 닿은 관계·기억을 양쪽에서 전부 지운다. 원장은 건드리지 않는다.</summary>
    private void ForgetResident(int resident)
    {
        _relations[resident] = null;
        _memories[resident] = null;

        for (int i = 0; i < Residents.Length; i++)
        {
            _relations[i]?.RemoveAll(r => r.Other == resident);
            _memories[i]?.RemoveAll(m => m.Other == resident);
        }

        HistoryEntry[] kept =
            [.. _history.Select(h => h.Actor == resident || h.Subject == resident
                ? h with { Actor = h.Actor == resident ? -1 : h.Actor, Subject = h.Subject == resident ? -1 : h.Subject }
                : h)];
        _history.Clear();

        foreach (HistoryEntry entry in kept)
        {
            _history.Enqueue(entry);
        }
    }

    private void Write(
        WorldRecord record, HistoryKind kind, int target, int before, int after, int? actor = null, int? subject = null)
    {
        if (!Definition.History)
        {
            return;
        }

        var entry = new HistoryEntry(
            ++HistoryCount, record.Tick, kind, record.Seq, actor ?? record.Actor, subject ?? record.Subject,
            record.Place, target, before, after);

        ReadOnlySpan<long> fields =
        [
            entry.Id, entry.Tick, (long)entry.Kind, entry.Cause, entry.Actor, entry.Subject, entry.Place, entry.Target,
            entry.Before, entry.After,
        ];

        foreach (long field in fields)
        {
            HistoryHash = unchecked((HistoryHash ^ (ulong)field) * 1_099_511_628_211UL);
        }

        if (_history.Count >= HistoryLimit)
        {
            _history.Dequeue();
        }

        _history.Enqueue(entry);
    }
}
