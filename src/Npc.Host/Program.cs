using System.Collections.Immutable;
using System.Diagnostics;
using System.Globalization;
using Microsoft.Extensions.FileProviders;
using Npc.Contracts;
using Npc.Core;
using Npc.Gateway;
using Npc.Host;
using Npc.Host.Api;
using Npc.Host.Commands;
using Npc.Host.Metrics;
using Npc.Host.Observability;
using Npc.Host.Persistence;
using Npc.Host.Reload;
using Npc.Host.Replan;
using Npc.Host.World;
using Npc.Hosting;
using Npc.Llm;
using Npc.MasterData;
using Npc.MasterData.Authoring;
using Npc.Memory;
using Npc.Planning;
using Npc.Runtime;
using Npc.Sim;
using Npc.Wire;
using Npc.Wire.V2;
using Npc.World;
using Npc.World.Storage;

// ASP.NET 의 Microsoft.Extensions.Hosting.HostOptions 와 이름이 겹친다. 우리 것을 쓴다.
using HostOptions = Npc.Host.HostOptions;

// 조립 루트. docs/11 §11 · README §주요 실행 옵션.
//
// 여기가 유일하게 "전부를 아는" 곳이다. Npc.Runtime 은 Npc.Llm 도 Npc.Sim 도 모른다.
// 링크 구현체는 --link 로만 갈린다 — 아래 어느 코드도 구현체를 이름으로 알지 못한다.

if (args.Length > 0 && args[0] == ValidateCommand.Name)
{
    return ValidateCommand.Run(args[1..], Console.Out);
}

if (args.Length > 0 && args[0] == DoctorCommand.Name)
{
    return await DoctorCommand.RunAsync(args[1..], Console.Out);
}

if (args.Contains("--help-all", StringComparer.Ordinal))
{
    Console.Out.Write(args.Contains("--markdown", StringComparer.Ordinal)
        ? HostOptions.UsageMarkdown : HostOptions.UsageAll);
    return 0;
}

// 컨테이너 HEALTHCHECK 진입점 (A-09). aspnet 이미지에 curl 이 없어서 .NET 으로 친다.
if (args.Length > 0 && args[0] == HealthCheckCommand.Name)
{
    return HealthCheckCommand.Run(args[1..], Console.Out);
}

// 검증 오류 사전 생성 (E-04). 문서는 생성물이다 — 두 벌 관리하면 반드시 어긋난다.
if (args.Length > 0 && args[0] == HintsCommand.Name)
{
    return HintsCommand.Run(args[1..], Console.Out);
}

// JSON Schema 발행 (E-02). 스키마도 생성물이다 — 손으로 두면 로더와 어긋난다.
if (args.Length > 0 && args[0] == SchemaCommand.Name)
{
    return SchemaCommand.Run(args[1..], Console.Out);
}

// npc 와 Studio 가 띄운 서버다. 출력을 UTF-8 로 읽어 가고, 표준입력을 붙들고 있다가 멈추라는 뜻으로 닫는다.
bool supervised = Environment.GetEnvironmentVariable("NPCSERVER_SUPERVISED") == "1";

if (supervised)
{
    // 한국어 Windows 의 파이프는 cp949 다. Console.OutputEncoding 을 바꾸지 않는다 — 콘솔 전체의 설정이라
    // 띄운 쪽의 글자가 깨진다.
    var utf8 = new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
    Console.SetOut(new StreamWriter(Console.OpenStandardOutput(), utf8) { AutoFlush = true });
    Console.SetError(new StreamWriter(Console.OpenStandardError(), utf8) { AutoFlush = true });
}

// 띄운 쪽은 이 수가 늘지 않는 것으로 멎은 서버를 알아본다. 제한 시간을 고정하면 긴 회차가 죽는다.
using ProgressSignal? progress = supervised ? new ProgressSignal(Console.Out) : null;

// 설정은 세 겹이다 (A-04): CLI > 환경변수(NPC_*) > 설정 파일(npc.settings.json) > 기본값.
// 배포 시스템이 ConfigMap·시크릿으로 넘길 길이 없으면 옵션 30개가 전부 손으로 친 명령줄이 된다.
if (!HostOptions.TryParseLayered(args, env: null, out HostOptions options, out string? parseError))
{
    Console.Error.WriteLine(parseError);
    Console.Error.WriteLine();
    Console.Error.WriteLine(HostOptions.Usage);
    return 2;
}

if (options.Help)
{
    Console.Out.WriteLine(HostOptions.Usage);
    return 0;
}

// 경로는 여기서 한 번에 푼다. 아래 코드는 절대경로만 다룬다.
// 경로 오타는 사용자 입력 문제이므로 미처리 예외로 스택트레이스를 쏟지 않는다.
if (!options.TryResolvePaths(out HostOptions resolved, out string? pathError))
{
    Console.Error.WriteLine(pathError);
    return 2;
}

options = resolved;

if (!ScenarioGuard.TryCheck(options, out string? scenarioWarning, out string? scenarioError))
{
    Console.Error.WriteLine(scenarioError);
    return 2;
}

if (scenarioWarning is not null)
{
    Console.Out.WriteLine(scenarioWarning);
}

// 와일드카드 바인드는 관리 토큰이 있을 때만 연다 (A-04). 토큰 없이 0.0.0.0 을 열면
// 킬스위치·리로드를 누구나 부를 수 있는 포트가 생긴다.
if (!options.TryValidateBind(Environment.GetEnvironmentVariable("NPC_ADMIN_TOKEN"), out string? bindError))
{
    Console.Error.WriteLine(bindError);
    return 2;
}

// 비밀 없이는 어떤 게임서버도 받아들일 수 없다. 띄워 두면 영영 붙기를 기다리는 것처럼 보인다 (V2-303).
if (options.RequireLinkAuth && string.IsNullOrEmpty(Environment.GetEnvironmentVariable("NPC_LINK_SECRET")))
{
    Console.Error.WriteLine(
        "--require-link-auth 인데 환경변수 NPC_LINK_SECRET 이 비어 있다. 게임서버와 같은 값(hex 64자)을 넣는다.");
    return 2;
}

if (options.LoadedConfigPath is { } configPath)
{
    Console.Out.WriteLine($"config: {configPath} (profile {options.Profile.ToString().ToLowerInvariant()})");
}

using var lifetime = new CancellationTokenSource();

// SIGTERM·SIGINT·SIGQUIT 을 한 취소로 모은다 (A-02).
// docker stop · k8s 종료 · Windows 서비스 정지는 전부 SIGTERM 이다 — 예전에는 SIGINT 만
// 처리해 컨테이너에서 드레인 없이 즉사했다.
using IDisposable signals = HostShutdown.RegisterSignals(lifetime, Console.Out);

Console.CancelKeyPress += (_, e) =>
{
    e.Cancel = true;
    lifetime.Cancel();
};

// 띄운 쪽이 강제로 죽어도 표준입력은 닫힌다. 그래서 주인 없는 서버가 포트를 잡고 남지 않는다.
if (supervised)
{
    new Thread(() =>
    {
        Span<byte> ignored = stackalloc byte[16];
        using Stream input = Console.OpenStandardInput();

        while (input.Read(ignored) > 0)
        {
        }

        try
        {
            lifetime.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // 이미 끝나는 중이다.
        }
    })
    { IsBackground = true, Name = "supervisor" }.Start();
}

// --days 기본값 1 은 실험용이다. 배속 60 이면 실시간 24분 뒤 exit 0 으로 조용히 사라진다 (A-02).
if (options.Profile == HostProfile.Dev && !options.DaysSpecified && options.Days > 0)
{
    Console.Out.WriteLine(
        $"warn: --days {options.Days} 는 실험용 기본값이다. "
        + "서비스로 띄울 때는 --profile service (--days 0 강제) 를 쓴다.");
}

NpcHost created;

try
{
    created = NpcHost.Create(options, Console.Out);
}
catch (Exception e) when (e is WorldDefinitionException or WorldStorageException)
{
    // 규칙 파일이나 상태 폴더의 문제다. 사람이 고칠 것이라 호출 스택은 도움이 되지 않는다.
    Console.Error.WriteLine($"world: {e.Message}");
    return 2;
}

await using NpcHost host = created;
progress?.Watch(() => host.TicksProcessed);

// ── 링크 결함 감시 (A-03) ────────────────────────────────────────
// Faulted 는 사람이 고쳐야 하는 상태다. 그대로 두면 소켓 태스크는 끝나고 틱 루프는 이벤트를
// 기다리며 영원히 블록되는데, 프로세스는 살아 있어 오케스트레이터가 재시작하지 않는다.
int exitCode = 0;

using var faultPolicy = new LinkFaultPolicy(
    options.OnLinkFault,
    options.FaultGraceSeconds,
    () => host.LinkRejectReason,
    (code, reason) =>
    {
        exitCode = code;
        Console.Error.WriteLine($"link-fault: {reason} (exit {code})");
        lifetime.Cancel();
    });

faultPolicy.Attach(host.Link);

host.Link.StateChanged += state => Console.Out.WriteLine($"link: {state}");

if (options.NoDashboard && options.HealthPort is null)
{
    int headless = await host.RunAsync(lifetime.Token, stopWeb: null, Console.Out);

    host.Report(Console.Out);
    return exitCode != 0 ? exitCode : headless;
}

// ContentRoot 기본값은 <b>작업 폴더</b>다. 그러면 wwwroot/dashboard.html 을 찾는 자리가
// "어디서 실행했는가"에 따라 달라져, 같은 빌드가 dotnet run 에서는 뜨고
// dll 을 직접 실행하면 /dashboard 가 404 가 된다. 실행 파일 폴더로 고정한다 —
// appsettings.json 도 출력 폴더에 있으므로 같이 안정된다.
WebApplicationBuilder builder = WebApplication.CreateBuilder(new WebApplicationOptions
{
    ContentRootPath = AppContext.BaseDirectory,
});

// --health-port 를 주면 프로브 전용 리스너를 하나 더 연다 (A-03).
// 대시보드·질의는 인증 뒤로 가고(A-06) 프로브만 무인증으로 남아야 하므로 포트를 가를 수 있다.
var bindings = new List<string>(2);

if (!options.NoDashboard)
{
    bindings.Add($"http://{options.Bind}:{options.Port}");
}

if (options.HealthPort is { } healthPort && healthPort != options.Port)
{
    bindings.Add($"http://{options.Bind}:{healthPort}");
}
else if (options.NoDashboard)
{
    bindings.Add($"http://{options.Bind}:{options.HealthPort ?? options.Port}");
}

builder.WebHost.UseUrls([.. bindings]);

// 로그는 형식이 갈린다 (A-05). 운영은 JSON 한 줄, 개발은 평문이다.
// ASP.NET 자체 로그는 여전히 Warning 이상만 — Information 을 켜면 요청마다 두 줄이 나온다.
builder.Logging.AddNpcLogging(options.LogFormat, LogLevel.Warning);

// 계측기 13종을 실제로 수집한다 (A-05). 아무도 수집하지 않으면 배선 비용을 내지 않는다.
builder.Services.AddNpcTelemetry(
    instanceId: $"{Environment.MachineName}:{options.Port}",
    otlpEndpoint: options.OtlpEndpoint is { } otlp ? new Uri(otlp) : null,
    prometheus: options.Prometheus);

WebApplication app = builder.Build();

// Prometheus 스크레이프 (A-05). 기존 /metrics JSON 은 그대로 둔다 —
// 대시보드가 그것을 쓰고, 브라우저 하나 띄우자고 수집기를 세울 이유가 없다.
if (options.Prometheus)
{
    app.MapPrometheusScrapingEndpoint(Telemetry.PrometheusRoute);
    Console.Out.WriteLine($"prometheus: http://{options.Bind}:{options.Port}{Telemetry.PrometheusRoute}");
}

