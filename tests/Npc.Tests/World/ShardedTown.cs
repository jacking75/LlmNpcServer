using System.Collections.Immutable;
using System.Text.Json.Nodes;
using Npc.Contracts;
using Npc.MasterData;
using Npc.World;

namespace Npc.Tests.World;

/// <summary>일부러 깨뜨리는 자리. 규칙 하나를 빼면 검사가 실제로 잡는지 본다.</summary>
[Flags]
internal enum Sabotage
{
    None = 0,

    /// <summary>확정되기 전에 상대에게 보낸다.</summary>
    SendBeforeDurable = 1,

    /// <summary>확정되기 전에 받았다고 답한다.</summary>
    AcknowledgeBeforeDurable = 2,

    /// <summary>번호를 보지 않고 온 것마다 새 것으로 친다.</summary>
    IgnoreNumbers = 4,
}

/// <summary>
/// 표본 마을을 여러 샤드로 나눈 시험대. 디스크와 망은 흉내다 — 틱마다 확정이 한 박자 늦고,
/// 편지는 늦거나 겹치거나 뒤집히거나 사라지고, 샤드는 아무 때나 죽어 확정된 것만 갖고 돌아온다.
/// </summary>
internal sealed class ShardedTown
{
    private readonly Random _random;
    private readonly Sabotage _sabotage;
    private readonly List<(int Due, int From, int To, byte[] Bytes, ShardLetter? Asked)> _wire = [];
    private readonly ImmutableArray<Resident> _people;
    private readonly int _count;
    private int _now;

    public ShardedTown(int shards, int seed, int population = 60, Sabotage sabotage = Sabotage.None, bool coarse = false)
    {
        _random = new Random(seed);
        _sabotage = sabotage;
        _people = Town.People(population);
        Def = Town.Define(population, json =>
        {
            // 하루 한 번인 이체를 매시간으로 당긴다. 그대로 두면 시험이 도는 동안 돈이 샤드를 거의 건너지 않는다.
            foreach (JsonNode? transfer in json["transfers"]!.AsArray())
            {
                transfer!["everyHours"] = 1;
            }

            if (coarse)
            {
                json["fidelity"] = new JsonObject
                {
                    ["focusZones"] = new JsonArray("town_center"),
                    ["localHops"] = 0,
                    ["remoteHops"] = 1,
                };
            }
        });
        _count = shards;
        Shards = [.. Enumerable.Range(1, shards).Select(n => new Node(this, n))];
        Zones = [.. Town.Data.Zones.Zones.Select(z => (int)z.Code.Value)];

        // 여는 기록이 확정돼야 누가 무엇을 맡았는지 말할 수 있다.
        while (Shards.Any(s => s.Durable.Count == 0))
        {
            foreach (Node shard in Shards)
            {
                shard.Step();
            }
        }
    }

    public WorldDefinition Def { get; }

    public ImmutableArray<Node> Shards { get; }

    public ImmutableArray<int> Zones { get; }

    /// <summary>망이 얼마나 나쁜가. 0 이면 바로 닿는다.</summary>
    public int Trouble { get; set; } = 12;

    /// <summary>한 샤드가 죽을 확률의 분모. 0 이면 죽지 않는다.</summary>
    public int CrashOneIn { get; set; } = 25;

    public int Crashes { get; private set; }

    public int Handoffs { get; private set; }

    public int Crossings { get; private set; }

    /// <summary>샤드를 건너 받은 짐과 돈의 건수.</summary>
    public int Goods => Shards.Sum(
        s => s.Durable.Count(r => r.Kind == RecordKind.Received && (ShardCargo)r.Args[2] == ShardCargo.Goods));

    /// <summary>지금까지 확정된 것만으로 전체를 센다.</summary>
    public IReadOnlyList<string> Audit() => ShardAudit.Check(
        [.. Shards.Select(s => s.Replay())], [.. Shards.Select(s => s.Durable.Where(r => r.Kind == RecordKind.Sent))]);

