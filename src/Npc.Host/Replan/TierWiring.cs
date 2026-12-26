using System.Collections.Immutable;
using Microsoft.Extensions.AI;
using Npc.Contracts;
using Npc.Core;
using Npc.Core.Plan;
using Npc.Host.Config;
using Npc.Host.Observability;
using Npc.Host.World;
using Npc.Llm;
using Npc.MasterData;
using Npc.Planning;
using Npc.Runtime;
using Npc.Sim.Validation;

namespace Npc.Host.Replan;

/// <summary>
/// 재계획 티어 한 벌. docs/14 §3·§4 · T4-15.
///
/// <b><c>--tier</c> 가 무엇을 켤지 정한다.</b> <c>none</c> 이면 아무것도 만들지 않고
/// 런타임 LLM 호출이 0 이다 — P1 게이트가 그 상태로 돈다.
///
/// <b>여기가 유일하게 "전부를 아는" 곳이다.</b> <c>Npc.Runtime</c> 은 <c>Npc.Llm</c> 을 모르고
/// (AGENTS.md §3), 워커는 조립 루트에서만 조립된다 (T4-10).
/// </summary>
internal sealed class TierWiring : IAsyncDisposable
{
    private readonly List<ReplanWorker> _workers = [];

    private TierWiring(TierMode mode) => Mode = mode;

    /// <summary>켜진 티어 구성.</summary>
    public TierMode Mode { get; }

    /// <summary>계측 누계기. 티어가 꺼져 있으면 null 이다 — 그때 <c>LlmCalls</c> 는 0 이다.</summary>
    public CompileStatsCollector? Stats { get; private set; }

    /// <summary>예산. 상한 4개를 들고 있다 (docs/14 §3).</summary>
    public ReplanBudget? Budget { get; private set; }

    /// <summary>티어 라우터.</summary>
    public TieredPlanCompiler? Router { get; private set; }

    /// <summary>T2 서킷 브레이커.</summary>
    public CircuitBreaker? Breaker { get; private set; }

    /// <summary>개체 스필오버 서브 쿼터 (C-07). 대시보드·계측이 읽는다.</summary>
    public SpilloverQuota? Quota { get; private set; }

    /// <summary>
    /// 로컬 추론 프로세스 감독 (C-08). T1 에 로컬 엔진이 없으면 null 이다.
    ///
    /// <b>프로브가 죽었다고 판정하면 T1 요청이 T2 로 우회한다</b> — 라우터의
    /// <c>LocalHealthy</c> 가 이것을 읽는다.
    /// </summary>
    public LocalEngineProbe? LocalProbe { get; private set; }

    /// <summary>개별 재계획 공급원 (T1).</summary>
    public IndividualReplanSource? Individual { get; private set; }

    /// <summary>아키타입 버킷 미스 공급원 (T2).</summary>
    public BucketReplanSource? Buckets { get; private set; }

    /// <summary>독립 세계가 청하는 고중요도 결정 (V2-505). 세계나 티어가 꺼져 있으면 null 이다.</summary>
    public DecisionReplanSource? Decisions { get; private set; }

    /// <summary>돌고 있는 워커 풀. <c>--tier none</c> 이면 비어 있다.</summary>
    public IReadOnlyList<ReplanWorker> Workers => _workers;

    /// <summary>티어가 하나라도 켜졌는가.</summary>
    public bool Enabled => _workers.Count > 0;

    /// <summary>
    /// 관계 밴드를 서픽스에 실은 횟수 (D-03). 기억 저장소가 꺼져 있으면 언제나 0 이다.
    ///
    /// <b>켰는데 0 이면 저장소가 비어 있다는 뜻이다</b> — 게임서버가 아직 아무것도 안 썼다.
    /// 이 값이 로드맵 D-03 의 "로그로 확인" 이 보는 계기다.
    /// </summary>
    public long BandsAttached
    {
        get
        {
            long total = 0;

            foreach (ReplanWorker worker in _workers)
            {
                total += worker.BandsAttached;
            }

            return total;
        }
    }

    /// <summary>쓰고 있는 엔진 id. 티어가 꺼져 있으면 빈 문자열이다. 대시보드 비용 패널이 읽는다.</summary>
    public string EngineIds { get; private set; } = string.Empty;

