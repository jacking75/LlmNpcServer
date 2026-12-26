using System.Collections.Immutable;
using Npc.Contracts;
using Npc.Core.Plan;

namespace Npc.World;

/// <summary>거래와 값. 요청 → 예약 → 확정(다음 틱) 또는 실패다.</summary>
public sealed partial class WorldEngine
{
    /// <summary>다른 물건으로 갈음할 때 얹는 불편의 천분율.</summary>
    public const int SubstitutePenalty = 250;

    /// <summary>한 거래에서 견주는 후보의 상한.</summary>
    public const int MaxCandidates = 16;

    /// <summary>후보 하나. <paramref name="Cost"/> 가 작을수록 낫다.</summary>
    private readonly record struct Candidate(int Good, int Seller, int Price, int Amount, int Cost, TradeWhy Why);

    private void Trade(int resident, uint correlation, int good, int amount, int declared, long tick)
    {
        bool market = declared >= 0 && _def.Accounts[declared].Role == AccountRole.Market;

        if (good == WorldDefinition.Currency || !market)
        {
            Refuse(resident, correlation, good, amount, declared, buying: true, TradeWhy.NotHere, [], -1, tick);
        }
        else if ((_def.Sells[_state.Residents[resident].Profession] & (1UL << good)) != 0)
        {
            Sell(resident, correlation, good, amount, declared, tick);
        }
        else
        {
            Buy(resident, correlation, good, amount, declared, tick);
        }
    }

    private void Buy(int resident, uint correlation, int good, int amount, int declared, long tick)
    {
        var candidates = new List<Candidate>();
        int refuser = -1;

        Consider(resident, good, amount, declared, substitute: false, tick, candidates, ref refuser);

        foreach (ImmutableArray<int> set in _def.Substitutes)
        {
            foreach (int other in set.Contains(good) ? set : [])
            {
                if (other != good)
                {
                    Consider(resident, other, amount, declared, substitute: true, tick, candidates, ref refuser);
                }
            }
        }

        int best = -1;

        for (int i = 0; i < candidates.Count; i++)
        {
            if (candidates[i].Why == TradeWhy.None && (best < 0 || candidates[i].Cost < candidates[best].Cost))
            {
                best = i;
            }
        }

        if (best < 0)
        {
            Refuse(
                resident, correlation, good, amount, declared, buying: true,
                candidates.Count == 0 ? TradeWhy.NotHere : candidates[0].Why, candidates, refuser, tick);
            return;
        }

        Candidate chosen = candidates[best];
        Reserve(
            resident, correlation, chosen, declared, buying: true, candidates,
            buyer: resident, seller: chosen.Seller, tick);
    }

    /// <summary>한 재화를 파는 이를 전부 후보에 올린다. 시장이 먼저고 그다음이 자리에 있는 장사꾼이다.</summary>
    private void Consider(
        int resident, int good, int amount, int declared, bool substitute, long tick,
        List<Candidate> candidates, ref int refuser)
    {
        int m = _def.MarketIndex(declared, good);

        if (m < 0)
        {
            return;
        }

        int price = _state.Price(m), basePrice = _def.Markets[m].BasePrice;
        int account = _state.DeclaredAccount(declared);
        int urgency = _state.Urgency(resident, tick);

        // 살 때는 그 물건의 소지만 본다. 팔 물건을 한가득 든 사람이 끼니를 못 사면 안 된다.
        int room = _def.Household.CarryLimit - _state.Balance(resident, good);
        int affordable = Math.Min(_state.Available(resident, WorldDefinition.Currency) / price, room);
        bool hungry = _state.GoalOf(resident) == Goal.FindFood;
        int stock = _state.Available(account, good);
        int perUnit = 1_000 + (substitute ? SubstitutePenalty : 0);

        TradeWhy why = _state.IsAccountClosed(declared) ? TradeWhy.MarketClosed
            : stock <= 0 ? TradeWhy.OutOfStock
            : stock < _def.Decisions.RationBelow && urgency < _def.Decisions.RationUrgency ? TradeWhy.Rationed
            : !hungry && (long)price * 100 > (long)basePrice * _def.Decisions.PanicPercent ? TradeWhy.TooExpensive
            : room <= 0 ? TradeWhy.BagFull
            : affordable <= 0 ? TradeWhy.NoCoins
            : TradeWhy.None;

        candidates.Add(new Candidate(good, account, price, Math.Min(amount, Math.Min(stock, affordable)), Cost(price, perUnit, basePrice), why));

        if (why is TradeWhy.MarketClosed or TradeWhy.NoCoins or TradeWhy.BagFull)
        {
            return;
        }

        foreach (int other in PresentAt(_presence.PlaceOf(resident), tick))
        {
            if (other == resident || candidates.Count >= MaxCandidates
                || (_def.Sells[_state.Residents[other].Profession] & (1UL << good)) == 0)
            {
                continue;
            }

            int surplus = _state.Available(other, good);

            if (surplus <= 0)
            {
                continue;
            }

            int keep = Keeps(other, good, tick);
            bool refuses = surplus <= keep;
            int affinity = _state.Affinity(resident, other);

            if (refuses && refuser < 0)
            {
                refuser = other;
            }

            candidates.Add(new Candidate(
                good, other, price, Math.Min(amount, Math.Min(surplus - keep, affordable)),
                Cost(price, Math.Max(1, perUnit - (affinity * _def.Decisions.RelationWeight)), basePrice),
                refuses ? TradeWhy.SellerKeeps : TradeWhy.None));
        }
    }