    /// <summary>한 박자. 샤드마다 시계가 조금씩 다르게 간다.</summary>
    public void Step(bool act = true)
    {
        _now++;

        foreach (Node shard in Shards)
        {
            // 멈춘 샤드는 멈춘 채다. 다시 띄우면 멈춘 까닭이 지워진다.
            if (_random.Next(10) == 0 || shard.Port.Fault is not null)
            {
                continue;
            }

            if (CrashOneIn > 0 && _random.Next(CrashOneIn) == 0)
            {
                Crashes++;
                shard.Restart();
            }

            if (act)
            {
                Act(shard);
            }

            shard.Step();
        }

        foreach (Node shard in Shards)
        {
            foreach (Node peer in Shards)
            {
                if (peer != shard && _random.Next(3) == 0 && shard.Port.LetterTo(peer.Number) is { } letter)
                {
                    Mail(shard.Number, peer.Number, ShardLetterCodec.Write(ShardVerdict.Ok, letter), asked: null);
                }
            }
        }

        foreach (var mail in _wire.Where(m => m.Due <= _now).ToArray())
        {
            _wire.Remove(mail);
            Node to = Shards[mail.To - 1];
            (ShardVerdict verdict, ShardLetter? letter) = ShardLetterCodec.Read(mail.Bytes);

            if (mail.Asked is null)
            {
                verdict = to.Port.Accept(letter!);
                Mail(
                    mail.To, mail.From, ShardLetterCodec.Write(verdict, to.Port.LetterTo(mail.From, reply: true)),
                    letter);
            }
            else if (mail.Asked.Stamp == to.Stamp)
            {
                // 답은 물은 연결로만 간다. 물은 프로세스가 죽었으면 답도 사라지고 후임이 받지 않는다.
                to.Port.AcceptReply(mail.Asked, verdict, letter);
            }
        }
    }

    /// <summary>
    /// 망을 고치고 아무 일도 시키지 않은 채 건너던 것이 전부 닿게 한다. 그동안에도 경제가 돌아 새 짐이 떠나므로
    /// 박자 수가 아니라 건너는 것이 없는 순간을 기다린다. 상한까지 남아 있는 것이 돌아온다 — 있으면 잃은 것이다.
    /// </summary>
    public IReadOnlyList<string> Settle()
    {
        (Trouble, CrashOneIn) = (0, 0);

        for (int i = 0; i < 60 || (Afloat().Count > 0 && i < 400); i++)
        {
            Step(act: false);
        }

        return Afloat();
    }

    private List<string> Afloat() =>
    [
        .. Enumerable.Range(0, Def.Goods.Length).Select(good => (good, left: Shards.Sum(s => s.State.Away(good))))
            .Where(g => g.left != 0).Select(g => $"{Def.NameOf(g.good)} {g.left} 이 끝내 닿지 않았다"),
    ];

    private void Mail(int from, int to, byte[] bytes, ShardLetter? asked)
    {
        if (Trouble > 0 && _random.Next(5) == 0)
        {
            return;
        }

        for (int copies = Trouble > 0 && _random.Next(4) == 0 ? 2 : 1; copies > 0; copies--)
        {
            _wire.Add((_now + _random.Next(Trouble + 1), from, to, bytes, asked));
        }
    }

    private void Act(Node shard)
    {
        for (int n = 0; n < 4; n++)
        {
            int who = _random.Next(_people.Length);
            ItemId item = Def.Goods[_random.Next(Def.Goods.Length)];

            switch (_random.Next(6))
            {
                case 0 or 1:
                    PoiId place = Town.Data.Pois.Pois[_random.Next(Town.Data.Pois.Count)].Code;
                    shard.Place[who] = place;
                    Crossings += shard.Engine.Depart(who, place, shard.Tick) ? 1 : 0;
                    break;
                case 2:
                    shard.Engine.BeginWork(who, ++shard.Correlation[who], item, _random.Next(1, 12), shard.Tick);
                    break;
                case 3:
                    shard.Engine.FinishWork(who, shard.Correlation[who], shard.Tick);
                    break;
                case 4:
                    shard.Engine.Change(who, ++shard.Correlation[who], item, _random.Next(-3, 20), shard.Tick);
                    break;
                default:
                    shard.Engine.Talk(who, -1, shard.Tick);
                    break;
            }
        }

        if (_random.Next(15) == 0)
        {
            Handoffs += shard.Engine.Release(
                Zones[_random.Next(Zones.Length)], _random.Next(1, Shards.Length + 1), shard.Tick) ? 1 : 0;
        }
    }