    /// <summary>
    /// 옵션대로 조립한다. 기동 시 1회.
    ///
    /// <b>엔진이 설정되지 않았으면(키가 없으면) 경고만 하고 그 티어를 끈다</b> —
    /// 기동을 막으면 부하 매트릭스의 다른 셀도 같이 죽는다. 무엇이 꺼졌는지는 로그에 남는다.
    /// </summary>
    /// <param name="engines">엔진 설정. null 이면 설정 파일을 찾아 읽는다.</param>
    /// <param name="connect">엔진에 붙는 클라이언트. null 이면 진짜로 붙는다. 시험이 가짜를 넣는다.</param>
    public static TierWiring Build(
        HostOptions options,
        MasterDataSet data,
        string masterDataDir,
        NpcStore store,
        PlanStore plans,
        ReplanQueue queue,
        ReplanHandoff handoff,
        ReplanSnapshots snapshots,
        IndividualPlanPool pool,
        PlanSwapper swapper,
        ZoneStateTable zoneStates,
        GameClock clock,
        TextWriter log,
        KillSwitchState? switches = null,
        IAlarmSink? alarms = null,
        Npc.Memory.IMemoryReader? memory = null,
        Action<ReplanJob, PlanCompileResult, Tick>? onResult = null,
        DecisionReplanSource? decisions = null,
        LlmOptions? engines = null,
        Func<LlmEngineOptions, IChatClient>? connect = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(log);

        // 싱크가 없으면 예산 경보는 로그로만 간다. 테스트가 그 경로를 쓴다.
        IAlarmSink sink = alarms ?? NullAlarmSink.Instance;

        if (options.Tier == TierMode.None)
        {
            return new TierWiring(TierMode.None);
        }

        if ((engines ?? LoadEngines(log)) is not { } llm)
        {
            log.WriteLine($"warn: {LlmOptions.FileName} 을 찾지 못해 --tier {options.Tier} 를 끈다.");
            return new TierWiring(TierMode.None);
        }

        connect ??= ChatClientFactory.Create;
        switches ??= new KillSwitchState();

        var stats = new CompileStatsCollector();
        ReplanBudgetLimits limits = ReplanBudgetLimits.Measured.ForWorkers(options.T1Workers);

        // 예산 경보는 싱크로 간다 (A-05 · C-02). 예전에는 콘솔 한 줄이었고
        // RateLimited 는 로그조차 없어서 "왜 처리율이 안 오르나" 를 추적할 수 없었다.
        var bridge = new BudgetAlarmBridge(sink, limits);

        var budget = new ReplanBudget(limits, clock.Current)
        {
            Alarm = alarm =>
            {
                bridge.OnBudgetAlarm(alarm);
                LogAlarm(log, alarm);
            },
        };

        var breaker = new CircuitBreaker();
        PromptPrefix prefix = PromptPrefix.Build(data, masterDataDir);

        // reasoning 정화 (C-06). 금칙어 파일이 없으면 빈 정화기다 — 없는 것은 오류가 아니다.
        ReasoningSanitizer moderator = ReasoningSanitizer.Load(Path.Combine(masterDataDir, "prompt"));

        if (moderator.BlockedWordCount > 0)
        {
            log.WriteLine($"moderation: 금칙어 {moderator.BlockedWordCount}건");
        }

        var dryRun = new DryRunValidator(data);

        // 인접 버킷 재사용은 LLM 을 부르기 전에 공짜로 한 번 더 시도하는 경로다 (docs/12 §7).
        var reuse = new NeighborReuseSource(plans, data);

        IPlanCompiler? local = TryBuildCompiler(
            llm, options.T1Engine ?? FirstLocalEngineId(llm), data, prefix, stats, dryRun, reuse,
            log, "T1", () => clock.Current, sink, moderator, ConnectT1);

        IPlanCompiler? external = TryBuildCompiler(
            llm, options.T2Engine, data, prefix, stats, dryRun, reuse,
            log, "T2", () => clock.Current, sink, moderator, connect);

        // T1 은 캡 밖이다. 그 자리에 적힌 외부 엔진은 호출마다 캡에서 사 오게 한다.
        IChatClient ConnectT1(LlmEngineOptions engine)
        {
            if (engine.IsLocal)
            {
                return connect(engine);
            }

            log.WriteLine($"budget: T1 의 {engine.Id} 은 외부 엔진이다. 일일 캡과 T2 킬스위치를 따른다.");
            return new MeteredChatClient(connect(engine), engine, budget, switches, () => clock.Current);
        }

        // 요청한 티어의 엔진이 없으면 그 티어는 꺼진다. 라우터는 둘 다 필요하므로
        // 없는 쪽을 있는 쪽으로 메꾸고, 메꾼 자리로는 부르지 않는다 (HasT1 · HasT2).
        IPlanCompiler? t1 = options.UsesT1 ? local : null;
        IPlanCompiler? t2 = options.UsesT2 ? external : null;

        if (t1 is null && t2 is null)
        {
            log.WriteLine($"warn: --tier {options.Tier} 에 쓸 엔진이 하나도 없다. 티어를 끈다.");
            return new TierWiring(TierMode.None);
        }

        // 개체 스필오버 서브 쿼터 (C-07). 버킷 미스 보충이 굶지 않게 개체 몫을 제한한다.
        var quota = new SpilloverQuota(options.BudgetIndividualShare, limits.DailyTokenCap);

        log.WriteLine(
            $"budget: 일일 {limits.DailyTokenCap:N0} tok · "
            + $"개체 몫 {options.BudgetIndividualShare:P0} ({quota.IndividualCap:N0} tok)");

        // C-08 — 로컬 추론 프로세스 감독. T1 자리에 진짜 로컬 엔진이 있을 때만 만든다:
        // T1 자리가 외부 엔진으로 메꿔진 회차에서 /v1/models 를 두드릴 이유가 없다.
        LocalEngineProbe? probe = t1 is null
            ? null
            : BuildProbe(llm, options.T1Engine ?? FirstLocalEngineId(llm), sink, log);

        var router = new TieredPlanCompiler(t1 ?? t2!, t2 ?? t1!, budget, () => clock.Current)
        {
            LocalQueueDepth = () => queue.Count,
            Quota = quota,
            Breaker = breaker,
            Switches = switches,

            // 메꾼 자리는 반드시 알려 준다 (T5-21). 이게 없으면 --tier t2 에서 캡이나 킬스위치에 막힌 요청이
            // T1 자리에 앉은 같은 외부 엔진으로 나간다.
            HasT1 = t1 is not null,
            HasT2 = t2 is not null,

            // 프로브가 없으면 항상 살아 있다고 본다 — 감시하지 않는 것이 죽은 것은 아니다.
            LocalHealthy = probe is null ? null : () => probe.Healthy,
        };

        var wiring = new TierWiring(options.Tier)
        {
            Stats = stats,
            Budget = budget,
            Router = router,
            Breaker = breaker,
            Quota = quota,
            LocalProbe = probe,
        };

        probe?.Start();

        if (t1 is not null)
        {
            wiring.Individual = new IndividualReplanSource(
                store, queue, handoff, snapshots, pool, swapper, data, () => clock.TimeOfDay)
            {
                ZoneStates = zoneStates,
            };

            wiring._workers.Add(
                new ReplanWorker(wiring.Individual, router, () => clock.Current, options.T1Workers)
                {
                    // D-03 — 관계 밴드는 개체 재계획에만 붙는다. 버킷 플랜은 수천 NPC 가
                    // 공유하므로 개체의 관계를 실으면 그 플랜이 그 개체의 것이 된다.
                    Memory = memory,
                    OnResult = onResult,
                });
        }

        if (t2 is not null)
        {
            wiring.Buckets = new BucketReplanSource(plans, data);

            wiring._workers.Add(
                new ReplanWorker(wiring.Buckets, router, () => clock.Current, options.T2Workers)
                {
                    OnResult = onResult,
                });
        }

        if (decisions is not null && t1 is not null)
        {
            // 개체 요청은 T1 로 간다. T1 이 없으면 물어볼 곳이 없다.
            // 워커는 하나다 — 한꺼번에 기다리는 요청이 많아야 여덟이다.
            wiring.Decisions = decisions;
            wiring._workers.Add(
                new ReplanWorker(decisions, router, () => clock.Current, 1)
                {
                    OnResult = (job, result, _) => decisions.Note(job, result),
                });
        }

        wiring.EngineIds = string.Join(
            " + ",
            new[]
            {
                t1 is null ? null : $"T1 {EngineIdOf(t1)}",
                t2 is null ? null : $"T2 {EngineIdOf(t2)}",
            }.Where(s => s is not null));

        return wiring;
    }

