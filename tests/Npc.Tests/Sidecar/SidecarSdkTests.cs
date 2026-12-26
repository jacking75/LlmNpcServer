using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Globalization;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using MemoryPack;
using Npc.Conformance;
using Npc.Contracts;
using Npc.Gateway;
using Npc.Host;
using Npc.MasterData;
using Npc.MasterData.Authoring;
using Npc.Sdk.Sidecar;
using Npc.Wire;
using Npc.Wire.V2;
using SidecarSample;

namespace Npc.Tests.Sidecar;

/// <summary>
/// V2-301 — 게임서버 쪽 SDK. <b>상대는 전부 진짜다</b> — NPC 서버의 링크(<see cref="TcpGameServerLink"/>)나
/// 호스트(<see cref="NpcHost"/>)를 소켓으로 붙인다. 게임은 <c>samples/sidecar_csharp</c> 의 것을 그대로 쓴다.
/// </summary>
[Trait("Category", "TestBed")]
[Collection(Npc.Tests.Runtime.AllocationCollection.Name)]
public sealed class SidecarSdkTests
{
    private static readonly Lazy<MasterDataSet> s_data = new(() => MasterDataLoader.Load(TestPaths.MasterData));

    private static readonly Lazy<NpcInstanceTable> s_instances = new(() =>
        NpcInstanceTable.Load(Path.Combine(TestPaths.MasterData, "npc_instances.json"), s_data.Value));

    /// <summary>적합성 키트가 두 와이어 버전 모두에서 위반을 찾지 못한다. 300명이라 스폰이 두 프레임으로 나뉜다.</summary>
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public async Task SampleGame_PassesTheConformanceKit(int wire)
    {
        await using Pair pair = await Pair.StartAsync(300, o => o with { MaxProtocolVersion = wire });

        Observer observer = pair.Observe();
        var game = new MiniGame(pair.Npc, 60);

        await pair.ConnectAsync(game.Step);

        BundleNpc target = pair.Npc.Bundle.Npcs[0];

        // 가장 먼 일터까지 걷는 시간이 회차 길이를 정한다.
        for (int i = 0; i < 400 || (game.Finished < 20 && i < 5_000); i++)
        {
            // 명령을 내야 응답 규약을, 싸움이 나야 전투 규약을 볼 수 있다.
            if (i == 10)
            {
                for (uint n = 1; n <= 20; n++)
                {
                    BundleNpc npc = pair.Npc.Bundle.Npcs[(int)n];

                    pair.Command(observer, npc.Id, n, NpcCommandKind.MoveTo, npc.Workplace);
                }
            }

            if (i is 20 or 21 or 30)
            {
                pair.Npc.Submit(new GameEvent
                {
                    Kind = i switch
                    {
                        20 => GameEventKind.CombatStarted,
                        21 => GameEventKind.DamageTaken,
                        _ => GameEventKind.CombatEnded,
                    },
                    Sequence = 0,
                    OccurredAt = default,
                    Npc = target.Id,
                    Amount = i == 21 ? 5 : 0,
                });
            }

            await pair.StepAsync(game.Step);
        }

        observer.Detach();

        ImmutableArray<CheckResult> results = Report.Run(observer.Snapshot(paced: false));
        string all = string.Join("\n", results.Select(r => $"{r.Id} {r.Verdict} {r.Detail} {string.Join(" / ", r.Violations)}"));

        Assert.Equal(wire, pair.Npc.Stats.ProtocolVersion);
        Assert.DoesNotContain(results, r => r.Verdict == Verdict.Fail);

        // 미판정은 통과가 아니다. 이 회차가 볼 수 없는 것은 틱 속도(C2)뿐이다 — 틱을 테스트가 민다.
        Assert.True(
            results.All(r => r.Verdict == Verdict.Pass || r.Id.StartsWith("C2", StringComparison.Ordinal)), all);
        Assert.Equal(0, pair.Npc.Stats.Warnings);
    }

