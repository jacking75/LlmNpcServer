using System.Buffers;
using System.Buffers.Binary;
using System.IO.Pipelines;
using System.Threading.Channels;
using MemoryPack;
using Npc.Contracts;
using Npc.Wire;
using Npc.Wire.V2;

namespace Npc.Sdk.Sidecar;

/// <summary>한 틱에 보낼 이벤트 묶음. 배열은 풀에서 빌린 것이고 보낸 쪽이 돌려준다.</summary>
internal readonly record struct OutboundBatch(GameEvent[] Events, int Count, long Tick);

/// <summary>
/// NPC 서버 하나와의 연결. 핸드셰이크·송신·수신·하트비트를 소켓 쪽에서 맡는다.
///
/// <para>
/// 게임 스레드는 <see cref="TryEnqueue"/> 로 넣기만 하고 소켓을 만지지 않는다.
/// 시퀀스는 <b>보내는 순간</b> 붙인다 — 넣을 때 붙이면 연결이 끊겨 못 나간 만큼 번호가 비고,
/// NPC 서버가 그것을 유실로 센다.
/// </para>
/// </summary>
internal sealed class SidecarSession
{
    /// <summary>한 프레임에 싣는 이벤트 상한. 연동 규약이 정한 값이다.</summary>
    public const int MaxEventsPerFrame = 256;

    private readonly Stream _stream;
    private readonly SidecarOptions _options;
    private readonly SequenceCounter _sequence;
    private readonly Channel<OutboundBatch> _outbound;
    private readonly CancellationTokenSource _stop = new();
    private readonly WireEventV2[] _wireV2 = new WireEventV2[MaxEventsPerFrame];
    private readonly byte[] _frame = new byte[FrameCodec.HeaderSize + WireWriter.EventBatchSize(MaxEventsPerFrame)];

    private long _lastReceived = Environment.TickCount64;
    private long _lastTick;
    private int _closing = -1;

    public SidecarSession(Stream stream, SidecarOptions options, SequenceCounter sequence)
    {
        _stream = stream;
        _options = options;
        _sequence = sequence;
        _outbound = Channel.CreateBounded<OutboundBatch>(new BoundedChannelOptions(options.MaxQueuedTicks)
        {
            SingleReader = true,
            SingleWriter = true,
            FullMode = BoundedChannelFullMode.Wait,
        });
    }

    /// <summary>세션 번호. 붙을 때마다 하나씩 오른다. 핸드셰이크가 끝나 자리를 얻기 전에는 0 이다.</summary>
    public int Number { get; set; }

    public int ProtocolVersion { get; private set; }

    public LinkFeatures Features { get; private set; }

    public bool ContentHashWarning { get; private set; }

    public LinkRejectCode Reject { get; private set; }

    /// <summary>상대가 알린 종료 이유. 말없이 끊겼으면 null.</summary>
    public LinkByeCode? PeerBye { get; private set; }

    /// <summary>아직 살아 있는가. 게임 스레드가 틱마다 본다.</summary>
    public bool IsOpen => !_stop.IsCancellationRequested;

    private bool ExtSlots => ProtocolVersion >= 2 && Features.HasFlag(LinkFeatures.ExtSlots);

