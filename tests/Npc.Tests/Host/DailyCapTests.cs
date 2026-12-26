using System.Collections.Immutable;
using Microsoft.Extensions.AI;
using Npc.Contracts;
using Npc.Core;
using Npc.Host;
using Npc.Host.Replan;
using Npc.Llm;
using Npc.Planning;
using Npc.Runtime;
using Npc.Tests.Runtime;

namespace Npc.Tests.Host;

/// <summary>일일 캡 시험이 나눠 쓰는 호스트. 한 틱도 돌리지 않는다 — 조립에 넣을 부품만 빌린다.</summary>
public sealed class IdleHost : IAsyncDisposable
{
    internal NpcHost Host { get; } = Create();

    public ValueTask DisposeAsync() => Host.DisposeAsync();

    private static NpcHost Create()
    {
        Assert.True(HostOptions.TryParse(["--loopback", "--no-llm", "--npcs", "4", "--no-dashboard", "--snapshot-interval-s", "0"], out HostOptions options, out string? error), error);
        Assert.True(options.TryResolvePaths(out options, out error), error);
        return NpcHost.Create(options, TextWriter.Null);
    }
}

/// <summary>
/// 외부로 나간 호출은 <b>어느 자리로 나갔든</b> 일일 캡이 센다 (AGENTS.md §2.7).
///
/// 회귀 — T2 만 켜면 비어 있는 T1 자리를 T2 엔진이 메꾸는데, 캡 · 초당 상한 · 장애로 T1 로 내려간 요청이 그 자리를 통해
/// 같은 외부 엔진으로 나가면서 '로컬' 로 적혔다. 캡에 닿은 뒤에도 과금이 멈추지 않았다.
///
/// 조립은 진짜(<see cref="TierWiring"/>)고 모델만 가짜다.
/// </summary>
[Collection(AllocationCollection.Name)]
public sealed class DailyCapTests(IdleHost idle) : IClassFixture<IdleHost>
{
    private const long Day = ReplanBudget.TicksPerDay;

    private static readonly long s_cap = ReplanBudgetLimits.Measured.DailyTokenCap;

    /// <summary>외부 엔진이 앉을 수 있는 자리 전부. 마지막 것은 로컬이 죽어 체인의 다음인 외부로 넘어간다.</summary>
    public static TheoryData<string> Setups => ["t2 only", "paid t1", "local then paid t1"];

    /// <summary>
    /// 캡에서 먼 동안에도 하나도 빠뜨리지 않는다. 초당 상한에 걸려 밀려난 요청이 다른 자리로 새던 구간이다.
    /// </summary>
    [Theory]
    [MemberData(nameof(Setups))]
    public async Task BeforeTheCap_EveryPaidAnswerIsCounted(string setup)
    {
        await using Bench bench = New(setup, tokensPerCall: 1_000);

        for (int i = 0; i < 30; i++)
        {
            await bench.AskBothAsync();
        }

        Assert.True(bench.PaidCalls > 0);
        Assert.True(bench.Budget.RateLimited > 0);
        Assert.Equal(bench.PaidCalls * 1_000L, bench.Budget.TokensToday);
        Assert.Equal(bench.PaidCalls * 0.0001, bench.Budget.CostToday, 9);
        Assert.Equal(0, bench.Budget.LocalTokensToday);
    }