// ── 헬스체크 (A-03) ─────────────────────────────────────────────
// --no-dashboard 여도 --health-port 를 주면 이 세 라우트만 뜬다.
app.MapGet(HealthEndpoints.LiveRoute, () => Probe(host.Live()));
app.MapGet(HealthEndpoints.ReadyRoute, () => Probe(host.Ready()));
app.MapGet(HealthEndpoints.StartupRoute, () => Probe(host.Startup()));

// ── 파일 감시 리로드 (A-07) ─────────────────────────────────────
// <b>개발용이다.</b> 운영은 POST /admin/reload 로 사람이 부른다 — 파일이 반쯤 쓰인
// 순간에도 워처는 깨어나고, 프리베이크가 2,880개를 쏟는 동안에는 수천 번 깨어난다.
using ReloadWatcher? watcher = options.Watch
    ? new ReloadWatcher(
        host.Reloader, options.ResolvePlanStore(), options.ResolveMasterData(), Console.Out)
    : null;

if (watcher is not null)
{
    Console.Out.WriteLine(
        $"watch: 경로 {watcher.WatchedPaths}개 · 조용해진 뒤 {ReloadWatcher.QuietMillis}ms 에 리로드");
}

if (options.NoDashboard)
{
    await app.StartAsync(CancellationToken.None);
    Console.Out.WriteLine($"health: http://{options.Bind}:{options.HealthPort}{HealthEndpoints.LiveRoute}");

    int probeOnly = await host.RunAsync(lifetime.Token, StopWeb, Console.Out);

    host.Report(Console.Out);
    return exitCode != 0 ? exitCode : probeOnly;
}

// ── 관리·질의 API 인증 (A-06) ──────────────────────────────────
// 토큰이 설정돼 있으면 상태를 읽고 바꾸는 라우트에 Bearer 를 요구한다.
// /healthz/* 와 /metrics/prometheus 는 무인증이다 — 오케스트레이터와 수집기가 토큰을
// 들고 다니게 하면 그 토큰이 사방에 퍼지고, 그 둘은 상태를 바꾸지 않는다.
var adminAuth = new AdminAuth(AdminAuth.TokenFromEnvironment());

// B-08 — SSE 연결 수 상한. 0 이면 스트림을 열지 않는다.
var streams = new StreamLimiter(options.QueryMaxStreams);
var world = new WorldEndpoints(host.Store, host.Data, host.ZoneStates,
    () => host.Clock.Current.Value);

if (adminAuth.Enabled)
{
    app.Use(async (context, next) =>
    {
        if (!AdminAuth.IsProtected(context.Request.Path))
        {
            await next(context);
            return;
        }

        int? status = adminAuth.Check(
            context.Request.Headers.Authorization.ToString(),
            context.Connection.RemoteIpAddress?.ToString() ?? "unknown");

        if (status is { } code)
        {
            context.Response.StatusCode = code;
            await context.Response.WriteAsJsonAsync(new { error = "unauthorized" });
            return;
        }

        await next(context);
    });

    Console.Out.WriteLine("admin-auth: Authorization: Bearer <NPC_ADMIN_TOKEN> 필요");
}

app.MapGet("/", () => Results.Redirect("/dashboard"));
app.MapGet("/status", () => host.Snapshot());
app.MapGet("/metrics", () => host.Metrics.Snapshot());
app.MapGet(WorldEndpoints.MapRoute, () => world.Map);
app.MapGet(WorldEndpoints.NpcsRoute, () => world.Npcs());
app.MapStandaloneWorld(host.World);
app.MapShards(host.World);

// NPC 추적 (T4-21). SoA 배열을 읽기만 하고 값을 복사해 나간다 — 틱 루프를 막지 않는다.
app.MapGet(NpcTraceEndpoint.Route, (int id) => host.Trace(id));

// ── 읽기 전용 질의 API (B-08) ───────────────────────────────────
//
// <b>링크가 아니라 HTTP 다.</b> N1(명령은 fire-and-forget)은 그대로다 — 게임서버가
// NPC 서버에 물어볼 수단이 구조적으로 없는 것은 옳은 설계이고, 그것을 흔들지 않으려고
// 질의를 링크 밖에 둔다. <b>런타임 게임 로직이 여기에 의존하면 안 된다.</b>
app.MapGet(QueryEndpoints.ListRoute, (
    string? zone, string? archetype, string? flag, string? status, int? limit, int? cursor) =>
    host.QueryNpcs(zone, archetype, flag, status, limit ?? QueryEndpoints.DefaultLimit, cursor ?? 0));

app.MapGet(QueryEndpoints.ContextRoute, (int id) => host.Context(id));

// 명세 (E-05). 툴 러너가 여기서 받아 이 서버를 부른다.
// docs/openapi.json 과 같은 내용이고, 그쪽은 OpenApiTests 가 만들고 대조한다.
app.MapGet(OpenApiCatalog.Route, () => Results.Text(
    OpenApiCatalog.Render(host.Version), "application/json; charset=utf-8"));
app.MapGet(QueryEndpoints.BucketsRoute, (string? state) => host.Buckets(state));

// 변경 스트림 (SSE). 1Hz · 바뀐 것만.
//
// <b>연결 수에 상한을 둔다.</b> 상한이 없으면 GM 도구를 여러 개 띄운 것만으로
// 응답 조립이 틱마다 수십 번 돈다 — 조회는 다른 스레드지만 CPU 는 같이 쓴다.
app.MapGet(QueryEndpoints.StreamRoute, async (HttpContext http, string? ids) =>
{
    if (!streams.TryEnter())
    {
        http.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
        await http.Response.WriteAsJsonAsync(new { error = "too many streams", limit = streams.Limit });
        return;
    }

    try
    {
        await QueryStream.RunAsync(http, host, ids, CancellationToken.None);
    }
    finally
    {
        streams.Exit();
    }
});

// 버킷 히트맵 원자료 (T4-22). W12 보고서 §6 "발견" 의 원자료라 CSV 로도 뽑을 수 있게 둔다 —
// /metrics 의 JSON 은 대시보드용이고, 이쪽은 T5-18 이 파일로 받아 가는 경로다.
app.MapGet("/heatmap.csv", () => Results.Text(
    host.HeatmapCsv(), "text/csv; charset=utf-8"));

// 대시보드 1차. docs/11 §10. 단일 HTML 이고 /metrics 를 폴링한다.
app.MapGet("/dashboard", () =>
{
    IFileInfo file = app.Environment.WebRootFileProvider.GetFileInfo("dashboard.html");

    return file.Exists
        ? Results.File(file.CreateReadStream(), "text/html; charset=utf-8")
        : Results.NotFound($"dashboard.html 이 없다: {app.Environment.WebRootPath}");
});

// ── 운영 제어 (A-11) ────────────────────────────────────────────
// 토큰이 설정돼 있거나 --dev-control 이면 연다. 앞의 미들웨어(A-06)가 인증을 보므로
// 여기서 다시 보지 않는다 — 두 곳에서 보면 한쪽만 고쳐지는 날이 온다.
//
// <b>이벤트 주입은 없다.</b> 그건 게임서버의 일이고, 여기서 같이 내면 세계가 두 번 밀린다.
if (adminAuth.Enabled || options.DevControl)
{
    var audit = new AuditLog(
        Path.Combine(options.ResolveSnapshotDir(), "audit.jsonl"), Console.Out);

    string Client(HttpContext context) =>
        context.Connection.RemoteIpAddress?.ToString() ?? "unknown";

    if (!adminAuth.Enabled)
    {
        app.Use(async (context, next) =>
        {
            if (AdminAuth.IsFromAnotherSite(context.Request))
            {
                context.Response.StatusCode = StatusCodes.Status403Forbidden;
                await context.Response.WriteAsJsonAsync(new { error = "cross-origin" });
                return;
            }

            await next(context);
        });
    }

    app.MapHandOff(host.World, audit, () => host.Clock.Current.Value);

    // 되돌릴 수 있다 (A-11). 예전에는 한 번 켜면 재기동뿐이었고 재기동은 상태 전손이었다.
    app.MapPost(AdminEndpoints.KillSwitchRoute, (
        HttpContext context, string? target, string? state, string? reason) =>
    {
        AdminResult result = AdminEndpoints.KillSwitch(
            host.Switches, audit, host.Clock.Current.Value, target, state, reason, Client(context));

        return result.Ok ? Results.Ok(result) : Results.BadRequest(result);
    });

    // 즉시 스냅샷 (A-01). 배포 직전에 손으로 한 장 떠 두는 용도다.
    app.MapPost(AdminEndpoints.SnapshotRoute, async (HttpContext context, string? reason) =>
    {
        if (host.Snapshots is not { } writer)
        {
            return Results.BadRequest(new AdminResult(
                false, "스냅샷이 꺼져 있다 (--snapshot-interval-s)", []));
        }

        SnapshotWriteResult written = await writer.CaptureNowAsync(
            TimeSpan.FromSeconds(10), CancellationToken.None);

        audit.Write(new AuditEntry(
            host.Clock.Current.Value, "snapshot", string.Empty, Client(context),
            reason ?? "(사유 없음)", written.Error ?? $"tick {written.Tick} · {written.Bytes}B"));

        return written.Error is null
            ? Results.Ok(new AdminResult(true, $"tick {written.Tick} · {written.Bytes}B", []))
            : Results.BadRequest(new AdminResult(false, written.Error, []));
    });

    // 무중단 리로드 (A-07). <b>트랜잭션이다</b> — 실패하면 아무것도 안 바뀐다.
    //
    // 로드·검증은 이 요청 스레드에서 돌고 틱 루프가 하는 일은 참조 읽기뿐이다.
    // 그래서 리로드가 느려도 틱은 안 밀린다 (AGENTS.md §2.1).
    app.MapPost(AdminEndpoints.ReloadRoute, (HttpContext context, string? scope, string? reason) =>
    {
        if (ReloadService.ParseScope(scope) is not { } parsed)
        {
            return Results.BadRequest(new AdminResult(
                false, $"scope 를 모른다: '{scope}'. planstore|content 중 하나다.", []));
        }

        ReloadResult result = host.Reloader.Reload(parsed);

        audit.Write(new AuditEntry(
            host.Clock.Current.Value, "reload", parsed.ToString(), Client(context),
            reason ?? "(사유 없음)", result.Detail));

        return result.Ok ? Results.Ok(result) : Results.BadRequest(result);
    });

    // 플레이어 기억 삭제 (D-03). <b>개인정보 요건이라 감사 로그에 반드시 남긴다</b> —
    // 지웠다는 사실 자체가 증빙이고, 지운 줄 수가 그 증빙의 내용이다.
    app.MapDelete(AdminEndpoints.ForgetPlayerRoute, async (
        HttpContext context, int player, string? reason) =>
    {
        if (host.Memory is not { } store)
        {
            return Results.BadRequest(new AdminResult(
                false, "기억 저장소가 꺼져 있다 (--memory)", []));
        }

        if (player <= 0)
        {
            return Results.BadRequest(new AdminResult(false, "player 는 1 이상이어야 한다", []));
        }

        int removed = await store.ForgetPlayerAsync(player, CancellationToken.None);
        await store.FlushAsync(CancellationToken.None);

        audit.Write(new AuditEntry(
            host.Clock.Current.Value, "memory.forget", player.ToString(CultureInfo.InvariantCulture),
            Client(context), reason ?? "(사유 없음)", $"{removed}줄 삭제"));

        return Results.Ok(new AdminResult(true, $"플레이어 {player} 의 기록 {removed}줄을 지웠다", []));
    });

    // 대역의 시계 (V2-405). 틱을 우리가 미는 회차에만 있다 — 게임서버가 붙으면 시간은 게임서버의 것이다.
    if (host.Play is { } play)
    {
        app.MapGet(AdminEndpoints.ClockRoute, () => play.View());
        app.MapPost(AdminEndpoints.ClockRoute, (HttpContext context, bool? run, int? speed, int? days, string? reason) =>
        {
            string? problem = play.Set(run, speed, days);
            PlayClockView now = play.View();

            audit.Write(new AuditEntry(
                now.Tick, "clock", $"run={run} speed={speed} days={days}", Client(context), reason ?? "(사유 없음)", problem ?? "ok"));

            return problem is null ? Results.Ok(now) : Results.BadRequest(new AdminResult(false, problem, []));
        });
    }

    // 호환: 예전 경로를 남긴다. 켜기만 하던 시절의 스크립트가 아직 있다.
    app.MapPost("/control/killswitch", (HttpContext context, string? target) =>
    {
        AdminResult result = AdminEndpoints.KillSwitch(
            host.Switches, audit, host.Clock.Current.Value, target, "on", "legacy", Client(context));

        return result.Ok ? Results.Ok(result) : Results.BadRequest(result);
    });

    Console.Out.WriteLine(
        $"admin: POST {AdminEndpoints.KillSwitchRoute}?target=T2|T1|PlanStore&state=on|off&reason=..."
        + $" · POST {AdminEndpoints.SnapshotRoute}"
        + $" · POST {AdminEndpoints.ReloadRoute}?scope=planstore|content"
        + $" · DELETE {AdminEndpoints.ForgetPlayerRoute}?player=N"
        + (host.Play is null ? string.Empty : $" · POST {AdminEndpoints.ClockRoute}?run=true|false&speed=N&days=N"));
}