    /// <summary>컴파일러가 쓰는 엔진 id. 라우터가 아닌 실제 컴파일러에서 읽는다.</summary>
    private static string EngineIdOf(IPlanCompiler compiler) =>
        compiler is LlmPlanCompiler llm ? llm.Engine.Id : "?";

    /// <summary>워커를 띄운다. 틱 루프와 다른 스레드에서 돈다 (AGENTS.md §2.1).</summary>
    public async Task StartAsync(CancellationToken ct)
    {
        foreach (ReplanWorker worker in _workers)
        {
            await worker.StartAsync(ct).ConfigureAwait(false);
        }
    }

    /// <summary>워커를 세운다.</summary>
    public async Task StopAsync()
    {
        foreach (ReplanWorker worker in _workers)
        {
            await worker.StopAsync(CancellationToken.None).ConfigureAwait(false);
        }
    }

    /// <summary>기동 로그 한 줄.</summary>
    public string Describe()
    {
        if (!Enabled)
        {
            return "llm off (런타임 호출 없음)";
        }

        var parts = new List<string>(2);

        if (Individual is not null)
        {
            parts.Add($"T1 워커 {WorkersOf(Individual)}");
        }

        if (Buckets is not null)
        {
            parts.Add($"T2 워커 {WorkersOf(Buckets)}");
        }

        if (Decisions is not null)
        {
            parts.Add($"세계 결정 워커 {WorkersOf(Decisions)}");
        }

        return $"tier {Mode} · {string.Join(" · ", parts)}";
    }

