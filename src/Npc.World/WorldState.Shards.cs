using System.Collections.Immutable;

namespace Npc.World;

/// <summary>샤드 사이에 오가는 것의 종류. <b>번호를 바꾸지 않는다</b> — 저널에 남는다.</summary>
public enum ShardCargo : byte
{
    /// <summary>물건이나 돈. 길을 떠난 짐이거나 주기 이체다.</summary>
    Goods = 1,

    /// <summary>존의 소유권과 그 존의 상태 전부.</summary>
    Zone,

    /// <summary>주문. 받는 쪽의 재고가 떨어졌으니 짐을 보내라는 말이다.</summary>
    Order,

    /// <summary>한 사람과 그가 가진 것. 다른 샤드의 존에 걸어 들어갔다.</summary>
    Person,
}

/// <summary>한 상대와 어디까지 주고받았는가(워터마크).</summary>
/// <param name="Number">마지막 번호. 1 부터 빈틈없이 오른다.</param>
/// <param name="Chain">그 번호까지의 내용을 이은 해시. 번호가 같아도 내용이 다르면 저널이 갈라진 것이다.</param>
/// <param name="Epoch">그것을 보낸 쪽의 epoch. 이보다 낮은 것은 옛 소유자가 뒤늦게 쓴 것이다.</param>
/// <param name="Stamp">그것을 보낸 프로세스의 표식. epoch 이 같은데 이것이 다르면 폴더의 사본이다.</param>
public readonly record struct ShardMark(long Number, ulong Chain, int Epoch, int Stamp)
{
    /// <summary>이 자리까지 온 뒤에 그 epoch 과 표식의 것을 받아도 되는가.</summary>
    public bool Admits(int epoch, int stamp) => epoch > Epoch || (epoch == Epoch && (Stamp == 0 || stamp == Stamp));

    /// <summary>한 건을 더 이은 자리. 보낸 기록으로 재든 받은 기록으로 재든 같다.</summary>
    public ShardMark Next(WorldRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);

        ulong chain = Chain;

        void Mix(int value) => chain = unchecked((chain ^ (uint)value) * 1_099_511_628_211UL);

        foreach (int arg in record.Args.AsSpan()[1..])
        {
            Mix(arg);
        }

        // 존과 사람이 가진 것은 분개에만 실린다. 받은 쪽의 분개는 부호만 반대다.
        if ((ShardCargo)record.Args[2] is ShardCargo.Zone or ShardCargo.Person)
        {
            foreach (Posting posting in record.Postings)
            {
                Mix(posting.Account);
                Mix(posting.Good);
                Mix(Math.Abs(posting.Amount));
            }
        }

        return new ShardMark(record.Args[1], chain, record.Args[3], record.Args[4]);
    }
}

/// <summary>
/// 세계를 여러 프로세스가 나눠 맡을 때의 몫. 나누는 단위는 존이고, 사람은 서 있는 존을 맡은 쪽이 맡는다.
///
/// <b>맡지 않은 계정에는 쓸 수 없다.</b> 그런 기록은 적용되지 않고 던진다 — 두 소유자가 같은 재고를
/// 고치는 일을 원장이 스스로 막는다. 내주는 기록이 저널에 확정된 뒤에야 받는 쪽이 그것을 볼 수 있으므로
/// 어느 순간에도 소유자는 하나이거나, 건너는 중이라 없다.
/// </summary>
public sealed partial class WorldState
{
    /// <summary>
    /// 세계를 여는 샤드. 처음에는 모든 존이 이 샤드의 것이고 나머지는 넘겨받아야만 갖는다 —
    /// 처음 소유권의 출처가 저널 하나뿐이라, 배치 파일을 서로 다르게 읽어도 두 소유자가 생기지 않는다.
    /// </summary>
    public const int FounderShard = 1;

    /// <summary>주고받는 기록에서 본문이 시작하는 자리. 앞은 [상대, 번호, 종류, 보낸 쪽 epoch, 보낸 쪽 표식] 이다.</summary>
    public const int CargoBody = 5;

    private readonly int[] _zoneOf;
    private readonly int[] _holder;
    private readonly bool[] _ownsZone;
    private readonly int[] _zoneEpoch;
    private readonly int[] _owner;
    private readonly bool[] _ordered;
    private readonly bool[] _orders;
    private readonly long[] _away;
    private readonly SortedDictionary<int, ShardMark> _sent = [];
    private readonly SortedDictionary<int, ShardMark> _received = [];

