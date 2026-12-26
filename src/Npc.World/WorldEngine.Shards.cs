using System.Collections.Immutable;
using Npc.Contracts;

namespace Npc.World;

/// <summary>받은 것을 어떻게 했는가.</summary>
public enum Receipt
{
    /// <summary>적용했다.</summary>
    Applied,

    /// <summary>이미 적용한 번호다. 버렸다.</summary>
    Duplicate,

    /// <summary>앞 번호가 아직 오지 않았다. 적용하지 않았으니 나중에 다시 준다.</summary>
    Early,

    /// <summary>더 새 소유자의 것을 이미 받았다. 옛 소유자가 뒤늦게 보낸 것이라 버렸다.</summary>
    Stale,
}

/// <summary>
/// 존의 이전과, 샤드를 건너는 사람·물건.
///
/// <b>전문은 보내는 쪽의 <see cref="RecordKind.Sent"/> 기록 그대로다.</b> 부르는 쪽은 그것이 저널에 확정된 뒤에만
/// 상대에게 넘긴다. 받는 쪽은 보낸 샤드마다 번호 차례로 한 번씩만 적용한다 — 두 번 와도, 뒤섞여 와도, 받다 죽어도 같다.
/// </summary>
public sealed partial class WorldEngine
{
    /// <summary>이 프로세스의 샤드 번호. <see cref="Open"/> 전에 정한다. 0 이면 나누지 않는다.</summary>
    public int Seat { get; set; }

    /// <summary>이 프로세스의 표식. 보내는 기록마다 실린다. 같은 폴더의 사본 둘을 가리는 데만 쓴다.</summary>
    public int Stamp { get; set; }

    /// <summary>세계가 뜻을 모르는 대역의 몫(기력 따위). 사람이 건너갈 때 한 칸을 같이 싣는다.</summary>
    public Func<int, int>? Vitals { get; set; }

    /// <summary>
    /// 존을 넘긴다. 그 존에 걸린 일을 먼저 닫고, 재고와 상태를 한 기록에 실어 내보낸다.
    /// 이 기록이 적용된 순간부터 그 존의 계정에는 쓸 수 없다.
    /// </summary>
    /// <returns>넘겼는가. 맡지 않은 존이거나 자기 자신에게면 false.</returns>
    public bool Release(int zone, int shard, long tick)
    {
        if (_state.Shard == 0 || shard <= 0 || shard == _state.Shard || !_state.OwnsZone(zone))
        {
            return false;
        }

        var people = new List<int>();

        for (int i = 0; i < _state.Residents.Length; i++)
        {
            bool here = _state.Owns(i) && _state.ZoneOf(i) == zone;

            // 옆 존에 살아도 이 존의 시장이나 일터에 걸어 둔 것이 있으면 같이 닫는다.
            if (here || (_state.Open(i) is { } op && Touches(op, zone)))
            {
                Abandon(i, tick);
            }

            if (here)
            {
                Withdraw(i, tick);
                people.Add(i);
            }
        }

        foreach (Fidelity tier in (ReadOnlySpan<Fidelity>)[Fidelity.Remote, Fidelity.Aggregate])
        {
            int[] coarse = [.. people.Where(i => _state.TierOf(i) == tier)];

            if (coarse.Length > 0)
            {
                StepGroup(zone, coarse, tier, tick);
            }
        }

        var postings = ImmutableArray.CreateBuilder<Posting>();

        for (int account = 0; account < _state.AccountCount; account++)
        {
            for (int good = 0; _state.ZoneOf(account) == zone && _state.Owns(account) && good < _state.GoodCount; good++)
            {
                Move(postings, account, Boundary.Away, good, _state.Balance(account, good));
            }
        }

        Send(
            shard, ShardCargo.Zone,
            [
                zone, _state.ZoneEpoch(zone) + 1, people.Count, .. people, .. people.Select(i => Vitals?.Invoke(i) ?? 0),
                .. _state.WriteZone(zone, people, tick),
            ],
            tick, postings);
        return true;
    }

