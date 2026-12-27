using System.Collections.Immutable;
using System.Globalization;
using Npc.Conformance;
using Npc.Contracts;
using Npc.Gateway;
using Npc.MasterData;
using Npc.Wire;
using Npc.Wire.V2;

// B-07 — 게임서버 적합성 테스트 키트.
//
// NPC 서버 대신 게임서버에 붙어 발행 규약을 지키는지 관찰하고 보고서를 낸다.
// 판정은 순수 함수(Checks/)가 하고 여기서는 소켓과 인자만 다룬다.

// npc 가 띄웠다. 한국어 Windows 의 파이프는 cp949 인데 읽는 쪽은 UTF-8 이다 (Npc.Host 와 같은 약속).
if (Environment.GetEnvironmentVariable("NPCSERVER_SUPERVISED") == "1")
{
    var utf8 = new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
    Console.SetOut(new StreamWriter(Console.OpenStandardOutput(), utf8) { AutoFlush = true });
    Console.SetError(new StreamWriter(Console.OpenStandardError(), utf8) { AutoFlush = true });
}

return await Cli.RunAsync(args).ConfigureAwait(false);

/// <summary>
/// 명령줄. <b>로직을 두지 않는다</b> — 인자를 읽고 <see cref="Observer"/>·<see cref="Report"/> 를 부른다.
/// </summary>
internal static class Cli
{
    /// <summary>합격.</summary>
    public const int Ok = 0;

    /// <summary>불합격. <b>붙었지만 규약을 어겼다.</b></summary>
    public const int Violations = 1;

    /// <summary>인자가 틀렸거나 붙지 못했다.</summary>
    public const int BadUsage = 2;

    /// <summary>돌린다.</summary>
    public static async Task<int> RunAsync(string[] args)
    {
        if (args.Contains("--help") || args.Contains("-h"))
        {
            Console.Out.WriteLine(Usage);
            return Ok;
        }

        string masterdata = Flag(args, "--masterdata") ?? "./masterdata";
        string host = Flag(args, "--host") ?? "127.0.0.1";
        int port = Int(args, "--port", 7010);
        int npcs = Int(args, "--npcs", 500);
        int timeScale = Int(args, "--time-scale", 600);
        int seconds = Int(args, "--seconds", 60);
        string outDir = Flag(args, "--out") ?? "docs/measurements";
        string? name = Flag(args, "--name");
        bool probe = args.Contains("--probe");
        bool dynamic = args.Contains("--dynamic-roster");

        MasterDataSet data;

        try
        {
            data = MasterDataLoader.Load(masterdata);
        }
        catch (Exception e) when (e is IOException or InvalidDataException or ArgumentException)
        {
            Console.Error.WriteLine($"마스터데이터를 못 읽었다: {e.Message}");
            return BadUsage;
        }

        NpcInstanceTable instances = NpcInstanceTable.Load(
            Path.Combine(masterdata, "npc_instances.json"), data);

        // 로스터 선택 규칙은 NpcRoster 한 곳에 있다 — 게임서버도 같은 함수를 부른다.
        // 여기서 다른 규칙을 쓰면 해시가 어긋나 붙지 못한다.
        if (!TryZones(data, Flag(args, "--zone"), out ZoneId[] zones)
            || !Enum.TryParse(Flag(args, "--link-tls") ?? "off", ignoreCase: true, out LinkTlsMode tls))
        {
            Console.Error.WriteLine("--zone 의 존이 세계에 없거나 --link-tls 가 off · tls · mtls 가 아니다.");
            return BadUsage;
        }

        NpcRoster roster = NpcRoster.Select(instances, npcs, zones);

        var options = new TcpLinkOptions
        {
            Host = host,
            Port = port,
            TimeScale = timeScale,
            NpcCount = roster.Count,
            MasterData = WireHash.FromHex(data.ContentHash),
            MasterDataStructural = WireHash.FromHex(data.StructuralHash),
            MasterDataContent = WireHash.FromHex(data.ContentHash),
            Roster = WireHash.FromHex(dynamic ? NpcRoster.HashOf(instances.Instances) : roster.Hash),
            Secret = Secret(),
            Tls = tls,
            TlsHost = Flag(args, "--link-tls-host"),
            ClientCertificatePath = Flag(args, "--link-cert"),
            ClientCertificatePassword = Environment.GetEnvironmentVariable("NPC_LINK_CERT_PASSWORD"),
            ShardId = (ushort)Int(args, "--shard", 0),
            ZoneMask = ShardTable.MaskOf(zones),
        };

        await using TcpGameServerLink link = tls == LinkTlsMode.Off
            ? new TcpGameServerLink(options)
            : new TcpGameServerLink(options, new TlsStreamFactory(options).ConnectAsync);
        var observer = new Observer(link, roster.Count, data.Zones.Zones.Length);

        using var cts = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) =>
        {
            e.Cancel = true;
            cts.Cancel();
        };