    /// <summary>이 프로세스의 샤드 번호. 나누지 않은 세계면 0 이다.</summary>
    public int Shard { get; private set; }

    /// <summary>그 계정이 적힌 존. 주민은 집을 이 샤드가 맡으면 집, 아니면 손님으로 온 존이다.</summary>
    public int ZoneOf(int account) => _zoneOf[account];

    /// <summary>그 존을 지금 맡고 있는가. 나누지 않은 세계는 전부 맡는다.</summary>
    public bool OwnsZone(int zone) => _ownsZone[zone];

    /// <summary>그 계정(주민도 계정이다)을 지금 맡고 있는가.</summary>
    public bool Owns(int account) =>
        account < Residents.Length ? _holder[account] == Shard : _ownsZone[_zoneOf[account]];

    /// <summary>
    /// 아는 한 그 계정을 맡은 샤드. 넘겨준 쪽은 넘겨준 곳을 가리킨다 — 따라가면 언제나 뒤 시점의 소유자에 닿는다.
    /// </summary>
    public int OwnerOf(int account) => account < Residents.Length ? _holder[account] : _owner[_zoneOf[account]];

    /// <summary>아는 한 그 존을 맡은 샤드.</summary>
    public int ZoneOwner(int zone) => _owner[zone];

    /// <summary>존이 주인을 바꾼 횟수. 옛 소유권으로 온 것을 가린다.</summary>
    public int ZoneEpoch(int zone) => _zoneEpoch[zone];

    /// <summary>그 샤드로 어디까지 보냈는가.</summary>
    public ShardMark SentTo(int shard) => _sent.GetValueOrDefault(shard);

    /// <summary>그 샤드에서 어디까지 받았는가. 이 아래는 다시 와도 이미 적용한 것이다.</summary>
    public ShardMark ReceivedFrom(int shard) => _received.GetValueOrDefault(shard);

    /// <summary>재화별로 내보낸 양에서 받은 양을 뺀 것. 모든 샤드를 더하면 건너는 중인 양이다.</summary>
    public long Away(int good) => _away[good];

    /// <summary>주문해 두고 기다리는 길인가.</summary>
    public bool IsOrdered(int route) => _ordered[route];

    /// <summary>다른 샤드가 보내 달라고 한 길인가.</summary>
    public bool HasOrder(int route) => _orders[route];

    /// <summary>
    /// 계정마다 존을 정한다. 주민은 집의 존, 선언 계정과 공급원은 첫 장소의 존, 길 위의 짐은 보낸 쪽의 존이다.
    /// 장소가 없는 금고는 장소가 있는 첫 계정을 따라간다.
    /// </summary>
    private int[] MapZones()
    {
        int[] zones = new int[AccountCount];
        int seat = Definition.Accounts.FirstOrDefault(a => !a.Places.IsEmpty) is { } first
            ? Definition.Data.Pois[first.Places[0]].Zone.Value : 0;

        for (int i = 0; i < Residents.Length; i++)
        {
            zones[i] = Residents[i].Zone.Value;
        }

        for (int a = 0; a < Definition.Accounts.Length; a++)
        {
            zones[DeclaredAccount(a)] = Definition.Accounts[a].Places is [var place, ..]
                ? Definition.Data.Pois[place].Zone.Value : seat;
        }

        for (int s = 0; s < Definition.Sources.Length; s++)
        {
            zones[SourceAccount(s)] = Definition.Data.Pois[Definition.Sources[s].Places[0]].Zone.Value;
        }

        for (int t = 0; t < Definition.Routes.Length; t++)
        {
            zones[RouteAccount(t)] = zones[DeclaredAccount(Definition.Routes[t].From)];
        }

        for (int zone = 0; zone < ZoneCapacity; zone++)
        {
            zones[ZoneAccount(zone)] = zone;
        }

        return zones;
    }

    /// <summary>번호와 소유권을 본다. 상태를 바꾸기 전에 부르고, 어긋나면 던진다.</summary>
    private void CheckShard(WorldRecord record)
    {
        bool crossing = record.Kind is RecordKind.Sent or RecordKind.Received;

        if (Shard == 0 && !crossing)
        {
            return;
        }

        if (crossing)
        {
            CheckCrossing(record);
        }

        foreach (Posting posting in record.Postings.AddRange(record.Holds))
        {
            if (posting.Account >= 0 && posting.Account < AccountCount && !Owns(posting.Account)
                && !(record.Kind == RecordKind.Received && Grants(record.Args, posting.Account)))
            {
                throw new WorldInvariantException(
                    $"기록 {record.Seq}({record.Kind}) 가 샤드 {Shard} 가 맡지 않은 계정 {posting.Account} 를 고친다.");
            }
        }
    }