    /// <summary>정확히 캡까지 쓰고, 그 뒤로는 한 번도 나가지 않고, 날이 바뀌면 0 부터 다시 센다.</summary>
    [Theory]
    [MemberData(nameof(Setups))]
    public async Task AtTheCap_NothingGoesOutUntilTheNextDay(string setup)
    {
        await using Bench bench = New(setup, tokensPerCall: 1_500_000);

        for (int i = 0; i < 20 && bench.Budget.TokensToday < s_cap; i++)
        {
            bench.Clock.RestoreTo(new Tick(i * 100), 0);
            await bench.AskBothAsync();
        }

        Assert.Equal(s_cap, bench.Budget.TokensToday);
        Assert.Equal(10, bench.PaidCalls);

        for (int i = 0; i < 20; i++)
        {
            bench.Clock.RestoreTo(new Tick(10_000 + (i * 100)), 0);
            await bench.AskBothAsync();
        }

        Assert.Equal(10, bench.PaidCalls);

        bench.Clock.RestoreTo(new Tick(Day), 0);
        await bench.AskBothAsync();
        Assert.True(bench.PaidCalls > 10);
        Assert.Equal((bench.PaidCalls - 10) * 1_500_000L, bench.Budget.TokensToday);
    }

    /// <summary>T1 자리의 외부 엔진은 호출마다 산다. 첫 답이 캡을 채웠으면 고쳐 묻지 않는다.</summary>
    [Fact]
    public async Task PaidT1_DoesNotRetryPastTheCap()
    {
        await using Bench bench = New("paid t1", tokensPerCall: 5_000_000);

        for (int i = 0; i < 5; i++)
        {
            bench.Clock.RestoreTo(new Tick(i * 100), 0);
            PlanCompileResult result = await bench.AskAsync(PlanQuality.Individual);
            Assert.Equal(i == 0, result.Plan is not null);
        }

        Assert.Equal(3, bench.PaidCalls);
        Assert.Equal(s_cap, bench.Budget.TokensToday);
        Assert.Equal(0, bench.Budget.LocalTokensToday);
    }

    /// <summary>워커 여럿이 같은 잔량을 보고 같이 넘어가지 않는다. 한 건 몫만 남았으면 한 건만 나간다.</summary>
    [Fact]
    public void WorkersRacingForTheLastSlot_OnlyOneWins()
    {
        for (int round = 0; round < 300; round++)
        {
            var budget = new ReplanBudget(ReplanBudgetLimits.Measured with { T2RequestsPerSecond = 1_000, DailyTokenCap = 1_000, DailyCostCapUsd = 0 });
            using var start = new Barrier(8);
            int won = 0;

            Thread[] workers = [.. Enumerable.Range(0, 8).Select(_ => new Thread(() =>
            {
                start.SignalAndWait();

                if (budget.TryAcquire(Tier.T2, 1_000, new Tick(0)))
                {
                    Interlocked.Increment(ref won);
                }
            }))];

            Array.ForEach(workers, w => w.Start());
            Array.ForEach(workers, w => w.Join());
            Assert.Equal(1, won);
            Assert.Equal(1_000, budget.TokensToday);
        }
    }

    /// <summary>대조 — 진짜 로컬이 있으면 캡 뒤에도 T1 로 내려가 계속 답한다. 로컬의 답은 캡에 들지 않는다.</summary>
    [Fact]
    public async Task RealLocal_KeepsAnsweringPastTheCap()
    {
        await using Bench bench = New("local t1", tokensPerCall: 1_500_000);

        for (int i = 0; i < 20; i++)
        {
            bench.Clock.RestoreTo(new Tick(i * 100), 0);
            await bench.AskAsync(PlanQuality.Archetype);
        }

        Assert.Equal(10, bench.PaidCalls);
        Assert.Equal(30, bench.Free.Calls);
        Assert.Equal(s_cap, bench.Budget.TokensToday);
        Assert.Equal(15, bench.Budget.Downgrades);
    }