await app.StartAsync(CancellationToken.None);
Console.Out.WriteLine($"dashboard: http://{options.Bind}:{options.Port}/dashboard");

host.World?.StartShards();

int shutdownCode = await host.RunAsync(lifetime.Token, StopWeb, Console.Out);

host.Report(Console.Out);

return exitCode != 0 ? exitCode : shutdownCode;

// 종료 시퀀스 5단계 — 웹 호스트를 세운다 (A-02).
async Task<string> StopWeb(TimeSpan budget)
{
    using var deadline = new CancellationTokenSource(budget);

    await app.StopAsync(deadline.Token);
    return "웹 호스트 정지";
}

// 프로브 응답. fail 만 503 이고 나머지는 200 이다 — degraded 에 503 을 주면
// 오케스트레이터가 "돌고는 있지만 완전하지 않은" 인스턴스를 로테이션에서 빼 버린다.
static IResult Probe(HealthReport report) =>
    Results.Json(report, statusCode: HealthEndpoints.StatusCode(report));

/// <summary>
/// 조립된 NPC 서버 한 벌. docs/11 §11.
///
/// <b>Sim 은 틱 루프와 다른 스레드에서 돈다.</b> 게임서버 대역의 이벤트 채널은 단일 기록자라
/// 틱 루프가 <c>FlushAsync</c> 중에 직접 <c>ApplyCommand</c> 를 부르면 기록자가 둘이 된다.
/// 명령은 <see cref="CommandRing"/> 을 거쳐 드라이버 쪽에서 적용한다 — 실제 게임서버가
/// 자기 스레드에서 수신 패킷을 처리하는 것과 같은 모양이고, 덤으로 할당이 0 이다.
/// </summary>
internal sealed class NpcHost : IAsyncDisposable
{
    /// <summary>드라이버가 틱 루프보다 앞설 수 있는 틱 수. 1 이면 사실상 락스텝이다.</summary>
    private const int MaxLeadTicks = 1;

    private readonly HostOptions _options;
    private readonly IGameServerLink _link;
    private readonly NpcServerLoop _loop;
    private readonly GameClock _clock;
    private readonly PlanExecutor _executor;
    private readonly CognitionScheduler _cognition;
    private readonly InterruptMatcher _interrupts;
    private readonly ReplanQueue _replanQueue;
    private readonly NpcStore _store;
    private readonly PlanStore _plans;
    private readonly MasterDataSet _data;
    private readonly ZoneStateTable _zoneStates;
    private readonly NpcMeter _meter;
    private readonly SimDriver? _driver;
    private readonly NullGameServerLink? _nullLink;

    /// <summary>
    /// 소켓 링크. <c>--link tcp</c>(와 그것을 감싼 <c>--link record</c>)일 때만 있다.
    ///
    /// <b>이것을 따로 들고 있어야 하는 이유.</b> 접속·재접속 루프는 <c>IGameServerLink</c> 에
    /// 없는 동작이라(계약이 <c>Enqueue</c>·<c>FlushAsync</c>·<c>Events</c> 뿐이다 — docs/02 §1)
    /// 누군가는 구체 타입으로 <c>RunAsync</c> 를 돌려야 한다. <c>--link record</c> 는
    /// 데코레이터라 <see cref="_link"/> 로는 안쪽 소켓에 닿을 수 없다.
    /// </summary>
    private readonly TcpGameServerLink? _tcp;
    private readonly TierWiring _tiers;
    private readonly KillSwitchState _switches;
    private readonly long _totalTicks;
    private readonly SnapshotWriter? _snapshots;
    private readonly TickSyncWatchdog _tickSync;
    private readonly IAlarmSink _alarms;

    private NpcHost(
        HostOptions options,
        IGameServerLink link,
        NpcServerLoop loop,
        NpcRuntimeCore core,
        NpcMeter meter,
        SimDriver? driver,
        NullGameServerLink? nullLink,
        TcpGameServerLink? tcp,
        long totalTicks,
        NpcRoster roster,
        TierWiring tiers,
        KillSwitchState switches,
        SnapshotWriter? snapshots,
        IAlarmSink alarms)
    {
        _options = options;
        _link = link;
        _loop = loop;
        Core = core;
        _clock = core.Clock;
        _executor = core.Executor;
        _cognition = core.Cognition;
        _interrupts = core.Interrupts;
        _replanQueue = core.ReplanQueue;
        _store = core.Store;
        _plans = core.Plans;
        _data = core.Data;
        _zoneStates = core.ZoneStates;
        _meter = meter;
        _tcp = tcp;
        _driver = driver;
        _nullLink = nullLink;
        _totalTicks = totalTicks;
        _tiers = tiers;
        _switches = switches;
        _snapshots = snapshots;
        _alarms = alarms;
        Roster = roster;

        // TickSync 워치독 (A-10). 게임서버가 틱을 멈추면 NPC 서버는 조용히 얼어붙는다.
        _tickSync = new TickSyncWatchdog(
            _clock,
            options.TickSyncStallSeconds,
            message => alarms.Raise(new AlarmPayload(
                AlarmKind.TickSyncStalled, AlarmSeverity.Critical, "tick-sync", message)),
            held: () => Play?.Held == true);

        // 게임서버가 알려준 시각을 시계에 예약한다 (A-10). 반영은 틱 경계에서 한다.
        //
        // <b>게임서버 값이 스냅샷보다 세다.</b> 세계를 미는 것은 게임서버이고,
        // NPC 서버가 다른 시각을 들고 있으면 스케줄 전체가 어긋난다.
        if (tcp is { } socket)
        {
            socket.StateChanged += state =>
            {
                if (state == Npc.Contracts.LinkState.Connected)
                {
                    _clock.RequestOrigin(socket.StartTick, socket.StartGameMinuteOfDay);
                }

                // 상태 전이는 그 자체가 사건이다 (A-05). 쿨다운이 같은 상태의 반복을 접는다.
                alarms.Raise(new AlarmPayload(
                    AlarmKind.LinkState,
                    state is Npc.Contracts.LinkState.Faulted or Npc.Contracts.LinkState.Degraded
                        ? AlarmSeverity.Critical
                        : AlarmSeverity.Info,
                    state.ToString(),
                    $"링크 상태 {state}" + (socket.RejectCode != LinkRejectCode.None
                        ? $" — {socket.RejectCode}"
                        : string.Empty)));
            };
        }
    }

    /// <summary><c>TickSync</c> 워치독 (A-10). 계측·테스트가 읽는다.</summary>
    public TickSyncWatchdog TickSync => _tickSync;

    /// <summary>경보 싱크 (A-05). 호스트 안의 모든 경보가 여기로 모인다.</summary>
    public IAlarmSink Alarms => _alarms;

    /// <summary>이 호스트가 돌리는 NPC 수. <b><c>--npcs</c> 가 아니라 로스터가 정한다</b> — <c>--zone</c> 이 줄인다.</summary>
    public int Npcs => Roster.Count;

    /// <summary>
    /// 이 호스트가 보는 NPC 집합. <b>해시가 핸드셰이크에 실린다</b> (docs/20 §5.5).
    ///
    /// 밖에서 읽을 수 있어야 하는 이유는 진단이다 — 연결이 <c>RosterMismatch</c> 로 거절될 때
    /// 양쪽 해시를 나란히 놓고 볼 수 없으면 원인을 존 필터까지 되짚기 어렵다.
    /// </summary>
    public NpcRoster Roster { get; }

    /// <summary>틱 루프. 게이트 러너가 통계를 읽는다.</summary>
    public NpcServerLoop Loop => _loop;

    /// <summary>
    /// 조립된 링크. 결정론 테스트가 재생 결과(<c>ReplayGameServerLink.Commands</c>)를 읽는다 —
    /// 재생은 명령을 파일로 내보내지 않고 메모리에만 모으기 때문이다.
    /// </summary>
    public IGameServerLink Link => _link;

    /// <summary>게임서버 대역. Loopback·Record 일 때만 있다.</summary>
    public SimDriver? Driver => _driver;

    /// <summary>계측. /metrics 와 게이트 러너가 읽는다.</summary>
    public NpcMeter Metrics => _meter;

    /// <summary>재계획 티어 한 벌. 부하 하네스가 워커·예산 통계를 읽는다 (T4-15).</summary>
    public TierWiring Tiers => _tiers;

    /// <summary>
    /// 킬스위치 상태. <c>--dev-control</c> 의 <c>POST /control/killswitch</c> 가 여기에 쓴다.
    /// <b>한 번 켜지면 꺼지지 않는다</b> — 되돌리려면 재기동한다.
    /// </summary>
    public KillSwitchState Switches => _switches;

    /// <summary>NPC 상태. 측정 하네스가 읽는다 — <b>쓰지 않는다</b> (T4-17·T4-21).</summary>
    public NpcStore Store => _store;

    /// <summary>지도 API가 읽는 마스터데이터.</summary>
    public MasterDataSet Data => _data;

    /// <summary>지도 API가 읽는 존 상태.</summary>
    public ZoneStateTable ZoneStates => _zoneStates;

    /// <summary>
    /// 플랜 스토어. <b>어느 회차의 플랜이 올라왔는지</b>를 밖에서 세려고 연다 (C-03).
    /// 측정·테스트가 읽는다 — 쓰지 않는다.
    /// </summary>
    public PlanStore Plans => _plans;

    /// <summary>재계획 큐. 가중치 A/B 가 유입·처리량을 읽는다 (T4-17).</summary>
    public ReplanQueue ReplanQueue => _replanQueue;

    /// <summary>인지 스캐너. 어느 가중치로 돌았는지 리포트에 적을 때 읽는다.</summary>
    public CognitionScheduler Cognition => _cognition;

    /// <summary>게임 시계.</summary>
    public GameClock Clock => _clock;

    /// <summary>
    /// 틱 루프 생존 계측 (A-03). 헬스 엔드포인트가 읽는다.
    ///
    /// 조립 시점에 루프에 붙이므로 프로세스 수명 내내 같은 인스턴스다.
    /// </summary>
    public HealthProbe Probe { get; } = new();

    /// <summary>
    /// 링크가 <c>Connected</c> 여야 하는 회차인가 (A-03).
    ///
    /// 루프백·널·재생은 소켓이 없으므로 readiness 에서 링크를 보지 않는다 —
    /// 그 회차에서 링크를 요구하면 프로브가 영원히 503 이다.
    /// </summary>
    public bool LinkRequired => _tcp is not null;

    /// <summary>핸드셰이크 거절 사유. 없으면 null. <c>/healthz/ready</c> 본문에 실린다.</summary>
    public string? LinkRejectReason =>
        _tcp is { RejectCode: not LinkRejectCode.None } tcp ? tcp.RejectCode.ToString() : null;

    /// <summary>
    /// 로드가 끝났는가. 조립이 끝난 시점에 참이다 — <see cref="Create"/> 가 마스터데이터와
    /// 플랜 스토어를 동기로 읽고 나서야 인스턴스를 돌려주기 때문이다.
    /// </summary>
    public bool Loaded => true;