    private void CheckCrossing(WorldRecord record)
    {
        ImmutableArray<int> args = record.Args;
        bool sending = record.Kind == RecordKind.Sent;
        ReadOnlySpan<int> body = args.AsSpan()[CargoBody..];
        ShardMark last = sending ? SentTo(args[0]) : ReceivedFrom(args[0]);

        if (Shard == 0 || args[0] == Shard)
        {
            throw new WorldInvariantException($"기록 {record.Seq}: 샤드 {Shard} 가 샤드 {args[0]} 과 주고받을 수 없다.");
        }

        if (args[1] != last.Number + 1)
        {
            throw new WorldInvariantException(
                $"기록 {record.Seq}: 샤드 {args[0]} {(sending ? "로 보낸" : "에서 받은")} 번호가 {last.Number} 다음에 {args[1]} 이다.");
        }

        if (sending ? args[3] != Epoch : !last.Admits(args[3], args[4]))
        {
            throw new WorldInvariantException(
                $"기록 {record.Seq}: 샤드 {args[0]} 의 epoch {last.Epoch} 뒤에 옛 소유자(epoch {args[3]})의 것이 왔다.");
        }

        string? wrong = (ShardCargo)args[2] switch
        {
            ShardCargo.Zone when _ownsZone[body[0]] != sending => sending ? "맡지 않은 존을 넘긴다" : "이미 맡은 존을 받는다",
            ShardCargo.Zone when body[1] <= _zoneEpoch[body[0]] => $"존 {body[0]} 의 옛 소유권 {body[1]} 이다 (지금 {_zoneEpoch[body[0]]})",
            ShardCargo.Person when Owns(body[0]) != sending => sending ? "맡지 않은 사람을 보낸다" : "이미 맡은 사람을 받는다",
            _ => null,
        };

        if (wrong is not null)
        {
            throw new WorldInvariantException($"기록 {record.Seq}: 샤드 {Shard} 가 {wrong}.");
        }
    }

    /// <summary>받는 기록이 그 계정까지 같이 넘겨주는가.</summary>
    private bool Grants(ImmutableArray<int> args, int account)
    {
        ReadOnlySpan<int> body = args.AsSpan()[CargoBody..];

        return (ShardCargo)args[2] switch
        {
            ShardCargo.Person => account == body[0],
            ShardCargo.Zone when account < Residents.Length => body.Slice(3, body[2]).BinarySearch(account) >= 0,
            ShardCargo.Zone => _zoneOf[account] == body[0],
            _ => false,
        };
    }

    /// <summary>처음 여는 기록이 자리를 정한다. Args: [epoch, 샤드]. 샤드가 없으면 나누지 않은 세계다.</summary>
    private void TakeSeat(ImmutableArray<int> args)
    {
        if (args.Length == 1)
        {
            return;
        }

        Shard = args[1];
        Array.Fill(_owner, FounderShard);
        Array.Fill(_holder, FounderShard);
        Array.Fill(_ownsZone, Shard == FounderShard);
    }

