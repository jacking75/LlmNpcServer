using System.Collections.Immutable;
using Npc.Contracts;
using Npc.Core.Plan;

namespace Npc.World;

/// <summary>
/// 처리 등급과 먼 존의 거친 갱신. 옮기는 것은 분개뿐이라 어느 등급으로 가든 합이 같다.
/// </summary>
public sealed partial class WorldEngine
{
    private static readonly Fidelity[] s_tiers = Enum.GetValues<Fidelity>();

    /// <summary>
    /// 관심 존에서 몇 홉인지로 등급을 다시 매긴다. 올리는 것은 바로, 내리는 것은 주기 마감에서만 한다 —
    /// 경계에서 관심이 흔들려도 한 주기에 한 번 넘게 오르내리지 않는다.
    /// </summary>
    private void ReviewTiers(long tick, bool promoteOnly)
    {
        if (_def.Fidelity is not { } rules)
        {
            return;
        }

        int[] hops = Hops();

        for (int zone = 0; zone < hops.Length; zone++)
        {
            if (!_state.OwnsZone(zone))
            {
                continue;
            }

            Fidelity next = hops[zone] == 0 ? Fidelity.Active
                : hops[zone] <= rules.LocalHops ? Fidelity.Local
                : hops[zone] <= rules.RemoteHops ? Fidelity.Remote
                : Fidelity.Aggregate;

            foreach (Fidelity now in s_tiers)
            {
                if (now != next && !(promoteOnly && next > now) && PeopleAt(zone, now) is { Length: > 0 } residents)
                {
                    Retier(zone, residents, now, next, tick);
                }
            }
        }
    }

    /// <summary>
    /// 그 존에 살고 지금 그 등급인 사람. 나누지 않은 세계의 존은 등급이 하나라 표를 그대로 쓴다.
    /// 나눈 세계에서는 다른 샤드에 가 있는 사람이 있고, 다녀온 사람은 떠날 때의 등급으로 돌아와 한 존에 등급이 섞인다.
    /// </summary>
    private int[] PeopleAt(int zone, Fidelity tier)
    {
        int[] all = _reach.PeopleOf(zone);

        return _state.Shard > 0 ? Array.FindAll(all, i => _state.Owns(i) && _state.TierOf(i) == tier)
            : all.Length > 0 && _state.TierOf(all[0]) == tier ? all
            : [];
    }

    /// <summary><see cref="PeopleAt"/> 의 첫 사람. 없으면 -1. 매 틱 묻는 자리라 배열을 만들지 않는다.</summary>
    private int FirstAt(int zone, Fidelity tier)
    {
        foreach (int i in _reach.PeopleOf(zone))
        {
            if (_state.Owns(i) && _state.TierOf(i) == tier)
            {
                return i;
            }

            if (_state.Shard == 0)
            {
                break;
            }
        }

        return -1;
    }

    private void Retier(int zone, int[] residents, Fidelity now, Fidelity next, long tick)
    {
        foreach (int resident in residents)
        {
            Abandon(resident, tick);
        }

        // 떠나기 전에 지금까지의 몫을 먼저 셈한다. 건너뛰면 그 사이의 끼니와 산출이 사라진다.
        if (now >= Fidelity.Remote)
        {
            StepGroup(zone, residents, now, tick);
        }

        var postings = ImmutableArray.CreateBuilder<Posting>();
        int account = _state.ZoneAccount(zone);

        if (next == Fidelity.Aggregate)
        {
            foreach (int resident in residents)
            {
                for (int good = 0; good < _state.GoodCount; good++)
                {
                    Move(postings, resident, account, good, _state.Balance(resident, good));
                }
            }
        }
        else if (now == Fidelity.Aggregate)
        {
            for (int good = 0; good < _state.GoodCount; good++)
            {
                Split(residents, account, good, postings);
            }
        }

        Commit(tick, RecordKind.TierChanged, [zone, (int)next, residents.Length, .. residents], postings.ToImmutable());
    }

