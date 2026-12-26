using System.Collections.Immutable;

namespace Npc.World;

/// <summary>
/// 세계의 상태. <b><see cref="Apply"/> 만 이것을 바꾼다</b> — 라이브와 재생이 같은 길을 지나므로
/// 같은 기록이면 같은 상태다.
///
/// 계정 번호: 주민 → 선언 계정 → 공급원 → 운송 중 → 존 집계 순으로 이어 붙인다.
/// </summary>
public sealed partial class WorldState
{
    /// <summary>멱등 판정에 기억하는 최근 명령 수(주민당).</summary>
    public const int RecentPerResident = 8;

    /// <summary>들고 있는 역사의 상한. 넘으면 오래된 것부터 버린다. 원본은 저널에 남는다.</summary>
    public const int HistoryLimit = 4_096;

    private readonly int[] _balance;
    private readonly int[] _reserved;
    private readonly long[] _initial;
    private readonly long[] _produced;
    private readonly long[] _consumed;
    private readonly long[] _discarded;

    private readonly bool[] _sourceStopped;
    private readonly bool[] _accountClosed;
    private readonly bool[] _routeClosed;
    private readonly bool[] _focused;
    private readonly long[] _shipArrival;
    private readonly int[] _price;
    private readonly int[] _unmet;
    private readonly bool[] _stockout;
    private readonly bool[] _priceHigh;

    private readonly long[] _lastMeal;
    private readonly byte[] _goal;
    private readonly int[] _goalVersion;
    private readonly OpenOp?[] _open;
    private readonly uint[] _recent;
    private readonly byte[] _recentAt;
    private readonly byte[] _tier;
    private readonly long[] _coarseAt;
    private readonly int[] _share;
    private readonly long[] _day = new long[(int)DayCount.Length];

    /// <summary>빈 세계를 만든다. 첫 기록은 <see cref="RecordKind.EpochOpened"/> 여야 한다.</summary>
    public WorldState(WorldDefinition definition, ImmutableArray<Resident> residents)
    {
        ArgumentNullException.ThrowIfNull(definition);

        Definition = definition;
        Residents = residents;
        GoodCount = definition.Goods.Length;
        ZoneCapacity = definition.Data.Zones.Zones.Max(z => z.Code.Value) + 1;

        int r = residents.Length, s = definition.Sources.Length, t = definition.Routes.Length;
        AccountCount = r + definition.Accounts.Length + s + t + ZoneCapacity;
        _balance = new int[AccountCount * GoodCount];
        _reserved = new int[AccountCount * GoodCount];
        _initial = new long[GoodCount];
        _produced = new long[GoodCount];
        _consumed = new long[GoodCount];
        _discarded = new long[GoodCount];
        _sourceStopped = new bool[s];
        _accountClosed = new bool[definition.Accounts.Length];
        _routeClosed = new bool[t];
        _focused = new bool[ZoneCapacity];
        _shipArrival = new long[t];
        _price = [.. definition.Markets.Select(m => m.BasePrice)];
        _unmet = new int[_price.Length];
        _stockout = new bool[_price.Length];
        _priceHigh = new bool[_price.Length];
        _lastMeal = new long[r];
        _goal = new byte[r];
        _goalVersion = new int[r];
        _open = new OpenOp?[r];
        _recent = new uint[r * RecentPerResident];
        _recentAt = new byte[r];
        _tier = new byte[r];
        _coarseAt = new long[r];
        _share = new int[r * GoodCount];

        _zoneOf = MapZones();
        _ownsZone = new bool[ZoneCapacity];
        Array.Fill(_ownsZone, true);
        _zoneEpoch = new int[ZoneCapacity];
        _owner = new int[ZoneCapacity];
        _holder = new int[r];
        _ordered = new bool[t];
        _orders = new bool[t];
        _away = new long[GoodCount];

        FactionCapacity = residents.IsEmpty ? 1 : residents.Max(p => p.Faction) + 1;
        _reputation = new int[FactionCapacity * FactionCapacity];
        _relations = new List<Relation>?[r];
        _memories = new List<Memory>?[r];

        foreach (var zone in definition.Fidelity?.Focus ?? [])
        {
            _focused[zone.Value] = true;
        }
    }