        Console.Out.WriteLine($"{host}:{port} 에 붙는다. {seconds}초 관찰한다.");

        Task run = link.RunAsync(cts.Token);

        observer.Start();

        try
        {
            if (probe)
            {
                await ProbeAsync(link, observer, roster, data, cts.Token).ConfigureAwait(false);
            }

            await Task.Delay(TimeSpan.FromSeconds(seconds), cts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested)
        {
            Console.Out.WriteLine("중단됐다. 여기까지의 관찰로 판정한다.");
        }
        catch (OperationCanceledException) when (probe)
        {
            Console.Error.WriteLine(WhyNot(link) ?? "C6 확인용 명령을 보내기 전에 재동기화가 5초 안에 끝나지 않았다.");
            await cts.CancelAsync().ConfigureAwait(false);
            try { await run.ConfigureAwait(false); } catch (OperationCanceledException) { }
            return BadUsage;
        }

        observer.Stop();
        observer.Detach();

        await cts.CancelAsync().ConfigureAwait(false);

        try
        {
            await run.ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // 종료 지시다.
        }

        // 게임서버가 스스로 페이싱한 회차다 — 틱 속도를 판정할 수 있다.
        Observation observation = observer.Snapshot(paced: true);

        if (!observation.Connected)
        {
            Console.Error.WriteLine(WhyNot(link) ?? $"붙지 못했다: {observation.NegotiationDetail}");
            return BadUsage;
        }

        ImmutableArray<CheckResult> results = Report.Run(observation);

        // 시각은 밖에서 넣는다. 보고서 안에서 DateTime 을 부르면 결정론이 깨진다 (AGENTS.md §7).
        string stamp = DateTime.Now.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
        string target = $"{host}:{port}";

        Directory.CreateDirectory(outDir);

        string stem = name ?? "conformance_" + DateTime.Now.ToString("yyyyMMdd_HHmm", CultureInfo.InvariantCulture);

        File.WriteAllText(
            Path.Combine(outDir, stem + ".md"), Report.Markdown(results, observation, target, stamp));
        File.WriteAllText(
            Path.Combine(outDir, stem + ".json"), Report.Json(results, target, stamp));

        foreach (CheckResult result in results)
        {
            Console.Out.WriteLine($"[{result.Verdict,-10}] {result.Id,-16} {result.Detail}");

            foreach (string violation in result.Violations)
            {
                Console.Out.WriteLine($"             - {violation}");
            }
        }

        bool passed = Report.Passed(results);

        Console.Out.WriteLine();
        Console.Out.WriteLine($"{Path.Combine(outDir, stem)}.md · .json 에 썼다.");
        Console.Out.WriteLine(passed ? "합격." : "불합격 — 위 위반을 게임서버 팀에 전달한다.");

        return passed ? Ok : Violations;
    }

    /// <summary>링크 비밀. <b>환경변수로만 온다</b> — 인자는 <c>ps</c> 에 보인다 (A-06).</summary>
    private static byte[] Secret()
    {
        if (Environment.GetEnvironmentVariable("NPC_LINK_SECRET") is not { Length: > 0 } hex)
        {
            return [];
        }

        return LinkAuth.TryParseSecret(hex, out byte[] secret, out string? error)
            ? secret
            : throw new ArgumentException($"NPC_LINK_SECRET: {error}");
    }

    /// <summary>붙지 못한 이유. 한 번이라도 붙었으면 null.</summary>
    private static string? WhyNot(TcpGameServerLink link) =>
        link.RejectCode != LinkRejectCode.None ? $"핸드셰이크를 거절했다: {link.RejectCode}"
        : link.NegotiatedVersion == 0 ? "연결되지 않았다. 듣고 있지 않거나, 핸드셰이크 전에 끊었거나, TLS 가 맞지 않는다."
        : null;