    /// <summary>스냅샷 복원 판정 (A-01). 기동 중에 채워진다.</summary>
    public RestoreResult Restore { get; init; }

    /// <summary>스냅샷 복원 판정을 사람 말로.</summary>
    public string RestoreDetail => Restore.Detail.Length == 0 ? "복원 대상 없음 (시드로 기동)" : Restore.Detail;

    /// <summary>주기 스냅샷 쓰기 (A-01). 꺼져 있으면 null.</summary>
    public SnapshotWriter? Snapshots => _snapshots;

    /// <summary>마지막 종료 시퀀스 (A-02). 테스트가 단계 순서를 읽는다.</summary>
    public HostShutdown? LastShutdown { get; private set; }

    /// <summary>경보 웹훅 (A-05). 없으면 null. 종료 시 큐를 비운다.</summary>
    internal WebhookAlarmSink? Webhook { get; init; }

    /// <summary>벽시계 청구 캡 (C-02). 꺼져 있어도 인스턴스는 있다.</summary>
    public BillingGuard Billing { get; init; } = null!;

    /// <summary>
    /// 기억·관계 저장소 (D-03). <c>--memory</c> 를 안 주면 null 이다.
    ///
    /// <b>호스트는 쓰기까지 든다</b> — 삭제 API(개인정보 요건)와 종료 시 <c>Flush</c> 때문이다.
    /// 재계획 워커에는 <c>IMemoryReader</c> 로만 준다: 타입이 곧 권한이다.
    /// </summary>
    public IMemoryStore? Memory { get; init; }

    /// <summary>결정 기록. <c>--decisions</c> 가 없으면 null.</summary>
    public DecisionRecorder? Decisions { get; init; }

    /// <summary>이 회차의 프리픽스 해시. 회차 요약에 적는다.</summary>
    public string PrefixSha256 { get; init; } = string.Empty;

    /// <summary>이 회차의 로스터 해시. 회차 요약에 적는다.</summary>
    public string RosterHash { get; init; } = string.Empty;

    /// <summary>기동 때 올린 플랜 묶음. 회차 요약에 적는다. 요약을 안 쓰면 재지 않는다.</summary>
    public PlanSetStamp? PlanSet { get; init; }

    /// <summary>독립 세계. <c>--world</c> 를 안 주면 null 이고 대역의 규칙 그대로다.</summary>
    public StandaloneWorld? World { get; init; }

    /// <summary>되살려 이어 도는 회차가 시작한 틱. 처음부터 도는 회차는 0 이다.</summary>
    public long StartTick { get; init; }

    /// <summary>조립된 런타임. 테스트가 가짜 모델을 물릴 때 쓴다.</summary>
    internal NpcRuntimeCore Core { get; }

    /// <summary>처리한 틱 수. 다른 스레드에서 읽어도 된다 — 조금 늦은 값일 뿐이다.</summary>
    public long TicksProcessed => _loop.TicksProcessed;

    /// <summary>
    /// 대역의 시계. 틱을 우리가 미는 회차에만 있다 — 게임서버가 붙으면 시간은 게임서버의 것이고,
    /// 재생은 기록에 있는 틱을 그대로 돈다.
    /// </summary>
    public PlayClock? Play { get; init; }

    /// <summary>
    /// 무중단 리로드 (A-07). <c>POST /admin/reload</c> 와 <c>--watch</c> 가 부른다.
    ///
    /// <b>여기 있는 것은 서비스뿐이고 틱 루프는 이것을 모른다</b> — 교체는 참조 쓰기라
    /// 루프가 다음 스텝 경계에서 새 플랜을 본다 (AGENTS.md §2.1·§2.6).
    /// </summary>
    public ReloadService Reloader { get; init; } = null!;

    /// <summary>
    /// 릴리스 버전 (A-09). <c>MAJOR.MINOR.PATCH+메타</c>.
    ///
    /// 어셈블리 정보 버전은 빌드가 정하고(태그 → <c>VersionPrefix</c>), 마스터데이터
    /// <c>content_hash</c> 앞 8자리를 메타로 붙인다 — <b>같은 바이너리라도 다른 콘텐츠면
    /// 다른 버전이다</b>. 장애 대응에서 "어느 데이터로 떠 있나" 가 먼저 필요하다.
    /// </summary>
    public string Version =>
        $"{HostVersion.Assembly}+md.{Head(_data.ContentHash)}";

    private static string Head(string hash) => hash.Length <= 8 ? hash : hash[..8];

    /// <summary>liveness 판정.</summary>
    public HealthReport Live() =>
        HealthEndpoints.Live(Probe, _options.LiveStallSeconds * 1_000L);

    /// <summary>readiness 판정. 틱 진행 관측을 겸한다.</summary>
    public HealthReport Ready()
    {
        Probe.Observe(_clock.Current.Value);

        return HealthEndpoints.Ready(
            Probe,
            Loaded,
            _link.State,
            LinkRequired,
            _options.ReadyTickStallSeconds * 1_000L,
            LinkRejectReason);
    }

    /// <summary>startup 판정.</summary>
    public HealthReport Startup() => HealthEndpoints.Startup(Loaded, restoreDecided: true, RestoreDetail);

    /// <summary>
    /// TCP 링크를 만든다. docs/20 §10.3.
    ///
    /// <b>핸드셰이크에 실을 값 넷을 여기서 채운다</b> — 프로토콜 버전은 링크가, 나머지 셋은
    /// 우리가 안다. 게임서버가 하나라도 다른 값을 보내면 연결이 거절되고
    /// <c>Faulted</c> 로 간다 (docs/20 §5.5). <b>우회 옵션은 없다.</b>
    /// </summary>
    private static TcpGameServerLink TcpLink(
        HostOptions options, MasterDataSet data, string rosterHash, int npcCount, ulong zoneMask)
    {
        // 비밀·인증서 비밀번호는 환경변수로만 온다 (A-06). 인자는 ps 에 보이고
        // 파일은 이미지에 굽힌다.
        byte[] secret = [];

        if (Environment.GetEnvironmentVariable("NPC_LINK_SECRET") is { Length: > 0 } hex)
        {
            if (!LinkAuth.TryParseSecret(hex, out secret, out string? secretError))
            {
                throw new ArgumentException($"NPC_LINK_SECRET: {secretError}", nameof(options));
            }
        }

        var linkOptions = new TcpLinkOptions
        {
            Host = options.GameServerHost,
            Port = options.GameServerPort,
            TimeScale = options.TimeScale,
            NpcCount = npcCount,
            MasterData = WireHash.FromHex(data.ContentHash),
            MasterDataStructural = WireHash.FromHex(data.StructuralHash),
            MasterDataContent = WireHash.FromHex(data.ContentHash),
            Roster = WireHash.FromHex(rosterHash),
            Secret = secret,
            RequireAuth = options.RequireLinkAuth,
            Tls = options.LinkTls,
            TlsHost = options.LinkTlsHost,
            ClientCertificatePath = options.LinkCertificate,
            ClientCertificatePassword = Environment.GetEnvironmentVariable("NPC_LINK_CERT_PASSWORD"),

            // A-08 — 게임서버가 다른 샤드로 붙으면 거절한다. 0/0 이면 단일 샤드라 오늘과 같다.
            ShardId = (ushort)options.Shard,
            ZoneMask = zoneMask,
        };

        // 평문이면 링크가 스스로 소켓을 연다. TLS 면 생성기를 끼운다 —
        // 링크 본문은 스트림이 무엇인지 모른 채 그대로 돈다.
        return options.LinkTls == LinkTlsMode.Off
            ? new TcpGameServerLink(linkOptions)
            : new TcpGameServerLink(linkOptions, new TlsStreamFactory(linkOptions).ConnectAsync);
    }

    /// <summary>옵션대로 전부 조립한다. 기동 시 1회.</summary>
    public static NpcHost Create(HostOptions options, TextWriter log)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(log);

        string masterDataDir = options.ResolveMasterData();
        MasterDataSet data = MasterDataLoader.Load(masterDataDir);

        // 파생물이 낡았으면 경고한다 (F-04). 기동을 막지 않는 이유는, 낡은 거리표로도
        // 개발 중에는 돌려 봐야 하기 때문이다 — 다만 조용히 넘기면 그 상태를 아무도 모른다.
        foreach (Npc.MasterData.Authoring.DerivedStatus stale in data.StaleArtifacts)
        {
            log.WriteLine($"경고 파생물 {stale}");
        }

        // D-02 · V14 — 로컬라이즈 누락은 <b>경고다</b>. 표시 계층이라 기동을 막지 않는다 —
        // 막으면 문구 하나 빠진 것으로 서버가 안 뜨고, 그러면 사람이 이 검사를 꺼 버린다.
        foreach (LocalizationTable locale in data.Locales)
        {
            string line = locale.Describe(data);

            log.WriteLine(locale.Missing(data).IsEmpty ? $"locale: {line}" : $"경고 locale {line}");
        }

        string instancePath = Path.Combine(masterDataDir, "npc_instances.json");
        NpcInstanceTable instances = NpcInstanceTable.Load(instancePath, data);

        // ── 로스터 · 런타임 (Npc.Hosting) ─────────────────────────
        // 조립 본체는 SDK 와 같이 쓴다. 여기 남는 것은 서비스만의 것 — 프롬프트, 복원, 링크 선택,
        // 재계획 티어, 경보, 계측, 스냅샷이다.
        RosterPlan rosterPlan = RosterPlan.Select(
            new RosterRequest
            {
                Npcs = options.Npcs,
                Zones = options.Zones,

                // 나눠 맡는 독립 세계는 모든 샤드가 전원을 안다. 누가 누구를 맡는지는 저널이 정하고 바뀐다 (DESIGN.md §10.14).
                Shard = options.WorldPeers.IsEmpty ? options.Shard : 0,
                ShardsPath = options.Shard == 0 || !options.WorldPeers.IsEmpty ? null : options.ResolveShards(),
                DynamicRoster = options.DynamicRoster,
                Capacity = options.NpcCapacity,
            },
            data, instances, log);

        NpcRoster roster = rosterPlan.Roster;
        int npcs = roster.Count;
        ulong zoneMask = rosterPlan.ZoneMask;
        string rosterHash = rosterPlan.Hash;

        // C-03 — 프리픽스는 여기서 한 번만 조립한다. 예전에는 세 곳에서 각각 조립했는데
        // 그것은 같은 값을 세 번 만드는 일이고(11,967 토큰짜리 문자열이다) 기동을 느리게 한다.
        PromptPrefix prefix = PromptPrefix.Build(data, masterDataDir);
        PromptManifest promptManifest = PromptManifest.Load(
            Path.Combine(masterDataDir, PromptPrefix.PromptFolderName));

        if (promptManifest.IsMissing)
        {
            log.WriteLine(
                $"warn: {PromptManifest.FileName} 이 없다. 프롬프트 버전이 "
                + $"'{PromptManifest.UnknownVersion}' 로 기록된다 — 되돌릴 좌표가 SHA 뿐이다.");
        }

        if (!Weights.TryParse(options.Weights, out Weights weights))
        {
            throw new ArgumentException(
                $"--weights '{options.Weights}' 를 모른다. "
                + $"있는 것: {string.Join(", ", Weights.AbSets.Select(s => s.Name))}",
                nameof(options));
        }

        PlanStoreBoot planBoot = PlanStoreBoot.Load(
            new PlanStoreRequest
            {
                Root = options.ResolvePlanStore(),
                Prompt = new PromptStamp(prefix.Sha256, promptManifest.PromptVersion, prefix.Text),
                PlanStoreSha = options.PlanStoreSha,
                NoLlm = options.NoLlm,
            },
            data, log);

        // 독립 세계 (--world). 런타임보다 먼저 연다 — 저널이 끝난 틱에서 시드해야 하기 때문이다.
        StandaloneWorld? world = StandaloneWorld.Open(options, data, roster, log);
        world?.JoinShards(options, data);

