using System.Globalization;
using Npc.World;

namespace Npc.Host.World;

/// <summary>역사 한 줄. 저널에 있는 사실만 적는다. 만들어 낸 문장은 없다.</summary>
/// <param name="Cause">근거가 된 저널 순번.</param>
/// <param name="What">무엇의 일인가. 종류마다 다르다 — 시장이면 <c>market/bread</c>, 길이면 <c>route:farm_road</c>, 거절한 제안이면 <c>request:12/Stale</c>.</param>
public sealed record HistoryView(
    long Id, long Tick, int Day, string Kind, long Cause, int? Npc, int? Other, string? Place, string What, int Before,
    int After);

/// <summary>역사 한 쪽.</summary>
/// <param name="Oldest">들고 있는 가장 오래된 줄. 그 앞은 저널에서 다시 세울 수 있다.</param>
/// <param name="Count">지금까지 적은 줄 수.</param>
/// <param name="Hash">버린 줄까지 전부 이은 해시. 두 세계의 역사가 같은지 이것으로 견준다.</param>
/// <param name="Next">다음 쪽의 <c>after</c>.</param>
public sealed record HistoryPage(long Oldest, long Count, string Hash, long Next, IReadOnlyList<HistoryView> Entries);

/// <summary>멈춰 있는 공급원·길·계정.</summary>
public sealed record ShockView(long Seq, long Tick, string What);

/// <summary>주민의 결정 하나와 그 까닭.</summary>
/// <param name="Outcome"><c>Bought</c> · <c>Refused</c> · <c>Helped</c>.</param>
/// <param name="Because">
/// <c>Usual</c> 찾던 것을 시장에서 샀다 · <c>Substitute</c> 다른 물건이 나았다 · <c>Friend</c> 시장에도 있는데 가까운 사람에게 샀다 ·
/// <c>OtherSeller</c> 시장에 없어 자리의 장사꾼에게 샀다 · <c>Hungry</c> 급해서 비싼 값을 받아들였다 · 못 샀으면 그 까닭.
/// </param>
/// <param name="Candidates">견준 후보. <paramref name="Affinities"/> 와 차례가 같다.</param>
/// <param name="Upstream">찾던 물건의 공급 사슬에서 그때 멈춰 있던 곳. 원인일 수 있는 것이지 증명은 아니다.</param>
public sealed record DecisionView(
    long Seq, long Tick, int Npc, string? Goal, int? Urgency, string? Wanted, string? Got, int Amount, string? From,
    string Outcome, string Because, IReadOnlyList<CandidateView> Candidates, IReadOnlyList<int> Affinities,
    IReadOnlyList<ShockView> Upstream);

/// <summary>결정 한 쪽.</summary>
public sealed record DecisionPage(long Oldest, long Last, long Next, IReadOnlyList<DecisionView> Decisions);

/// <summary>역사와 결정의 읽기 모델. 저널에 있는 기록만 보고 만든다.</summary>
internal sealed partial class StandaloneWorld
{
    /// <summary>들고 있는 충격 기록의 상한.</summary>
    private const int ShockCapacity = 1_024;

    private readonly Queue<ShockFact> _shocks = new();
    private readonly Dictionary<int, HashSet<int>> _feeds = [];

    private readonly record struct ShockFact(long Seq, long Tick, ShockKind Kind, int Target, bool On);

    /// <summary>역사 한 쪽.</summary>
    public HistoryPage History(long after, int limit, string? kind)
    {
        int size = Math.Clamp(limit, 1, MaxPage);
        var entries = new List<HistoryView>();
        long next = after;

        foreach (HistoryEntry entry in State.History)
        {
            if (entry.Id <= after)
            {
                continue;
            }

            if (entries.Count == size)
            {
                break;
            }

            next = entry.Id;

            if (kind is null || string.Equals(entry.Kind.ToString(), kind, StringComparison.OrdinalIgnoreCase))
            {
                entries.Add(ViewOf(entry));
            }
        }

        return new HistoryPage(
            State.History.Count == 0 ? 0 : State.History.First().Id, State.HistoryCount,
            State.HistoryHash.ToString("x16", CultureInfo.InvariantCulture), next, entries);
    }