    /// <summary>규칙.</summary>
    public WorldDefinition Definition { get; }

    /// <summary>주민.</summary>
    public ImmutableArray<Resident> Residents { get; }

    /// <summary>재화 수.</summary>
    public int GoodCount { get; }

    /// <summary>계정 수.</summary>
    public int AccountCount { get; }

    /// <summary>존 code 상한 + 1.</summary>
    public int ZoneCapacity { get; }

    /// <summary>마지막으로 적용한 기록.</summary>
    public long Seq { get; private set; }

    /// <summary>마지막으로 적용한 기록의 틱.</summary>
    public long Tick { get; private set; }

    /// <summary>프로세스가 세계를 연 횟수. 옛 소유자의 명령과 지금 것을 가른다.</summary>
    public int Epoch { get; private set; }

    /// <summary>선언 계정의 번호.</summary>
    public int DeclaredAccount(int index) => Residents.Length + index;

    /// <summary>공급원의 번호.</summary>
    public int SourceAccount(int index) => Residents.Length + Definition.Accounts.Length + index;

    /// <summary>운송 중 계정의 번호.</summary>
    public int RouteAccount(int index) => SourceAccount(Definition.Sources.Length) + index;

    /// <summary>존 집계 계정의 번호.</summary>
    public int ZoneAccount(int zone) => RouteAccount(Definition.Routes.Length) + zone;

    /// <summary>가진 양.</summary>
    public int Balance(int account, int good) => _balance[(account * GoodCount) + good];

    /// <summary>예약을 뺀, 지금 쓸 수 있는 양.</summary>
    public int Available(int account, int good)
    {
        int at = (account * GoodCount) + good;
        return _balance[at] - _reserved[at];
    }

    /// <summary>통화를 뺀 재고의 합.</summary>
    public int StockOf(int account)
    {
        int sum = 0;

        for (int good = 1; good < GoodCount; good++)
        {
            sum += Balance(account, good);
        }

        return sum;
    }

    /// <summary>재화별 초기·생산·소비·폐기 누계.</summary>
    public (long Initial, long Produced, long Consumed, long Discarded) Totals(int good) =>
        (_initial[good], _produced[good], _consumed[good], _discarded[good]);

    /// <summary>공급원이 멈췄는가. 맡지 않은 존의 것은 멈춘 것과 같다.</summary>
    public bool IsSourceStopped(int source) => _sourceStopped[source] || !Owns(SourceAccount(source));

    /// <summary>계정이 닫혔는가. 맡지 않은 존의 것은 닫힌 것과 같다.</summary>
    public bool IsAccountClosed(int account) => _accountClosed[account] || !Owns(DeclaredAccount(account));

    /// <summary>운송로가 닫혔는가.</summary>
    public bool IsRouteClosed(int route) => _routeClosed[route];

    /// <summary>관심 존인가.</summary>
    public bool IsFocused(int zone) => _focused[zone];

    /// <summary>짐이 닿을 틱. 떠난 짐이 없으면 0.</summary>
    public long ShipmentArrival(int route) => _shipArrival[route];

    /// <summary>지금 값.</summary>
    public int Price(int market) => _price[market];

    /// <summary>이번 주기에 못 산 수요.</summary>
    public int Unmet(int market) => _unmet[market];

    /// <summary>품절 상태인가.</summary>
    public bool IsStockout(int market) => _stockout[market];

    /// <summary>마지막 끼니의 틱.</summary>
    public long LastMeal(int resident) => _lastMeal[resident];

    /// <summary>지금 목표.</summary>
    public Goal GoalOf(int resident) => (Goal)_goal[resident];

    /// <summary>목표가 바뀔 때마다 오르는 번호. 낡은 제안을 거른다.</summary>
    public int GoalVersion(int resident) => _goalVersion[resident];

