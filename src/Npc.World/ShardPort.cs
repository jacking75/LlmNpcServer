using System.Collections.Immutable;
using System.Text;

namespace Npc.World;

/// <summary>샤드끼리 주고받는 한 장. 요청도 답도 이것이다.</summary>
/// <param name="World">세계의 신원. 다르면 받지 않는다.</param>
/// <param name="From">보낸 샤드.</param>
/// <param name="To">받을 샤드.</param>
/// <param name="Epoch">보낸 쪽이 세계를 연 횟수. 0 이면 아직 열지 않았다.</param>
/// <param name="Stamp">보낸 프로세스의 표식. epoch 이 같은데 이것이 다르면 같은 폴더의 사본이 둘 돌고 있다.</param>
/// <param name="Sent">받는 쪽으로 확정해 보낸 마지막 번호.</param>
/// <param name="Received">받는 쪽에서 받아 확정한 마지막 번호.</param>
/// <param name="Chain">그 번호까지의 내용 해시.</param>
/// <param name="Records">아직 받았다는 답이 없는 것. 번호 순서다.</param>
public sealed record ShardLetter(
    string World, int From, int To, int Epoch, int Stamp, long Sent, long Received, ulong Chain,
    ImmutableArray<WorldRecord> Records);

/// <summary>받은 한 장에 대한 판정.</summary>
public enum ShardVerdict : byte
{
    /// <summary>받았다.</summary>
    Ok = 0,

    /// <summary>다른 세계이거나 모르는 샤드다. 설정을 고친다.</summary>
    Stranger,

    /// <summary>더 새 소유자를 이미 만났다. 보낸 쪽이 멈춰야 한다.</summary>
    Stale,

    /// <summary>보낸 쪽이 자기가 확정한 기록을 잃었다. 보낸 쪽이 멈춰야 한다.</summary>
    Behind,

    /// <summary>이쪽이 확정한 기록을 잃었다. 이쪽이 멈췄다.</summary>
    Lost,

    /// <summary>아직 열리지 않았다. 나중에 다시 보낸다.</summary>
    NotYet,
}

/// <summary>한 상대와의 형편.</summary>
/// <param name="Waiting">보냈지만 받았다는 답이 없는 건수.</param>
/// <param name="Met">한 번이라도 악수했는가.</param>
public sealed record ShardPeerView(int Shard, int Epoch, long Sent, long Acknowledged, long Received, int Waiting, bool Met);

/// <summary>
/// 다른 샤드와 이어지는 자리. 소켓도 파일도 모르고, 무엇을 보내고 받은 것을 어떻게 볼지만 정한다.
///
/// 전송은 믿지 않는다. 확정된 것만 나가고, 받았다는 답이 올 때까지 들고 있다가 다시 보내고, 번호로 한 번만 받는다.
/// <b>틀린 쪽은 스스로 멈춘다</b> — 상대의 말에서 자기가 옛 소유자이거나 기록을 잃었다는 증거가 나오면
/// <see cref="Fault"/> 가 서고 다시 내려가지 않는다.
///
/// 세계의 스레드와 전송 스레드가 같이 부른다. NPC 틱 루프는 부르지 않는다.
/// </summary>
public sealed class ShardPort
{
    /// <summary>상대마다 줄 세워 둘 수 있는 받은 건수. 차면 받지 않고, 답의 번호를 본 상대가 다시 보낸다.</summary>
    public const int InboxCapacity = 256;

    /// <summary>한 장에 담는 정수의 상한. 넘어도 한 건은 담는다.</summary>
    public const int LetterCapacity = 500_000;

    private readonly Lock _gate = new();
    private readonly SortedDictionary<int, Peer> _peers = [];
    private readonly string _world;
    private readonly int _shard;
    private readonly int _stamp;
    private readonly bool _fresh;
    private int _epoch;
    private string? _fault;

    /// <summary>상대마다의 자리.</summary>
    private sealed class Peer
    {
        public List<(ShardMark Mark, WorldRecord Record)> Outbox { get; } = [];

        public Queue<WorldRecord> Inbox { get; } = new();

        public ShardMark Sent { get; set; }

        public ShardMark Acknowledged { get; set; }

        public ShardMark Received { get; set; }

        public long Queued { get; set; }

        public int Epoch { get; set; }

        public int Stamp { get; set; }

        public bool Met { get; set; }
    }