    /// <summary>결정 한 쪽. 사고 나눈 것만 센다 — 파는 것은 고를 것이 없다.</summary>
    public DecisionPage Decisions(long after, int limit, int? npc)
    {
        int? who = npc is { } id ? IndexOf(id) : null;
        var decisions = new List<DecisionView>();
        long seq = Math.Max(after + 1, _ledgerFirst);
        long stop = Math.Min(_ledgerLast, seq + MaxScan - 1);
        int size = Math.Clamp(limit, 1, MaxPage);

        for (; seq <= stop && decisions.Count < size; seq++)
        {
            WorldRecord record = _ledger[seq % LedgerCapacity];

            if ((who is null || record.Actor == who || (record.Kind == RecordKind.Helped && record.Subject == who))
                && Decide(record) is { } decision)
            {
                decisions.Add(decision);
            }
        }

        return new DecisionPage(_ledgerFirst, _ledgerLast, Math.Max(after, seq - 1), decisions);
    }

    private DecisionView? Decide(WorldRecord record)
    {
        if (record.Kind == RecordKind.Helped)
        {
            // 받은 쪽의 결정 옆에 놓이게 받은 사람을 주인공으로 적는다.
            return new DecisionView(
                record.Seq, record.Tick, State.Residents[record.Subject].Id, null, null, null, _def.NameOf(record.Args[0]), record.Args[1],
                AccountName(record.Actor), "Helped", "Friend", [], [], []);
        }

        if (record.Kind is not (RecordKind.TradeReserved or RecordKind.TradeFailed) || record.Args[3] != 1 || record.Cause != 0)
        {
            return null;
        }

        CandidateView[] candidates = [.. ViewOf(record).Candidates];
        int tail = 6 + (candidates.Length * 6);
        bool known = record.Args.Length > tail + 1;
        int[] affinities = known ? [.. record.Args.AsSpan()[(tail + 2)..]] : [];
        bool bought = record.Kind == RecordKind.TradeReserved;
        int wanted = candidates.Length > 0 ? record.Args[6] : record.Args[0];
        string? seller = null;
        string because;

        if (!bought)
        {
            because = ((TradeWhy)record.Reason).ToString();
        }
        else
        {
            seller = record.Subject >= 0 ? AccountName(record.Subject) : _def.Accounts[record.Args[2]].Id;
            CandidateView shop = candidates.First(c => c.Good == _def.NameOf(record.Args[0]));
            int market = _def.MarketIndex(record.Args[2], record.Args[0]);

            because = record.Args[0] != wanted ? "Substitute"
                : record.Subject >= 0 ? shop.Why == nameof(TradeWhy.None) ? "Friend" : "OtherSeller"
                : (long)record.Args[4] * 100 > (long)_def.Markets[market].BasePrice * _def.Decisions.PanicPercent ? "Hungry"
                : "Usual";
        }

        return new DecisionView(
            record.Seq, record.Tick, State.Residents[record.Actor].Id, known ? ((Goal)record.Args[tail]).ToString() : null,
            known ? record.Args[tail + 1] : null, _def.NameOf(wanted), bought ? _def.NameOf(record.Args[0]) : null,
            record.Args[1], seller, bought ? "Bought" : "Refused", because, candidates, affinities,
            because == "Usual" ? [] : UpstreamOf(wanted, record.Seq));
    }

