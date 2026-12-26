using Npc.World;

namespace Npc.Host.World;

/// <summary>분개 한 줄. <paramref name="Account"/> 는 <c>npc:번호</c> · 선언 계정 id · 경계 이름이다.</summary>
public sealed record PostingView(string Account, string Good, int Amount);

/// <summary>거래에서 견준 후보 하나. <paramref name="Why"/> 가 <c>None</c> 이면 살 수 있었다.</summary>
public sealed record CandidateView(string Good, string Seller, int Price, int Amount, int Cost, string Why);

/// <summary>저널 한 줄. 원인(<paramref name="Cause"/>)을 거슬러 올라가면 왜 그렇게 됐는지 나온다.</summary>
/// <param name="Npc">NPC id. 주민의 일이 아니면 null.</param>
/// <param name="Why">성립하지 않은 까닭. 성립했으면 null.</param>
public sealed record LedgerEntryView(
    long Seq, long Tick, string Kind, long Cause, int? Npc, int? Other, string? Place, uint Correlation, string? Why,
    string? Good, int Amount, IReadOnlyList<PostingView> Postings, IReadOnlyList<CandidateView> Candidates);

/// <summary>저널 한 쪽. <paramref name="Oldest"/> 보다 앞의 것은 메모리에 없고 저널 파일에만 있다.</summary>
/// <param name="Next">다음 쪽의 <c>after</c>.</param>
public sealed record LedgerPage(long Oldest, long Last, long Next, IReadOnlyList<LedgerEntryView> Entries);

/// <summary>경제 주기 하나의 끝. 배열의 차례는 <see cref="SeriesView"/> 의 이름표와 같다.</summary>
/// <param name="Hungry">끼니를 두 번 넘게 거른 주민 수.</param>
public sealed record SeriesPoint(
    long Tick, IReadOnlyList<int> Prices, IReadOnlyList<int> Stocks, IReadOnlyList<long> Produced,
    IReadOnlyList<long> Consumed, int Trades, int Refused, int Hungry);

/// <summary>주기마다의 값·재고·생산·소비. 생산과 소비는 그 주기의 몫이다.</summary>
public sealed record SeriesView(IReadOnlyList<string> Markets, IReadOnlyList<string> Goods, IReadOnlyList<SeriesPoint> Points);

/// <summary>하루 동안 한 직업이 한 장소로 떠난 횟수. 명령에서 센다 — 원장이 바뀌어도 이것이 그대로면 행동은 안 바뀐 것이다.</summary>
public sealed record TripView(int Day, string Profession, string Place, int Count);

/// <summary>하루 동안 한 직업이 한 까닭으로 거래하지 못한 횟수.</summary>
public sealed record RefusalView(int Day, string Profession, string Good, string Why, int Count);

/// <summary>직업마다 가진 것의 합. 나눠 맡은 세계에서는 이 샤드가 맡은 주민만 센다.</summary>
public sealed record GroupView(string Profession, int Residents, IReadOnlyDictionary<string, int> Holdings, int Hungry);

/// <summary>원장·주기 기록의 읽기 모델.</summary>
internal sealed partial class StandaloneWorld
{
    /// <summary>메모리에 들고 있는 저널 줄 수. 그 앞은 저널 파일에만 있다.</summary>
    public const int LedgerCapacity = 32_768;

    /// <summary>한 쪽의 상한.</summary>
    public const int MaxPage = 500;

    /// <summary>한 번 물을 때 훑는 줄의 상한. 거르는 조건이 드물어도 세계를 세우지 않는다.</summary>
    private const int MaxScan = 8_192;

    private const int SeriesCapacity = 4_096;

    private readonly WorldRecord[] _ledger = new WorldRecord[LedgerCapacity];
    private readonly Queue<SeriesPoint> _series = new();
    private readonly SortedDictionary<(int Day, int Profession, int Place), int> _trips = [];
    private readonly SortedDictionary<(int Day, int Profession, int Good, byte Why), int> _refusals = [];
    private long[] _producedBefore = [];
    private long[] _consumedBefore = [];
    private long _ledgerFirst;
    private long _ledgerLast;
    private int _trades;
    private int _refused;