    /// <summary>자리를 연다.</summary>
    /// <param name="world">세계의 신원.</param>
    /// <param name="shard">이 샤드의 번호.</param>
    /// <param name="stamp">이 프로세스의 표식. 0 이 아니어야 한다. <see cref="WorldEngine.Stamp"/> 와 같은 값이다.</param>
    /// <param name="state">되살린 세계. 여기 있는 것은 전부 확정된 것이다. 아무것도 더하기 전에 준다.</param>
    /// <param name="sent">저널에 있는, 지금까지 보낸 기록 전부. 순번 순서다.</param>
    /// <param name="peers">상대 샤드의 번호.</param>
    public ShardPort(
        string world, int shard, int stamp, WorldState state, IEnumerable<WorldRecord> sent, IEnumerable<int> peers)
    {
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(sent);
        ArgumentNullException.ThrowIfNull(peers);

        (_world, _shard, _stamp, _fresh) = (world, shard, stamp, state.Seq == 0);

        foreach (int peer in peers)
        {
            ShardMark received = state.ReceivedFrom(peer);
            _peers[peer] = new Peer
            {
                Received = received,
                Queued = received.Number,
                Epoch = received.Epoch,
                Stamp = received.Stamp,
            };
        }

        foreach (WorldRecord record in sent)
        {
            if (!_peers.TryGetValue(record.Args[0], out Peer? peer))
            {
                throw new WorldInvariantException($"샤드 {record.Args[0]} 로 보낸 기록이 있는데 그 샤드의 주소가 없다.");
            }

            Push(peer, record);
        }

        foreach ((int number, Peer peer) in _peers)
        {
            if (peer.Sent != state.SentTo(number))
            {
                throw new WorldInvariantException(
                    $"샤드 {number} 로 보낸 것이 저널에는 {peer.Sent.Number} 까지, 상태에는 {state.SentTo(number).Number} 까지다.");
            }
        }
    }

    /// <summary>이쪽이 멈춰야 하는 까닭. 한번 서면 내려가지 않는다.</summary>
    public string? Fault => Volatile.Read(ref _fault);

    /// <summary>모든 상대와 한 번씩 악수했는가.</summary>
    public bool MetEveryone
    {
        get
        {
            lock (_gate)
            {
                return _peers.Values.All(p => p.Met);
            }
        }
    }

    /// <summary>
    /// 기록 하나가 <b>확정됐다</b>. 순번 순서로 전부 준다. 새 epoch 을 여는 기록이 확정된 때부터 기록을 주고받고,
    /// 보낸 것은 이때부터 나가고, 받은 것은 이때부터 받았다고 답한다.
    /// </summary>
    public void Commit(WorldRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);