        if (world is not null && options.WorldPeers.IsEmpty && (options.Shard != 0 || !options.Zones.IsEmpty))
        {
            log.WriteLine(
                $"warn: --zone · --shard 로 고른 주민 {roster.Count}명만으로 닫힌 경제가 돈다. "
                + "나머지 주민의 일과 소비는 없다. 세계 하나를 나눠 맡기려면 --world-peers 를 쓴다.");
        }

        NpcRuntimeCore core = NpcRuntimeCore.Build(
            data,
            rosterPlan,
            planBoot,
            new RuntimeCoreOptions
            {
                TimeScale = options.TimeScale,
                InitialHour = options.StartHour,
                Weights = weights,
                ScanCap = options.ScanCap,
                NpcWorkers = options.NpcWorkers,
                DynamicRoster = options.DynamicRoster,
                StartTick = world?.StartTick ?? 0,
            });

        PlanStore plans = core.Plans;
        NpcStore store = core.Store;
        GameClock clock = core.Clock;
        ZoneStateTable zoneStates = core.ZoneStates;

        // ── 스냅샷 복원 (A-01) ────────────────────────────────────
        // 조건(형식 버전·마스터데이터 해시·로스터 해시·NPC 수)이 전부 맞을 때만 덮는다.
        var restorer = new SnapshotRestorer(
            store, clock, zoneStates, core.Correlations, core.IndividualPlans, data);

        // 독립 세계가 있으면 짝이 맞는 스냅숏이 둘 다 있을 때만 되살린다. 고르는 것은 세계다 (docs/index.html#manual-design §10.5).
        string? paired = world?.RuntimeSnapshot(options.ResolveSnapshotDir());

        RestoreResult restore = restorer.TryRestore(
            world is null ? options.Restore : paired is null ? RestoreMode.None : RestoreMode.File,
            paired ?? (options.Restore == RestoreMode.File ? options.RestorePath! : options.ResolveSnapshotDir()),
            data.ContentHash,
            rosterHash,
            prefix.Sha256,
            log);

        log.WriteLine($"restore: {restore.Detail}");

        world?.Resume(restore.Restored);

        // ── 링크 · 게임서버 대역 ──────────────────────────────────
        SimDriver? driver = null;
        NullGameServerLink? nullLink = null;
        TcpGameServerLink? tcp = null;
        IGameServerLink link;

        switch (options.Link)
        {
            case LinkKind.Null:
                nullLink = new NullGameServerLink();
                link = nullLink;
                break;

            case LinkKind.Replay:
                link = ReplayGameServerLink.Load(options.TracePath!);
                break;

            case LinkKind.Tcp:
                // 대역을 만들지 않는다 — Replay 와 같은 경로다. 세계를 미는 것은 게임서버이고
                // 우리는 이벤트를 받아 명령을 낼 뿐이다 (docs/20 §10.3).
                link = tcp = TcpLink(options, data, rosterHash, roster.Count, zoneMask);
                break;

            case LinkKind.Record:
            {
                // 데코레이터라 안쪽이 무엇이든 감싼다. --link record --gs-port ... 조합이면
                // 소켓으로 받은 이벤트 열을 그대로 기록해 나중에 --link replay 로 재생할 수 있다.
                IGameServerLink inner;

                if (options.UsesGameServer)
                {
                    inner = tcp = TcpLink(options, data, rosterHash, roster.Count, zoneMask);
                }
                else
                {
                    driver = SimDriver.Create(options, data, roster.Npcs);
                    inner = driver.Link;
                }

                string path = options.TracePath ?? Path.Combine("artifacts", "link.jsonl");
                Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
                link = new RecordingGameServerLink(inner, path);
                break;
            }

            case LinkKind.Loopback:
            default:
                driver = SimDriver.Create(options, data, roster.Npcs);
                link = driver.Link;
                break;
        }

        // 킬스위치를 실제 티어에 결선한다 (docs/15 §4).
        //
        // 같은 상태를 셋이 읽는다 — PlanStore·티어 라우터(TieredPlanCompiler)·재계획 워커.
        // 라우터 쪽은 아래 TierWiring.Build 에 넘긴다. --tier none 이면 라우터가 없으므로
        // 실제로 끊기는 것은 PlanStore 하나다.
        //
        // <b>대역이 없어도 만든다</b> (T6-13). 예전에는 driver 가 null 이면 상태 자체가 없어서
        // --link tcp 에서는 시나리오의 KillSwitch 줄도 --dev-control 도 끊을 대상이 없었다.
        // 대역이 있으면 그 시나리오가 쓰는 상태를 그대로 물려받아 <b>한 상태를 둘이 본다</b>.
        // 아무도 발동하지 않으면 전부 켜진 상태 그대로라 기존 동작과 같다.
        if (world is not null)
        {
            driver!.Attach(world);
            world.TakeDesk();
        }
        else if (restore.Restored)
        {
            driver?.Resume(store, restore.Tick);
        }

        KillSwitchState switches = driver?.Scenario.Switches ?? new KillSwitchState();

        plans.Switches = switches;

        // 이어 도는 회차가 시작하는 틱. 새로 시드했으면 0 이다. --days 는 여기서부터 센다.
        long startTick = world?.StartTick ?? restore.Tick;
        long totalTicks = options.Days == 0 ? 0 : clock.TicksForGameDays(options.Days) + startTick;

        NpcServerLoop loop = core.Connect(link, totalTicks);

        // ── 결정 기록 (--decisions) ──────────────────────────────
        // 켜지 않으면 링이 없고 틱 루프는 null 검사만 한다. 복원까지 끝난 뒤에 붙인다 —
        // 붙이는 순간의 플랜이 각 NPC 의 시작 플랜으로 적힌다.
        DecisionRecorder? decisions = null;

        if (options.DecisionsPath is { } decisionsPath)
        {
            var ring = new DecisionRing(store, plans, core.Correlations);

            decisions = new DecisionRecorder(ring, decisionsPath, data, store, plans, core.Interrupts, options, log);
            loop.Decisions = ring;

            log.WriteLine($"decisions: {decisions.Path}");
        }

        // ── 경보 싱크 (A-05) ─────────────────────────────────────
        // 텍스트가 기본이고 웹훅은 있으면 덧붙인다. 쿨다운이 바깥을 감싼다 —
        // 억제는 싱크마다가 아니라 사건마다여야 한다.
        var textAlarms = new TextAlarmSink(log);
        IAlarmSink alarmTarget = textAlarms;

        WebhookAlarmSink? webhook = null;

        if (options.AlarmWebhook is { } webhookUrl)
        {
            webhook = new WebhookAlarmSink(new Uri(webhookUrl), textAlarms);
            alarmTarget = new CompositeAlarmSink(textAlarms, webhook);

            log.WriteLine($"alarm-webhook: {webhookUrl}");
        }

        var alarms = new CooldownAlarmSink(alarmTarget, options.AlarmCooldownSeconds);

        if (world is not null)
        {
            world.OnFault = reason => alarms.Raise(new AlarmPayload(
                AlarmKind.SnapshotFailed, AlarmSeverity.Critical, "world",
                $"세계 저장소가 고장났다 — {reason}. 지금부터 경제 명령을 전부 거절한다"));
        }

        // ── 기억·관계 저장소 (D-03) ──────────────────────────────
        // 켜지 않으면 null 이고 서픽스에 relationship_band 가 실리지 않는다.
        // <b>쓰기 주체는 우리가 아니다</b> — 게임서버·대화 서비스가 쓰고 우리는 읽는다.
        IMemoryStore? memory = null;

        if (options.MemoryDir is { Length: > 0 } memoryDir)
        {
            FileMemoryStore opened = FileMemoryStore.Open(memoryDir);
            memory = opened;

            string ttl = options.MemoryTtlDays == 0
                ? "보존 무제한"
                : $"보존 {options.MemoryTtlDays} 게임일";

            log.WriteLine(
                $"memory: {opened.Path} · 관계 {opened.RelationshipCount} · "
                + $"기억 {opened.EpisodeCount} · {ttl}"
                + (opened.Loaded ? string.Empty : " (새 파일)"));
        }

        // ── 재계획 티어 (docs/14 §4). --tier 가 결정한다 ──
        TierWiring tiers = TierWiring.Build(
            options, data, masterDataDir, store, plans, core.ReplanQueue, core.Handoff, core.ReplanSnapshots,
            core.IndividualPlans, core.Swapper, zoneStates, clock, log, switches, alarms, memory,
            decisions is null ? null : decisions.OnReplanResult,
            world is null ? null : new DecisionReplanSource(core));

        if (world is not null)
        {
            world.Proposals = tiers.Decisions;
        }

        var meter = new NpcMeter(
            store, core.Bands, plans, core.ReplanQueue, core.Cognition, core.Interrupts, link, loop, clock, data,
            tiers.Stats, new CacheMetrics(plans, core.IndividualPlans), tiers);

        // 킬스위치 스케줄이 계측기를 감싼다 (T6-13 · docs/20 §11.4).
        // --link tcp 에서 이벤트를 내는 것은 게임서버이고, 우리는 KillSwitch 줄만 본다.
        //
        // Npc.Runtime 에 훅을 넣지 않았다 — ITickObserver 라는 이음매가 이미 있었다.
        // 대역이 도는 모드에서는 ScenarioRunner 도 같은 줄을 보지만, Fire 는 멱등이라(N7)
        // 두 번 끊겨도 상태가 같다.
        var killSwitches = KillSwitchSchedule.Load(options.Scenario, data, switches, meter);

        loop.Observer = killSwitches;
        loop.Phases = meter;

        // ── 스냅샷 쓰기 (A-01) ───────────────────────────────────
        // 틱 루프는 그림자 버퍼로 복사만 한다. 파일은 별도 스레드가 쓴다.
        SnapshotWriter? snapshotWriter = null;

        if (options.SnapshotEnabled)
        {
            var port = new SnapshotPort
            {
                Buffer = new ShadowBuffer(store.Count, store.InventoryStride, zoneStates.Capacity),
                Store = store,
                Zones = zoneStates,
                Correlations = core.Correlations,
                Individuals = core.IndividualPlans,
            };

            loop.Snapshots = port;

            string prefixHash = prefix.Sha256;
            string snapshotDir = options.ResolveSnapshotDir();

            snapshotWriter = new SnapshotWriter(
                port,
                snapshotDir,
                options.SnapshotIntervalSeconds,
                options.SnapshotKeep,
                () => new SnapshotHeader(
                    SnapshotFile.FormatVersion,
                    port.Buffer.Tick,
                    port.Buffer.SyncedTick,
                    port.Buffer.Count,
                    store.InventoryStride,
                    zoneStates.Capacity,
                    port.Buffer.NextCorrelation,
                    data.ContentHash,
                    rosterHash,
                    prefixHash),
                () => IndividualPlanCapture.From(port.Buffer),
                result =>
                {
                    meter.OnSnapshotWritten(result);

                    if (result.Error is { } error)
                    {
                        alarms.Raise(new AlarmPayload(
                            AlarmKind.SnapshotFailed, AlarmSeverity.Critical, "snapshot",
                            $"스냅샷 실패 — {error}. 상태 손실 창이 주기보다 커진다"));
                    }
                });

            meter.Snapshots = snapshotWriter;

            log.WriteLine(
                $"snapshot: {snapshotDir} · 주기 {options.SnapshotIntervalSeconds}s · 보존 {options.SnapshotKeep}");
        }

        // 벽시계 청구 캡 (C-02). ReplanBudget 의 틱 기준 하루는 배속 회차에서
        // 실제 청구일 하루에 여러 번 리셋된다 — 이것은 그것을 우회하지 않고 더한다.
        var billing = new BillingGuard(
            switches, alarms, options.BillingCapUsd, options.BillingResetHour);

        if (billing.Enabled)
        {
            log.WriteLine(
                $"billing-guard: 벽시계 하루 ${options.BillingCapUsd:0.##} "
                + $"(리셋 UTC {options.BillingResetHour:00}시)");
        }