    /// <summary>열려 있는 예약. 없으면 null.</summary>
    public OpenOp? Open(int resident) => _open[resident];

    /// <summary>처리 등급.</summary>
    public Fidelity TierOf(int resident) => (Fidelity)_tier[resident];

    /// <summary>거친 갱신을 마지막으로 받은 틱.</summary>
    public long CoarseAt(int resident) => _coarseAt[resident];

    /// <summary>집계에 들어갈 때 가져간 양. 돌아올 때 나누는 비율이 된다.</summary>
    public int Share(int resident, int good) => _share[(resident * GoodCount) + good];

    /// <summary>오늘의 합계.</summary>
    public long Today(DayCount count) => _day[(int)count];

    /// <summary>배고픈 정도. 0~100 이고 끼니 간격을 두 번 넘기면 100 이다.</summary>
    public int Urgency(int resident, long tick) =>
        Owns(resident) ? (int)Math.Clamp((tick - _lastMeal[resident]) * 50 / MealTicks, 0, 100) : 0;

    /// <summary>끼니 간격(틱).</summary>
    public long MealTicks => Math.Max(1, Definition.DayTicks * Definition.Household.MealHours / 24);

    /// <summary>이 epoch 에서 이미 닫힌 명령인가.</summary>
    public bool IsClosed(int resident, uint correlation) =>
        correlation != 0 && _recent.AsSpan(resident * RecentPerResident, RecentPerResident).Contains(correlation);

    /// <summary>
    /// 기록을 적용한다. 순번이 이미 지난 것이면 아무 일도 하지 않고 false 다(중복 재생).
    /// 규칙을 깨면 상태를 건드리지 않고 <see cref="WorldInvariantException"/> 을 던진다.
    /// </summary>
    public bool Apply(WorldRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);

        if (record.Seq <= Seq)
        {
            return false;
        }

        if (record.Seq != Seq + 1)
        {
            throw new WorldInvariantException($"기록 순번이 건너뛰었다: {Seq} 다음에 {record.Seq}.");
        }

        if (record.Tick < Tick)
        {
            throw new WorldInvariantException($"기록 {record.Seq} 의 틱 {record.Tick} 이 세계 틱 {Tick} 보다 앞선다.");
        }

        if (Seq == 0 && record.Kind != RecordKind.EpochOpened)
        {
            throw new WorldInvariantException("첫 기록은 EpochOpened 여야 한다.");
        }

        bool closes = record.Kind is RecordKind.WorkSettled or RecordKind.WorkFailed
            or RecordKind.TradeSettled or RecordKind.TradeFailed;
        bool opens = record.Kind is RecordKind.WorkReserved or RecordKind.TradeReserved;
        OpenOp? closing = closes ? _open[record.Actor] : null;

        if (opens && _open[record.Actor] is { } pending)
        {
            throw new WorldInvariantException($"주민 {record.Actor} 의 예약 {pending.Seq} 가 아직 열려 있다.");
        }

        if (Seq == 0)
        {
            TakeSeat(record.Args);
        }

        CheckShard(record);

        if (record.Kind == RecordKind.EpochOpened)
        {
            Array.Clear(_reserved);
            Array.Clear(_open);
            Array.Clear(_recent);
            Array.Clear(_recentAt);
        }

        Post(record, closing);

        Seq = record.Seq;
        Tick = record.Tick;

        if (closes)
        {
            _open[record.Actor] = null;
        }

        if (opens)
        {
            _open[record.Actor] = new OpenOp(
                record.Kind, record.Correlation, record.Seq, record.Tick, record.Place, record.Subject, record.Args,
                record.Holds);
        }
        else if (record.Correlation != 0 && record.Actor >= 0)
        {
            _recent[(record.Actor * RecentPerResident) + _recentAt[record.Actor]] = record.Correlation;
            _recentAt[record.Actor] = (byte)((_recentAt[record.Actor] + 1) % RecentPerResident);
        }