    /// <summary>저널 한 쪽. 확정된 것만 있다.</summary>
    /// <param name="after">이 순번 뒤부터.</param>
    /// <param name="limit">줄 수. 1~500.</param>
    /// <param name="npc">이 NPC 가 당사자이거나 상대인 것만.</param>
    /// <param name="kind">이 종류만. 모르는 이름이면 0건이다.</param>
    public LedgerPage Ledger(long after, int limit, int? npc, string? kind)
    {
        int? who = npc is { } id ? IndexOf(id) : null;
        var entries = new List<LedgerEntryView>();
        long seq = Math.Max(after + 1, _ledgerFirst);
        long stop = Math.Min(_ledgerLast, seq + MaxScan - 1);
        int size = Math.Clamp(limit, 1, MaxPage);

        for (; seq <= stop && entries.Count < size; seq++)
        {
            WorldRecord record = _ledger[seq % LedgerCapacity];

            if ((who is null || (who >= 0 && (record.Actor == who || record.Subject == who)))
                && (kind is null || string.Equals(record.Kind.ToString(), kind, StringComparison.OrdinalIgnoreCase)))
            {
                entries.Add(ViewOf(record));
            }
        }

        return new LedgerPage(_ledgerFirst, _ledgerLast, Math.Max(after, seq - 1), entries);
    }

    /// <summary>주기 기록.</summary>
    public SeriesView Series() => new(
        [.. _def.Markets.Select(m => $"{_def.Accounts[m.Account].Id}/{_def.NameOf(m.Good)}")],
        [.. Enumerable.Range(0, State.GoodCount).Select(_def.NameOf)],
        [.. _series]);

    /// <summary>날마다 누가 어디로 떠났는가.</summary>
    public IReadOnlyList<TripView> Trips() =>
        [.. _trips.Select(t => new TripView(
            t.Key.Day, ProfessionName(t.Key.Profession), PlaceName(t.Key.Place)!, t.Value))];

    /// <summary>날마다 누가 무엇을 왜 못 사고팔았는가.</summary>
    public IReadOnlyList<RefusalView> Refusals() =>
        [.. _refusals.Select(r => new RefusalView(
            r.Key.Day, ProfessionName(r.Key.Profession), _def.NameOf(r.Key.Good), ((TradeWhy)r.Key.Why).ToString(), r.Value))];

    /// <summary>직업마다의 지금 형편.</summary>
    public IReadOnlyList<GroupView> Groups() =>
        [.. Enumerable.Range(0, State.Residents.Length).Where(State.Owns).GroupBy(i => State.Residents[i].Profession).OrderBy(g => g.Key)
            .Select(group => new GroupView(
                ProfessionName(group.Key), group.Count(),
                Enumerable.Range(0, State.GoodCount).ToDictionary(_def.NameOf, good => group.Sum(i => State.Balance(i, good))),
                group.Count(IsStarving)))];

    /// <summary>확정된 기록을 읽기 모델에 올린다.</summary>
    private void Publish(WorldRecord record)
    {
        _ledger[record.Seq % LedgerCapacity] = record;
        _ledgerLast = record.Seq;
        _ledgerFirst = _ledgerFirst == 0 ? record.Seq : Math.Max(_ledgerFirst, record.Seq - LedgerCapacity + 1);

        _trades += record.Kind == RecordKind.TradeSettled ? 1 : 0;

        if (record.Kind == RecordKind.Shock && (ShockKind)record.Args[0] != ShockKind.Focus)
        {
            KeepShock(new ShockFact(record.Seq, record.Tick, (ShockKind)record.Args[0], record.Args[1], record.Args[2] != 0));
        }

        if (record.Kind is RecordKind.Helped or RecordKind.Talked)
        {
            SortedDictionary<int, int> days = record.Kind == RecordKind.Helped ? _helps : _talks;
            int day = (int)(record.Tick / _def.DayTicks);
            days[day] = days.GetValueOrDefault(day) + 1;
        }

        if (record.Kind == RecordKind.TradeFailed)
        {
            _refused++;
            var key = ((int)(record.Tick / _def.DayTicks), State.Residents[record.Actor].Profession, record.Args[0], record.Reason);
            _refusals[key] = _refusals.GetValueOrDefault(key) + 1;
        }
    }

    private void CountTrip(int resident, int place, long tick)
    {
        (int, int, int) key = ((int)(tick / _def.DayTicks), State.Residents[resident].Profession, place);
        _trips[key] = _trips.GetValueOrDefault(key) + 1;
    }