    /// <summary>그 물건과 그 재료가 지나는 자리 가운데 그때 멈춰 있던 것.</summary>
    private List<ShockView> UpstreamOf(int good, long before)
    {
        HashSet<int> chain = Feeds(good);
        var active = new SortedDictionary<(ShockKind Kind, int Target), ShockFact>();

        foreach (ShockFact shock in _shocks.TakeWhile(s => s.Seq < before))
        {
            if (!shock.On)
            {
                active.Remove((shock.Kind, shock.Target));
            }
            else if (shock.Kind switch
            {
                ShockKind.Source => chain.Contains(_def.Sources[shock.Target].Good),
                ShockKind.Route => chain.Contains(_def.Routes[shock.Target].Good),
                _ => _def.Accounts[shock.Target].Role == AccountRole.Workshop
                    || chain.Any(g => _def.MarketIndex(shock.Target, g) >= 0),
            })
            {
                active[(shock.Kind, shock.Target)] = shock;
            }
        }

        return [.. active.Values.Select(s => new ShockView(s.Seq, s.Tick, TargetName(s.Kind, s.Target)))];
    }

    /// <summary>그 물건을 만드는 데 드는 것 전부. 자기도 든다.</summary>
    private HashSet<int> Feeds(int good)
    {
        if (_feeds.TryGetValue(good, out HashSet<int>? known))
        {
            return known;
        }

        var chain = new HashSet<int>();
        var queue = new Queue<int>([good]);

        while (queue.TryDequeue(out int next))
        {
            if (chain.Add(next) && _def.RecipeFor(next) is { } recipe)
            {
                foreach (GoodAmount input in recipe.Inputs)
                {
                    queue.Enqueue(input.Good);
                }
            }
        }

        return _feeds[good] = chain;
    }

    private HistoryView ViewOf(HistoryEntry entry) => new(
        entry.Id, entry.Tick, (int)(entry.Tick / _def.DayTicks), entry.Kind.ToString(), entry.Cause,
        IdOf(entry.Actor), IdOf(entry.Subject), PlaceName(entry.Place),
        entry.Kind switch
        {
            HistoryKind.Stopped or HistoryKind.Resumed => TargetName((ShockKind)entry.Before, entry.Target),
            HistoryKind.Stockout or HistoryKind.Restocked or HistoryKind.PriceHigh or HistoryKind.PriceNormal =>
                $"{_def.Accounts[_def.Markets[entry.Target].Account].Id}/{_def.NameOf(_def.Markets[entry.Target].Good)}",
            HistoryKind.Helped => _def.NameOf(entry.Target),
            HistoryKind.Befriended => "affinity",
            HistoryKind.DayPassed => $"day:{entry.Target}",
            HistoryKind.TierChanged or HistoryKind.OwnerChanged => $"zone:{_def.Data.Zones[new Contracts.ZoneId((ushort)entry.Target)].Id}",
            HistoryKind.DecisionRejected => $"request:{entry.Target}/{(DecisionWhy)entry.After}",
            _ => $"request:{entry.Target}",
        },
        entry.Before, entry.After);

    private string TargetName(ShockKind kind, int target) => kind switch
    {
        ShockKind.Source => $"source:{_def.Sources[target].Id}",
        ShockKind.Route => $"route:{_def.Routes[target].Id}",
        ShockKind.Account => $"account:{_def.Accounts[target].Id}",
        _ => $"zone:{_def.Data.Zones[new Contracts.ZoneId((ushort)target)].Id}",
    };

    /// <summary>되살린 세계가 이미 막혀 있는 길을 안다. 빼면 재기동한 뒤의 결정에 원인이 비어 보인다.</summary>
    private void SeedShocks()
    {
        foreach (HistoryEntry entry in State.History.Where(h => h.Kind is HistoryKind.Stopped or HistoryKind.Resumed))
        {
            KeepShock(new ShockFact(entry.Cause, entry.Tick, (ShockKind)entry.Before, entry.Target, entry.Kind == HistoryKind.Stopped));
        }
    }

    private void KeepShock(ShockFact shock)
    {
        if (_shocks.Count >= ShockCapacity)
        {
            _shocks.Dequeue();
        }

        _shocks.Enqueue(shock);
    }
}