    /// <summary>샤드 하나. 확정된 기록만 죽음을 넘긴다.</summary>
    internal sealed class Node : IWorldPresence
    {
        private readonly ShardedTown _town;
        private readonly List<WorldRecord> _writing = [];
        public Node(ShardedTown town, int number)
        {
            (_town, Number) = (town, number);
            Place = [.. town._people.Select(p => p.Home)];
            Correlation = new uint[town._people.Length];
            Start();
        }

        public int Number { get; }

        public int Stamp { get; private set; }

        public WorldState State { get; private set; } = null!;

        public WorldEngine Engine { get; private set; } = null!;

        public ShardPort Port { get; private set; } = null!;

        public List<WorldRecord> Durable { get; } = [];

        public PoiId[] Place { get; }

        public uint[] Correlation { get; }

        public long Tick { get; private set; }

        public PoiId PlaceOf(int resident) => Place[resident];

        public bool IsPresent(int resident) => State.TierOf(resident) <= Fidelity.Local;

        /// <summary>확정된 기록만으로 다시 세운다.</summary>
        public WorldState Replay()
        {
            var state = new WorldState(_town.Def, _town._people);

            foreach (WorldRecord record in Durable)
            {
                state.Apply(record);
            }

            return state;
        }

        public void Restart()
        {
            _writing.Clear();
            Start();
        }

        /// <summary>지난 박자에 쓴 것이 확정되고, 받은 것을 적용하고, 한 틱을 민다.</summary>
        public void Step()
        {
            Tick++;

            foreach (WorldRecord record in _writing)
            {
                Durable.Add(record);
                Announce(record, early: false);
            }

            _writing.Clear();

            while (Port.TryTake(out int from, out WorldRecord sent))
            {
                Engine.Receive(from, sent, Tick);

                if (_town._sabotage.HasFlag(Sabotage.IgnoreNumbers) && (ShardCargo)sent.Args[2] == ShardCargo.Goods)
                {
                    int next = (int)State.ReceivedFrom(from).Number + 1;
                    Engine.Receive(from, sent with { Args = sent.Args.SetItem(1, next) }, Tick);
                }
            }

            Engine.Step(Tick);
            _writing.AddRange(Engine.Drain());

            foreach (WorldRecord record in _writing)
            {
                Announce(record, early: true);
            }
        }

        private void Announce(WorldRecord record, bool early)
        {
            bool now = record.Kind switch
            {
                RecordKind.Sent => _town._sabotage.HasFlag(Sabotage.SendBeforeDurable) == early,
                RecordKind.Received => _town._sabotage.HasFlag(Sabotage.AcknowledgeBeforeDurable) == early,
                _ => !early,
            };

            if (now)
            {
                Port.Commit(record);
            }
        }

        private void Start()
        {
            // 저장된 본문을 거쳐 온다. 소유권·번호·해시가 스냅숏에 빠지면 여기서 어긋난다.
            WorldState state = Replay();
            State = state.Seq == 0 ? state : WorldState.Load(_town.Def, _town._people, state.Save());
            Stamp = Stamp == 0 ? Number << 24 : Stamp + 1;
            Engine = new WorldEngine(State, this) { Seat = Number, Stamp = Stamp, AsksForProposals = true };
            Port = new ShardPort(
                "town", Number, Stamp, State, Durable.Where(r => r.Kind == RecordKind.Sent),
                Enumerable.Range(1, _town._count).Where(n => n != Number));
            Tick = Math.Max(Tick, State.Tick);
            Engine.Open(Tick);
        }
    }
}