        var host = new NpcHost(
            options, link, loop, core, meter, driver, nullLink, tcp, totalTicks, roster, tiers, switches, snapshotWriter, alarms)
        {
            Restore = restore,
            Webhook = webhook,
            Billing = billing,
            Memory = memory,
            Decisions = decisions,
            PrefixSha256 = prefix.Sha256,
            RosterHash = rosterHash,
            PlanSet = options.ReportPath is null ? null : PlanStoreIo.StampOf(plans, data),
            World = world,
            StartTick = startTick,
            Play = driver is null && nullLink is null
                ? null
                : new PlayClock(startTick, clock.TicksPerGameDay, options.TimeScale, options.StartHour, options.MaxSpeed),

            // A-07 — 리로드는 기동 때 읽은 것과 같은 경로·같은 프리픽스를 다시 읽는다.
            // 프리픽스를 여기서 다시 만들지 않는 것이 핵심이다: 다시 만들면 그 사이에 바뀐
            // archetypes.json 이 조용히 새 SHA 를 만들고, 올라간 플랜과 기록된 회차가 어긋난다.
            Reloader = new ReloadService(
                plans, data, masterDataDir, options.ResolvePlanStore(),
                prefix.Sha256, options.PlanStoreSha)
            {
                Interrupts = core.Interrupts,
            },
        };

        meter.TickSync = host.TickSync;
        meter.Billing = billing;

        // 생존 신호는 루프가 조립된 뒤에 붙인다 (A-03). Volatile 쓰기 하나라 틱 예산에 영향이 없다.
        loop.Probe = host.Probe;

        log.WriteLine(
            $"contract {Npc.Contracts.ContractVersion.Text} · "
            + $"wire [{FrameCodec.MinVersion}, {FrameCodec.MaxVersion}]");

        log.WriteLine(
            $"npcs {npcs} · link {options.Link} · time-scale {options.TimeScale} · npc-workers {loop.NpcWorkers} · "
            + $"days {options.Days} ({(totalTicks == 0 ? "무제한" : totalTicks + " ticks")}) · "
            + $"버킷 {plans.FilledBuckets}/{data.Buckets.TotalKeys} · {tiers.Describe()}");