    private static bool TryZones(MasterDataSet data, string? text, out ZoneId[] zones)
    {
        string[] ids = (text ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        zones = new ZoneId[ids.Length];

        for (int i = 0; i < ids.Length; i++)
        {
            if (!data.Zones.TryGet(ids[i], out ZoneDef zone))
            {
                return false;
            }

            zones[i] = zone.Code;
        }

        return true;
    }

    private static string? Flag(string[] args, string name)
    {
        int i = Array.IndexOf(args, name);

        return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
    }

    private static int Int(string[] args, string name, int fallback) =>
        Flag(args, name) is { } text
        && int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int value)
            ? value
            : fallback;

    /// <summary>재동기화 뒤 안전한 명령 세 가지를 보내 C6 응답을 실제로 관찰한다.</summary>
    private static async Task ProbeAsync(
        TcpGameServerLink link, Observer observer, NpcRoster roster,
        MasterDataSet data, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(5));

        while (link.State != LinkState.Connected
            || observer.EventCount < roster.Count + data.Zones.Zones.Length * 2)
        {
            await Task.Delay(50, timeout.Token).ConfigureAwait(false);
        }

        NpcInstanceDef first = roster.Npcs[0];
        long tick = observer.Events[^1].Event.OccurredAt.Value;
        var id = new NpcId(first.Id);
        var issued = new Tick(tick);

        var visual = new NpcCommand
        {
            Kind = NpcCommandKind.SetVisualState,
            Npc = id,
            IssuedAt = issued,
            Correlation = new CorrelationId(0xF001),
            Priority = CommandPriority.Normal,
            Visual = VisualState.Idle,
        };
        var move = new NpcCommand
        {
            Kind = NpcCommandKind.MoveTo,
            Npc = id,
            IssuedAt = issued,
            Correlation = new CorrelationId(0xF002),
            Priority = CommandPriority.Normal,
            TargetPoi = first.Home,
        };
        var inventory = new NpcCommand
        {
            Kind = NpcCommandKind.InventoryChange,
            Npc = id,
            IssuedAt = issued,
            Correlation = new CorrelationId(0xF003),
            Priority = CommandPriority.Normal,
            Item = data.Items.Items[0].Code,
            Amount = 1,
        };

        foreach (NpcCommand command in new[] { visual, move, inventory })
        {
            link.Enqueue(in command);
            observer.RecordIssued(in command, timeoutTicks: 200);
        }

        await link.FlushAsync(ct).ConfigureAwait(false);
        Console.Out.WriteLine("C6 확인용 명령 3건을 보냈다.");
    }

    private const string Usage = """
        Npc.Conformance — 게임서버 적합성 테스트 키트 (B-07)

          NPC 서버 대신 게임서버에 붙어 발행 규약(docs/index.html#reference_link §11)을
          지키는지 관찰하고 보고서를 낸다. 기본 모드는 명령을 내지 않는다.
          --probe 모드는 명령 3건을 보내며 게임 세계의 상태를 바꿀 수 있다.

        사용:
          Npc.Conformance [옵션]

        옵션:
          --host <이름>        게임서버 호스트 (기본 127.0.0.1)
          --port <번호>        링크 포트 (기본 7010)
          --masterdata <경로>  마스터데이터 (기본 ./masterdata)
          --npcs <수>          로스터 크기. 게임서버와 같아야 붙는다 (기본 500)
          --time-scale <배속>  게임서버와 같아야 붙는다 (기본 600)
          --seconds <초>       관찰 시간 (기본 60)
          --zone <id>[,<id>]   존을 나눠 붙이는 게임서버면 그 존
          --shard <n>          게임서버의 샤드 번호. 그 샤드의 존을 --zone 으로 같이 준다
          --dynamic-roster     게임서버가 동적 로스터로 떠 있으면 준다
          --out <폴더>         보고서 폴더 (기본 docs/measurements)
          --name <이름>        보고서 파일 이름 (기본 conformance_<시각>)
          --link-tls <모드>    off · tls · mtls. 게임서버와 같게 (기본 off)
          --link-tls-host <이름>  인증서의 이름이 --host 와 다를 때
          --link-cert <pfx>    mtls 의 클라이언트 인증서
          --probe              재동기화 뒤 명령 3건을 보내 C6 를 확인한다

        환경변수:
          NPC_LINK_SECRET      링크 HMAC 비밀 hex 64자. 게임서버가 인증을 켰으면 필요하다
          NPC_LINK_CERT_PASSWORD  --link-cert 의 암호

        종료 코드:
          0  합격
          1  불합격 — 규약 위반이 있다
          2  붙지 못했거나 인자가 틀렸다

        미판정은 통과가 아니다. 보고서의 "미판정" 절을 반드시 읽는다.
        """;
}