    /// <summary>
    /// 존이 들고 있는 양을 주민에게 정확히 나눈다. 비율은 집계에 들어갈 때 각자 가져온 양이고,
    /// 아무도 가져온 것이 없던 재화는 고르게 나눈다. 나머지는 몫의 소수부가 큰 순, 같으면 번호 순이다.
    /// </summary>
    private void Split(int[] residents, int account, int good, ImmutableArray<Posting>.Builder postings)
    {
        long total = _state.Balance(account, good);

        if (total == 0)
        {
            return;
        }

        long weight = residents.Sum(r => (long)_state.Share(r, good));
        bool even = weight == 0;
        weight = even ? residents.Length : weight;
        var parts = new (int Resident, long Amount, long Remainder)[residents.Length];
        long given = 0;

        for (int i = 0; i < parts.Length; i++)
        {
            long share = total * (even ? 1 : _state.Share(residents[i], good));
            parts[i] = (residents[i], share / weight, share % weight);
            given += share / weight;
        }

        int[] order = [.. Enumerable.Range(0, parts.Length).OrderByDescending(i => parts[i].Remainder).ThenBy(i => parts[i].Resident)];

        for (int n = 0; n < total - given; n++)
        {
            parts[order[n]].Amount++;
        }

        foreach ((int resident, long amount, _) in parts)
        {
            Move(postings, account, resident, good, (int)amount);
        }
    }

    private int[] Hops()
    {
        int[] hops = new int[_state.ZoneCapacity];
        Array.Fill(hops, int.MaxValue);
        var queue = new Queue<int>();

        for (int zone = 0; zone < hops.Length; zone++)
        {
            if (_state.IsFocused(zone))
            {
                hops[zone] = 0;
                queue.Enqueue(zone);
            }
        }

        while (queue.TryDequeue(out int zone))
        {
            foreach (ZoneId next in _def.Data.Zones[new ZoneId((ushort)zone)].Adjacent)
            {
                if (hops[next.Value] == int.MaxValue)
                {
                    hops[next.Value] = hops[zone] + 1;
                    queue.Enqueue(next.Value);
                }
            }
        }

        return hops;
    }

    /// <summary>
    /// 때가 된 먼 존을 갱신한다. 차례는 존마다 어긋난다 — 한 마감에 몰리면 5만 명 세계가 그 틱에서만 틱 간격을 넘긴다.
    /// </summary>
    private void StepCoarse(long tick)
    {
        if (_def.Fidelity is not { } rules)
        {
            return;
        }

        for (int zone = 0; zone < _state.ZoneCapacity; zone++)
        {
            foreach (Fidelity tier in (ReadOnlySpan<Fidelity>)[Fidelity.Remote, Fidelity.Aggregate])
            {
                if (!_state.OwnsZone(zone) || FirstAt(zone, tier) is not (>= 0 and var first))
                {
                    continue;
                }

                long step = tier == Fidelity.Remote ? rules.RemoteStepTicks : rules.AggregateStepTicks;
                long phase = step * zone / _state.ZoneCapacity;

                if ((tick + phase) / step != (_state.CoarseAt(first) + phase) / step)
                {
                    StepGroup(zone, PeopleAt(zone, tier), tier, tick);
                }
            }
        }
    }

    /// <summary>
    /// 한 존을 지난 갱신부터 지금까지 셈한다. 산출은 공급원에서만 오고, 팔고 먹는 값은 시장의 지금 값이다.
    /// Args: [존, 거른 끼니, 먹은 수, 주민…]
    /// </summary>
    private void StepGroup(int zone, int[] residents, Fidelity tier, long tick)
    {
        var sheet = new Sheet(_state);
        var fed = ImmutableArray.CreateBuilder<int>();
        int missed = 0;

        foreach (int i in residents)
        {
            long since = _state.CoarseAt(i);
            int holder = tier == Fidelity.Aggregate ? _state.ZoneAccount(zone) : i;
            GoodAmount output = _def.CoarseOutput[_state.Residents[i].Profession];

            if (output.Good > 0)
            {
                Harvest(sheet, zone, holder, output.Good, Due(i, since, tick, output.Count, _def.DayTicks));
                SellOff(sheet, zone, holder, output.Good);
            }

            int meals = Due(i, since, tick, 1, _state.MealTicks);
            int eaten = 0;

            while (eaten < meals && Eat(sheet, zone, holder))
            {
                eaten++;
            }

            missed += meals - eaten;

            if (eaten > 0)
            {
                fed.Add(i);
            }
        }

        Commit(
            tick, tier == Fidelity.Aggregate ? RecordKind.AggregateStepped : RecordKind.RemoteStepped,
            [zone, missed, fed.Count, .. fed], sheet.ToPostings());
    }

