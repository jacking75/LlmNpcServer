using System.Buffers;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using System.Threading.Channels;
using Npc.Contracts;
using Npc.Wire;

namespace Npc.Sdk.Sidecar;

/// <summary>
/// 게임서버가 여는 NPC 연결. 따로 떠 있는 <c>npc-server</c>(<c>--link tcp</c>)가 여기에 붙는다.
///
/// <code>
/// await using NpcSidecar npc = NpcSidecar.Listen(new SidecarOptions { Bundle = WorldBundle.Load("bundle.json") });
///
/// // 게임 루프, 0.1초마다
/// while (npc.TryReadCommands(buffer, out int count)) { /* 게임이 판정하고 답을 만든다 */ }
/// npc.Submit(CommandReply.Succeeded(in command, position));   // 사건 먼저
/// npc.PublishTick(tick);                                       // 틱은 마지막
/// </code>
///
/// <para>
/// 핸드셰이크·버전 협상·인증·시퀀스·상관 번호·프레임 나누기·하트비트·재접속은 여기서 한다.
/// 다시 붙으면 NPC 와 존의 지금 상태를 알아서 다시 보낸다.
/// </para>
///
/// <para>
/// <b>모든 메서드와 이벤트는 게임 스레드 하나에서만 쓴다.</b> 소켓을 기다리지 않으므로 틱이 밀리지 않는다.
/// 어느 스레드에서나 읽어도 되는 것은 <see cref="Stats"/> 와 <see cref="Port"/> 뿐이다.
/// </para>
/// </summary>
public sealed class NpcSidecar : IAsyncDisposable
{
    /// <summary>한꺼번에 받아 주는 핸드셰이크 수. 붙기만 하고 말이 없는 접속이 자리를 다 차지하지 못하게 한다.</summary>
    private const int MaxHandshakes = 8;

    /// <summary>한 번에 메워 주는 빈 틱의 상한.</summary>
    private const int MaxTickFill = 600;

    /// <summary>근접 판정 주기(틱). 재동기화를 이 경계에 맞추면 다시 알린 근접과 다음 판정이 겹치지 않는다.</summary>
    private const int ResyncAlignment = ProximityTracker.PeriodTicks;

    private readonly SidecarOptions _options;
    private readonly TcpListener _listener;
    private readonly CancellationTokenSource _stop = new();
    private readonly SequenceCounter _sequence;
    private readonly uint _epoch;
    private readonly Channel<Inbound> _inbound;
    private readonly ConcurrentDictionary<Task, byte> _connections = new();
    private readonly ConcurrentQueue<string> _warnings = new();
    private readonly Lock _gate = new();
    private readonly Task _accepting;

    // 게임 스레드 전용
    private readonly WorldMirror _mirror;
    private readonly CorrelationMap _correlations;
    private readonly List<GameEvent> _staged = [];
    private readonly List<GameEvent> _scratch = [];
    private SidecarSession? _active;
    private byte _timeOfDay;
    private LinkState _announced = LinkState.Connecting;

    // 소켓 쪽과 나눠 보는 것
    private SidecarSession? _slot;
    private SidecarSession? _ready;
    private SidecarSession? _latest;
    private int _numbers;
    private int _handshaking;
    private long _publishedTick;
    private int _lastReject;
    private int _lastBye = -1;
    private long _eventsOffline;
    private long _commandsReceived;
    private long _commandsDropped;
    private long _commandsStale;
    private int _commandsPending;
    private long _repliesDiscarded;
    private long _warningCount;
    private long _rejected;
    private long _failed;
    private int _disposed;

    private NpcSidecar(SidecarOptions options)
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;