    /// <summary>
    /// <c>Hello</c> 를 보내고 <c>HelloAck</c> 를 판정한다. <b>첫 말은 게임서버가 한다.</b>
    /// </summary>
    public async Task<bool> HandshakeAsync(Tick startTick, uint epoch, CancellationToken ct)
    {
        WorldBundle bundle = _options.Bundle;
        WireNonce nonce = _options.Secret.Length > 0 ? LinkAuth.NewNonce() : WireNonce.Zero;
        byte[] payload;
        byte version;

        if (_options.MaxProtocolVersion >= 2)
        {
            var hello = new WireHelloV2
            {
                ProtocolVersion = _options.MaxProtocolVersion,

                // 인증을 켰으면 인증이 없는 v1 로 내려가지 않는다.
                MinProtocolVersion = _options.Secret.Length > 0 ? 2 : FrameCodec.MinVersion,
                ContractMajor = ContractVersion.Major,
                ContractMinor = ContractVersion.Minor,
                Features = (ulong)_options.Features,
                TickRate = bundle.TickRate,
                TimeScale = _options.TimeScale,
                NpcCount = bundle.Npcs.Length,
                StartTick = startTick.Value,
                StartGameMinuteOfDay = (ushort)_options.MinuteOfDayAt(startTick),
                ShardId = bundle.Shard,
                ZoneMask = bundle.ZoneMask,
                SessionEpoch = epoch,
                MasterDataStructural = bundle.Structural,
                MasterDataContent = bundle.Content,
                Roster = bundle.RosterHash,
                Nonce = nonce,
            };

            if (_options.Secret.Length > 0)
            {
                hello.Auth = LinkAuth.ComputeHello(_options.Secret, in hello);
            }

            payload = MemoryPackSerializer.Serialize(hello);
            version = 2;
        }
        else
        {
            payload = MemoryPackSerializer.Serialize(new WireHello
            {
                ProtocolVersion = FrameCodec.MinVersion,
                TickRate = bundle.TickRate,
                TimeScale = _options.TimeScale,
                NpcCount = bundle.Npcs.Length,
                StartTick = startTick.Value,
                MasterData = bundle.Content,
                Roster = bundle.RosterHash,
            });
            version = 1;
        }

        await WriteFrameAsync(LinkMessageKind.Hello, version, payload, ct).ConfigureAwait(false);

        (LinkMessageKind kind, byte[] body, byte ackVersion) = await ReadFrameAsync(ct).ConfigureAwait(false);

        if (kind != LinkMessageKind.HelloAck)
        {
            Reject = LinkRejectCode.ProtocolVersion;

            return false;
        }

        bool accepted = ackVersion >= 2 ? ReadAckV2(body, in nonce) : ReadAckV1(body);

        if (!accepted)
        {
            await SendByeAsync(LinkByeCode.HandshakeRejected).ConfigureAwait(false);
        }

        Volatile.Write(ref _lastReceived, Environment.TickCount64);

        return accepted;
    }

    /// <summary>한 틱의 이벤트를 넣는다. 상대가 밀려 자리가 없으면 false 이고, 부르는 쪽이 세션을 닫는다.</summary>
    public bool TryEnqueue(in OutboundBatch batch) => _outbound.Writer.TryWrite(batch);

    /// <summary>
    /// 세션이 끝날 때까지 송신과 수신을 돌린다. 받은 명령은 <paramref name="onCommand"/> 로 준다.
    /// </summary>
    public async Task RunAsync(Action<NpcCommand> onCommand, CancellationToken ct)
    {
        using CancellationTokenSource linked = CancellationTokenSource.CreateLinkedTokenSource(ct, _stop.Token);

        Task receive = ReceiveLoopAsync(onCommand, linked.Token);
        Task send = SendLoopAsync(linked.Token);

        await Task.WhenAny(receive, send).ConfigureAwait(false);

        // 먼저 닫힘을 알려야 게임 스레드가 더 넣지 않는다.
        await _stop.CancelAsync().ConfigureAwait(false);
        await Quiet(send).ConfigureAwait(false);

        if (PeerBye is null)
        {
            int code = Volatile.Read(ref _closing);

            await SendByeAsync(code >= 0 ? (LinkByeCode)code
                : ct.IsCancellationRequested ? LinkByeCode.Shutdown : LinkByeCode.Timeout).ConfigureAwait(false);
        }

        await _stream.DisposeAsync().ConfigureAwait(false);
        await Quiet(receive).ConfigureAwait(false);

        while (_outbound.Reader.TryRead(out OutboundBatch left))
        {
            ArrayPool<GameEvent>.Shared.Return(left.Events);
        }
    }

    /// <summary>이유를 알리고 닫는다. 실제 정리는 <see cref="RunAsync"/> 가 한다.</summary>
    public void Close(LinkByeCode code)
    {
        Interlocked.CompareExchange(ref _closing, (int)code, -1);

        _stop.Cancel();
    }