        ApplyKind(record);
        WatchMarkets(record);
        return true;
    }

    /// <summary>
    /// 규칙이 지금 서 있는지 전부 다시 센다. 비어 있으면 선다.
    /// 적용할 때마다 보는 것과 따로 두는 까닭은 스냅숏에서 읽은 상태도 재기 위해서다.
    /// </summary>
    public ImmutableArray<string> CheckInvariants()
    {
        var broken = ImmutableArray.CreateBuilder<string>();
        int[] held = new int[_reserved.Length];

        foreach (OpenOp? op in _open)
        {
            foreach (Posting hold in op?.Holds ?? [])
            {
                held[(hold.Account * GoodCount) + hold.Good] += hold.Amount;
            }
        }

        for (int good = 0; good < GoodCount; good++)
        {
            long sum = 0;

            for (int account = 0; account < AccountCount; account++)
            {
                int at = (account * GoodCount) + good;
                sum += _balance[at];

                if (_balance[at] < 0 || _reserved[at] < 0 || _reserved[at] > _balance[at] || held[at] != _reserved[at])
                {
                    broken.Add(
                        $"계정 {account} · {Definition.NameOf(good)}: 보유 {_balance[at]} · 예약 {_reserved[at]} · 열린 예약의 합 {held[at]}");
                }
            }

            long expected = _initial[good] + _produced[good] - _consumed[good] - _discarded[good] - _away[good];

            if (sum != expected)
            {
                broken.Add($"{Definition.NameOf(good)}: 계정 합 {sum} ≠ 초기+생산−소비−폐기−내보냄 {expected}");
            }
        }

        return broken.ToImmutable();
    }

    private void Post(WorldRecord record, OpenOp? closing)
    {
        Span<long> sums = stackalloc long[GoodCount];

        foreach (Posting posting in record.Postings)
        {
            if ((uint)posting.Good >= (uint)GoodCount || posting.Account >= AccountCount || posting.Account < Boundary.Away)
            {
                throw new WorldInvariantException($"기록 {record.Seq} 의 분개가 없는 계정이나 재화를 가리킨다: {posting}.");
            }

            sums[posting.Good] += posting.Amount;
        }

        for (int good = 0; good < GoodCount; good++)
        {
            if (sums[good] != 0)
            {
                throw new WorldInvariantException(
                    $"기록 {record.Seq}({record.Kind}) 의 {Definition.NameOf(good)} 분개 합이 0 이 아니라 {sums[good]} 다.");
            }
        }

        Shift(record.Postings, 1, _balance);
        Shift(closing?.Holds ?? [], -1, _reserved);
        Shift(record.Holds, 1, _reserved);

        if ((Overdrawn(record.Postings) ?? Overdrawn(record.Holds)) is { } bad)
        {
            Shift(record.Holds, -1, _reserved);
            Shift(closing?.Holds ?? [], 1, _reserved);
            Shift(record.Postings, -1, _balance);

            throw new WorldInvariantException(
                $"기록 {record.Seq}({record.Kind}) 가 계정 {bad.Account} 의 {Definition.NameOf(bad.Good)} 를 가진 것보다 많이 쓴다.");
        }

        foreach (Posting posting in record.Postings)
        {
            switch (posting.Account)
            {
                case Boundary.Initial:
                    _initial[posting.Good] -= posting.Amount;
                    break;
                case Boundary.Produced:
                    _produced[posting.Good] -= posting.Amount;
                    break;
                case Boundary.Consumed:
                    _consumed[posting.Good] += posting.Amount;
                    break;
                case Boundary.Discarded:
                    _discarded[posting.Good] += posting.Amount;
                    break;
                case Boundary.Away:
                    _away[posting.Good] += posting.Amount;
                    break;
                default:
                    break;
            }
        }
    }

    private Posting? Overdrawn(ImmutableArray<Posting> postings)
    {
        foreach (Posting posting in postings)
        {
            if (posting.Account < 0)
            {
                continue;
            }

            int at = (posting.Account * GoodCount) + posting.Good;

            if (_balance[at] < 0 || _reserved[at] < 0 || _reserved[at] > _balance[at])
            {
                return posting;
            }
        }

        return null;
    }

    private void Shift(ImmutableArray<Posting> postings, int sign, int[] target)
    {
        foreach (Posting posting in postings)
        {
            if (posting.Account >= 0)
            {
                target[(posting.Account * GoodCount) + posting.Good] += sign * posting.Amount;
            }
        }
    }

    private void ApplyKind(WorldRecord record)
    {
        ImmutableArray<int> args = record.Args;

        switch (record.Kind)
        {
            case RecordKind.EpochOpened:
                Epoch = args[0];
                break;

            case RecordKind.TradeSettled:
                _day[(int)DayCount.Trades]++;
                OnTraded(record);
                break;

            case RecordKind.TradeFailed:
                _day[(int)DayCount.Failures]++;

                if (args[3] == 1 && args[2] >= 0
                    && (TradeWhy)record.Reason is TradeWhy.OutOfStock or TradeWhy.Rationed
                    && Definition.MarketIndex(args[2], args[0]) is var wanted and >= 0)
                {
                    _unmet[wanted] += args[1];
                }

                OnRefused(record);
                break;

            case RecordKind.Consumed when Definition.IsFood(args[0]):
                _lastMeal[record.Actor] = record.Tick;
                _day[(int)DayCount.Meals]++;
                break;

            case RecordKind.ShipmentSent:
                _shipArrival[args[0]] = record.Tick + args[3];
                _orders[args[0]] = false;
                break;

            case RecordKind.ShipmentArrived:
                if (Balance(RouteAccount(args[0]), args[1]) == 0)
                {
                    _shipArrival[args[0]] = 0;
                }

                _ordered[args[0]] = false;
                break;

            case RecordKind.PeriodClosed:
                ClosePeriod(record);
                break;

            case RecordKind.Shock:
                ApplyShock(record);
                break;

            case RecordKind.Talked:
                _day[(int)DayCount.Talks]++;
                OnTalked(record);
                break;

            case RecordKind.Helped:
                _day[(int)DayCount.Helps]++;
                OnHelped(record);
                break;

            case RecordKind.DayClosed:
                Write(record, HistoryKind.DayPassed, args[0], (int)_day[0], (int)_day[1]);
                Array.Clear(_day);
                Expire(record.Tick);
                break;

            case RecordKind.TierChanged:
                ChangeTiers(record);
                break;

            case RecordKind.RemoteStepped:
            case RecordKind.AggregateStepped:
                CoarseStep(record);
                break;

            case RecordKind.DecisionOpened:
                _decisions.Add(new OpenDecision(
                    args[0], record.Actor, args[1], record.Seq, record.Tick, record.Tick + args[2]));
                NextRequest = args[0] + 1;
                break;

            case RecordKind.DecisionClosed:
                _decisions.RemoveAll(d => d.RequestId == args[0]);
                Write(
                    record, record.Reason == 0 ? HistoryKind.DecisionAdopted : HistoryKind.DecisionRejected,
                    args[0], 0, record.Reason);
                break;

            case RecordKind.Forgotten:
                ForgetResident(record.Actor);
                break;

            case RecordKind.Sent:
            case RecordKind.Received:
                ApplyCargo(record);
                break;

            default:
                break;
        }
    }

    /// <summary>Args: [주기, 시장 수, (시장, 전, 후, 유효 재고)…, 목표 수, (주민, 목표, 급함)…]</summary>
    private void ClosePeriod(WorldRecord record)
    {
        ImmutableArray<int> args = record.Args;
        int at = 1;

        for (int n = args[at++]; n > 0; n--, at += 4)
        {
            int market = args[at], next = args[at + 2];
            _price[market] = next;

            bool high = next >= Definition.Markets[market].BasePrice * 2;

            if (high != _priceHigh[market] && (high || next <= Definition.Markets[market].BasePrice))
            {
                _priceHigh[market] = high;
                Write(record, high ? HistoryKind.PriceHigh : HistoryKind.PriceNormal, market, args[at + 1], next);
            }
        }

        Array.Clear(_unmet);

        for (int n = args[at++]; n > 0; n--, at += 3)
        {
            _goal[args[at]] = (byte)args[at + 1];
            _goalVersion[args[at]]++;
        }
    }

    /// <summary>Args: [종류, 대상, 켜짐]. 켜짐이 1 이면 멈춘다(관심 존은 관심을 둔다).</summary>
    private void ApplyShock(WorldRecord record)
    {
        int target = record.Args[1];
        bool on = record.Args[2] != 0;

        switch ((ShockKind)record.Args[0])
        {
            case ShockKind.Source:
                _sourceStopped[target] = on;
                break;
            case ShockKind.Route:
                _routeClosed[target] = on;
                break;
            case ShockKind.Account:
                _accountClosed[target] = on;
                break;
            case ShockKind.Focus:
                _focused[target] = on;
                return;
            default:
                throw new WorldInvariantException($"충격 종류 {record.Args[0]} 를 모른다.");
        }

        Write(record, on ? HistoryKind.Stopped : HistoryKind.Resumed, target, record.Args[0], 0);
    }

    /// <summary>Args: [존, 새 등급, 수, 주민…]. 분개가 존 계정과 주민 사이를 오간다.</summary>
    private void ChangeTiers(WorldRecord record)
    {
        ImmutableArray<int> args = record.Args;
        var tier = (Fidelity)args[1];
        int before = -1;

        for (int i = 3; i < 3 + args[2]; i++)
        {
            int resident = args[i];
            before = before < 0 ? _tier[resident] : before;
            _tier[resident] = (byte)tier;
            _coarseAt[resident] = record.Tick;
            _share.AsSpan(resident * GoodCount, GoodCount).Clear();
        }

        if (tier == Fidelity.Aggregate)
        {
            foreach (Posting posting in record.Postings)
            {
                if (posting.Account >= 0 && posting.Account < Residents.Length)
                {
                    _share[(posting.Account * GoodCount) + posting.Good] = -posting.Amount;
                }
            }
        }

        Write(record, HistoryKind.TierChanged, args[0], before, args[1]);
    }

    /// <summary>Args: [존, 거른 끼니, 먹은 수, 주민…]</summary>
    private void CoarseStep(WorldRecord record)
    {
        ImmutableArray<int> args = record.Args;

        for (int i = 0; i < Residents.Length; i++)
        {
            if (Residents[i].Zone.Value == args[0]
                && TierOf(i) >= Fidelity.Remote)
            {
                _coarseAt[i] = record.Tick;
            }
        }

        for (int i = 3; i < 3 + args[2]; i++)
        {
            _lastMeal[args[i]] = record.Tick;
        }

        _day[(int)DayCount.Meals] += args[2];
        _day[(int)DayCount.MissedMeals] += args[1];
    }

    /// <summary>분개가 닿은 시장 재고의 품절·회복을 적는다.</summary>
    private void WatchMarkets(WorldRecord record)
    {
        int first = Residents.Length;

        // 존이 통째로 오가는 것은 품절도 회복도 아니다.
        if (record.Kind is RecordKind.Sent or RecordKind.Received && (ShardCargo)record.Args[2] == ShardCargo.Zone)
        {
            return;
        }

        foreach (Posting posting in record.Postings)
        {
            int account = posting.Account - first;

            if (account < 0 || account >= Definition.Accounts.Length
                || Definition.MarketIndex(account, posting.Good) is not (var market and >= 0))
            {
                continue;
            }

            int stock = Balance(posting.Account, posting.Good);

            if (stock == 0 && !_stockout[market])
            {
                _stockout[market] = true;
                Write(record, HistoryKind.Stockout, market, -posting.Amount, 0);
            }
            else if (_stockout[market] && stock * 4 >= Definition.Markets[market].TargetStock)
            {
                _stockout[market] = false;
                Write(record, HistoryKind.Restocked, market, 0, stock);
            }
        }
    }
}