    /// <summary>
    /// 자정을 걸친 호출은 부른 날의 것이다. 새 날에서 추정분을 돌려받으면 그만큼 캡이 늘어난다.
    /// </summary>
    [Fact]
    public async Task CallAcrossMidnight_DoesNotRefundTheNewDay()
    {
        await using Bench bench = New("t2 only", tokensPerCall: 1_000);
        bench.Clock.RestoreTo(new Tick(Day - 1), 0);
        bench.Paid.Hold = new TaskCompletionSource();
        Task late = bench.AskAsync(PlanQuality.Archetype);

        bench.Clock.RestoreTo(new Tick(Day), 0);
        TaskCompletionSource held = bench.Paid.Hold;
        bench.Paid.Hold = null;
        await bench.AskAsync(PlanQuality.Archetype);
        Assert.Equal(2_000, bench.Budget.TokensToday);

        held.SetResult();
        await late;
        Assert.Equal(2_000, bench.Budget.TokensToday);
        Assert.Equal(4_000, bench.Budget.TokensTotal);
    }

    /// <summary>사용량을 안 적어 주는 제공사도 있다. 0 으로 세면 캡이 영영 차지 않는다.</summary>
    [Theory]
    [MemberData(nameof(Setups))]
    public async Task AnswerWithoutUsage_IsStillCounted(string setup)
    {
        await using Bench bench = New(setup, tokensPerCall: null);
        await bench.AskBothAsync();

        Assert.True(bench.PaidCalls > 0);
        Assert.True(bench.Budget.TokensToday >= (long)bench.PaidCalls * bench.PrefixTokens, $"{bench.Budget.TokensToday}");
        Assert.True(bench.Budget.CostToday > 0);
    }

    /// <summary>
    /// T2 킬스위치는 외부를 끊는 것이다. 벽시계 비용 상한(<see cref="BillingGuard"/>)이 당기는 것도 이것이라,
    /// T1 자리의 외부 엔진이 남으면 상한을 넘기고도 돈이 나간다.
    /// </summary>
    [Theory]
    [MemberData(nameof(Setups))]
    public async Task T2Switch_CutsEveryPaidEngine(string setup)
    {
        await using Bench bench = New(setup, tokensPerCall: 1_000);
        bench.Switches.Fire(KillSwitchTarget.T2);
        await bench.AskBothAsync();
        Assert.Equal(0, bench.PaidCalls);

        // 대조 — 풀면 나간다.
        bench.Switches.Clear(KillSwitchTarget.T2);
        await bench.AskBothAsync();
        Assert.True(bench.PaidCalls > 0);
    }

    /// <summary>
    /// 외부가 죽었을 때 메꾼 자리로 '페일오버' 하면 같은 죽은 엔진을 한 번 더 부른다. 부르지 않고, 못 만들었다고 답한다 —
    /// 대신 채운 폴백을 주면 버킷이 그것으로 굳어 외부가 살아나도 다시 만들지 않는다.
    /// </summary>
    [Fact]
    public async Task DeadProvider_IsNotCalledAgainThroughTheEmptySlot()
    {
        await using Bench bench = New("t2 only", tokensPerCall: 1_000);
        bench.Paid.Dead = true;
        PlanCompileResult result = await bench.AskAsync(PlanQuality.Archetype);

        Assert.Equal(LlmPlanCompiler.MaxAttempts, bench.PaidCalls);
        Assert.Null(result.Plan);
        Assert.Equal(0, bench.Budget.TokensToday);
    }

    private Bench New(string setup, int? tokensPerCall) => new(idle.Host, setup, tokensPerCall);

    /// <summary>진짜 조립 한 벌과 가짜 엔진들.</summary>
    private sealed class Bench : IAsyncDisposable
    {
        private readonly TierWiring _wiring;
        private readonly List<FakeEngine> _engines = [];