    /// <summary>진짜 NPC 서버가 붙어 NPC 가 일하고, NPC 서버를 다시 띄워도 이어서 일한다.</summary>
    [Fact]
    public async Task RealNpcServer_WorksAndResumesAfterItRestarts()
    {
        await using NpcSidecar npc = NpcSidecar.Listen(Options(24));
        var game = new MiniGame(npc, 60);
        long tick = 0;

        for (int life = 1; life <= 2; life++)
        {
            long finished = game.Finished;

            Assert.True(HostOptions.TryParse(
                [
                    "--link", "tcp", "--gs-port", npc.Port.ToString(CultureInfo.InvariantCulture),
                    "--npcs", "24", "--time-scale", "60", "--days", "0", "--tier", "none", "--no-dashboard",
                    "--planstore", "no-planstore-sidecar",
                ], out HostOptions options, out string? error), error);

            using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(60));
            NpcHost host = NpcHost.Create(options with { MasterData = TestPaths.MasterData }, TextWriter.Null);
            Task run = host.RunAsync(stop.Token);

            // 이동이 끝나 다음 명령까지 나오는 만큼 민다.
            while (game.Finished < finished + 60 && !stop.IsCancellationRequested)
            {
                game.Step(new Tick(++tick));
                await Task.Delay(1);
            }

            HostSnapshot snapshot = host.Snapshot();

            Assert.True(game.Finished >= finished + 60, $"{life}번째 NPC 서버: 명령 {npc.Stats.CommandsReceived}");
            Assert.True(snapshot.StepsAdvanced > 0);
            Assert.Equal(0, snapshot.Link.EventGapsDetected);
            Assert.Equal(life, npc.Stats.Session);

            await stop.CancelAsync();
            await Quiet(run);
            await host.DisposeAsync();
            await WaitAsync(() => npc.Stats.State != LinkState.Connected);
        }