    /// <summary>
    /// 견주는 점수. 평소 값의 몇 천분율인가에 사정을 얹는다. 값 그대로 견주면 원래 싼 물건이 늘 이겨
    /// 빵을 사러 온 사람이 멀쩡한 빵을 두고 푸성귀를 산다.
    /// </summary>
    private static int Cost(int price, int perUnit, int basePrice) => (int)((long)price * perUnit / basePrice);

    /// <summary>파는 이가 자기 끼니로 남기는 양.</summary>
    private int Keeps(int resident, int good, long tick) =>
        _def.IsFood(good)
        && (_state.GoalOf(resident) != Goal.Routine || _state.Urgency(resident, tick) >= _def.Decisions.RationUrgency)
            ? 1 : 0;

    private void Sell(int resident, uint correlation, int good, int amount, int declared, long tick)
    {
        int m = _def.MarketIndex(declared, good);
        int account = _state.DeclaredAccount(declared);
        int price = m < 0 ? 0 : Math.Max(1, _state.Price(m) * _def.Markets[m].BuyPercent / 100);
        int held = _state.Available(resident, good) - Keeps(resident, good, tick);
        int room = _def.Accounts[declared].Capacity - _state.StockOf(account) - Arriving(account, good: -1);

        if (m >= 0)
        {
            // 값이 하한에 닿는 양(목표의 두 배)까지만 사들인다. 끝없이 사면 넘치는 물건에 시장 돈이 다 묶인다.
            room = Math.Min(room, (_def.Markets[m].TargetStock * 2) - _state.Balance(account, good) - Arriving(account, good));
        }

        int funds = price == 0 ? 0 : _state.Available(account, WorldDefinition.Currency) / price;

        TradeWhy why = m < 0 ? TradeWhy.NotHere
            : _state.IsAccountClosed(declared) ? TradeWhy.MarketClosed
            : held <= 0 ? TradeWhy.NothingToSell
            : room <= 0 ? TradeWhy.MarketFull
            : funds <= 0 ? TradeWhy.MarketNoCoins
            : TradeWhy.None;

        var candidate = new Candidate(
            good, account, price, Math.Min(Math.Min(amount, held), Math.Min(room, funds)), price * 1_000, why);

        if (why != TradeWhy.None)
        {
            Refuse(resident, correlation, good, amount, declared, buying: false, why, [candidate], -1, tick);
            return;
        }

        Reserve(resident, correlation, candidate, declared, buying: false, [candidate], buyer: account, seller: resident, tick);
    }