        public Bench(NpcHost host, string setup, int? tokensPerCall)
        {
            (string tier, string[] t1) = setup switch
            {
                "t2 only" => ("t2", Array.Empty<string>()),
                "paid t1" => ("all", ["paid-t1"]),
                "local then paid t1" => ("all", ["free", "paid-t1"]),
                "local t1" => ("all", ["free"]),
                _ => throw new ArgumentOutOfRangeException(nameof(setup)),
            };

            Assert.True(HostOptions.TryParse(["--loopback", "--tier", tier], out HostOptions options, out string? error), error);
            LlmOptions engines = new()
            {
                Default = "paid-t2",
                Engines = [Engine("paid-t2", LlmEngineKind.External), Engine("paid-t1", LlmEngineKind.External), Engine("free", LlmEngineKind.LlamaCpp)],
                Chains = ImmutableDictionary<string, ImmutableArray<string>>.Empty.Add("t2", ["paid-t2"]).Add("t1", [.. t1]),
            };

            Clock = new GameClock(host.Data.Buckets, 120);
            Prefix = PromptPrefix.Build(host.Data, TestPaths.MasterData);
            _wiring = TierWiring.Build(
                options, host.Data, TestPaths.MasterData, host.Core.Store, host.Plans, host.Core.ReplanQueue, host.Core.Handoff,
                host.Core.ReplanSnapshots, host.Core.IndividualPlans, host.Core.Swapper, host.Core.ZoneStates, Clock,
                TextWriter.Null, Switches, engines: engines, connect: engine =>
                {
                    var fake = new FakeEngine(engine, tokensPerCall) { Dead = setup == "local then paid t1" && engine.IsLocal };
                    _engines.Add(fake);
                    return fake;
                });
        }

        private PromptPrefix Prefix { get; }

        public GameClock Clock { get; }

        public KillSwitchState Switches { get; } = new();

        public ReplanBudget Budget => _wiring.Budget!;

        public int PrefixTokens => Prefix.TokenCount;

        public FakeEngine Paid => _engines.Single(e => e.Engine.Id == "paid-t2");

        public FakeEngine Free => _engines.Single(e => e.Engine.IsLocal);

        public int PaidCalls => _engines.Where(e => !e.Engine.IsLocal).Sum(e => e.Calls);

        public async Task AskBothAsync()
        {
            await AskAsync(PlanQuality.Archetype);
            await AskAsync(PlanQuality.Individual);
        }

        public async Task<PlanCompileResult> AskAsync(PlanQuality quality) => await _wiring.Router!.CompileAsync(
            new PlanRequest(
                new BucketKey(new ArchetypeId(3), TimeOfDay.Morning, RegionState.Peace, Climate.Fair),
                WorldFlags.IsDay,
                quality,
                quality == PlanQuality.Individual ? new NpcSnapshot([], []) : null),
            CancellationToken.None);

        public ValueTask DisposeAsync() => _wiring.DisposeAsync();

        /// <summary>입력 백만 토큰에 0.1달러. 토큰 캡(1.5달러어치)이 비용 캡(2달러)보다 먼저 닿는다.</summary>
        private static LlmEngineOptions Engine(string id, LlmEngineKind kind) => new(
            id, kind, id, Endpoint: string.Empty,
            InputUsdPerMTok: kind == LlmEngineKind.External ? 0.1 : 0);
    }

    /// <summary>늘 엉터리로 답하는 엔진. 그래서 요청 하나에 두 번 불린다.</summary>
    private sealed class FakeEngine(LlmEngineOptions engine, int? tokens) : IChatClient
    {
        public LlmEngineOptions Engine => engine;

        public int Calls { get; private set; }

        public bool Dead { get; set; }

        public TaskCompletionSource? Hold { get; set; }

        public async Task<ChatResponse> GetResponseAsync(
            IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
        {
            Calls++;

            if (Dead)
            {
                throw new HttpRequestException("connection refused");
            }

            if (Hold is { } hold)
            {
                await hold.Task;
            }

            return new ChatResponse(new ChatMessage(ChatRole.Assistant, "no"))
            {
                Usage = tokens is { } count ? new UsageDetails { InputTokenCount = count, OutputTokenCount = 0 } : null,
            };
        }

        public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
            IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public object? GetService(Type serviceType, object? serviceKey = null) => null;

        public void Dispose()
        {
        }
    }
}