        return host;
    }

    /// <summary>
    /// 드라이버와 틱 루프를 함께 돌린다. 둘 중 하나가 끝나면 <see cref="HostShutdown"/> 시퀀스를 돈다.
    /// 재계획 워커는 <b>루프 밖</b>에서 같이 돈다 (AGENTS.md §2.1).
    /// </summary>
    /// <returns>종료 코드. 정상 0, 종료 타임아웃 초과 2 (A-02).</returns>
    public Task<int> RunAsync(CancellationToken ct) => RunAsync(ct, stopWeb: null, log: null);

    /// <summary>
    /// 위와 같되 웹 호스트 정지를 시퀀스 5단계로 끼운다 (A-02).
    /// </summary>
    /// <param name="ct">취소 토큰. 신호가 여기로 온다.</param>
    /// <param name="stopWeb">웹 호스트 정지. 없으면 건너뛴다.</param>
    /// <param name="log">종료 시퀀스 로그.</param>
    public async Task<int> RunAsync(
        CancellationToken ct, Func<TimeSpan, Task<string>>? stopWeb, TextWriter? log)
    {
        log ??= TextWriter.Null;

        using var workers = CancellationTokenSource.CreateLinkedTokenSource(ct);

        await _tiers.StartAsync(workers.Token).ConfigureAwait(false);

        _snapshots?.Start();
        _tickSync.Start();

        // 벽시계 캡 감시 (C-02). 비용 누계는 워커가 올리므로 주기 폴링이면 충분하다 —
        // 틱 루프에 넣을 이유가 없다.
        Task billing = Billing.Enabled
            ? Task.Run(() => WatchBillingAsync(workers.Token), CancellationToken.None)
            : Task.CompletedTask;

        // 소켓 링크는 스스로 붙지 않는다 — 접속·재접속 루프를 누군가 돌려야 한다.
        // <b>WhenAll 에 넣지 않는다</b>: 이 루프는 취소될 때까지 끝나지 않으므로
        // --days N 처럼 틱 루프가 먼저 끝나는 회차에서 종료를 막는다.
        Task socket = _tcp is null
            ? Task.CompletedTask
            : Task.Run(() => _tcp.RunAsync(workers.Token), CancellationToken.None);

        // 한쪽이 죽으면 다른 쪽은 오지 않을 것을 영영 기다린다. 그러면 서버가 아무 말 없이 멎은 채 살아 있다.
        using var fault = new CancellationTokenSource();
        using var pumpStop = CancellationTokenSource.CreateLinkedTokenSource(ct, fault.Token);

        Task pump = Task.Run(() => PumpAsync(pumpStop.Token), CancellationToken.None);

        // 독립 세계는 드라이버가 낸 마지막 틱까지 런타임이 처리하고 멈춰야 두 스냅숏의 틱이 맞는다.
        // 취소는 드라이버만 받고, 틱 루프는 드라이버가 채널을 닫을 때 끝난다.
        using var loopStop = CancellationTokenSource.CreateLinkedTokenSource(
            World is null ? ct : CancellationToken.None, fault.Token);
        Task loop = _loop.RunAsync(loopStop.Token);

        try
        {
            await Task.WhenAll(StopOtherOnFault(pump), StopOtherOnFault(loop)).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // 신호로 끝났다. 정상 종료 경로다.
        }

        async Task StopOtherOnFault(Task side)
        {
            try
            {
                await side.ConfigureAwait(false);
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                await fault.CancelAsync().ConfigureAwait(false);
                throw;
            }
        }

        // ── 정상 종료 시퀀스 (A-02) ─────────────────────────────
        // 순서가 규약이다. 워커를 먼저 세우면 마지막 스왑이 유실되고,
        // 스냅샷을 나중에 쓰면 틱 루프가 이미 멈춰 사본을 만들 수 없다.
        var shutdown = new HostShutdown();

        LastShutdown = shutdown;

        int code = await shutdown.RunAsync(
            TimeSpan.FromSeconds(_options.ShutdownTimeoutSeconds),
            stopTickLoop: _ => Task.FromResult(
                $"틱 {_loop.TicksProcessed} 처리 · 마지막 틱 {_clock.Current.Value}"),
            writeSnapshot: _snapshots is null
                ? null
                : (Func<TimeSpan, Task<string>>)(_ =>
                {
                    SnapshotWriteResult result = _snapshots.WriteFinal(
                        _clock.Current.Value, _clock.SyncedTick);

                    return Task.FromResult((result.Error is { } error
                        ? $"실패: {error}"
                        : $"tick {result.Tick} · {result.Bytes}B · {result.ElapsedMs:0}ms")
                        + (World is null ? string.Empty : $" · world {World.Close(_clock.Current.Value)}"));
                }),
            stopWorkers: async _ =>
            {
                await workers.CancelAsync().ConfigureAwait(false);
                await _tiers.StopAsync().ConfigureAwait(false);

                // D-03 — 기억을 확정한다. <b>워커를 세운 뒤다</b>: 돌고 있는 동안 쓰면
                // 방금 읽은 밴드와 파일 안의 값이 어긋난 회차가 남는다.
                if (Memory is { } memoryStore)
                {
                    if (_options.MemoryTtlDays > 0)
                    {
                        long cutoff = _clock.Current.Value - _clock.TicksForGameDays(_options.MemoryTtlDays);

                        if (cutoff > 0)
                        {
                            await memoryStore
                                .PruneAsync(new Tick(cutoff), CancellationToken.None)
                                .ConfigureAwait(false);
                        }
                    }

                    await memoryStore.FlushAsync(CancellationToken.None).ConfigureAwait(false);
                }

                try
                {
                    await billing.ConfigureAwait(false);
                }
                catch (Exception)
                {
                    // 취소로 끝난다.
                }

                return "재계획 워커 정지 (진행 중인 LLM 결과는 버린다)";
            },
            closeLink: async budget =>
            {
                string bye = "링크 없음";

                if (_tcp is { } tcp)
                {
                    await tcp.FlushAsync(CancellationToken.None).ConfigureAwait(false);

                    bool sent = await tcp
                        .SendByeAsync(LinkByeCode.Shutdown, Min(budget, TimeSpan.FromSeconds(2)), CancellationToken.None)
                        .ConfigureAwait(false);

                    bye = sent ? "Bye(Shutdown) 송신" : "Bye 미송신 (이미 끊김)";
                }

                try
                {
                    await socket.ConfigureAwait(false);
                }
                catch (Exception)
                {
                    // 취소·소켓 종료로 끝난다. 종료 경로에서는 예외가 정상이다.
                }

                return bye;
            },
            stopWeb: stopWeb ?? (_ => Task.FromResult("웹 호스트 없음")),
            log).ConfigureAwait(false);

        // 루프와 워커가 멈춘 뒤라 남은 기록이 전부 링에 있다.
        if (Decisions is { } decisions)
        {
            await decisions.CompleteAsync().ConfigureAwait(false);
        }

        return code;
    }

    private static TimeSpan Min(TimeSpan a, TimeSpan b) => a < b ? a : b;

    /// <summary>벽시계 캡을 주기로 본다 (C-02). 워커 스레드 밖이다.</summary>
    private async Task WatchBillingAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(10), ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }

            // 예산의 누계를 본다. 컴파일러의 계측은 체인 첫 엔진의 단가로 셈해서, 로컬이 죽어 외부로 넘어간 값을 0 으로 안다.
            Billing.Observe(_tiers.Budget?.CostTotal ?? 0);
        }
    }

    /// <summary>
    /// NPC 한 마리의 추적 스냅샷 (T4-21). <b>틱 루프를 막지 않는다</b> — 읽기와 값 복사뿐이다.
    /// </summary>
    /// <summary>
    /// NPC 하나 추적 (T4-21). <paramref name="npc"/> 는 <b>전역 id</b> 다 (A-08).
    /// </summary>
    /// <param name="npc">전역 NPC id = <c>npc_instances.json</c> 의 id.</param>
    public NpcTrace Trace(int npc)
    {
        NpcTrace trace = NpcTraceEndpoint.Snapshot(
            _store.SlotOf(npc), _store, _plans, _data, _clock.Current);

        // 물어본 id 를 그대로 돌려준다. 슬롯을 돌려주면 다음 호출이 어긋난다.
        return trace with { Npc = npc };
    }

    /// <summary>
    /// 벌크 조회 (B-08). <b>도구·대화·운영 전용이다</b> — 런타임 게임 로직이 여기에 의존하면
    /// 그것은 링크를 우회한 동기 호출이 되고, 틱 예산과 장애 격리가 동시에 무너진다.
    /// </summary>
    /// <param name="zone">존 id 필터.</param>
    /// <param name="archetype">아키타입 id 필터.</param>
    /// <param name="flag">월드 플래그 이름 필터.</param>
    /// <param name="status">스텝 상태 필터.</param>
    /// <param name="limit">한 쪽 크기.</param>
    /// <param name="cursor">이 슬롯부터.</param>
    public NpcListPage QueryNpcs(
        string? zone = null,
        string? archetype = null,
        string? flag = null,
        string? status = null,
        int limit = QueryEndpoints.DefaultLimit,
        int cursor = 0) =>
        QueryEndpoints.List(
            _store, _plans, _data, _clock.Current, zone, archetype, flag, status, limit, cursor);

    /// <summary>대화·진단용 맥락 (B-08). 전부 id·enum 이다 — 자연어를 담지 않는다.</summary>
    /// <param name="npc">NPC 첨자.</param>
    public NpcContext Context(int npc) =>
        QueryEndpoints.Context(npc, _store, _plans, _data, _clock.Current);

    /// <summary>플랜 스토어 상태 (B-08).</summary>
    /// <param name="state"><c>missing</c>·<c>pinned</c>·<c>filled</c>. 빈 값이면 집계만.</param>
    public BucketReport Buckets(string? state = null) =>
        QueryEndpoints.Buckets(_plans, _data, state);

    /// <summary>
    /// 스트림이 볼 요약 한 줄 (B-08). SSE 루프가 부른다.
    /// </summary>
    /// <param name="npc">전역 NPC id (A-08).</param>
    public NpcSummary Summary(int npc) =>
        _store.SlotOf(npc) is int slot && slot >= 0
            ? QueryEndpoints.List(_store, _plans, _data, _clock.Current, limit: 1, cursor: slot)
                .Npcs is [var only, ..] ? only : default
            : default;

    /// <summary>슬롯 총수. 페이지네이션 커서의 상한이다.</summary>
    public int SlotCount => _store.Count;

    /// <summary>
    /// 받아 줄 수 있는 가장 큰 전역 id + 1 (A-08). 스트림이 <c>ids</c> 를 거르는 데 쓴다.
    /// </summary>
    public int GlobalIdSpace => _store.Ids.MaxGlobalId + 1;

    /// <summary>
    /// 버킷 히트맵 원자료 CSV (T4-22). W12 보고서 §6 "발견" 의 원자료다 (T5-18 이 읽는다).
    ///
    /// 열은 <c>archetype,time_of_day,region_state,climate,queries,filled</c> 이고
    /// <b>조회가 0 인 버킷도 전부 낸다</b> — "쓰이지 않았다" 가 이 파일의 내용이다.
    /// </summary>
    public string HeatmapCsv()
    {
        var csv = new System.Text.StringBuilder(_data.Buckets.TotalKeys * 40);

        csv.AppendLine("archetype,time_of_day,region_state,climate,queries,filled");

        for (int i = 0; i < _data.Buckets.TotalKeys; i++)
        {
            BucketKey key = BucketKey.FromIndex(i);
            long queries = _plans.HitsOf(key) + _plans.MissesOf(key);

            csv.Append(_data.Archetypes[key.A].Id).Append(',')
               .Append(key.T).Append(',')
               .Append(key.R).Append(',')
               .Append(key.C).Append(',')
               .Append(queries).Append(',')
               .Append(_plans.HasBucket(key) ? '1' : '0')
               .AppendLine();
        }

        return csv.ToString();
    }

    /// <summary>대시보드·게이트가 읽는 현재 상태.</summary>
    public HostSnapshot Snapshot() => new(
        Version: Version,
        Tick: _clock.Current.Value,
        GameDay: _clock.GameDay,
        GameHour: _clock.GameHour,
        TimeOfDay: _clock.TimeOfDay.ToString(),
        Npcs: Npcs,
        TicksProcessed: _loop.TicksProcessed,
        EventsDrained: _loop.EventsDrained,
        CommandsEmitted: _executor.CommandsEmitted,
        StepsAdvanced: _executor.StepsAdvanced,
        TimeoutsSynthesized: _executor.TimeoutsSynthesized,
        ScanPerTick: _cognition.LastScanned,
        Deviations: _cognition.Deviations,
        InterruptsForced: _interrupts.Forced,
        HostilityEvents: _loop.HostilityChanges,
        PlayerTargetedCommands: _executor.PlayerTargetedCommands,
        ReplanQueued: _replanQueue.Count,
        EventBacklogs: _loop.EventBacklogs,
        LlmCalls: _tiers.Stats?.Calls ?? 0,
        Tier: _options.Tier.ToString().ToLowerInvariant(),
        LinkState: _link.State.ToString(),
        LinkReject: LinkRejectReason,
        LinkNegotiation: _tcp?.NegotiationDetail ?? "링크 없음",
        KillSwitches: AdminEndpoints.Names(_switches),
        TicksBehind: _tickSync.TicksBehind,
        TickSyncStalled: _tickSync.Stalled,
        ContractVersion: Npc.Contracts.ContractVersion.Text,
        LastSnapshotTick: _snapshots?.LastTick ?? 0,
        SnapshotFailures: _snapshots?.Failures ?? 0,
        RestoredFromTick: Restore.Tick,
        Reloads: Reloader?.Reloads ?? 0,
        ReloadFailures: Reloader?.Failures ?? 0,
        LastReload: Reloader?.Last.Detail ?? "리로드 없음",
        Link: _link.Stats);

    /// <summary>종료 요약. 게이트 러너가 이 숫자를 본다.</summary>
    public void Report(TextWriter log)
    {
        ArgumentNullException.ThrowIfNull(log);

        HostSnapshot s = Snapshot();
        MetricsSnapshot m = _meter.Snapshot();

        log.WriteLine(
            $"tick p50 {m.Tick.P50Ms:0.###}ms · p99 {m.Tick.P99Ms:0.###}ms · max {m.Tick.MaxMs:0.###}ms · "
            + $"overruns {m.Tick.Overruns} · gen0 {m.Tick.Gen0Collections} · "
            + $"bytes/tick {m.Tick.BytesPerTick} · heap {m.Tick.ManagedHeapMb}MB");

        // 드롭은 대시보드에만 있으면 안 된다 — 헤드리스로 돌린 사람은 못 본다.
        // link 는 발행 큐가 넘친 수, sim 은 게임서버 대역의 수신 링이 넘친 수다. 둘 다 0 이어야 정상이다.
        log.WriteLine(
            $"ticks {s.TicksProcessed} · game day {s.GameDay} · events {s.EventsDrained} · "
            + $"commands {s.CommandsEmitted} · steps {s.StepsAdvanced} · "
            + $"timeouts {s.TimeoutsSynthesized} · scan/tick {s.ScanPerTick} · "
            + $"interrupts {s.InterruptsForced} · replan-q {s.ReplanQueued}"
            + (_options.NoLlm ? " (LLM 꺼짐: 소비자 없음)" : string.Empty) + " · "
            + $"drops link {s.Link.CommandsDropped} sim {_driver?.CommandsDropped ?? 0} · "
            + $"backlogs {s.EventBacklogs} · llm {s.LlmCalls}"
            + (_options.NoLlm ? " (LLM 꺼짐 — --tier none)" : string.Empty));

        if (Play?.Pace is { MaxSpeed: false, LateTicks: > 0 } pace)
        {
            log.WriteLine(
                $"pace: {pace.LateTicks} 틱이 제시각보다 {RunPace.LateMs}ms 넘게 늦었다 · 가장 늦은 것 {pace.WorstMs}ms (틱 {pace.WorstTick})");
        }

        string? issue = RunVerdict.FirstIssue(
            s.TicksProcessed, m.Tick.P99Ms, m.Tick.BytesPerTick, m.Link.EventGaps, m.Tick.Overruns,
            s.Link.CommandsDropped, _driver?.CommandsDropped ?? 0,
            s.TimeoutsSynthesized, s.StepsAdvanced, _options.DropRate == 0)
            ?? (World?.Fault is { } fault ? $"세계 저장소 고장 ({fault})" : null)
            ?? (World?.Status() is { SnapshotError: { } error } world
                ? $"세계 스냅숏을 {world.SnapshotFailures}번 남기지 못했다 ({error})" : null);
        log.WriteLine(issue is null
            ? $"판정: 정상 — 틱 p99 {m.Tick.P99Ms:0.###}ms (예산 {RunVerdict.TickBudgetMs:0}ms) · 틱 할당 {m.Tick.BytesPerTick}B · 링크 드롭 0 · 이벤트 갭 0"
            : $"판정: 주의 — {issue}");

        World?.Report(log);

        if (World is { } reported && _options.WorldReportPath is { } worldReport)
        {
            WorldReport.Write(worldReport, reported);
            WorldRunFiles.Write(worldReport, reported, Roster.Npcs.Select(n => n.Id));
        }

        if (_options.ReportPath is { } reportPath)
        {
            RunReport.Write(reportPath, new RunReport.Inputs(
                _options, s, m, _data.ContentHash, _data.StructuralHash, PrefixSha256, RosterHash, StartTick,
                PlanSet, _driver?.CommandsDropped ?? 0, issue, Decisions, _link as ReplayGameServerLink, Play?.Pace));
        }
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        _meter.Dispose();
        _tickSync.Dispose();

        if (_snapshots is { } snapshots)
        {
            await snapshots.DisposeAsync().ConfigureAwait(false);
        }

        if (Webhook is { } webhook)
        {
            await webhook.DisposeAsync().ConfigureAwait(false);
        }

        await _tiers.DisposeAsync().ConfigureAwait(false);
        await _link.DisposeAsync().ConfigureAwait(false);

        if (Decisions is { } decisions)
        {
            await decisions.DisposeAsync().ConfigureAwait(false);
        }

        if (_driver is not null)
        {
            await _driver.DisposeAsync().ConfigureAwait(false);
        }

        if (World is { } world)
        {
            await world.StopShardsAsync().ConfigureAwait(false);
            await world.DisposeAsync().ConfigureAwait(false);
        }
    }

    /// <summary>
    /// 세계를 한 틱씩 민다. 게임서버가 없을 때(Null) 는 TickSync 만,
    /// Loopback·Record 면 Sim 전체를 돌린다. Replay 는 파일이 이미 이벤트를 갖고 있어 아무것도 안 한다.
    /// </summary>
    private async Task PumpAsync(CancellationToken ct)
    {
        if (Play is null)
        {
            return;   // Replay — 채널에 이미 다 들어 있다
        }

        long start = StartTick;
        long tick = start;
        Play.Begin();

        while (!ct.IsCancellationRequested && (_totalTicks == 0 || tick < _totalTicks))
        {
            tick++;

            var now = new Tick(tick);

            // 틱 루프보다 앞서 나가면 안 된다. 앞서면 명령이 나오기도 전에 세계가 다음 틱으로
            // 넘어가 버려서 응답 이벤트가 하나도 돌아오지 않는다 (전부 타임아웃 합성이 된다).
            //
            // 기다리는 것을 <b>세계를 밀기 전으로</b> 옮겼다. 밀고 나서 기다리면 tick N+1 의
            // 이벤트가 이미 채널에 들어간 뒤라, 틱 루프가 N 을 돌리는 동안 N+1 이 섞여 들어온다.
            // 기준도 TicksProcessed 가 아니라 TicksCommitted 다 — 처리만 끝나고 명령이 아직
            // 링크 큐에 있는 순간에 세계를 밀면 어떤 명령이 반영되는지가 스레드 스케줄에 달린다.
            // 이 둘이 docs/15 §3 의 "리플레이 100% 일치"가 성립하기 위한 조건이다.
            // 이어 도는 회차는 시작 틱보다 앞을 기다리지 않는다 — 그 틱들은 이번 회차에 돌지 않는다.
            if (tick - MaxLeadTicks > start)
            {
                TickGate.WaitForCommit(_loop, tick - MaxLeadTicks, running: null, ct);
            }

            if (_driver is not null)
            {
                _driver.Tick(now);
            }
            else
            {
                _nullLink!.PushTick(now);
            }

            await Play.WaitAsync(tick, WhileHeld, ct).ConfigureAwait(false);
        }

        // 채널을 닫아야 틱 루프의 WaitToReadAsync 가 풀린다.
        if (_driver is not null)
        {
            await _driver.CompleteAsync().ConfigureAwait(false);
        }
        else
        {
            await _nullLink!.DisposeAsync().ConfigureAwait(false);
        }
    }

    /// <summary>사람이 세워 둔 동안. 멎은 것이 아니므로 살아 있다고 알리고, 줄 선 질문에 답한다.</summary>
    private void WhileHeld()
    {
        Probe.Hold();
        World?.AnswerWaiting();
    }
}