    /// <summary>예약만 되고 아직 들어오지 않은 양. 같은 틱에 여럿이 팔아도 창고가 넘치지 않게 한다.</summary>
    private int Arriving(int account, int good)
    {
        int sum = 0;

        foreach (int resident in _trading)
        {
            if (_state.Open(resident) is { Kind: RecordKind.TradeReserved } op && op.Args[3] == 0
                && _state.DeclaredAccount(op.Args[2]) == account && (good < 0 || op.Args[0] == good))
            {
                sum += op.Args[1];
            }
        }

        return sum;
    }

    /// <summary>Args: [재화, 수량, 계정, 사는 쪽인가, 값, 후보 수, (재화, 파는 계정, 값, 수량, 점수, 까닭)…, 목표, 급함, 호감…]</summary>
    private void Reserve(
        int resident, uint correlation, Candidate chosen, int declared, bool buying, List<Candidate> candidates,
        int buyer, int seller, long tick)
    {
        Commit(new WorldRecord
        {
            Seq = _state.Seq + 1,
            Tick = tick,
            Kind = RecordKind.TradeReserved,
            Actor = resident,
            Subject = buying && seller < _state.Residents.Length ? seller : -1,
            Place = _presence.PlaceOf(resident).Value,
            Correlation = correlation,
            Args = Report(resident, tick, chosen.Good, chosen.Amount, declared, buying, chosen.Price, candidates),
            Holds =
            [
                new Posting(buyer, WorldDefinition.Currency, chosen.Amount * chosen.Price),
                new Posting(seller, chosen.Good, chosen.Amount),
            ],
        });

        _trading.Add(resident);
    }

    private void Refuse(
        int resident, uint correlation, int good, int amount, int declared, bool buying, TradeWhy why,
        List<Candidate> candidates, int refuser, long tick)
    {
        int friend = buying && good != WorldDefinition.Currency && _def.IsFood(good) ? FriendWithFood(resident, tick, out _) : -1;

        Commit(new WorldRecord
        {
            Seq = _state.Seq + 1,
            Tick = tick,
            Kind = RecordKind.TradeFailed,
            Actor = resident,
            Subject = refuser,
            Place = _presence.PlaceOf(resident).Value,
            Correlation = correlation,
            Reason = (byte)why,
            Args = Report(resident, tick, good, amount, declared, buying, 0, candidates),
            Outbox = friend >= 0 ? [] : [Failure(resident, correlation, ReasonOf(why))],
        });

        if (friend >= 0)
        {
            Help(friend, resident, correlation, _state.Seq, tick);
        }
    }

    /// <summary>견준 후보 뒤에 고른 사람의 형편을 붙인다. 나중에 되짚어 셈하면 그때의 사실이 아니라 추정이 된다.</summary>
    private ImmutableArray<int> Report(
        int resident, long tick, int good, int amount, int declared, bool buying, int price, List<Candidate> candidates)
    {
        var args = ImmutableArray.CreateBuilder<int>(8 + (candidates.Count * 7));
        args.AddRange(good, amount, declared, buying ? 1 : 0, price, candidates.Count);

        foreach (Candidate c in candidates)
        {
            args.AddRange(c.Good, c.Seller, c.Price, c.Amount, c.Cost, (int)c.Why);
        }

        args.AddRange((int)_state.GoalOf(resident), _state.Urgency(resident, tick));

        foreach (Candidate c in candidates)
        {
            args.Add(c.Seller < _state.Residents.Length ? _state.Affinity(resident, c.Seller) : 0);
        }

        return args.MoveToImmutable();
    }

    /// <summary>NPC 런타임이 아는 실패 사유로 옮긴다.</summary>
    public static ActionFailReason ReasonOf(TradeWhy why) => why switch
    {
        TradeWhy.OutOfStock or TradeWhy.Rationed or TradeWhy.NoCoins or TradeWhy.NothingToSell
            or TradeWhy.MarketNoCoins => ActionFailReason.InsufficientResource,
        TradeWhy.MarketFull or TradeWhy.BagFull => ActionFailReason.InventoryFull,
        TradeWhy.NotHere => ActionFailReason.PreconditionFailed,
        _ => ActionFailReason.Rejected,
    };