        Assert.Equal(0, npc.Stats.CommandsDropped);
        Assert.Equal(0, npc.Stats.Warnings);
    }

    /// <summary>끊긴 사이에 바뀐 것이 다시 붙을 때 전해진다. 떠난 플레이어가 곁에 남지 않는다.</summary>
    [Fact]
    public async Task Reconnect_SendsWhatChangedWhileAway()
    {
        await using Pair pair = await Pair.StartAsync(4);

        await pair.ConnectAsync();

        NpcId moved = pair.Npc.Bundle.Npcs[0].Id;
        NpcId gone = pair.Npc.Bundle.Npcs[1].Id;
        ZoneId zone = pair.Npc.Bundle.Zones[0].Id;
        var there = new WorldPos(12, 0, 34);

        pair.Npc.Submit(Event(GameEventKind.PlayerProximity, moved) with { Player = new PlayerId(7), Amount = 10 });
        await pair.StepAsync();
        await pair.WaitSeenAsync(e => e.Kind == GameEventKind.PlayerProximity);
        pair.Sever();
        await WaitAsync(() => pair.Npc.Stats.State != LinkState.Connected);
        pair.Seen.Clear();

        pair.Npc.Submit(Event(GameEventKind.NpcTransform, moved) with { Pos = there });
        pair.Npc.Submit(Event(GameEventKind.PlayerProximity, moved) with
        {
            Player = new PlayerId(7),
            Amount = 900,
            Code = (byte)ProximityChange.Leave,
        });
        pair.Npc.Submit(Event(GameEventKind.NpcDespawned, gone));
        pair.Npc.Submit(new GameEvent
        {
            Kind = GameEventKind.ZoneStateChanged,
            Sequence = 0,
            OccurredAt = default,
            Zone = zone,
            Code = 2,
        });

        await pair.ConnectAsync();
        await pair.WaitSeenAsync(e => e.Kind == GameEventKind.PlayerProximity);

        GameEvent[] seen = [.. pair.Seen];

        // 장소를 같이 실으면 NPC 서버는 위치를 버리고 그 장소에 세운다. 길 위의 NPC 는 장소가 없다.
        GameEvent back = seen.Single(e => e.Kind == GameEventKind.NpcSpawned && e.Npc == moved);
        Assert.Equal((there, default(PoiId)), (back.Pos, back.Poi));
        Assert.DoesNotContain(seen, e => e.Kind == GameEventKind.NpcSpawned && e.Npc == gone);
        Assert.Equal(2, seen.Single(e => e.Kind == GameEventKind.ZoneStateChanged && e.Zone == zone).Code);
        Assert.Equal(
            (byte)ProximityChange.Leave, seen.Single(e => e.Kind == GameEventKind.PlayerProximity).Code);
        Assert.Equal(0, pair.Link.Stats.EventGapsDetected);
    }

    /// <summary>
    /// 지난 세션의 명령에 늦게 답해도 새 세션의 같은 번호가 끝나지 않는다.
    /// NPC 서버는 다시 뜰 때마다 1번부터 센다.
    /// </summary>
    [Fact]
    public async Task LateReply_DoesNotFinishTheNewSessionsCommand()
    {
        await using Pair pair = await Pair.StartAsync(4);
        BundleNpc who = pair.Npc.Bundle.Npcs[0];

        await pair.ConnectAsync();
        pair.Command(null, who.Id, 1, NpcCommandKind.MoveTo, who.Workplace);

        NpcCommand old = await pair.ReadCommandAsync();

        pair.Sever();
        await WaitAsync(() => pair.Npc.Stats.State != LinkState.Connected);
        await pair.ConnectAsync();
        pair.Command(null, who.Id, 1, NpcCommandKind.Interact, default);

        NpcCommand fresh = await pair.ReadCommandAsync();

        pair.Npc.Submit(CommandReply.Succeeded(in old, new WorldPos(1, 0, 1)));
        await pair.StepAsync();
        Assert.Equal(1, pair.Npc.Stats.RepliesDiscarded);
        Assert.DoesNotContain(pair.Seen, e => e.Correlation.Value != 0);

        pair.Npc.Submit(CommandReply.Succeeded(in fresh, new WorldPos(3, 0, 4)));
        await pair.StepAsync();
        await pair.WaitSeenAsync(e => e.Correlation.Value == 1);
        Assert.Contains(pair.Seen, e => e.Kind == GameEventKind.NpcTransform && e.Pos == new WorldPos(3, 0, 4));
        Assert.Equal(GameEventKind.NpcActionCompleted, pair.Seen.Single(e => e.Correlation.Value == 1).Kind);
        Assert.Equal(0, pair.Npc.Stats.CommandsPending);
    }

    /// <summary>둘째 접속은 돌려보내고 먼저 붙은 쪽은 그대로다. 둘이 붙으면 같은 NPC 를 둘이 조종한다.</summary>
    [Fact]
    public async Task SecondServer_IsTurnedAway()
    {
        await using Pair pair = await Pair.StartAsync(4, o => o with { HeartbeatTimeout = TimeSpan.FromSeconds(1) });

        await pair.ConnectAsync();

        using var second = new TcpClient();

        await second.ConnectAsync(IPAddress.Loopback, pair.Npc.Port);

        Assert.Equal(LinkMessageKind.Bye, (await ReadFrameAsync(second.GetStream())).Kind);
        Assert.Equal(LinkState.Connected, pair.Npc.Stats.State);
        Assert.Equal(1, pair.Npc.Stats.ConnectionsRejected);
    }

    /// <summary>
    /// 말없이 사라진 NPC 서버가 다시 붙으면 받아 준다. 옛 접속이 살아 보인다고 돌려보내면
    /// NPC 서버는 거절로 알고 스스로 끝낸다.
    /// </summary>
    [Fact]
    public async Task SilentServer_CanComeBack()
    {
        await using Pair pair = await Pair.StartAsync(
            4, o => o with { HeartbeatTimeout = TimeSpan.FromMilliseconds(700), HeartbeatInterval = TimeSpan.FromMilliseconds(300) });
        using var silent = new TcpClient();

        await silent.ConnectAsync(IPAddress.Loopback, pair.Npc.Port);
        Assert.Equal(LinkMessageKind.Hello, (await ReadFrameAsync(silent.GetStream())).Kind);
        await silent.GetStream().WriteAsync(Frame(
            LinkMessageKind.HelloAck, MemoryPackSerializer.Serialize(new WireHelloAck { Accepted = 1 })));
        await WaitAsync(() => pair.Npc.Stats.Session == 1);

        await pair.JoinAsync();

        Assert.Equal(2, pair.Npc.Stats.Session);
        Assert.Equal(0, pair.Npc.Stats.ConnectionsRejected);
    }

    /// <summary>비밀이 같으면 붙고, 다르거나 한쪽만 있으면 이유와 함께 거절된다.</summary>
    [Theory]
    [InlineData(1, 1, true)]
    [InlineData(1, 2, false)]
    [InlineData(1, 0, false)]
    [InlineData(0, 1, false)]
    public async Task Secret_MustMatchOnBothSides(byte game, byte server, bool accepted)
    {
        await using Pair pair = await Pair.StartAsync(4, o => o with { Secret = SecretOf(game) }, SecretOf(server));

        if (accepted)
        {
            await pair.ConnectAsync();
            Assert.True(pair.Npc.Stats.Features.HasFlag(LinkFeatures.Auth));

            return;
        }

        var warnings = new List<string>();

        pair.Npc.Warning += warnings.Add;
        await Assert.ThrowsAnyAsync<Exception>(() => pair.ConnectAsync());
        await pair.StepAsync();

        Assert.NotEqual(LinkState.Connected, pair.Npc.Stats.State);
        Assert.Contains(warnings, w => w.Contains(SidecarOptions.SecretVariable, StringComparison.Ordinal));
    }

    /// <summary>인증을 켰으면 태그가 없는 v1 답을 받아 주지 않는다. 받아 주면 인증을 건너뛰는 길이 생긴다.</summary>
    [Fact]
    public async Task Secret_RejectsADowngradedAck()
    {
        await using NpcSidecar npc = NpcSidecar.Listen(Options(4) with { Secret = SecretOf(1) });
        using var peer = new TcpClient();

        await peer.ConnectAsync(IPAddress.Loopback, npc.Port);
        Assert.Equal(LinkMessageKind.Hello, (await ReadFrameAsync(peer.GetStream())).Kind);

        await peer.GetStream().WriteAsync(Frame(
            LinkMessageKind.HelloAck, MemoryPackSerializer.Serialize(new WireHelloAck { Accepted = 1 })));

        Assert.Equal(LinkMessageKind.Bye, (await ReadFrameAsync(peer.GetStream())).Kind);
        Assert.Equal(LinkRejectCode.AuthFailed, npc.Stats.LastReject);
    }

    /// <summary>mTLS — 우리 루트가 발급한 인증서만 붙는다.</summary>
    [Fact]
    public async Task ClientCertificate_MustComeFromOurRoot()
    {
        using X509Certificate2 root = Certificate("root", null);
        using X509Certificate2 server = Certificate("localhost", root);
        using X509Certificate2 good = Certificate("npc-server", root);
        using X509Certificate2 stranger = Certificate("npc-server", null);

        SidecarOptions options = Options(4) with { ServerCertificate = server, ClientRoots = [root] };

        await using NpcSidecar npc = NpcSidecar.Listen(options);

        Assert.Equal(LinkMessageKind.Hello, (await HelloOverTlsAsync(good)).Kind);
        await Assert.ThrowsAnyAsync<Exception>(() => HelloOverTlsAsync(stranger));

        async Task<(LinkMessageKind Kind, byte[] Payload)> HelloOverTlsAsync(X509Certificate2 certificate)
        {
            using var client = new TcpClient();

            await client.ConnectAsync(IPAddress.Loopback, npc.Port);

            await using var ssl = new SslStream(client.GetStream());
            var trust = new X509ChainPolicy
            {
                TrustMode = X509ChainTrustMode.CustomRootTrust,
                RevocationMode = X509RevocationMode.NoCheck,
            };

            trust.CustomTrustStore.Add(root);
            await ssl.AuthenticateAsClientAsync(new SslClientAuthenticationOptions
            {
                TargetHost = "localhost",
                ClientCertificates = [certificate],
                CertificateChainPolicy = trust,
            });

            return await ReadFrameAsync(ssl);
        }
    }

    /// <summary>비밀 없이 밖으로 여는 설정은 시작하지 않는다.</summary>
    [Fact]
    public void Listen_RefusesAnOpenPortWithoutASecret() =>
        Assert.Throws<ArgumentException>(() => NpcSidecar.Listen(Options(4) with { Address = IPAddress.Any }));

    /// <summary>
    /// 근접은 200m 에서 켜지고 220m 를 벗어나야 꺼진다. 사이에서 흔들려도 다시 알리지 않는다.
    /// </summary>
    [Fact]
    public async Task Proximity_HoldsBetweenTheTwoRanges()
    {
        await using Pair pair = await Pair.StartAsync(1);

        await pair.ConnectAsync();

        var tracker = new ProximityTracker(pair.Npc);
        WorldPos home = pair.Npc.Bundle.Npcs[0].Spawn;

        foreach (float distance in new[] { 210f, 200f, 219f, 190f, 220f, 210f })
        {
            tracker.SetPlayer(new PlayerId(3), home with { X = home.X + distance });

            for (int i = 0; i < ProximityTracker.PeriodTicks; i++)
            {
                await pair.StepAsync(t => { tracker.Update(t); pair.Npc.PublishTick(t); });
            }
        }

        await pair.WaitSeenAsync(e => e.Kind == GameEventKind.PlayerProximity && e.Code == (byte)ProximityChange.Leave);

        Assert.Equal(
            [(byte)ProximityChange.Enter, (byte)ProximityChange.Leave],
            pair.Seen.Where(e => e.Kind == GameEventKind.PlayerProximity).Select(e => e.Code));
    }

    /// <summary>
    /// 다시 붙은 직후에 떠난 플레이어를 같은 주기에 또 알리지 않는다. 재동기화가 "곁에 있다" 를 방금 알렸으므로
    /// 바로 이어 재면 같은 NPC 에 5틱 안에 두 건이 간다 — 적합성 C4 가 실제로 잡은 위반이다.
    /// </summary>
    [Fact]
    public async Task Proximity_WaitsOnePeriodAfterAResync()
    {
        // 다섯 명이면 다섯 틱에 하나씩 나눠 잰다. 재동기화 바로 다음 틱에 걸리는 NPC 가 반드시 있다.
        await using Pair pair = await Pair.StartAsync(5);
        var tracker = new ProximityTracker(pair.Npc);

        foreach (BundleNpc npc in pair.Npc.Bundle.Npcs)
        {
            tracker.SetPlayer(new PlayerId(npc.Id.Value), npc.Spawn);
        }

        void Step(Tick t)
        {
            tracker.Update(t);
            pair.Npc.PublishTick(t);
        }

        // 붙기 전에 전원 곁에 플레이어를 두고, 붙자마자 전부 내보낸다.
        for (long t = 1; tracker.ObservedNpcs < 5; t++)
        {
            Step(new Tick(t));
        }

        await pair.ConnectAsync(Step);

        foreach (BundleNpc npc in pair.Npc.Bundle.Npcs)
        {
            tracker.RemovePlayer(new PlayerId(npc.Id.Value));
        }

        for (int i = 0; i < 12; i++)
        {
            await pair.StepAsync(Step);
        }

        GameEvent[] near = [.. pair.Seen.Where(e => e.Kind == GameEventKind.PlayerProximity)];

        foreach (IGrouping<NpcId, GameEvent> one in near.GroupBy(e => e.Npc))
        {
            GameEvent[] both = [.. one];

            Assert.Equal(2, both.Length);
            Assert.True(
                both[1].OccurredAt.Value - both[0].OccurredAt.Value >= ProximityTracker.PeriodTicks,
                $"NPC {one.Key.Value}: {both[0].OccurredAt.Value} → {both[1].OccurredAt.Value}");
        }

        Assert.Equal(10, near.Length);
    }

    // ---------------------------------------------------------------- 보조

    private static SidecarOptions Options(int npcs) => new()
    {
        Bundle = WorldBundle.Parse(LinkBundle.Create(s_data.Value, s_instances.Value, npcs)),
        Port = 0,
    };

    private static byte[] SecretOf(byte fill) => fill == 0 ? [] : [.. Enumerable.Repeat(fill, LinkAuth.SecretBytes)];

    private static GameEvent Event(GameEventKind kind, NpcId npc) => new()
    {
        Kind = kind,
        Sequence = 0,
        OccurredAt = default,
        Npc = npc,
    };

    private static async Task WaitAsync(Func<bool> until)
    {
        long limit = Environment.TickCount64 + 10_000;

        while (!until())
        {
            Assert.True(Environment.TickCount64 < limit, "10초 안에 조건이 이루어지지 않았다");
            await Task.Delay(1);
        }
    }

    private static async Task Quiet(Task task)
    {
        try
        {
            await task;
        }
        catch (OperationCanceledException)
        {
            // 끝내라는 지시다.
        }
    }

    private static byte[] Frame(LinkMessageKind kind, byte[] payload)
    {
        var frame = new byte[FrameCodec.HeaderSize + payload.Length];

        BitConverter.TryWriteBytes(frame, payload.Length);
        frame[4] = (byte)kind;
        frame[5] = 1;
        payload.CopyTo(frame, FrameCodec.HeaderSize);

        return frame;
    }

    private static async Task<(LinkMessageKind Kind, byte[] Payload)> ReadFrameAsync(Stream stream)
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var header = new byte[FrameCodec.HeaderSize];

        await stream.ReadExactlyAsync(header, limit.Token);

        var payload = new byte[BitConverter.ToInt32(header)];

        await stream.ReadExactlyAsync(payload, limit.Token);

        return ((LinkMessageKind)header[4], payload);
    }

    private static X509Certificate2 Certificate(string name, X509Certificate2? issuer)
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest($"CN={name}", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        DateTimeOffset from = DateTimeOffset.UtcNow.AddDays(-1);

        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(issuer is null, false, 0, true));

        if (issuer is null)
        {
            using X509Certificate2 self = request.CreateSelfSigned(from, from.AddDays(30));

            return X509CertificateLoader.LoadPkcs12(self.Export(X509ContentType.Pfx), null);
        }

        var names = new SubjectAlternativeNameBuilder();

        names.AddDnsName(name);
        request.CertificateExtensions.Add(names.Build());

        using X509Certificate2 signed = request.Create(issuer, from.AddMinutes(1), from.AddDays(20), RandomNumberGenerator.GetBytes(8));
        using X509Certificate2 whole = signed.CopyWithPrivateKey(key);

        return X509CertificateLoader.LoadPkcs12(whole.Export(X509ContentType.Pfx), null);
    }

    /// <summary>SDK 와 NPC 서버 링크 한 벌. 틱은 테스트가 민다.</summary>
    private sealed class Pair : IAsyncDisposable
    {
        private readonly TcpClientHolder _socket;
        private readonly Task _run;
        private readonly CancellationTokenSource _stop = new();
        private readonly SemaphoreSlim _allow = new(0);
        private long _seenTick;

        private Pair(NpcSidecar npc, int npcs, byte[] secret)
        {
            NpcRoster roster = NpcRoster.Select(s_instances.Value, npcs);

            Npc = npc;
            _socket = new TcpClientHolder();
            Link = new TcpGameServerLink(
                new TcpLinkOptions
                {
                    Host = "127.0.0.1",
                    Port = npc.Port,
                    TimeScale = 60,
                    NpcCount = roster.Count,
                    MasterData = WireHash.FromHex(s_data.Value.ContentHash),
                    MasterDataStructural = WireHash.FromHex(s_data.Value.StructuralHash),
                    MasterDataContent = WireHash.FromHex(s_data.Value.ContentHash),
                    Roster = WireHash.FromHex(roster.Hash),
                    Secret = secret,
                    RequireAuth = secret.Length > 0,
                    ReconnectBackoff = TimeSpan.FromMilliseconds(1),
                    HeartbeatInterval = TimeSpan.FromMilliseconds(100),
                },
                async ct =>
                {
                    await _allow.WaitAsync(ct);   // 테스트가 허락한 때에만 붙는다

                    return await _socket.ConnectAsync(npc.Port, ct);
                })
            {
                EventObserver = (ev, _) => See(ev),
            };
            _run = Link.RunAsync(_stop.Token);
        }

        public NpcSidecar Npc { get; }

        public TcpGameServerLink Link { get; }

        /// <summary>NPC 서버가 받은 이벤트.</summary>
        public ConcurrentQueue<GameEvent> Seen { get; } = new();

        /// <summary>적합성 키트의 관찰자를 같이 붙인다.</summary>
        public Observer Observe()
        {
            var observer = new Observer(Link, Npc.Bundle.Npcs.Length, Npc.Bundle.Zones.Length);
            Action<GameEvent, long>? watch = Link.EventObserver;

            Link.EventObserver = (ev, frame) =>
            {
                watch?.Invoke(ev, frame);
                See(ev);
            };

            return observer;
        }

        public static Task<Pair> StartAsync(
            int npcs, Func<SidecarOptions, SidecarOptions>? configure = null, byte[]? secret = null)
        {
            SidecarOptions options = Options(npcs);

            return Task.FromResult(new Pair(
                NpcSidecar.Listen(configure?.Invoke(options) ?? options), npcs, secret ?? []));
        }

        /// <summary>붙어서 재동기화를 받을 때까지 민다.</summary>
        public async Task ConnectAsync(Action<Tick>? step = null)
        {
            Assert.NotEqual(LinkState.Connected, Npc.Stats.State);

            long failed = Npc.Stats.HandshakesFailed;

            await JoinAsync(failed);

            if (Npc.Stats.State != LinkState.Connected)
            {
                throw new InvalidOperationException("붙지 못했다");
            }

            long limit = Environment.TickCount64 + 10_000;

            while (!Npc.IsConnected)
            {
                Assert.True(Environment.TickCount64 < limit, "10초 안에 재동기화가 나가지 않았다");
                await StepAsync(step);
            }

            await StepAsync(step);
        }

        /// <summary>NPC 서버가 붙거나 거절될 때까지 기다린다.</summary>
        public Task JoinAsync(long failed = 0)
        {
            int session = Npc.Stats.Session;

            _allow.Release();

            return WaitAsync(() => Npc.Stats.Session > session || Npc.Stats.HandshakesFailed > failed);
        }

        /// <summary>한 틱 밀고, 붙어 있으면 NPC 서버가 그 틱을 받을 때까지 기다린다.</summary>
        public async Task StepAsync(Action<Tick>? step = null)
        {
            var tick = new Tick(Npc.Now.Value + 1);

            (step ?? Npc.PublishTick)(tick);

            // NPC 서버도 틱마다 민다. 한 번에 못 나간 명령은 다음 차례에 나간다.
            await Link.FlushAsync(CancellationToken.None);

            while (Npc.IsConnected && Interlocked.Read(ref _seenTick) < tick.Value)
            {
                await Task.Yield();
            }
        }

        private void See(GameEvent ev)
        {
            Seen.Enqueue(ev);

            if (ev.Kind == GameEventKind.TickSync)
            {
                Interlocked.Exchange(ref _seenTick, ev.OccurredAt.Value);
            }
        }

        public Task WaitSeenAsync(Func<GameEvent, bool> match) => WaitAsync(() => Seen.Any(match));

        public void Command(Observer? observer, NpcId npc, uint correlation, NpcCommandKind kind, PoiId poi)
        {
            var command = new NpcCommand
            {
                Kind = kind,
                Npc = npc,
                IssuedAt = Npc_Now(),
                Correlation = new CorrelationId(correlation),
                Priority = CommandPriority.Normal,
                TargetPoi = poi,
            };

            Link.Enqueue(in command);
            Link.FlushAsync(CancellationToken.None).AsTask().GetAwaiter().GetResult();
            observer?.RecordIssued(in command, timeoutTicks: 10_000);

            Tick Npc_Now() => this.Npc.Now;
        }

        public async Task<NpcCommand> ReadCommandAsync()
        {
            var one = new NpcCommand[1];
            long limit = Environment.TickCount64 + 10_000;

            while (!Npc.TryReadCommands(one, out _))
            {
                Assert.True(Environment.TickCount64 < limit, "10초 안에 명령이 오지 않았다");
                await StepAsync();
            }

            return one[0];
        }

        /// <summary>말없이 끊는다. 다시 붙는 것은 <see cref="ConnectAsync"/> 가 허락할 때다.</summary>
        public void Sever() => _socket.Close();

        public async ValueTask DisposeAsync()
        {
            await _stop.CancelAsync();
            await _run;
            await Link.DisposeAsync();
            await Npc.DisposeAsync();
            _socket.Close();
            _stop.Dispose();
            _allow.Dispose();
        }
    }

    private sealed class TcpClientHolder
    {
        private TcpClient? _client;

        public async Task<Stream> ConnectAsync(int port, CancellationToken ct)
        {
            _client = new TcpClient { NoDelay = true };
            await _client.ConnectAsync(IPAddress.Loopback, port, ct);

            return _client.GetStream();
        }

        public void Close() => _client?.Dispose();
    }
}