        _options = options;
        _mirror = new WorldMirror(options.Bundle);
        _correlations = new CorrelationMap(Math.Max(options.CommandCapacity, options.Bundle.Npcs.Length * 4));
        _sequence = new SequenceCounter(SequenceCounter.StartFor(now));
        _epoch = (uint)now.ToUnixTimeSeconds();
        _publishedTick = options.StartTick.Value;
        _timeOfDay = options.Bundle.TimeOfDayAt(options.MinuteOfDayAt(options.StartTick));
        _inbound = Channel.CreateBounded<Inbound>(new BoundedChannelOptions(options.CommandCapacity)
        {
            SingleReader = true,
            FullMode = BoundedChannelFullMode.Wait,
        });
        _listener = new TcpListener(options.Address, options.Port);
        _listener.Start();
        Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        _accepting = Task.Run(AcceptLoopAsync);
    }

    /// <summary>듣기 시작한다. NPC 서버가 아직 없어도 곧바로 돌아오고, 붙으면 그때부터 명령이 온다.</summary>
    /// <exception cref="ArgumentException">설정이 틀렸다. 이유와 고치는 법이 메시지에 있다.</exception>
    /// <exception cref="SocketException">포트를 못 열었다.</exception>
    public static NpcSidecar Listen(SidecarOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        options.Validate();

        return new NpcSidecar(options);
    }

    /// <summary>실제로 듣는 포트.</summary>
    public int Port { get; }

    /// <summary>연동 번들. 이름과 번호를 여기서 찾는다.</summary>
    public WorldBundle Bundle => _options.Bundle;

    /// <summary>마지막으로 알린 틱.</summary>
    public Tick Now => new(Volatile.Read(ref _publishedTick));

    /// <summary>NPC 서버가 붙어 있는가.</summary>
    public bool IsConnected => _active is { IsOpen: true };

    /// <summary>
    /// 접속 상태가 바뀌었다. <see cref="PublishTick"/> 안에서 부른다.
    /// <b>새로 붙으면 지난 세션의 명령은 그만둔다</b> — NPC 서버는 이미 그 행동을 포기했다.
    /// </summary>
    public event Action<SidecarStats>? LinkChanged;

    /// <summary>
    /// 연동 규약을 어겼거나 상대가 거절했다. 고치는 법이 같이 온다. <see cref="PublishTick"/> 안에서 부른다.
    /// </summary>
    public event Action<string>? Warning;

    /// <summary>현재 상태와 누계.</summary>
    public SidecarStats Stats
    {
        get
        {
            SidecarSession? session = Volatile.Read(ref _latest);
            int bye = Volatile.Read(ref _lastBye);

            return new SidecarStats(
                State, Volatile.Read(ref _numbers),
                session?.ProtocolVersion ?? 0, session?.Features ?? LinkFeatures.None,
                session?.ContentHashWarning ?? false,
                _sequence.Issued, _sequence.Frames, Interlocked.Read(ref _eventsOffline),
                Interlocked.Read(ref _commandsReceived), Interlocked.Read(ref _commandsDropped),
                Interlocked.Read(ref _commandsStale), Volatile.Read(ref _commandsPending),
                Interlocked.Read(ref _repliesDiscarded), Interlocked.Read(ref _warningCount),
                Interlocked.Read(ref _rejected), Interlocked.Read(ref _failed),
                (LinkRejectCode)Volatile.Read(ref _lastReject), bye < 0 ? null : (LinkByeCode)bye);
        }
    }

    private LinkState State =>
        Volatile.Read(ref _disposed) != 0 ? LinkState.Disconnected
        : Volatile.Read(ref _slot) is { IsOpen: true } ? LinkState.Connected
        : Volatile.Read(ref _lastReject) != 0 ? LinkState.Faulted
        : LinkState.Connecting;

    /// <summary>그 NPC 가 지금 세계에 있는가. 게임이 낸 이벤트로 안다.</summary>
    public bool IsSpawned(NpcId npc) => _mirror.TryGet(npc, out WorldMirror.Actor actor) && actor.Alive;

    /// <summary>게임이 마지막으로 알린 NPC 의 위치.</summary>
    public WorldPos PositionOf(NpcId npc) => _mirror.TryGet(npc, out WorldMirror.Actor actor) ? actor.Position : default;

    /// <summary>세계에 있는 NPC 와 위치.</summary>
    internal IReadOnlyList<WorldMirror.Actor> Actors => _mirror.Actors;

    /// <summary>마지막으로 재동기화한 틱. 켜져 있던 근접을 이 틱에 다시 알렸다.</summary>
    internal Tick ResyncedAt { get; private set; } = new(-ProximityTracker.PeriodTicks);

    /// <summary>
    /// 사건 하나를 넣는다. 다음 <see cref="PublishTick"/> 이 한꺼번에 보낸다.
    ///
    /// <para>
    /// 시퀀스는 비워 둔다. 틱을 비우면 다음에 알리는 틱이 들어간다. 명령에 대한 답이면
    /// <see cref="CommandReply"/> 로 만들거나 명령의 상관 번호를 그대로 옮긴다.
    /// </para>
    ///
    /// <para>연결이 없을 때 넣어도 된다. 위치·존 상태는 기억했다가 붙을 때 맞춘다.</para>
    /// </summary>
    public void Submit(in GameEvent ev)
    {
        if (ev.Kind == GameEventKind.TickSync)
        {
            throw new ArgumentException("TickSync 는 직접 넣지 않는다. PublishTick 을 부른다.", nameof(ev));
        }

        // 완료 이벤트의 위치는 NPC 서버가 읽지 않는다. 장소가 아닌 곳으로 걸어간 결과를 따로 알린다.
        if (ev.Kind == GameEventKind.NpcActionCompleted && ev.Pos != default && ev.Pos != PositionOf(ev.Npc))
        {
            Submit(new GameEvent
            {
                Kind = GameEventKind.NpcTransform,
                Sequence = 0,
                OccurredAt = ev.OccurredAt,
                Npc = ev.Npc,
                Pos = ev.Pos,
                Heading = ev.Heading,
                Instance = ev.Instance,
            });
        }

        GameEvent staged = ev;
        bool deliver = true;

        if (ev.Correlation.Value != 0)
        {
            ReplyRoute route = _correlations.Resolve(
                in ev, _active?.Number ?? 0, out CorrelationId wire, out NpcCommandKind? mismatch);

            _commandsPending = _correlations.Count;

            if (mismatch is { } command)
            {
                Warn($"{command} 명령에 {ev.Kind} 로 답했다. CommandReply.Succeeded 가 맞는 종류를 고른다.");
            }

            staged = ev with { Correlation = wire };

            if (route == ReplyRoute.None)
            {
                Interlocked.Increment(ref _repliesDiscarded);
                deliver = TryDetach(ref staged);
            }
        }

        if (_mirror.Apply(in ev, _publishedTick) is { } problem)
        {
            Warn(problem);
        }

        if (!deliver)
        {
            return;
        }

        if (_active is null)
        {
            Interlocked.Increment(ref _eventsOffline);

            return;
        }

        _staged.Add(staged);
    }

    /// <summary>사건 여럿을 순서대로 넣는다.</summary>
    public void SubmitEvents(ReadOnlySpan<GameEvent> events)
    {
        foreach (ref readonly GameEvent ev in events)
        {
            Submit(in ev);
        }
    }

    /// <summary>
    /// 틱 하나를 알린다. <b>0.1초마다 한 번, 그 틱의 사건을 전부 넣은 뒤에 부른다.</b>
    /// NPC 서버의 시계는 이것으로만 움직인다. 소켓을 기다리지 않는다.
    /// </summary>
    /// <param name="tick">게임 틱. 앞서 알린 것보다 커야 한다.</param>
    /// <exception cref="ArgumentOutOfRangeException">틱이 되감겼다. NPC 서버의 시계는 뒤로 가지 않는다.</exception>
    public void PublishTick(Tick tick)
    {
        long previous = _publishedTick;

        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(tick.Value, previous);
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);

        if (_active is { IsOpen: false })
        {
            EndActive();
        }

        byte timeOfDay = Bundle.TimeOfDayAt(_options.MinuteOfDayAt(tick));

        if (_active is not null)
        {
            if (tick.Value - previous > MaxTickFill)
            {
                Warn($"틱이 {previous} 에서 {tick.Value} 로 건너뛰었다. 0.1초마다 하나씩 알린다.");
            }

            // 게임이 틱을 거르면 빈 자리를 메운다. TickSync 는 매 틱 나가는 것이 규약이다.
            for (long missing = Math.Max(previous + 1, tick.Value - MaxTickFill); missing < tick.Value; missing++)
            {
                _scratch.Add(TickSync(missing));
            }

            foreach (GameEvent ev in _staged)
            {
                _scratch.Add(ev.OccurredAt.Value > 0 && ev.OccurredAt.Value <= tick.Value ? ev : ev with { OccurredAt = tick });
            }

            if (timeOfDay != _timeOfDay)
            {
                _scratch.Add(new GameEvent
                {
                    Kind = GameEventKind.GameTimeChanged,
                    Sequence = 0,
                    OccurredAt = tick,
                    Code = timeOfDay,
                });
            }

            _scratch.Add(TickSync(tick.Value));
            Send(tick);
        }

        _staged.Clear();
        _timeOfDay = timeOfDay;
        Volatile.Write(ref _publishedTick, tick.Value);

        if (_active is null && tick.Value % ResyncAlignment == 0
            && Interlocked.Exchange(ref _ready, null) is { IsOpen: true } ready)
        {
            Activate(ready, tick);
        }

        Announce();
    }

    /// <summary>
    /// 받은 명령을 꺼낸다. 더 없으면 false 다. <b>명령마다 결과를 돌려준다</b> —
    /// 답이 없으면 NPC 서버가 시간 초과로 실패 처리하고 다음 행동으로 넘어간다.
    /// </summary>
    /// <param name="buffer">담을 곳.</param>
    /// <param name="count">담은 수.</param>
    public bool TryReadCommands(Span<NpcCommand> buffer, out int count)
    {
        int active = _active?.Number ?? 0;

        count = 0;

        while (count < buffer.Length && _inbound.Reader.TryPeek(out Inbound next))
        {
            if (next.Session > active)
            {
                break;   // 새 세션의 명령이다. 재동기화를 보낸 뒤에 준다
            }

            _inbound.Reader.TryRead(out _);

            if (next.Session < active)
            {
                Interlocked.Increment(ref _commandsStale);   // 뒤늦은 명령은 NPC 를 과거로 되돌린다
                continue;
            }

            NpcCommand command = next.Command;

            buffer[count++] = command with { Correlation = _correlations.Track(in command, active) };
        }

        _commandsPending = _correlations.Count;

        return count > 0;
    }

    /// <summary>끝낸다고 알리고 닫는다.</summary>
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        await _stop.CancelAsync().ConfigureAwait(false);
        _listener.Stop();
        await _accepting.ConfigureAwait(false);
        await Task.WhenAll(_connections.Keys).ConfigureAwait(false);
        _stop.Dispose();
    }

    // ---------------------------------------------------------------- 게임 스레드

    private void Activate(SidecarSession session, Tick tick)
    {
        _active = session;
        ResyncedAt = tick;

        // 1. 살아 있는 NPC 와 존 — 규약이 정한 순서다.
        _mirror.Resync(_scratch, tick);
        Send(tick);

        // 2. 켜져 있던 상태. 한 프레임에 몰면 받는 쪽이 "모아 두었다 쏟는다" 로 읽으므로 나눈다.
        var open = new List<GameEvent>();

        _mirror.ResyncOpen(open, tick);

        foreach (GameEvent[] part in open.Chunk(Math.Max(31, (open.Count / 16) + 1)))
        {
            _scratch.AddRange(part);
            Send(tick);
        }

        _scratch.Add(TickSync(tick.Value));
        Send(tick);
    }

    private void Send(Tick tick)
    {
        if (_active is { } session && _scratch.Count > 0)
        {
            GameEvent[] rented = ArrayPool<GameEvent>.Shared.Rent(_scratch.Count);

            _scratch.CopyTo(rented);

            if (!session.TryEnqueue(new OutboundBatch(rented, _scratch.Count, tick.Value)))
            {
                ArrayPool<GameEvent>.Shared.Return(rented);

                if (session.IsOpen)
                {
                    // 사건은 하나도 빠뜨리지 않거나, 못 하면 처음부터 다시 맞춘다. 조용히 버리지 않는다.
                    Warn($"NPC 서버가 {_options.MaxQueuedTicks}틱 넘게 못 따라온다. 연결을 끊고 다시 맞춘다.");
                    session.Close(LinkByeCode.Timeout);
                }

                EndActive();
            }
        }

        _scratch.Clear();
    }

    private void EndActive()
    {
        if (_active is { } session)
        {
            _active = null;
            _mirror.EndSession(session.PeerBye == LinkByeCode.Shutdown, _publishedTick);
        }
    }

    private void Announce()
    {
        LinkState state = IsConnected ? LinkState.Connected
            : State is LinkState.Faulted ? LinkState.Faulted : LinkState.Connecting;

        if (state != _announced)
        {
            _announced = state;
            LinkChanged?.Invoke(Stats);
        }

        while (_warnings.TryDequeue(out string? text))
        {
            Warning?.Invoke(text);
        }
    }

    /// <summary>받을 명령이 사라진 답에서 <b>세계의 사실만</b> 남긴다. 남길 것이 없으면 false.</summary>
    private static bool TryDetach(ref GameEvent ev)
    {
        switch (ev.Kind)
        {
            case GameEventKind.NpcArrived when ev.Pos != default:
                ev = ev with { Kind = GameEventKind.NpcTransform, Poi = default };

                return true;

            case GameEventKind.NpcTransform:
            case GameEventKind.NpcSpawned:
            case GameEventKind.NpcDespawned:
                return true;

            default:
                return false;   // 완료·실패·소지품은 그 명령을 낸 쪽만 뜻을 안다
        }
    }

    private static GameEvent TickSync(long tick) => new()
    {
        Kind = GameEventKind.TickSync,
        Sequence = 0,
        OccurredAt = new Tick(tick),
    };

    // ---------------------------------------------------------------- 소켓 쪽

    private async Task AcceptLoopAsync()
    {
        while (!_stop.IsCancellationRequested)
        {
            TcpClient client;

            try
            {
                client = await _listener.AcceptTcpClientAsync(_stop.Token).ConfigureAwait(false);
            }
            catch (Exception e) when (SidecarSession.IsLinkFailure(e))
            {
                if (_stop.IsCancellationRequested)
                {
                    return;
                }

                continue;   // 받는 도중에 상대가 끊었다. 듣기는 계속한다
            }

            Task serving = Task.Run(() => ServeAsync(client));

            _connections.TryAdd(serving, 0);
            _ = serving.ContinueWith(
                t => _connections.TryRemove(t, out _), CancellationToken.None,
                TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        }
    }

    private async Task ServeAsync(TcpClient client)
    {
        using TcpClient owned = client;
        SidecarSession? session = null;

        owned.NoDelay = true;   // 0.1초 배치를 운영체제가 모아 두면 그만큼 늦는다

        try
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);

            limit.CancelAfter(_options.HandshakeTimeout);

            bool room = Interlocked.Increment(ref _handshaking) <= MaxHandshakes;

            try
            {
                Stream stream = await OpenStreamAsync(owned, limit.Token).ConfigureAwait(false);

                session = new SidecarSession(stream, _options, _sequence);

                if (!room || !await WaitForSlotAsync().ConfigureAwait(false))
                {
                    await TurnAwayAsync(session, stream).ConfigureAwait(false);

                    return;
                }

                limit.CancelAfter(_options.HandshakeTimeout);   // 자리를 기다린 시간은 세지 않는다

                if (!await session.HandshakeAsync(Now, _epoch, limit.Token).ConfigureAwait(false))
                {
                    Interlocked.Increment(ref _failed);
                    Volatile.Write(ref _lastReject, (int)session.Reject);
                    Warn($"NPC 서버가 붙지 못했다 — {Advice(session.Reject)}");
                    await stream.DisposeAsync().ConfigureAwait(false);

                    return;
                }

                lock (_gate)
                {
                    if (_slot is null)
                    {
                        session.Number = ++_numbers;
                        _slot = session;
                        _latest = session;
                    }
                }

                if (session.Number == 0)
                {
                    await TurnAwayAsync(session, stream).ConfigureAwait(false);

                    return;
                }
            }
            finally
            {
                Interlocked.Decrement(ref _handshaking);
            }

            Volatile.Write(ref _lastReject, 0);
            Volatile.Write(ref _ready, session);

            if (session.ContentHashWarning)
            {
                Warn("NPC 서버가 다른 내용의 세계를 읽고 있다. 번호는 같아서 붙었다. 번들을 다시 뽑아 맞춘다.");
            }

            await session.RunAsync(command => Receive(session.Number, command), _stop.Token).ConfigureAwait(false);

            Volatile.Write(ref _lastBye, session.PeerBye is { } bye ? (int)bye : -1);
        }
        catch (Exception e) when (SidecarSession.IsLinkFailure(e))
        {
            if (session is not { Number: > 0 } && !_stop.IsCancellationRequested)
            {
                Interlocked.Increment(ref _failed);
                Warn($"접속이 핸드셰이크 전에 끊겼다: {e.Message}");
            }
        }
        finally
        {
            if (session is { Number: > 0 })
            {
                lock (_gate)
                {
                    _slot = null;
                }
            }
        }
    }

    /// <summary>
    /// 자리가 빌 때까지 잠깐 기다린다. 상대가 말없이 사라졌다가 다시 붙으면 옛 접속이 아직 살아 있는 것으로 보인다.
    /// 그때 곧바로 돌려보내면 <b>하나뿐인 NPC 서버가 스스로 종료한다</b> — 거절은 재시도하지 않는 것이 규약이다.
    /// </summary>
    private async Task<bool> WaitForSlotAsync()
    {
        long limit = Environment.TickCount64
            + (long)(_options.HeartbeatTimeout + _options.HeartbeatInterval).TotalMilliseconds;

        while (Volatile.Read(ref _slot) is not null)
        {
            if (Environment.TickCount64 >= limit)
            {
                return false;
            }

            await Task.Delay(20, _stop.Token).ConfigureAwait(false);
        }

        return true;
    }

    private async Task TurnAwayAsync(SidecarSession session, Stream stream)
    {
        Interlocked.Increment(ref _rejected);
        await session.SendByeAsync(LinkByeCode.HandshakeRejected).ConfigureAwait(false);
        await stream.DisposeAsync().ConfigureAwait(false);
    }

    private void Receive(int session, NpcCommand command)
    {
        Interlocked.Increment(ref _commandsReceived);

        if (!_inbound.Writer.TryWrite(new Inbound(session, command))
            && Interlocked.Increment(ref _commandsDropped) == 1)
        {
            Warn("명령이 쌓여 버리기 시작했다. 틱마다 TryReadCommands 를 false 가 나올 때까지 부른다.");
        }
    }

    private async Task<Stream> OpenStreamAsync(TcpClient client, CancellationToken ct)
    {
        NetworkStream raw = client.GetStream();

        if (_options.ServerCertificate is not { } certificate)
        {
            return raw;
        }

        var ssl = new SslStream(raw, leaveInnerStreamOpen: false);

        try
        {
            await ssl.AuthenticateAsServerAsync(new SslServerAuthenticationOptions
            {
                ServerCertificate = certificate,
                EnabledSslProtocols = SslProtocols.Tls13 | SslProtocols.Tls12,
                ClientCertificateRequired = _options.ClientRoots is not null,
                CertificateChainPolicy = _options.ClientRoots is { } roots ? ClientPolicy(roots) : null,
            }, ct).ConfigureAwait(false);

            return ssl;
        }
        catch
        {
            await ssl.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    private static X509ChainPolicy ClientPolicy(X509Certificate2Collection roots)
    {
        var policy = new X509ChainPolicy
        {
            TrustMode = X509ChainTrustMode.CustomRootTrust,

            // 사설 루트에는 폐기 목록 배포점이 없는 것이 보통이다. 체인과 서명은 그대로 확인한다.
            RevocationMode = X509RevocationMode.NoCheck,
        };

        policy.CustomTrustStore.AddRange(roots);

        return policy;
    }

    private void Warn(string text)
    {
        Interlocked.Increment(ref _warningCount);

        if (_warnings.Count < 100)
        {
            _warnings.Enqueue(text);
        }
    }

    private static string Advice(LinkRejectCode reject) => reject switch
    {
        LinkRejectCode.MasterDataMismatch =>
            "세계가 다르다(MasterDataMismatch). NPC 서버가 읽는 폴더에서 번들을 다시 뽑는다: npc export link-bundle.",
        LinkRejectCode.RosterMismatch =>
            "NPC 목록이 다르다(RosterMismatch). 번들을 뽑을 때의 --npcs · --zone · --shard · --dynamic-roster 를 NPC 서버와 같게 한다.",
        LinkRejectCode.TimeScaleMismatch =>
            "배속이 다르다(TimeScaleMismatch). SidecarOptions.TimeScale 과 NPC 서버의 --time-scale 을 같게 한다.",
        LinkRejectCode.AuthFailed =>
            $"인증이 맞지 않는다(AuthFailed). 양쪽의 {SidecarOptions.SecretVariable} 가 같은지, 한쪽만 켜지 않았는지 본다.",
        LinkRejectCode.ShardMismatch =>
            "맡은 샤드가 다르다(ShardMismatch). 번들의 --shard 와 NPC 서버의 --shard 를 같게 한다.",
        LinkRejectCode.ContractMismatch =>
            "계약 주 버전이 다르다(ContractMismatch). SDK 와 NPC 서버의 버전을 맞춘다.",
        LinkRejectCode.ProtocolVersion =>
            "와이어 버전이 맞지 않거나 NPC 서버가 아닌 상대다(ProtocolVersion).",
        _ => reject.ToString(),
    };

    private readonly record struct Inbound(int Session, NpcCommand Command);
}