    private void SettleTrades(long tick)
    {
        for (int i = 0; i < _trading.Count;)
        {
            int resident = _trading[i];

            if (_state.Open(resident) is { Kind: RecordKind.TradeReserved } op && op.Tick < tick)
            {
                Settle(resident, op, tick);
                _trading.RemoveAt(i);
            }
            else
            {
                i++;
            }
        }
    }

    private void Settle(int resident, OpenOp op, long tick)
    {
        int good = op.Args[0], amount = op.Args[1], declared = op.Args[2], cost = amount * op.Args[4];
        bool buying = op.Args[3] == 1;

        if (_state.IsAccountClosed(declared))
        {
            Close(
                op, resident, tick, RecordKind.TradeFailed, (byte)TradeWhy.MarketClosed,
                [Failure(resident, op.Correlation, ReasonOf(TradeWhy.MarketClosed))]);
            return;
        }

        int account = op.Subject >= 0 ? op.Subject : _state.DeclaredAccount(declared);
        (int buyer, int seller) = buying ? (resident, account) : (account, resident);
        var postings = ImmutableArray.CreateBuilder<Posting>(4);
        Move(postings, buyer, seller, WorldDefinition.Currency, cost);
        Move(postings, seller, buyer, good, amount);

        var outbox = ImmutableArray.CreateBuilder<Outcome>();

        if (op.Subject >= 0)
        {
            outbox.AddRange(Changes(postings, op.Subject, correlation: 0));
        }

        outbox.Add(new Outcome(
            OutcomeKind.Inventory, resident, 0, WorldDefinition.Currency, buying ? -cost : cost, 0));
        outbox.Add(new Outcome(
            OutcomeKind.Inventory, resident, op.Correlation, good, buying ? amount : -amount, 0));

        Commit(new WorldRecord
        {
            Seq = _state.Seq + 1,
            Tick = tick,
            Kind = RecordKind.TradeSettled,
            Cause = op.Seq,
            Actor = resident,
            Subject = op.Subject,
            Place = op.Place,
            Correlation = op.Correlation,
            Args = [.. op.Args.AsSpan(0, 5), 0],
            Postings = postings.ToImmutable(),
            Outbox = outbox.ToImmutable(),
        });
    }

    // ── 주기 ─────────────────────────────────────────────────────

    private void ClosePeriod(long tick)
    {
        long period = tick / _def.PeriodTicks;
        var postings = ImmutableArray.CreateBuilder<Posting>();

        for (int s = 0; s < _def.Sources.Length; s++)
        {
            SourceDef source = _def.Sources[s];

            if (_state.IsSourceStopped(s))
            {
                continue;
            }

            // 누계의 차라 나머지를 따로 들고 있지 않아도 하루 합이 정확하다.
            long due = (tick * source.PerDay / _def.DayTicks) - ((tick - _def.PeriodTicks) * source.PerDay / _def.DayTicks);
            int account = _state.SourceAccount(s);
            Move(
                postings, Boundary.Produced, account, source.Good,
                (int)Math.Clamp(due, 0, source.Max - _state.Balance(account, source.Good)));
        }

        var args = ImmutableArray.CreateBuilder<int>();
        args.Add((int)period);
        int count = args.Count;
        args.Add(0);

        for (int m = 0; m < _def.Markets.Length; m++)
        {
            if (!_state.Owns(_state.DeclaredAccount(_def.Markets[m].Account)))
            {
                continue;
            }

            int next = NextPrice(m, out int effective);

            if (next != _state.Price(m))
            {
                args.AddRange(m, _state.Price(m), next, effective);
                args[count]++;
            }
        }

        count = args.Count;
        args.Add(0);
        args[count] = ReviewGoals(tick, period, args);

        Commit(tick, RecordKind.PeriodClosed, args.ToImmutable(), postings.ToImmutable());
    }