        lock (_gate)
        {
            switch (record.Kind)
            {
                case RecordKind.EpochOpened:
                    _epoch = record.Args[0];
                    break;
                case RecordKind.Sent:
                    Push(_peers[record.Args[0]], record);
                    break;
                case RecordKind.Received:
                    Peer peer = _peers[record.Args[0]];
                    peer.Received = peer.Received.Next(record);
                    break;
                default:
                    break;
            }
        }
    }

    /// <summary>받아 둔 것을 하나 꺼낸다. 세계의 스레드가 틱마다 비운다.</summary>
    public bool TryTake(out int from, out WorldRecord record)
    {
        lock (_gate)
        {
            foreach ((int number, Peer peer) in _peers)
            {
                if (peer.Inbox.TryDequeue(out record!))
                {
                    from = number;
                    return true;
                }
            }
        }

        (from, record) = (0, null!);
        return false;
    }

    /// <summary>그 상대에게 보낼 한 장. 되살린 세계가 새 epoch 을 확정하기 전이면 null 이다.</summary>
    /// <param name="peer">상대.</param>
    /// <param name="reply">답이면 기록을 싣지 않는다.</param>
    public ShardLetter? LetterTo(int peer, bool reply = false)
    {
        lock (_gate)
        {
            // 처음 여는 세계는 열기 전에 먼저 인사한다. 이어 가는 세계가 확정 전의 epoch 으로 말하면,
            // 그 뒤에 죽고 같은 epoch 으로 다시 섰을 때 자기 자신과 다툰다.
            if ((_epoch == 0 && !_fresh) || !_peers.TryGetValue(peer, out Peer? to))
            {
                return null;
            }

            var records = ImmutableArray.CreateBuilder<WorldRecord>();
            int size = 0;

            // 다시 선 뒤의 첫 편지는 인사뿐이다. 보낼 함에는 저널의 처음부터 다 있고, 어디까지 닿았는지는 상대가 말해 준다.
            foreach ((_, WorldRecord record) in reply || !to.Met ? [] : to.Outbox)
            {
                size += record.Args.Length + (record.Postings.Length * 3);

                if (records.Count > 0 && size > LetterCapacity)
                {
                    break;
                }

                records.Add(record);
            }

            return new ShardLetter(
                _world, _shard, peer, _epoch, _stamp, to.Sent.Number, to.Received.Number, to.Received.Chain,
                records.ToImmutable());
        }
    }

    /// <summary>온 한 장을 본다. 요청이든 답이든 같은 규칙이다.</summary>
    public ShardVerdict Accept(ShardLetter letter)
    {
        ArgumentNullException.ThrowIfNull(letter);

        lock (_gate)
        {
            if (letter.World != _world || letter.To != _shard || !_peers.TryGetValue(letter.From, out Peer? peer))
            {
                return ShardVerdict.Stranger;
            }

            if (_epoch == 0 && !_fresh)
            {
                return ShardVerdict.NotYet;
            }

            if (!new ShardMark(0, 0, peer.Epoch, peer.Epoch == 0 ? 0 : peer.Stamp).Admits(letter.Epoch, letter.Stamp))
            {
                return ShardVerdict.Stale;
            }

            // 번호가 뒤로 가는 것은 늦게 온 편지면 당연하고, 새 epoch 의 첫 편지면 확정했던 것을 잃었다는 뜻이다.
            bool late = letter.Received < peer.Acknowledged.Number;

            if (letter.Epoch > peer.Epoch && (late || letter.Sent < peer.Received.Number))
            {
                return ShardVerdict.Behind;
            }

            if (letter.Received > peer.Sent.Number || (!late && ChainAt(peer, letter.Received) != letter.Chain))
            {
                Stop($"샤드 {letter.From} 는 이쪽에서 {letter.Received} 번까지 받았다는데 이 저널에는 "
                    + (letter.Received > peer.Sent.Number ? $"{peer.Sent.Number} 번까지만 있다" : "그 번호에 다른 내용이 있다")
                    + ". 옛 사본이거나 기록을 잃은 폴더다");
                return ShardVerdict.Lost;
            }

            (peer.Epoch, peer.Stamp, peer.Met) = (letter.Epoch, letter.Stamp, true);

            int done = peer.Outbox.FindLastIndex(o => o.Mark.Number <= letter.Received);

            if (done >= 0)
            {
                peer.Acknowledged = peer.Outbox[done].Mark;
                peer.Outbox.RemoveRange(0, done + 1);
            }

            foreach (WorldRecord record in letter.Records)
            {
                if (_epoch > 0 && record.Args[1] == peer.Queued + 1 && peer.Inbox.Count < InboxCapacity)
                {
                    peer.Inbox.Enqueue(record);
                    peer.Queued++;
                }
            }

            return ShardVerdict.Ok;
        }
    }

    /// <summary>답을 본다. 상대가 이쪽을 옛 소유자나 기록을 잃은 쪽이라고 하면 멈춘다.</summary>
    /// <param name="asked">답을 받은 편지. 이쪽이 보낸 것이다.</param>
    /// <param name="verdict">상대의 판정.</param>
    /// <param name="letter">같이 온 상대의 편지.</param>
    public ShardVerdict AcceptReply(ShardLetter asked, ShardVerdict verdict, ShardLetter? letter)
    {
        ArgumentNullException.ThrowIfNull(asked);

        lock (_gate)
        {
            // 인사가 망에서 늦는 사이에 상대의 편지로 악수가 끝나 새 epoch 이 열렸을 수 있다.
            // 그때 거절당한 것은 지난 epoch 의 편지이지 지금의 이쪽이 아니다.
            if (asked.Epoch != _epoch && verdict is ShardVerdict.Stale or ShardVerdict.Behind)
            {
                return verdict;
            }
        }

        if (verdict == ShardVerdict.Stale)
        {
            Stop("상대가 이 샤드의 더 새 소유자를 이미 만났다. 같은 폴더를 다른 프로세스가 이어받았다");
            return ShardVerdict.Lost;
        }

        if (verdict == ShardVerdict.Behind)
        {
            Stop("상대가 확인해 준 기록이 이 저널에 없다. 옛 사본이거나 기록을 잃은 폴더다");
            return ShardVerdict.Lost;
        }

        return letter is null ? verdict : Accept(letter);
    }

    /// <summary>상대마다의 형편.</summary>
    public IReadOnlyList<ShardPeerView> Peers()
    {
        lock (_gate)
        {
            return [.. _peers.Select(p => new ShardPeerView(
                p.Key, p.Value.Epoch, p.Value.Sent.Number, p.Value.Acknowledged.Number, p.Value.Received.Number,
                p.Value.Outbox.Count, p.Value.Met))];
        }
    }

    /// <summary>그 상대에게서 받아 확정한 마지막 번호.</summary>
    public long ReceivedFrom(int peer)
    {
        lock (_gate)
        {
            return _peers.TryGetValue(peer, out Peer? from) ? from.Received.Number : 0;
        }
    }

    /// <summary>그 상대에게 보낼 것이 남았는가.</summary>
    public bool HasMailFor(int peer)
    {
        lock (_gate)
        {
            return _peers[peer].Outbox.Count > 0;
        }
    }

    private static void Push(Peer peer, WorldRecord record)
    {
        peer.Sent = peer.Sent.Next(record);
        peer.Outbox.Add((peer.Sent, record));
    }

    /// <summary>답을 받은 마지막 번호나 그 뒤의 번호까지의 내용 해시.</summary>
    private static ulong ChainAt(Peer peer, long number) => number == peer.Acknowledged.Number
        ? peer.Acknowledged.Chain : peer.Outbox.Find(o => o.Mark.Number == number).Mark.Chain;

    private void Stop(string reason) => Interlocked.CompareExchange(ref _fault, reason, null);
}