    /// <summary>
    /// Args: [상대, 번호, 종류, 보낸 쪽 epoch, 보낸 쪽 표식, …]. 물건 [길, 이체, 수, (계정, 재화, 수량)…] ·
    /// 존 [존, 존 epoch, 사람 수, 사람…, 대역 몫…, 상태…] · 주문 [길] · 사람 [사람, 존, 장소, 대역 몫, 상태…].
    /// </summary>
    private void ApplyCargo(WorldRecord record)
    {
        ReadOnlySpan<int> args = record.Args.AsSpan();
        bool sending = record.Kind == RecordKind.Sent;
        SortedDictionary<int, ShardMark> marks = sending ? _sent : _received;
        marks[args[0]] = marks.GetValueOrDefault(args[0]).Next(record);
        ReadOnlySpan<int> body = args[CargoBody..];
        int next = sending ? args[0] : Shard;

        switch ((ShardCargo)args[2])
        {
            case ShardCargo.Goods when body[0] >= 0:
                if (sending && Balance(RouteAccount(body[0]), Definition.Routes[body[0]].Good) == 0)
                {
                    _shipArrival[body[0]] = 0;
                }
                else if (!sending && Owns(DeclaredAccount(Definition.Routes[body[0]].To)))
                {
                    _ordered[body[0]] = false;
                }

                break;

            case ShardCargo.Order:
                if (sending && Owns(DeclaredAccount(Definition.Routes[body[0]].To)))
                {
                    _ordered[body[0]] = true;
                }
                else if (!sending && Owns(RouteAccount(body[0])))
                {
                    _orders[body[0]] = true;
                }

                break;

            case ShardCargo.Zone:
                int zone = body[0];
                ReadOnlySpan<int> people = body.Slice(3, body[2]);
                _zoneEpoch[zone] = body[1];
                _ownsZone[zone] = !sending;
                _owner[zone] = next;

                foreach (int resident in people)
                {
                    _holder[resident] = next;
                }

                if (sending)
                {
                    ClearZone(zone, people);
                }
                else
                {
                    ReadZone(zone, people, body[(3 + (2 * people.Length))..], record);
                }

                Write(record, HistoryKind.OwnerChanged, zone, sending ? Shard : args[0], next);
                break;

            case ShardCargo.Person:
                _holder[body[0]] = next;

                if (sending)
                {
                    ClearPerson(body[0]);
                }
                else
                {
                    int at = 4, home = Residents[body[0]].Zone.Value;
                    _zoneOf[body[0]] = _ownsZone[home] ? home : body[1];
                    ReadPerson(body[0], body, ref at, record);
                }

                break;

            default:
                break;
        }
    }

    /// <summary>
    /// 존이나 사람을 넘긴 기록에 실린 사람들. 존째로 넘어온 사람은 집에서 시작한다 — 서 있던 곳이 그 존이 아닐 수 있다.
    /// </summary>
    public IEnumerable<(int Resident, int Place, int Vitals)> PeopleIn(WorldRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);
        ImmutableArray<int> body = record.Args[CargoBody..];