    /// <summary>
    /// 한 사람이 다른 샤드가 맡은 존에 닿았다. 가진 것과 상태를 전부 실어 그쪽으로 넘긴다.
    /// 건너는 동안에는 어느 쪽에도 없다.
    /// </summary>
    /// <returns>넘겼는가. 맡지 않은 사람이거나 그 존을 이 샤드가 맡으면 false.</returns>
    public bool Depart(int resident, PoiId place, long tick)
    {
        int zone = _def.Data.Pois[place].Zone.Value;

        if (_state.Shard == 0 || !_state.Owns(resident) || _state.OwnsZone(zone) || _state.TierOf(resident) > Fidelity.Local)
        {
            return false;
        }

        Abandon(resident, tick);
        Withdraw(resident, tick);

        var postings = ImmutableArray.CreateBuilder<Posting>();

        for (int good = 0; good < _state.GoodCount; good++)
        {
            Move(postings, resident, Boundary.Away, good, _state.Balance(resident, good));
        }

        var body = ImmutableArray.CreateBuilder<int>();
        body.AddRange(resident, zone, place.Value, Vitals?.Invoke(resident) ?? 0);
        _state.WritePerson(body, resident, tick);
        Send(_state.ZoneOwner(zone), ShardCargo.Person, body.ToImmutable(), tick, postings);
        return true;
    }

    /// <summary>떠나는 사람이 기다리던 제안을 거둔다. 남겨 두면 뒤늦게 온 답으로 이 샤드가 없는 사람에게 플랜을 준다.</summary>
    private void Withdraw(int resident, long tick)
    {
        foreach (OpenDecision open in _state.Decisions.Where(d => d.Resident == resident).ToArray())
        {
            Close(open, DecisionWhy.Gone, tick);
        }
    }

    /// <summary>다른 샤드의 <see cref="RecordKind.Sent"/> 기록을 받는다.</summary>
    /// <param name="from">보낸 샤드.</param>
    /// <param name="sent">보낸 쪽의 기록 그대로.</param>
    /// <param name="tick">지금 틱.</param>
    public Receipt Receive(int from, WorldRecord sent, long tick)
    {
        ArgumentNullException.ThrowIfNull(sent);

        if (sent.Kind != RecordKind.Sent || sent.Args[0] != _state.Shard)
        {
            throw new WorldInvariantException($"샤드 {from} 의 기록 {sent.Seq}({sent.Kind}) 는 샤드 {_state.Shard} 에 온 것이 아니다.");
        }

        ShardMark last = _state.ReceivedFrom(from);

        if (sent.Args[1] <= last.Number)
        {
            return Receipt.Duplicate;
        }

        if (!last.Admits(sent.Args[3], sent.Args[4]))
        {
            return Receipt.Stale;
        }

        if (sent.Args[1] != last.Number + 1)
        {
            return Receipt.Early;
        }

        var kind = (ShardCargo)sent.Args[2];
        ImmutableArray<int> body = sent.Args[WorldState.CargoBody..];
        var postings = ImmutableArray.CreateBuilder<Posting>();
        var outbox = ImmutableArray.CreateBuilder<Outcome>();
        var onward = new SortedDictionary<int, List<int>>();

        switch (kind)
        {
            case ShardCargo.Zone or ShardCargo.Person:
                foreach (Posting posting in sent.Postings)
                {
                    postings.Add(posting with { Amount = -posting.Amount });
                }

                break;

            case ShardCargo.Goods:
                for (int at = 3; at < body.Length; at += 3)
                {
                    (int account, int good, int amount) = (body[at], body[at + 1], body[at + 2]);

                    if (!_state.Owns(account))
                    {
                        // 오는 사이에 그 존을 넘겼거나 그 사람이 떠났다. 새 주인에게 그대로 보낸다. 그동안 양은 건너는 중인 채다.
                        Bundle(onward, _state.OwnerOf(account)).AddRange([account, good, amount]);
                    }
                    else if (account < _state.Residents.Length)
                    {
                        Move(postings, Boundary.Away, HolderOf(account), good, amount);
                        Notify(outbox, account, amount);
                    }
                    else
                    {
                        Move(postings, Boundary.Away, account, good, amount);
                    }
                }

                break;

            case ShardCargo.Order:
                if (!_state.Owns(_state.RouteAccount(body[0])))
                {
                    Bundle(onward, _state.OwnerOf(_state.RouteAccount(body[0])));
                }

                break;

            default:
                throw new WorldInvariantException($"샤드 {from} 의 기록 {sent.Seq} 에 실린 종류 {(int)kind} 를 모른다.");
        }

        Commit(
            tick, RecordKind.Received, [from, .. sent.Args.AsSpan()[1..]], postings.ToImmutable(), outbox: outbox.ToImmutable());

        foreach ((int shard, List<int> goods) in onward)
        {
            Send(
                shard, kind, kind == ShardCargo.Order ? body : [body[0], body[1], goods.Count / 3, .. goods], tick,
                ImmutableArray.CreateBuilder<Posting>());
        }

        return Receipt.Applied;
    }