    /// <summary>
    /// 재고와 못 채운 수요로 목표 값을 정하고, 한 주기에 움직일 수 있는 폭 안에서만 다가간다.
    /// 재고가 목표량이면 기준가, 비면 상한, 목표의 두 배면 하한이다.
    /// </summary>
    private int NextPrice(int market, out int effective)
    {
        MarketGoodDef def = _def.Markets[market];
        int price = _state.Price(market);
        effective = _state.Balance(_state.DeclaredAccount(def.Account), def.Good) - _state.Unmet(market);
        long gap = Math.Clamp((long)def.TargetStock - effective, -def.TargetStock, def.TargetStock);
        long target = gap >= 0
            ? def.BasePrice + ((def.MaxPrice - def.BasePrice) * gap / def.TargetStock)
            : def.BasePrice + ((def.BasePrice - def.MinPrice) * gap / def.TargetStock);
        int step = Math.Max(1, price * def.MaxStepPercent / 100);

        return (int)Math.Clamp(Math.Clamp(target, price - step, price + step), def.MinPrice, def.MaxPrice);
    }

    private void SendShipments(long tick)
    {
        for (int t = 0; t < _def.Routes.Length; t++)
        {
            RouteDef route = _def.Routes[t];
            int from = _state.DeclaredAccount(route.From), to = _state.DeclaredAccount(route.To);

            bool wanted = _state.HasOrder(t) || (_state.Owns(to) && _state.Balance(to, route.Good) < route.ReorderBelow);

            if (_state.IsRouteClosed(t) || _state.IsAccountClosed(route.From) || _state.ShipmentArrival(t) != 0 || !wanted)
            {
                continue;
            }

            int amount = Math.Min(route.Batch, _state.Available(from, route.Good) - route.Keep);

            if (amount > 0)
            {
                var postings = ImmutableArray.CreateBuilder<Posting>(2);
                Move(postings, from, _state.RouteAccount(t), route.Good, amount);
                Commit(tick, RecordKind.ShipmentSent, [t, route.Good, amount, (int)route.TravelTicks], postings.ToImmutable());
            }
        }
    }

    private void ReceiveShipments(long tick)
    {
        for (int t = 0; t < _def.Routes.Length; t++)
        {
            long arrival = _state.ShipmentArrival(t);
            RouteDef route = _def.Routes[t];

            if (arrival == 0 || tick < arrival || _state.IsRouteClosed(t) || ShipAway(t, tick)
                || _state.IsAccountClosed(route.To))
            {
                continue;
            }

            int to = _state.DeclaredAccount(route.To), transit = _state.RouteAccount(t);
            int amount = Math.Min(_state.Balance(transit, route.Good), _def.Accounts[route.To].Capacity - _state.StockOf(to) - Arriving(to, good: -1));

            if (amount > 0)
            {
                var postings = ImmutableArray.CreateBuilder<Posting>(2);
                Move(postings, transit, to, route.Good, amount);
                Commit(tick, RecordKind.ShipmentArrived, [t, route.Good, amount], postings.ToImmutable());
            }
        }
    }

    private void RunTransfers(long tick)
    {
        for (int x = 0; x < _def.Transfers.Length; x++)
        {
            TransferDef transfer = _def.Transfers[x];

            // 주기 마감에서만 돌므로 간격 안에 마감이 하나라도 들어 있으면 이번이 그 차례다.
            if (tick / transfer.EveryTicks == (tick - _def.PeriodTicks) / transfer.EveryTicks)
            {
                continue;
            }

            var postings = ImmutableArray.CreateBuilder<Posting>();
            var outbox = ImmutableArray.CreateBuilder<Outcome>();
            var away = new SortedDictionary<int, List<int>>();
            int total = transfer.FromAccount >= 0 && transfer.ToAccount >= 0 ? PayAccount(transfer, postings, away)
                : transfer.FromAccount >= 0 ? PayOut(transfer, tick, postings, outbox, away)
                : Collect(transfer, postings, outbox);

            if (total > 0 && transfer.FromAccount < 0 && !_state.Owns(_state.DeclaredAccount(transfer.ToAccount)))
            {
                int to = _state.DeclaredAccount(transfer.ToAccount);
                Send(
                    _state.OwnerOf(to), ShardCargo.Goods, [-1, x, 1, to, WorldDefinition.Currency, total], tick,
                    postings, outbox.ToImmutable());
            }
            else if (total > 0)
            {
                Commit(tick, RecordKind.Transferred, [x, total], postings.ToImmutable(), outbox: outbox.ToImmutable());
            }

            if (away.Count > 0)
            {
                SendTransfers(x, _state.DeclaredAccount(transfer.FromAccount), away, tick);
            }
        }
    }