    public async Task SendByeAsync(LinkByeCode code)
    {
        try
        {
            using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(1));

            await WriteFrameAsync(
                LinkMessageKind.Bye, 1, MemoryPackSerializer.Serialize(new WireBye { Code = (byte)code }), limit.Token)
                .ConfigureAwait(false);
        }
        catch (Exception e) when (IsLinkFailure(e))
        {
            // 상대가 먼저 끊었다. 알리는 것은 최선 노력이다.
        }
    }

    /// <summary>연결이 끊기거나 상대가 깨진 바이트를 보냈을 때 나오는 예외인가.</summary>
    public static bool IsLinkFailure(Exception e) => e is IOException or InvalidDataException or ObjectDisposedException
        or OperationCanceledException or System.Net.Sockets.SocketException or InvalidOperationException
        or MemoryPackSerializationException or System.Security.Authentication.AuthenticationException;

    private bool ReadAckV2(byte[] body, in WireNonce nonce)
    {
        WireHelloAckV2 ack = MemoryPackSerializer.Deserialize<WireHelloAckV2>(body);

        if (ack.Accepted != 1)
        {
            Reject = (LinkRejectCode)ack.RejectCode;

            return false;
        }

        if (_options.Secret.Length > 0)
        {
            WireHash expected = LinkAuth.ComputeAck(_options.Secret, in ack, in nonce);

            if (!LinkAuth.Verify(in expected, in ack.Auth))
            {
                Reject = LinkRejectCode.AuthFailed;

                return false;
            }
        }

        ProtocolVersion = ack.ProtocolVersion;
        Features = (LinkFeatures)ack.Features;
        ContentHashWarning = ack.ContentHashWarning == 1;

        return true;
    }

    private bool ReadAckV1(byte[] body)
    {
        WireHelloAck ack = MemoryPackSerializer.Deserialize<WireHelloAck>(body);

        if (ack.Accepted != 1)
        {
            Reject = (LinkRejectCode)ack.RejectCode;

            return false;
        }

        // v1 답에는 인증 태그가 없다. 받아 주면 "v1 인 척" 하는 상대가 인증을 건너뛴다.
        if (_options.Secret.Length > 0)
        {
            Reject = LinkRejectCode.AuthFailed;

            return false;
        }

        ProtocolVersion = 1;

        return true;
    }

    private async Task SendLoopAsync(CancellationToken ct)
    {
        ChannelReader<OutboundBatch> reader = _outbound.Reader;
        long nextBeat = Environment.TickCount64;

        try
        {
            while (!ct.IsCancellationRequested)
            {
                while (reader.TryRead(out OutboundBatch batch))
                {
                    try
                    {
                        await SendBatchAsync(batch, ct).ConfigureAwait(false);
                    }
                    finally
                    {
                        ArrayPool<GameEvent>.Shared.Return(batch.Events);
                    }
                }

                long now = Environment.TickCount64;

                if (now - Volatile.Read(ref _lastReceived) > (long)_options.HeartbeatTimeout.TotalMilliseconds)
                {
                    return;   // 상대가 조용하다. 끊고 다시 붙기를 기다린다
                }

                if (now >= nextBeat)
                {
                    await WriteFrameAsync(
                        LinkMessageKind.Heartbeat, 1,
                        MemoryPackSerializer.Serialize(new WireHeartbeat { Tick = _lastTick, Sequence = _sequence.Last }),
                        ct).ConfigureAwait(false);
                    nextBeat = now + (long)_options.HeartbeatInterval.TotalMilliseconds;
                }

                // 게임이 멈춰 있어도 하트비트는 나가야 하므로 기다림에 끝을 둔다.
                using var wait = CancellationTokenSource.CreateLinkedTokenSource(ct);

                wait.CancelAfter((int)Math.Max(1, nextBeat - now));

                try
                {
                    await reader.WaitToReadAsync(wait.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                {
                    // 하트비트 차례다.
                }
            }
        }
        catch (Exception e) when (IsLinkFailure(e))
        {
            // 소켓이 죽었거나 닫으라는 지시다.
        }
    }

    private async Task SendBatchAsync(OutboundBatch batch, CancellationToken ct)
    {
        _lastTick = batch.Tick;

        for (int start = 0; start < batch.Count; start += MaxEventsPerFrame)
        {
            int count = Math.Min(MaxEventsPerFrame, batch.Count - start);
            int length = ExtSlots ? EncodeV2(batch.Events.AsSpan(start, count)) : EncodeV1(batch.Events.AsSpan(start, count));

            await _stream.WriteAsync(_frame.AsMemory(0, length), ct).ConfigureAwait(false);

            _sequence.CountFrame();
        }

        await _stream.FlushAsync(ct).ConfigureAwait(false);
    }

    private int EncodeV2(ReadOnlySpan<GameEvent> events)
    {
        for (int i = 0; i < events.Length; i++)
        {
            _wireV2[i] = WireEventV2.From(in events[i]);
            _wireV2[i].Sequence = _sequence.Next();
        }

        int payload = WireWriter.WriteEvents(_frame.AsSpan(FrameCodec.HeaderSize), _wireV2.AsSpan(0, events.Length));

        return Header(LinkMessageKind.EventBatch, 2, payload);
    }

    private int EncodeV1(ReadOnlySpan<GameEvent> events)
    {
        var wire = new WireEvent[events.Length];

        for (int i = 0; i < events.Length; i++)
        {
            wire[i] = WireEvent.From(in events[i]);
            wire[i].Sequence = _sequence.Next();
        }

        byte[] payload = MemoryPackSerializer.Serialize(wire);

        payload.CopyTo(_frame, FrameCodec.HeaderSize);

        return Header(LinkMessageKind.EventBatch, 1, payload.Length);
    }

    private int Header(LinkMessageKind kind, byte version, int payload)
    {
        BinaryPrimitives.WriteUInt32LittleEndian(_frame, (uint)payload);
        _frame[4] = (byte)kind;
        _frame[5] = version;
        _frame[6] = 0;
        _frame[7] = 0;

        return FrameCodec.HeaderSize + payload;
    }

    private async Task ReceiveLoopAsync(Action<NpcCommand> onCommand, CancellationToken ct)
    {
        PipeReader reader = PipeReader.Create(_stream, new StreamPipeReaderOptions(leaveOpen: true));

        try
        {
            while (!ct.IsCancellationRequested && PeerBye is null)
            {
                ReadResult result = await reader.ReadAsync(ct).ConfigureAwait(false);
                ReadOnlySequence<byte> buffer = result.Buffer;

                while (FrameCodec.TryReadFrame(
                    ref buffer, out LinkMessageKind kind, out ReadOnlySequence<byte> payload, out byte version))
                {
                    Volatile.Write(ref _lastReceived, Environment.TickCount64);
                    Deliver(kind, payload, version, onCommand);
                }

                reader.AdvanceTo(buffer.Start, buffer.End);

                if (result.IsCompleted)
                {
                    return;
                }
            }
        }
        catch (InvalidDataException)
        {
            Interlocked.CompareExchange(ref _closing, (int)LinkByeCode.ProtocolViolation, -1);
        }
        catch (Exception e) when (IsLinkFailure(e))
        {
            // 소켓이 죽었거나 닫으라는 지시다.
        }
        finally
        {
            await reader.CompleteAsync().ConfigureAwait(false);
        }
    }

    /// <summary>프레임 하나. 배치 모양은 협상 결과가 아니라 <b>프레임이 말하는 버전</b>으로 고른다.</summary>
    private void Deliver(
        LinkMessageKind kind, in ReadOnlySequence<byte> payload, byte version, Action<NpcCommand> onCommand)
    {
        switch (kind)
        {
            case LinkMessageKind.CommandBatch when version >= 2:
                byte[] bytes = payload.ToArray();

                if (!WireWriter.TryReadCount(bytes, out int declared) || declared <= 0)
                {
                    return;
                }

                // 개수를 믿고 배열을 잡기 전에 실제로 그만큼 왔는지 본다.
                if (bytes.Length < (long)WireWriter.CountPrefixSize + ((long)declared * WireWriter.CommandSize))
                {
                    throw new InvalidDataException($"명령 {declared}건이라는데 {bytes.Length}바이트뿐이다.");
                }

                for (int i = 0; i < declared; i++)
                {
                    onCommand(WireWriter.ReadCommand(
                        bytes.AsSpan(WireWriter.CountPrefixSize + (i * WireWriter.CommandSize))).To());
                }

                return;

            case LinkMessageKind.CommandBatch:
                foreach (WireCommand command in MemoryPackSerializer.Deserialize<WireCommand[]>(payload) ?? [])
                {
                    onCommand(command.To());
                }

                return;

            case LinkMessageKind.Bye:
                WireBye bye = MemoryPackSerializer.Deserialize<WireBye>(payload);

                PeerBye = (LinkByeCode)bye.Code;

                return;

            default:
                return;   // 하트비트는 온 것만으로 뜻이 있다. 모르는 종류는 버린다
        }
    }

    private async Task WriteFrameAsync(LinkMessageKind kind, byte version, byte[] payload, CancellationToken ct)
    {
        var writer = new ArrayBufferWriter<byte>(FrameCodec.HeaderSize + payload.Length);

        FrameCodec.WriteHeader(writer, kind, payload.Length, version);
        writer.Write(payload);

        await _stream.WriteAsync(writer.WrittenMemory, ct).ConfigureAwait(false);
        await _stream.FlushAsync(ct).ConfigureAwait(false);
    }

    private async Task<(LinkMessageKind Kind, byte[] Payload, byte Version)> ReadFrameAsync(CancellationToken ct)
    {
        var header = new byte[FrameCodec.HeaderSize];

        await _stream.ReadExactlyAsync(header, ct).ConfigureAwait(false);

        // 버전과 길이 상한은 코덱이 본다. 어기면 InvalidDataException 이다.
        var probe = new ReadOnlySequence<byte>(header);

        FrameCodec.TryReadFrame(ref probe, out _, out _, out byte version);

        var payload = new byte[BinaryPrimitives.ReadUInt32LittleEndian(header)];

        await _stream.ReadExactlyAsync(payload, ct).ConfigureAwait(false);

        return ((LinkMessageKind)header[4], payload, version);
    }

    private static async Task Quiet(Task task)
    {
        try
        {
            await task.ConfigureAwait(false);
        }
        catch (Exception e) when (IsLinkFailure(e))
        {
            // 끝나는 과정의 예외다. 상태는 이미 닫힘으로 바뀌었다.
        }
    }
}

/// <summary>
/// 이벤트 시퀀스. <b>프로세스가 사는 동안 되감기지 않고, 다시 떠도 뒤로 가지 않는다.</b>
/// NPC 서버는 이미 본 번호 이하를 전부 중복으로 버린다 — 게임서버만 다시 떠서 0 부터 세면
/// NPC 가 영원히 멈춘다. 그래서 시작값을 시각에서 만든다.
/// </summary>
internal sealed class SequenceCounter(long start)
{
    private readonly long _start = start;
    private long _last = start;
    private long _frames;

    /// <summary>마지막으로 쓴 번호.</summary>
    public long Last => Interlocked.Read(ref _last);

    /// <summary>지금까지 붙인 수. 곧 보낸 이벤트 수다.</summary>
    public long Issued => Last - _start;

    /// <summary>보낸 이벤트 프레임 수.</summary>
    public long Frames => Interlocked.Read(ref _frames);

    /// <summary>프레임 하나를 보냈다.</summary>
    public void CountFrame() => Interlocked.Increment(ref _frames);

    /// <summary>다음 번호. 살아 있는 세션 하나의 송신 루프만 부른다.</summary>
    public long Next() => Interlocked.Increment(ref _last);

    /// <summary>초당 백만 건 아래로 보내는 한 다음 기동의 시작값이 이번 끝값보다 크다.</summary>
    public static long StartFor(DateTimeOffset now) => now.ToUnixTimeSeconds() * 1_000_000;
}