        return (ShardCargo)record.Args[2] switch
        {
            ShardCargo.Person => [(body[0], body[2], body[3])],
            ShardCargo.Zone => Enumerable.Range(3, body[2])
                .Select(at => (body[at], (int)Residents[body[at]].Home.Value, body[at + body[2]])),
            _ => [],
        };
    }

    // ── 넘기는 상태 ──────────────────────────────────────────────

    /// <summary>
    /// 재고를 뺀 존의 상태를 정수로 적는다. 재고는 같은 기록의 분개에 실린다.
    /// 틱은 전부 지난 시간으로 바꾼다 — 샤드마다 시계가 조금씩 다르다.
    /// </summary>
    internal ImmutableArray<int> WriteZone(int zone, IReadOnlyList<int> people, long tick)
    {
        var body = ImmutableArray.CreateBuilder<int>();

        foreach (int resident in people)
        {
            WritePerson(body, resident, tick);
        }

        for (int a = 0; a < Definition.Accounts.Length; a++)
        {
            if (_zoneOf[DeclaredAccount(a)] == zone)
            {
                body.Add(_accountClosed[a] ? 1 : 0);
            }
        }

        for (int m = 0; m < Definition.Markets.Length; m++)
        {
            if (_zoneOf[DeclaredAccount(Definition.Markets[m].Account)] == zone)
            {
                body.AddRange(_price[m], _unmet[m], (_stockout[m] ? 1 : 0) + (_priceHigh[m] ? 2 : 0));
            }
        }

        for (int s = 0; s < Definition.Sources.Length; s++)
        {
            if (_zoneOf[SourceAccount(s)] == zone)
            {
                body.Add(_sourceStopped[s] ? 1 : 0);
            }
        }

        for (int t = 0; t < Definition.Routes.Length; t++)
        {
            if (_zoneOf[RouteAccount(t)] == zone)
            {
                body.AddRange(
                    (_routeClosed[t] ? 1 : 0) + (_orders[t] ? 2 : 0),
                    _shipArrival[t] == 0 ? -1 : (int)Math.Clamp(_shipArrival[t] - tick, 0, int.MaxValue));
            }

            if (_zoneOf[DeclaredAccount(Definition.Routes[t].To)] == zone)
            {
                body.Add(_ordered[t] ? 1 : 0);
            }
        }

        body.Add(_focused[zone] ? 1 : 0);
        return body.ToImmutable();
    }

    /// <summary><see cref="WriteZone"/> 의 반대다.</summary>
    private void ReadZone(int zone, ReadOnlySpan<int> people, ReadOnlySpan<int> body, WorldRecord record)
    {
        int at = 0;

        foreach (int resident in people)
        {
            _zoneOf[resident] = zone;
            ReadPerson(resident, body, ref at, record);
        }

        for (int i = 0; i < Residents.Length; i++)
        {
            // 집을 맡은 사람은 집에 적는다. 손님의 집이 지금 왔을 수도 있고, 온 손님의 집을 이미 맡고 있었을 수도 있다.
            // 하나라도 빠지면 묶음 재고는 집 존에 있는데 사람은 다른 존을 따라간다.
            if (_holder[i] == Shard && _ownsZone[Residents[i].Zone.Value])
            {
                _zoneOf[i] = Residents[i].Zone.Value;
            }
        }

        for (int a = 0; a < Definition.Accounts.Length; a++)
        {
            if (_zoneOf[DeclaredAccount(a)] == zone)
            {
                _accountClosed[a] = body[at++] != 0;
            }
        }

        for (int m = 0; m < Definition.Markets.Length; m++)
        {
            if (_zoneOf[DeclaredAccount(Definition.Markets[m].Account)] == zone)
            {
                (_price[m], _unmet[m]) = (body[at], body[at + 1]);
                (_stockout[m], _priceHigh[m]) = ((body[at + 2] & 1) != 0, (body[at + 2] & 2) != 0);
                at += 3;
            }
        }

        for (int s = 0; s < Definition.Sources.Length; s++)
        {
            if (_zoneOf[SourceAccount(s)] == zone)
            {
                _sourceStopped[s] = body[at++] != 0;
            }
        }

        for (int t = 0; t < Definition.Routes.Length; t++)
        {
            if (_zoneOf[RouteAccount(t)] == zone)
            {
                (_routeClosed[t], _orders[t]) = ((body[at] & 1) != 0, (body[at] & 2) != 0);
                _shipArrival[t] = body[at + 1] < 0 ? 0 : record.Tick + body[at + 1];
                at += 2;
            }

            if (_zoneOf[DeclaredAccount(Definition.Routes[t].To)] == zone)
            {
                _ordered[t] = body[at++] != 0;
            }
        }

        _focused[zone] = body[at++] != 0;

        if (at != body.Length)
        {
            throw new WorldInvariantException($"존 {zone} 의 짐이 {body.Length} 칸인데 {at} 칸만 읽었다.");
        }
    }

    /// <summary>
    /// 넘긴 존에 남은 것을 지운다. 멈춤 표시는 남긴다 — 지시는 모든 샤드에 같이 주어지고, 돌려받을 때 새 값으로 덮인다.
    /// </summary>
    private void ClearZone(int zone, ReadOnlySpan<int> people)
    {
        foreach (int resident in people)
        {
            ClearPerson(resident);
        }

        for (int t = 0; t < Definition.Routes.Length; t++)
        {
            if (_zoneOf[RouteAccount(t)] == zone)
            {
                (_shipArrival[t], _orders[t]) = (0, false);
            }

            if (_zoneOf[DeclaredAccount(Definition.Routes[t].To)] == zone)
            {
                _ordered[t] = false;
            }
        }
    }

    /// <summary>한 사람의 목표·끼니·관계·기억. 가진 것은 분개에 실린다.</summary>
    internal void WritePerson(ImmutableArray<int>.Builder body, int resident, long tick)
    {
        body.AddRange(
            _goal[resident], _goalVersion[resident], _tier[resident], Age(_lastMeal[resident], tick),
            Age(_coarseAt[resident], tick));
        body.AddRange(_share.AsSpan(resident * GoodCount, GoodCount));
        body.Add(_relations[resident]?.Count ?? 0);

        foreach (Relation r in _relations[resident] ?? [])
        {
            // 말을 섞은 적이 없으면 0 이다. 지난 시간으로 바꾸면 시계가 다른 쪽에서 섞은 것이 된다.
            body.AddRange(
                r.Other, r.Affinity, r.Interactions, Age(r.LastTick, tick), r.LastTalkTick == 0 ? -1 : Age(r.LastTalkTick, tick));
        }

        body.Add(_memories[resident]?.Count ?? 0);

        foreach (Memory m in _memories[resident] ?? [])
        {
            body.AddRange((int)m.Kind, m.Other, m.Good, m.Importance, Age(m.Tick, tick));
        }
    }

    /// <summary>기억의 근거는 이 저널에 없으므로 받은 기록을 가리킨다.</summary>
    private void ReadPerson(int resident, ReadOnlySpan<int> body, ref int at, WorldRecord record)
    {
        long tick = record.Tick;
        _goal[resident] = (byte)body[at++];
        _goalVersion[resident] = body[at++];
        _tier[resident] = (byte)body[at++];
        _lastMeal[resident] = tick - body[at++];
        _coarseAt[resident] = tick - body[at++];
        body.Slice(at, GoodCount).CopyTo(_share.AsSpan(resident * GoodCount));
        at += GoodCount;

        List<Relation> relations = [];

        for (int n = body[at++]; n > 0; n--, at += 5)
        {
            relations.Add(new Relation(
                body[at], body[at + 1], body[at + 2], tick - body[at + 3], body[at + 4] < 0 ? 0 : tick - body[at + 4]));
        }

        List<Memory> memories = [];

        for (int n = body[at++]; n > 0; n--, at += 5)
        {
            memories.Add(new Memory(
                (MemoryKind)body[at], body[at + 1], body[at + 2], body[at + 3], tick - body[at + 4], record.Seq));
        }

        _relations[resident] = relations.Count == 0 ? null : relations;
        _memories[resident] = memories.Count == 0 ? null : memories;
    }

    private void ClearPerson(int resident)
    {
        (_goal[resident], _tier[resident], _coarseAt[resident], _lastMeal[resident]) = (0, 0, 0, 0);
        _share.AsSpan(resident * GoodCount, GoodCount).Clear();
        (_relations[resident], _memories[resident]) = (null, null);
        _decisions.RemoveAll(d => d.Resident == resident);
    }

    private static int Age(long then, long tick) => (int)Math.Clamp(tick - then, 0, int.MaxValue);

    // ── 저장 ─────────────────────────────────────────────────────

    /// <summary>나눈 세계에서만 덧붙인다. 나누지 않은 세계의 본문과 해시는 한 바이트도 달라지지 않는다.</summary>
    private void WriteShard(BinaryWriter writer)
    {
        if (Shard == 0)
        {
            return;
        }

        writer.Write7BitEncodedInt(Shard);
        Bools(writer, _ownsZone);
        Ints(writer, _zoneEpoch);
        Ints(writer, _owner);
        Ints(writer, _holder);
        Ints(writer, _zoneOf);
        Bools(writer, _ordered);
        Bools(writer, _orders);

        foreach (long value in _away)
        {
            writer.Write(value);
        }

        foreach (SortedDictionary<int, ShardMark> marks in new[] { _sent, _received })
        {
            writer.Write7BitEncodedInt(marks.Count);

            foreach ((int shard, ShardMark mark) in marks)
            {
                writer.Write7BitEncodedInt(shard);
                writer.Write7BitEncodedInt64(mark.Number);
                writer.Write(mark.Chain);
                writer.Write7BitEncodedInt(mark.Epoch);
                writer.Write7BitEncodedInt(mark.Stamp);
            }
        }
    }

    private void ReadShard(BinaryReader reader)
    {
        if (reader.BaseStream.Position == reader.BaseStream.Length)
        {
            return;
        }

        Shard = reader.Read7BitEncodedInt();
        Bools(reader, _ownsZone);
        Ints(reader, _zoneEpoch);
        Ints(reader, _owner);
        Ints(reader, _holder);
        Ints(reader, _zoneOf);
        Bools(reader, _ordered);
        Bools(reader, _orders);

        for (int good = 0; good < _away.Length; good++)
        {
            _away[good] = reader.ReadInt64();
        }

        foreach (SortedDictionary<int, ShardMark> marks in new[] { _sent, _received })
        {
            for (int n = reader.ReadLength(); n > 0; n--)
            {
                marks[reader.Read7BitEncodedInt()] =
                    new ShardMark(
                        reader.Read7BitEncodedInt64(), reader.ReadUInt64(), reader.Read7BitEncodedInt(),
                        reader.Read7BitEncodedInt());
            }
        }
    }
}