    private void StartSeries()
    {
        (_producedBefore, _consumedBefore) = Flows();
        SeedShocks();
    }

    private (long[] Produced, long[] Consumed) Flows() => (
        [.. Enumerable.Range(0, State.GoodCount).Select(g => State.Totals(g).Produced)],
        [.. Enumerable.Range(0, State.GoodCount).Select(g => State.Totals(g).Consumed)]);

    private void SamplePeriod(long tick)
    {
        (long[] produced, long[] consumed) = Flows();
        if (_series.Count >= SeriesCapacity)
        {
            _series.Dequeue();
        }

        _series.Enqueue(new SeriesPoint(
            tick,
            [.. Enumerable.Range(0, _def.Markets.Length).Select(State.Price)],
            [.. _def.Markets.Select(m => State.Balance(State.DeclaredAccount(m.Account), m.Good))],
            [.. produced.Select((p, g) => p - _producedBefore[g])],
            [.. consumed.Select((c, g) => c - _consumedBefore[g])],
            _trades, _refused, Enumerable.Range(0, State.Residents.Length).Count(IsStarving)));

        (_producedBefore, _consumedBefore, _trades, _refused) = (produced, consumed, 0, 0);
    }

    private bool IsStarving(int resident) => State.Urgency(resident, State.Tick) >= 100;

    private LedgerEntryView ViewOf(WorldRecord record)
    {
        bool trade = record.Kind is RecordKind.TradeReserved or RecordKind.TradeSettled or RecordKind.TradeFailed;
        bool goods = trade || record.Kind is RecordKind.Consumed or RecordKind.ConsumeFailed or RecordKind.Moved
            or RecordKind.WorkReserved or RecordKind.WorkSettled or RecordKind.WorkFailed or RecordKind.Helped;
        var candidates = new List<CandidateView>();

        for (int i = 0, at = 6; trade && i < record.Args[5]; i++, at += 6)
        {
            candidates.Add(new CandidateView(
                _def.NameOf(record.Args[at]), AccountName(record.Args[at + 1]), record.Args[at + 2], record.Args[at + 3],
                record.Args[at + 4], ((TradeWhy)record.Args[at + 5]).ToString()));
        }

        return new LedgerEntryView(
            record.Seq, record.Tick, record.Kind.ToString(), record.Cause,
            IdOf(record.Actor), IdOf(record.Subject), PlaceName(record.Place),
            record.Correlation,
            record.Reason == 0 ? null
                : trade ? ((TradeWhy)record.Reason).ToString() : ((Contracts.ActionFailReason)record.Reason).ToString(),
            goods ? _def.NameOf(record.Args[0]) : null, goods ? record.Args[1] : 0,
            [.. record.Postings.Select(p => new PostingView(AccountName(p.Account), _def.NameOf(p.Good), p.Amount))],
            candidates);
    }

    /// <summary>밖으로 나가는 번호는 전부 NPC id 다. 안에서 쓰는 첨자는 <c>--npcs</c> 로 일부만 뽑은 회차에서 id 와 다르다.</summary>
    private int? IdOf(int resident) => resident < 0 ? null : State.Residents[resident].Id;

    /// <summary>NPC id 의 주민. 이 세계에 없으면 -1.</summary>
    public int IndexOf(int npc) => _index.GetValueOrDefault(npc, -1);

    private string AccountName(int account)
    {
        int declared = account - State.Residents.Length, source = declared - _def.Accounts.Length;
        int route = source - _def.Sources.Length, zone = route - _def.Routes.Length;

        return account switch
        {
            Boundary.Initial => "initial",
            Boundary.Produced => "produced",
            Boundary.Consumed => "consumed",
            Boundary.Discarded => "discarded",
            Boundary.Away => "away",
            _ when declared < 0 => $"npc:{IdOf(account)}",
            _ when source < 0 => _def.Accounts[declared].Id,
            _ when route < 0 => $"source:{_def.Sources[source].Id}",
            _ when zone < 0 => $"route:{_def.Routes[route].Id}",
            _ => $"zone:{_def.Data.Zones[new Contracts.ZoneId((ushort)zone)].Id}",
        };
    }

    private string? PlaceName(int place) => place == 0 ? null : _def.Data.Pois[new Contracts.PoiId((ushort)place)].Id;

    private string ProfessionName(int profession) => _def.Data.Archetypes[new Contracts.ArchetypeId((ushort)profession)].Id;
}