    private int PayAccount(
        TransferDef transfer, ImmutableArray<Posting>.Builder postings, SortedDictionary<int, List<int>> away)
    {
        int to = _state.DeclaredAccount(transfer.ToAccount);
        int from = _state.DeclaredAccount(transfer.FromAccount);
        int spare = Math.Max(0, _state.Available(from, WorldDefinition.Currency) - transfer.Keep);
        int coins = transfer.Coins == 0 ? spare : Math.Min(transfer.Coins, spare);

        if (coins > 0 && !_state.Owns(to))
        {
            Bundle(away, _state.OwnerOf(to)).AddRange([to, WorldDefinition.Currency, coins]);
            return 0;
        }

        Move(postings, from, to, WorldDefinition.Currency, coins);
        return coins;
    }

    private int PayOut(
        TransferDef transfer, long tick, ImmutableArray<Posting>.Builder postings, ImmutableArray<Outcome>.Builder outbox,
        SortedDictionary<int, List<int>> away)
    {
        int from = _state.DeclaredAccount(transfer.FromAccount);
        int spare = Math.Max(0, _state.Available(from, WorldDefinition.Currency) - transfer.Keep);
        int count = _state.Residents.Length, total = 0;

        // 모자랄 때 늘 같은 사람이 못 받지 않도록 시작점을 회차마다 흩는다. 한 칸씩 옮기면 끝자리는 몇 달을 굶는다.
        int start = (int)(PlanHash.Mix((int)(tick / transfer.EveryTicks), count) % (uint)count);

        for (int n = 0; n < count && spare >= transfer.Coins; n++)
        {
            int i = (start + n) % count;

            if (_state.Residents[i].Profession != transfer.ToProfession)
            {
                continue;
            }

            spare -= transfer.Coins;

            if (!_state.Owns(i))
            {
                Bundle(away, _state.OwnerOf(i)).AddRange([i, WorldDefinition.Currency, transfer.Coins]);
                continue;
            }

            Move(postings, from, HolderOf(i), WorldDefinition.Currency, transfer.Coins);
            Notify(outbox, i, transfer.Coins);
            total += transfer.Coins;
        }

        return total;
    }

    private int Collect(
        TransferDef transfer, ImmutableArray<Posting>.Builder postings, ImmutableArray<Outcome>.Builder outbox)
    {
        int account = _state.DeclaredAccount(transfer.ToAccount), to = _state.Owns(account) ? account : Boundary.Away;
        int total = 0;

        for (int i = 0; i < _state.Residents.Length; i++)
        {
            // 집계에 든 주민은 자기 지갑이 없다. 존 지갑에서 걷으면 누구 몫인지 모르게 되므로 걷지 않는다.
            if (_state.Residents[i].Profession != transfer.FromProfession || _state.TierOf(i) == Fidelity.Aggregate)
            {
                continue;
            }

            int spare = Math.Max(0, _state.Available(i, WorldDefinition.Currency) - transfer.Keep);
            int coins = transfer.Coins == 0 ? spare : Math.Min(transfer.Coins, spare);

            if (coins > 0)
            {
                Move(postings, i, to, WorldDefinition.Currency, coins);
                Notify(outbox, i, -coins);
                total += coins;
            }
        }

        return total;
    }

    private void Notify(ImmutableArray<Outcome>.Builder outbox, int resident, int coins)
    {
        if (_state.TierOf(resident) <= Fidelity.Local)
        {
            outbox.Add(new Outcome(OutcomeKind.Inventory, resident, 0, WorldDefinition.Currency, coins, 0));
        }
    }

    /// <summary>그 주민의 몫을 들고 있는 계정. 집계에 들었으면 존이다.</summary>
    private int HolderOf(int resident) =>
        _state.TierOf(resident) == Fidelity.Aggregate
            ? _state.ZoneAccount(_state.Residents[resident].Zone.Value) : resident;
}