    /// <summary>다른 샤드가 맡은 곳으로 가는 길의 짐을 내보낸다. 이 샤드가 받을 짐이면 false.</summary>
    private bool ShipAway(int route, long tick)
    {
        RouteDef def = _def.Routes[route];
        int to = _state.DeclaredAccount(def.To), transit = _state.RouteAccount(route);

        if (_state.Owns(to))
        {
            return false;
        }

        // 받는 쪽 창고가 넘쳐도 보낸다. 되돌려 보낼 길이 없고, 넘친 만큼 다음 주문이 늦어질 뿐이다.
        int amount = _state.Balance(transit, def.Good);
        var postings = ImmutableArray.CreateBuilder<Posting>(2);
        Move(postings, transit, Boundary.Away, def.Good, amount);
        Send(_state.OwnerOf(to), ShardCargo.Goods, [route, -1, 1, to, def.Good, amount], tick, postings);
        return true;
    }

    /// <summary>받는 쪽만 맡은 길은 재고를 보낼 쪽이 볼 수 없다. 모자라면 주문하고, 짐이 닿기 전에는 다시 주문하지 않는다.</summary>
    private void PlaceOrders(long tick)
    {
        if (_state.Shard == 0)
        {
            return;
        }

        for (int t = 0; t < _def.Routes.Length; t++)
        {
            RouteDef route = _def.Routes[t];

            if (!_state.Owns(_state.RouteAccount(t)) && !_state.IsAccountClosed(route.To) && !_state.IsOrdered(t)
                && _state.Balance(_state.DeclaredAccount(route.To), route.Good) < route.ReorderBelow)
            {
                Send(_state.OwnerOf(_state.RouteAccount(t)), ShardCargo.Order, [t], tick, ImmutableArray.CreateBuilder<Posting>());
            }
        }
    }

    /// <summary>주기 이체 가운데 다른 샤드로 가는 몫. 받을 곳마다 한 기록이다.</summary>
    private void SendTransfers(int transfer, int payer, SortedDictionary<int, List<int>> bundles, long tick)
    {
        foreach ((int shard, List<int> goods) in bundles)
        {
            int total = 0;

            for (int at = 2; at < goods.Count; at += 3)
            {
                total += goods[at];
            }

            var postings = ImmutableArray.CreateBuilder<Posting>(2);
            Move(postings, payer, Boundary.Away, WorldDefinition.Currency, total);
            Send(shard, ShardCargo.Goods, [-1, transfer, goods.Count / 3, .. goods], tick, postings);
        }
    }

    private void Send(
        int shard, ShardCargo kind, ImmutableArray<int> body, long tick, ImmutableArray<Posting>.Builder postings,
        ImmutableArray<Outcome> outbox = default) =>
        Commit(
            tick, RecordKind.Sent, [shard, (int)(_state.SentTo(shard).Number + 1), (int)kind, _state.Epoch, Stamp, .. body],
            postings.ToImmutable(), outbox: outbox);

    private bool Touches(OpenOp op, int zone)
    {
        foreach (Posting hold in op.Holds)
        {
            if (hold.Account >= _state.Residents.Length && _state.ZoneOf(hold.Account) == zone)
            {
                return true;
            }
        }

        return op.Kind == RecordKind.TradeReserved && op.Args[2] >= 0
            && _state.ZoneOf(_state.DeclaredAccount(op.Args[2])) == zone;
    }

    private static List<int> Bundle(SortedDictionary<int, List<int>> bundles, int shard)
    {
        if (!bundles.TryGetValue(shard, out List<int>? bundle))
        {
            bundles[shard] = bundle = [];
        }

        return bundle;
    }
}