    /// <summary>두 틱 사이에 돌아온 차례 수. 주민마다 위상이 달라 한 틱에 몰리지 않는다.</summary>
    private int Due(int resident, long since, long tick, int perCycle, long cycle)
    {
        long phase = PlanHash.Mix(_state.Residents[resident].Id, 0x0F1D) % cycle;
        return (int)(((tick + phase) * perCycle / cycle) - ((since + phase) * perCycle / cycle));
    }

    private void Harvest(Sheet sheet, int zone, int holder, int good, int amount)
    {
        foreach (int s in _reach.Sources(zone, good))
        {
            amount -= sheet.Move(_state.SourceAccount(s), holder, good, amount);
        }
    }

    private void SellOff(Sheet sheet, int zone, int holder, int good)
    {
        foreach (int m in _reach.Markets(zone, good))
        {
            MarketGoodDef market = _def.Markets[m];
            int account = _state.DeclaredAccount(market.Account);

            if (_state.IsAccountClosed(market.Account))
            {
                continue;
            }

            int price = Math.Max(1, _state.Price(m) * market.BuyPercent / 100);
            // 가까이서 팔 때와 같은 상한이다. 다르면 관심이 떠난 것만으로 시장이 더 사들인다.
            int room = Math.Min(
                _def.Accounts[market.Account].Capacity - sheet.Stock(account),
                (market.TargetStock * 2) - sheet.Of(account, good));
            int amount = Math.Min(Math.Min(sheet.Of(holder, good), sheet.Of(account, WorldDefinition.Currency) / price), room);

            if (amount > 0)
            {
                sheet.Move(holder, account, good, amount);
                sheet.Move(account, holder, WorldDefinition.Currency, amount * price);
            }
        }
    }

    private bool Eat(Sheet sheet, int zone, int holder)
    {
        for (int good = 1; good < _state.GoodCount; good++)
        {
            if (_def.IsFood(good) && sheet.Move(holder, Boundary.Consumed, good, 1) == 1)
            {
                return true;
            }
        }

        foreach (int m in _reach.FoodMarkets(zone))
        {
            MarketGoodDef market = _def.Markets[m];
            int account = _state.DeclaredAccount(market.Account);

            if (!_state.IsAccountClosed(market.Account)
                && sheet.Of(account, market.Good) > 0 && sheet.Of(holder, WorldDefinition.Currency) >= _state.Price(m))
            {
                sheet.Move(holder, account, WorldDefinition.Currency, _state.Price(m));
                sheet.Move(account, Boundary.Consumed, market.Good, 1);
                return true;
            }
        }

        return false;
    }

    /// <summary>한 기록에 담을 여러 이동을 미리 셈하는 종이. 끝나면 계정마다 한 줄로 줄어든다.</summary>
    private sealed class Sheet(WorldState state)
    {
        private readonly SortedDictionary<(int Account, int Good), int> _delta = [];

        public int Of(int account, int good) =>
            state.Available(account, good) + _delta.GetValueOrDefault((account, good));

        public int Stock(int account)
        {
            int sum = 0;

            for (int good = 1; good < state.GoodCount; good++)
            {
                sum += state.Balance(account, good) + _delta.GetValueOrDefault((account, good));
            }

            return sum;
        }

        /// <summary>있는 만큼만 옮기고 옮긴 양을 돌려준다.</summary>
        public int Move(int from, int to, int good, int amount)
        {
            int moved = Math.Clamp(amount, 0, Math.Max(0, Of(from, good)));

            if (moved > 0)
            {
                _delta[(from, good)] = _delta.GetValueOrDefault((from, good)) - moved;
                _delta[(to, good)] = _delta.GetValueOrDefault((to, good)) + moved;
            }

            return moved;
        }

        public ImmutableArray<Posting> ToPostings() =>
            [.. _delta.Where(d => d.Value != 0).Select(d => new Posting(d.Key.Account, d.Key.Good, d.Value))];
    }
}