    private int WorkersOf(IReplanSource source) => _workers.First(w => w.Name == source.Name).Workers;

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        await StopAsync().ConfigureAwait(false);

        if (LocalProbe is { } probe)
        {
            await probe.DisposeAsync().ConfigureAwait(false);
        }

        foreach (ReplanWorker worker in _workers)
        {
            worker.Dispose();
        }
    }

    /// <summary>
    /// 로컬 엔진 프로브를 만든다 (C-08). 로컬 엔진이 아니면 null 이다.
    ///
    /// <b>여기서 시작하지 않는다</b> — 조립이 끝난 뒤에 <c>Start</c> 를 부른다.
    /// 반쯤 조립된 라우터를 프로브가 먼저 건드리면 그 창을 재현하기 어렵다.
    /// </summary>
    private static LocalEngineProbe? BuildProbe(
        LlmOptions llm, string? engineId, IAlarmSink alarms, TextWriter log)
    {
        LlmEngineOptions engine;

        try
        {
            engine = llm.Engine(engineId);
        }
        catch (InvalidDataException)
        {
            return null;
        }

        if (!engine.IsLocal || string.IsNullOrWhiteSpace(engine.Endpoint))
        {
            return null;
        }

        var client = new HttpClient { BaseAddress = EndpointOf(engine.Endpoint) };

        var probe = new LocalEngineProbe(engine.Id, LocalEngineProbe.HttpReader(client))
        {
            ExpectedModelSha256 = engine.ModelSha256,
            OnChange = (healthy, detail) =>
            {
                log.WriteLine($"local-engine: {detail}");

                // 죽음은 경보, 복귀는 정보다. 복귀까지 경보로 올리면 야간에 두 번 깨운다.
                alarms.Raise(new AlarmPayload(
                    AlarmKind.LocalEngineDown,
                    healthy ? AlarmSeverity.Info : AlarmSeverity.Critical,
                    engine.Id,
                    detail));
            },
        };

        log.WriteLine(
            $"local-engine: {engine.Id} 감시 시작 ({LocalEngineProbe.DefaultIntervalSeconds}초 주기"
            + (engine.ChecksModelHash ? " · 모델 해시 대조" : string.Empty) + ")");

        return probe;
    }

    /// <summary><c>/v1/chat/completions</c> 같은 경로가 붙어 있어도 기준 주소만 남긴다.</summary>
    private static Uri EndpointOf(string endpoint)
    {
        string text = endpoint.EndsWith('/') ? endpoint : endpoint + "/";

        return new Uri(text, UriKind.Absolute);
    }

    /// <summary>기록만 남긴다 — 워커 스레드에서 불리므로 블록하지 않는다.</summary>
    private static void LogAlarm(TextWriter log, ReplanBudgetAlarm alarm)
    {
        // 레이트리미터는 정상 동작의 일부라 로그를 남기지 않는다. 캡·강등·거절만 올린다.
        if (alarm.Kind == ReplanBudgetAlarmKind.RateLimited)
        {
            return;
        }

        log.WriteLine(
            $"budget: {alarm.Kind} · 요청 {alarm.Requested} → {alarm.Granted} · "
            + $"오늘 {alarm.TokensToday} tok · ${alarm.CostToday:0.####} · tick {alarm.At.Value}");
    }

    /// <summary>
    /// 엔진 설정을 찾아 읽는다. 없으면 null 이다.
    ///
    /// 탐색 기준은 ConfigPaths 한 곳이다 (A-04). 예전에는 작업 폴더 기준이라
    /// 같은 빌드가 실행 방식에 따라 다른 파일을 읽었고, 로그에는 무엇을 읽었는지 없었다.
    /// </summary>
    private static LlmOptions? LoadEngines(TextWriter log)
    {
        if (ConfigPaths.Resolve(LlmOptions.FileName) is not { } path)
        {
            return null;
        }

        try
        {
            LlmOptions llm = LlmOptions.Load(path);
            log.WriteLine($"llm-config: {path}");
            return llm;
        }
        catch (FileNotFoundException)
        {
            return null;
        }
    }

    private static string? FirstLocalEngineId(LlmOptions llm)
    {
        foreach (LlmEngineOptions engine in llm.Engines)
        {
            if (engine.IsLocal)
            {
                return engine.Id;
            }
        }

        return null;
    }

    /// <summary>
    /// 이 티어의 컴파일러를 만든다. <b>체인이 있으면 페일오버 클라이언트를 끼운다</b> (C-01).
    ///
    /// 체인의 첫 엔진이 단가·모델 태그의 기준이다 — 페일오버는 "같은 모델을 다른 경로로" 를
    /// 전제하므로 체인 안에서 단가가 크게 달라지면 그것은 체인 구성이 잘못된 것이다.
    /// </summary>
    private static IPlanCompiler? TryBuildCompiler(
        LlmOptions llm,
        string? engineId,
        MasterDataSet data,
        PromptPrefix prefix,
        CompileStatsCollector stats,
        DryRunValidator dryRun,
        IPlanReuseSource reuse,
        TextWriter log,
        string label,
        Func<Tick> now,
        IAlarmSink alarms,
        IContentModerator moderator,
        Func<LlmEngineOptions, IChatClient> connect)
    {
        // --t1-engine·--t2-engine 은 체인의 첫 자리를 덮어쓰는 것으로 의미를 유지한다.
        ImmutableArray<LlmEngineOptions> chain = llm.Chain(label.ToLowerInvariant(), engineId);

        if (chain.Length == 0)
        {
            LlmEngineOptions probe;

            try
            {
                probe = llm.Engine(engineId);
            }
            catch (InvalidDataException ex)
            {
                log.WriteLine($"warn: {label} 엔진을 못 찾았다 — {ex.Message}");
                return null;
            }

            log.WriteLine($"warn: {label} 엔진 '{probe.Id}' 의 키({probe.ApiKeyEnv})가 없다. 이 티어를 끈다.");
            return null;
        }

        LlmEngineOptions head = chain[0];

        if (chain.Length == 1)
        {
            log.WriteLine($"{label}: {head.Id}");

            return new LlmPlanCompiler(
                data, prefix, head, connect(head), stats, dryRun, reuse)
            {
                Moderator = moderator,
            };
        }

        var engines = new List<FailoverEngine>(chain.Length);

        foreach (LlmEngineOptions engine in chain)
        {
            engines.Add(new FailoverEngine(
                engine.Id, connect(engine), new CircuitBreaker()));
        }

        var failover = new FailoverChatClient(
            engines,
            now,
            e => alarms.Raise(new AlarmPayload(
                AlarmKind.Failover,
                e.To is null ? AlarmSeverity.Critical : AlarmSeverity.Warning,
                e.From,
                e.To is null
                    ? $"{label} 체인이 전부 실패했다 ({e.From}: {e.Reason}). 티어 강등으로 간다"
                    : $"{label} 페일오버 {e.From} → {e.To} ({e.Reason}). "
                      + "프리픽스 캐시는 제공사별이라 미적중이 난다")));

        log.WriteLine($"{label}: 체인 {string.Join(" → ", failover.EngineIds)}");

        return new LlmPlanCompiler(data, prefix, head, failover, stats, dryRun, reuse)
        {
            Moderator = moderator,
        };
    }
}

/// <summary>
/// 인접 버킷 재사용 공급원. docs/12 §7.
///
/// <c>tools/Npc.Prebake</c> 의 같은 이름 타입과 같은 한 줄이다 — 구현이
/// <c>BucketNeighbors</c>(Npc.Planning)의 정적 메서드이고 <c>Npc.Llm</c> 은 그것을 참조하지 않으므로
/// (AGENTS.md §3) 어댑터는 참조하는 쪽마다 필요하다.
/// </summary>
internal sealed class NeighborReuseSource(PlanStore store, MasterDataSet data) : IPlanReuseSource
{
    /// <inheritdoc />
    public bool TryReuse(BucketKey target, out CompiledPlan? plan, out BucketKey source) =>
        BucketNeighbors.TryReuse(target, store, data, out plan, out source);
}