/// <summary>한 장의 이진 표현.</summary>
public static class ShardLetterCodec
{
    private const uint Magic = 0x4D57_504E;   // "NPWM"
    private const int FormatVersion = 1;

    /// <summary>쓴다. 판정은 답에만 뜻이 있다.</summary>
    public static byte[] Write(ShardVerdict verdict, ShardLetter? letter)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream, Encoding.UTF8);
        writer.Write(Magic);
        writer.Write(FormatVersion);
        writer.Write((byte)verdict);
        writer.Write(letter is not null);

        if (letter is not null)
        {
            writer.Write(letter.World);
            writer.Write7BitEncodedInt(letter.From);
            writer.Write7BitEncodedInt(letter.To);
            writer.Write7BitEncodedInt(letter.Epoch);
            writer.Write(letter.Stamp);
            writer.Write7BitEncodedInt64(letter.Sent);
            writer.Write7BitEncodedInt64(letter.Received);
            writer.Write(letter.Chain);
            writer.Write7BitEncodedInt(letter.Records.Length);

            foreach (WorldRecord record in letter.Records)
            {
                WorldRecordCodec.Write(writer, record);
            }
        }

        writer.Flush();
        return stream.ToArray();
    }

    /// <summary>읽는다. 깨졌으면 <see cref="InvalidDataException"/> 이다.</summary>
    public static (ShardVerdict Verdict, ShardLetter? Letter) Read(byte[] bytes)
    {
        using var reader = new BinaryReader(new MemoryStream(bytes), Encoding.UTF8);

        try
        {
            if (reader.ReadUInt32() != Magic || reader.ReadInt32() != FormatVersion)
            {
                throw new InvalidDataException("샤드 전문이 아니거나 형식 버전이 다르다.");
            }

            var verdict = (ShardVerdict)reader.ReadByte();

            if (!reader.ReadBoolean())
            {
                return (verdict, null);
            }

            string world = reader.ReadString();
            int from = reader.Read7BitEncodedInt(), to = reader.Read7BitEncodedInt(), epoch = reader.Read7BitEncodedInt();
            int stamp = reader.ReadInt32();
            long sent = reader.Read7BitEncodedInt64(), received = reader.Read7BitEncodedInt64();
            ulong chain = reader.ReadUInt64();
            var records = new WorldRecord[reader.ReadLength()];

            for (int i = 0; i < records.Length; i++)
            {
                records[i] = WorldRecordCodec.Read(reader);
            }

            return (verdict, new ShardLetter(world, from, to, epoch, stamp, sent, received, chain, [.. records]));
        }
        catch (Exception e) when (e is EndOfStreamException or FormatException or IndexOutOfRangeException)
        {
            throw new InvalidDataException("샤드 전문이 끊겼다.", e);
        }
    }
}