/// <summary>대시보드·게이트가 읽는 상태 한 장. docs/11 §10.</summary>
/// <param name="Version">릴리스 버전 + 마스터데이터 해시 앞 8자리 (A-09).</param>
/// <param name="Tick">현재 틱.</param>
/// <param name="GameDay">게임 일수.</param>
/// <param name="GameHour">게임 시각(0~23).</param>
/// <param name="TimeOfDay">시간대 이름.</param>
/// <param name="Npcs">NPC 수.</param>
/// <param name="TicksProcessed">처리한 틱 수.</param>
/// <param name="EventsDrained">배수한 이벤트 수.</param>
/// <param name="CommandsEmitted">발행한 명령 수.</param>
/// <param name="StepsAdvanced">전진한 스텝 수.</param>
/// <param name="TimeoutsSynthesized">합성한 타임아웃 수.</param>
/// <param name="ScanPerTick">마지막 틱의 인지 스캔 수.</param>
/// <param name="Deviations">이탈로 판정해 재계획 큐에 넣은 수.</param>
/// <param name="InterruptsForced">인터럽트가 즉시 발행한 액션 수.</param>
/// <param name="ReplanQueued">재계획 큐 깊이.</param>
/// <param name="EventBacklogs">한 틱 상한에 걸려 다음 틱으로 넘긴 횟수.</param>
/// <param name="LlmCalls">LLM 호출 수. P1 에서는 항상 0 이다.</param>
/// <param name="Tier">활성 LLM 티어. none이면 재계획 소비자가 없다.</param>
/// <param name="LinkState">링크 접속 상태 (A-03). <c>/status</c> 가 링크와 무관하게 200 이던 결손을 메운다.</param>
/// <param name="LinkReject">핸드셰이크 거절 사유. 없으면 null.</param>
/// <param name="LinkNegotiation">협상 결과 (B-01). 프로토콜·계약·기능 비트.</param>
/// <param name="KillSwitches">지금 끊겨 있는 킬스위치 대상 (A-11). 비어 있으면 전부 정상이다.</param>
/// <param name="TicksBehind">게임서버가 알려준 틱과 우리가 처리한 틱의 차이 (A-10). 0 이 정상.</param>
/// <param name="TickSyncStalled"><c>TickSync</c> 가 임계를 넘겨 멈춰 있는가 (A-10).</param>
/// <param name="ContractVersion">이 프로세스가 구현한 계약 버전 (B-01).</param>
/// <param name="LastSnapshotTick">마지막으로 쓴 스냅샷의 틱 (A-01). 상태 손실 창의 하한이다.</param>
/// <param name="SnapshotFailures">스냅샷 실패 누계. 0 이 아니면 손실 창이 주기보다 크다.</param>
/// <param name="RestoredFromTick">복원한 스냅샷의 틱. 복원 안 했으면 0.</param>
/// <param name="Reloads">성공한 무중단 리로드 수 (A-07).</param>
/// <param name="ReloadFailures">거절된 리로드 수. <b>0 이 아니면 디스크에 못 올릴 것이 있다.</b></param>
/// <param name="LastReload">마지막 리로드 결과 한 줄. 아직 없으면 "아직 없음".</param>
/// <param name="LocalEngine">
/// 로컬 추론 프로세스 상태 (C-08). 감시하지 않으면 "감시 없음".
///
/// <b>"감시 없음" 은 "정상" 이 아니다</b> — T1 에 로컬 엔진이 없거나 티어가 꺼진 것이다.
/// </param>
/// <param name="Link">링크 통계.</param>
internal readonly record struct HostSnapshot(
    string Version,
    long Tick,
    long GameDay,
    int GameHour,
    string TimeOfDay,
    int Npcs,
    long TicksProcessed,
    long EventsDrained,
    long CommandsEmitted,
    long StepsAdvanced,
    long TimeoutsSynthesized,
    int ScanPerTick,
    long Deviations,
    long InterruptsForced,
    long HostilityEvents,
    long PlayerTargetedCommands,
    int ReplanQueued,
    long EventBacklogs,
    long LlmCalls,
    string Tier,
    string LinkState,
    string? LinkReject,
    string LinkNegotiation,
    IReadOnlyList<string> KillSwitches,
    long TicksBehind,
    bool TickSyncStalled,
    string ContractVersion,
    long LastSnapshotTick,
    long SnapshotFailures,
    long RestoredFromTick,
    long Reloads,
    long ReloadFailures,
    string LastReload,
    LinkStats Link);

/// <summary>게임서버 대역 한 벌. Sim 하위 시뮬을 조립하고 틱마다 민다.</summary>
internal sealed class SimDriver : IAsyncDisposable
{
    private readonly SimWorld _world;
    private readonly MovementSim _movement;
    private readonly InteractionSim _interaction;
    private readonly TransformEmitter _transforms;
    private readonly NeedsSim _needs;
    private readonly PlayerBots _bots;
    private readonly ScenarioRunner _scenario;
    private readonly CommandRing _inbox;
    private readonly TickBatchReader _events;
    private readonly ImmutableArray<NpcInstanceDef> _npcs;
    private long _released;

    private SimDriver(
        SimWorld world,
        ImmutableArray<NpcInstanceDef> npcs,
        MovementSim movement,
        InteractionSim interaction,
        TransformEmitter transforms,
        NeedsSim needs,
        PlayerBots bots,
        ScenarioRunner scenario,
        CommandRing inbox,
        TickBatchReader events,
        LoopbackGameServerLink link)
    {
        _world = world;
        _npcs = npcs;
        _movement = movement;
        _interaction = interaction;
        _transforms = transforms;
        _needs = needs;
        _bots = bots;
        _scenario = scenario;
        _inbox = inbox;
        _events = events;
        Link = link;
    }

    /// <summary>NPC 서버가 물리는 링크.</summary>
    public LoopbackGameServerLink Link { get; }

    /// <summary>월드.</summary>
    public SimWorld World => _world;

    /// <summary>시나리오 러너. 호스트가 킬스위치 상태를 여기서 꺼내 결선한다 (docs/15 §4).</summary>
    public ScenarioRunner Scenario => _scenario;

    /// <summary>링이 가득 차 버린 명령 수. 0 이 아니면 Sim 이 밀린 것이다.</summary>
    public long CommandsDropped => _inbox.Dropped;

    /// <summary>조립한다.</summary>
    public static SimDriver Create(
        HostOptions options, MasterDataSet data, ImmutableArray<NpcInstanceDef> npcs)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(data);

        // A-08 — 로스터는 균등 간격으로 뽑으므로 전역 id 가 듬성듬성하다. 수용량으로 잡으면
        // 대부분이 역방향 표 밖으로 나가고, 그 NPC 의 명령이 통째로 버려진다.
        int maxGlobalId = 0;

        foreach (NpcInstanceDef def in npcs)
        {
            maxGlobalId = Math.Max(maxGlobalId, def.Id);
        }

        var world = new SimWorld(
            data,
            npcs.Length,
            new SimOptions(
                Seed: options.Seed,
                TimeScale: options.TimeScale,
                FailRate: options.FailRate,
                DropRate: options.DropRate,
                PlayerBots: options.PlayerBots,
                HostileBots: options.HostileBots),
            maxGlobalId);

        for (int i = 0; i < npcs.Length; i++)
        {
            world.Place(i, npcs[i].Id, npcs[i].Archetype, npcs[i].Home);
        }

        var movement = new MovementSim(world);
        var interaction = new InteractionSim(world);
        var faults = new FaultInjector(
            world,
            (in NpcCommand c, Tick t) => movement.TryHandle(in c, t) || interaction.TryHandle(in c, t));

        world.Handler = faults.TryHandle;

        // 인구를 세계에 올린다. 스폰되지 않은 NPC 는 PlayerBots 도 MovementSim 도 건너뛴다.
        // 실제 게임서버라면 접속·로딩이 하는 일이고, 대역에서는 기동 시 한 번에 한다.
        for (int i = 0; i < npcs.Length; i++)
        {
            var spawn = new NpcCommand
            {
                Kind = NpcCommandKind.Spawn,

                // A-08 — 와이어의 NpcId 는 전역 인스턴스 id 다. 슬롯 번호가 아니다.
                Npc = new NpcId(npcs[i].Id),
                IssuedAt = default,
                Correlation = default,
                Priority = CommandPriority.Critical,
                Archetype = npcs[i].Archetype,
                Zone = npcs[i].Zone,
                TargetPoi = npcs[i].Home,
            };

            world.ApplyCommand(in spawn, default);
        }

        // 링크 큐는 <b>한 틱치 명령</b>을 담아야 한다. 소비자(FlushAsync)가 매 틱 전량을 비우므로
        // 여기서 넘치는 것은 역압(docs/02 §1)이 아니라 사이징 실수다 —
        // 틱 0 에 전원이 첫 스텝을 내면 npcs × MaxCommandsPerStep 이 한 번에 들어온다.
        // 기본값 4,096 을 그대로 두면 NPC 5,000 에서 첫 틱에 904건이 버려지고
        // 그 NPC 들은 timeout_s 가 만료될 때까지 첫 걸음을 못 뗀다.
        int linkCapacity = Math.Max(
            LoopbackGameServerLink.DefaultCapacity,
            checked(npcs.Length * CommandEmitter.MaxCommandsPerStep));
        var inbox = new CommandRing(linkCapacity);

        var events = new TickBatchReader(world.Events);

        return new SimDriver(
            world,
            npcs,
            movement,
            interaction,
            new TransformEmitter(world, movement),
            new NeedsSim(world),
            new PlayerBots(world),
            options.Scenario is { } path ? ScenarioRunner.Load(path, data) : ScenarioRunner.CreateEmpty(),
            inbox,
            events,
            new LoopbackGameServerLink(inbox.Enqueue, events, linkCapacity));
    }

    /// <summary>한 틱. 받은 명령을 적용하고 하위 시뮬을 민 뒤 TickSync 를 낸다.</summary>
    public void Tick(Tick now)
    {
        while (_inbox.TryDequeue(out NpcCommand command))
        {
            _world.ApplyCommand(in command, now);
        }

        _scenario.Tick(now, _world);
        _bots.Tick(now);
        _movement.Tick(now);
        _interaction.Tick(now);
        _transforms.Tick(now);
        _needs.Tick(now);
        _world.Tick(now);

        // 이 틱의 통보를 한꺼번에 보인다. 첫 틱에는 기동 시 올린 인구의 스폰 통보가 같이 나간다.
        _events.Release((int)(_world.EventsEmitted - _released));
        _released = _world.EventsEmitted;
    }

    /// <summary>이벤트 스트림을 닫는다. 틱 루프가 여기서 풀려 나온다.</summary>
    public ValueTask CompleteAsync()
    {
        _events.Complete();

        return _world.DisposeAsync();
    }

    /// <summary>
    /// 되살린 런타임이 아는 자리 · 소지품 · 기력에서 잇는다.
    ///
    /// 대역은 새로 떴으므로 그대로 두면 이벤트 번호를 1 부터 다시 매긴다. 런타임은 이미 반영한 번호로 보고
    /// 전부 버리고, 모든 명령이 타임아웃이 된다.
    /// </summary>
    /// <param name="store">되살린 런타임의 상태.</param>
    /// <param name="tick">되살린 틱.</param>
    public void Resume(NpcStore store, long tick)
    {
        ArgumentNullException.ThrowIfNull(store);

        // 기동하며 낸 스폰은 런타임이 이미 아는 것이다. 흘리면 전원이 집으로 되돌아간다.
        while (_world.Events.TryRead(out _))
        {
        }

        _released = _world.EventsEmitted;
        _world.ResumeSequence(store.LastEventSequence.Max());

        // 로스터 해시가 같을 때만 되살리므로 양쪽의 사람은 같다.
        for (int i = 0; i < _npcs.Length; i++)
        {
            int slot = store.SlotOf(_npcs[i].Id);
            _world.SetSpawned(i, store.StepStatus[slot] != (byte)StepStatus.Unspawned);

            if (store.CurrentPoi[slot] != 0)
            {
                _world.MoveTo(i, new PoiId(store.CurrentPoi[slot]));
            }

            store.InventoryOf(slot).CopyTo(_world.InventoryOf(i));
            _needs.Resume(i, store.Hp[slot], store.Stamina[slot]);
        }

        _scenario.SkipTo(new Tick(tick));
    }

    /// <summary>독립 세계를 판정 자리에 끼운다.</summary>
    public void Attach(StandaloneWorld world) => world.Attach(_world, _movement, _interaction, _needs, _scenario);

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        await Link.DisposeAsync().ConfigureAwait(false);
        await CompleteAsync().ConfigureAwait(false);
    }
}
