using Npc.Contracts;
using Npc.Core;
using Npc.Core.Plan;
using Npc.Core.Validation;
using Npc.Host.Replan;
using Npc.Llm;
using Npc.MasterData;
using Npc.Planning;
using Npc.Runtime;

namespace Npc.Tests.Host;

/// <summary>docs/14 §4 — 워커는 틱 루프 밖에서 돌고 PendingPlanId 한 칸만 건드린다.</summary>
public sealed class ReplanWorkerTests
{
    private static readonly MasterDataSet s_data = MasterDataLoader.Load(TestPaths.MasterData);

    /// <summary>고정 플랜을 돌려주는 컴파일러. <see cref="Gate"/> 로 워커를 안에 붙잡아 둘 수 있다.</summary>
    private sealed class StubCompiler(CompiledPlan? plan) : IPlanCompiler
    {
        private int _calls;

        public int Calls => Volatile.Read(ref _calls);

        public List<int> ThreadIds { get; } = [];

        /// <summary>호출이 안에 들어오면 신호한다.</summary>
        public ManualResetEventSlim? Entered { get; init; }

        /// <summary>
        /// 신호가 올 때까지 <b>동기로</b> 기다린다. 비동기 대기로 하면 워커가 스레드를 놓아
        /// 그 스레드가 테스트 스레드로 재사용될 수 있고, 그러면 스레드 id 비교가 무의미해진다.
        /// </summary>
        public ManualResetEventSlim? Hold { get; init; }

        /// <summary>지금까지 기록된 스레드 id. 잠금 아래에서 복사한다.</summary>
        public int[] Snapshot()
        {
            lock (ThreadIds)
            {
                return [.. ThreadIds];
            }
        }

        public ValueTask<PlanCompileResult> CompileAsync(
            PlanRequest request, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _calls);

            lock (ThreadIds)
            {
                ThreadIds.Add(Environment.CurrentManagedThreadId);
            }

            Entered?.Set();
            Hold?.Wait(cancellationToken);

            return ValueTask.FromResult(new PlanCompileResult(
                plan,
                plan is null ? ValidationResult.Fail(ValidationStage.Schema, "V1.PARSE", -1, "테스트") : ValidationResult.Ok,
                CompileStats.None with { Model = "stub", PromptTokens = 100, CompletionTokens = 10 },
                "{}"));
        }
    }

    private sealed record Rig(
        NpcStore Store,
        ReplanQueue Queue,
        ReplanHandoff Handoff,
        ReplanSnapshots Snapshots,
        IndividualPlanPool Pool,
        PlanSwapper Swapper,
        IndividualReplanSource Source,
        PlanStore Plans);

    private const long Day = 14_400;

    private static Rig NewRig(int npcs = 8)
    {
        var store = new NpcStore();
        store.Allocate(npcs, s_data.Items.MaxCode + 1);

        for (int i = 0; i < npcs; i++)
        {
            store.StepStatus[i] = (byte)StepStatus.Ready;
            store.ArchetypeCode[i] = 1;
            store.Flags[i] = WorldFlags.IsDay | WorldFlags.RegionPeaceful;
        }

        var queue = new ReplanQueue(npcs);
        var snapshots = new ReplanSnapshots(npcs);
        var pool = new IndividualPlanPool();
        var swapper = new PlanSwapper(store);
        PlanStore plans = PlanStore.CreateIdleOnly(s_data);

        var handoff = new ReplanHandoff();

        var source = new IndividualReplanSource(
            store, queue, handoff, snapshots, pool, swapper, s_data, () => TimeOfDay.Morning)
        {
            DeviationInterval = Day,
        };

        return new Rig(store, queue, handoff, snapshots, pool, swapper, source, plans);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void LateResult_CannotCrossDespawn(int next)
    {
        Rig r = NewRig();
        Assert.True(r.Store.Bind(0, 1));
        r.Queue.TryEnqueueUrgent(0, 1);
        r.Handoff.Pump(r.Queue);
        Assert.True(r.Source.TryTake(new Tick(1), out ReplanJob old));

        r.Queue.TryEnqueueUrgent(0, 1);
        r.Handoff.Pump(r.Queue);
        r.Queue.TryEnqueueUrgent(0, 2);
        r.Store.ClearSlot(0);
        Assert.True(r.Store.Bind(0, next));
        r.Store.MakeReady(0);
        r.Store.ArchetypeCode[0] = 1;
        r.Handoff.Pump(r.Queue);
        Assert.False(r.Source.TryTake(new Tick(2), out _));
        r.Source.Apply(old, SomePlan(r.Plans), new Tick(3));
        Assert.False(r.Swapper.HasPending(0));

        r.Queue.TryEnqueue(0, 5f);
        r.Handoff.Pump(r.Queue);
        Assert.True(r.Source.TryTake(new Tick(4), out ReplanJob current));
        Assert.Equal(next, current.GlobalNpc);
    }

    [Fact]
    public void StaleTicket_DoesNotConsumeNewerSnapshotOrReturnToNextResident()
    {
        Rig r = NewRig();
        Assert.True(r.Store.Bind(0, 1));
        r.Queue.TryEnqueue(0, 5f);
        r.Snapshots.Capture(0, (WorldFlags)0xffff, new Tick(1), 5f);
        r.Handoff.Pump(r.Queue);
        r.Queue.TryEnqueue(0, 6f);
        r.Snapshots.Capture(0, r.Store.Flags[0], new Tick(2), 6f);
        Assert.False(r.Source.TryTake(new Tick(3), out _));
        Assert.Equal(1, r.Handoff.ReturnCount);
        r.Handoff.Pump(r.Queue);
        Assert.True(r.Source.TryTake(new Tick(4), out ReplanJob current));
        Assert.Equal(2, current.QueuedTick);
        r.Store.ClearSlot(0);
        Assert.True(r.Store.Bind(0, 1));
        r.Handoff.DrainReturns(r.Queue);
        Assert.False(r.Queue.Contains(0));
    }

    [Fact]
    public void NewerUrgentJob_SurvivesOlderCompletionAndCancellation()
    {
        Rig r = NewRig();
        r.Queue.TryEnqueue(0, 5f);
        r.Handoff.Pump(r.Queue);
        Assert.True(r.Source.TryTake(new Tick(1), out ReplanJob old));
        r.Queue.TryEnqueueUrgent(0, 1);
        r.Handoff.Pump(r.Queue);
        Assert.True(r.Source.TryTake(new Tick(2), out ReplanJob current));
        r.Source.Apply(current, SomePlan(r.Plans), new Tick(3));
        int id = r.Store.PendingPlanId[0];
        r.Source.Apply(old, SomePlan(r.Plans), new Tick(4));
        r.Source.Abandon(old, new Tick(5));
        Assert.NotEqual(0, id);
        Assert.Equal(id, r.Store.PendingPlanId[0]);

        r.Queue.TryEnqueue(0, 5f);
        r.Handoff.Pump(r.Queue);
        Assert.False(r.Source.TryTake(new Tick(6), out _));
    }

    private static CompiledPlan SomePlan(PlanStore plans) => plans[PlanStore.IdlePlanId];

    /// <summary>
    /// T4-10 완료 조건 — 워커는 틱 스레드와 다른 스레드에서 돈다.
    /// 워커가 틱 루프를 블록하면 틱 p99 가 폭증한다 (docs/14 §10).
    ///
    /// <b>스레드 id 를 그냥 비교하면 안 된다</b> — xunit 도 워커도 스레드 풀에서 돌기 때문에
    /// 테스트 스레드가 나중에 워커에 재사용될 수 있다. 대신 <b>워커를 컴파일러 안에서 붙잡아 두고</b>
    /// 그 동안 이 스레드가 틱을 계속 돌린다. 틱이 진행됐다는 것 자체가 "워커가 틱 루프를 막지 않았다" 이고,
    /// 붙잡힌 순간의 스레드 id 는 지금 틱을 돌리는 이 스레드와 반드시 다르다.
    /// </summary>
    [Fact]
    public async Task Worker_RunsOutsideTickLoop()
    {
        Rig rig = NewRig(64);

        using var entered = new ManualResetEventSlim(false);
        using var hold = new ManualResetEventSlim(false);
        var compiler = new StubCompiler(SomePlan(rig.Plans))
        {
            Entered = entered,
            Hold = hold,
        };

        var worker = new ReplanWorker(
            rig.Source, compiler, () => new Tick(0), workers: ReplanWorker.DefaultT1Workers);

        for (int npc = 0; npc < 32; npc++)
        {
            rig.Queue.TryEnqueue(npc, npc);
            rig.Snapshots.Capture(npc, rig.Store.Flags[npc], new Tick(0), npc);
        }

        rig.Handoff.Pump(rig.Queue, max: 64);   // 틱 루프가 하는 일

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        await worker.StartAsync(cts.Token);

        // 워커가 컴파일러 안에 들어와 스레드를 점유한 채 붙잡혔다.
        //
        // 안쪽 시한을 바깥 cts 와 맞춘다. 이 테스트는 StubCompiler 가 풀 스레드 둘을 동기로
        // 붙잡는데, 전체 스위트를 병렬로 돌릴 때는 스레드 풀이 그 둘을 내주기까지 시간이 걸린다
        // (풀은 최소치를 넘으면 초당 한둘씩만 늘린다). 10초라는 짧은 안쪽 시한은 근거가 없었고
        // 부하가 걸린 회차에서만 터졌다 — 풀이 30초 안에 두 건을 못 잡으면 그건 진짜 문제다.
        Assert.True(
            entered.Wait(TimeSpan.FromSeconds(30)),
            $"워커가 컴파일러에 들어오지 않았다 (호출 {compiler.Calls}회).");

        // 이 시점부터 아래 200틱까지 이 스레드는 틱만 돈다. 붙잡힌 워커의 스레드와 겹칠 수 없다.
        int tickThread = Environment.CurrentManagedThreadId;

        // 워커가 블록하고 있어도 틱 루프는 막히지 않는다.
        int ticks = 0;
        var loop = new NpcServerLoop(
            new Fakes.NullSinkLink(),
            new GameClock(s_data.Buckets, 60),
            new EventApplier(s_data, rig.Store, new GameClock(s_data.Buckets, 60), new CorrelationTable(rig.Store.Count)),
            new InterruptMatcher(s_data, rig.Store),
            new CognitionScheduler(rig.Store, new LodBandSet(rig.Store), rig.Plans),
            NewExecutor(rig),
            rig.Swapper,
            new LodBandSet(rig.Store),
            rig.Queue)
        {
            Handoff = rig.Handoff,
        };

        for (; ticks < 200; ticks++)
        {
            loop.RunTick(new Tick(ticks + 1));
        }

        Assert.Equal(200, loop.TicksProcessed);
        Assert.Equal(tickThread, Environment.CurrentManagedThreadId);

        // 붙잡힌 워커는 이 스레드가 아니다 — 이 스레드는 방금 200틱을 돌렸다.
        int[] workerThreads = compiler.Snapshot();
        Assert.NotEmpty(workerThreads);
        Assert.DoesNotContain(tickThread, workerThreads);

        hold.Set();

        while ((rig.Queue.Count > 0 || rig.Handoff.PendingCount > 0) && !cts.IsCancellationRequested)
        {
            await Task.Delay(10, cts.Token);
        }

        await worker.StopAsync(CancellationToken.None);

        Assert.Equal(2, worker.Workers);
        Assert.True(worker.Applied > 0, "워커가 아무 플랜도 반영하지 않았다.");
        Assert.Equal(0, worker.Failed);
    }

    private static PlanExecutor NewExecutor(Rig rig) => new(
        s_data,
        rig.Store,
        rig.Plans,
        new CorrelationTable(rig.Store.Count),
        new CommandEmitter(s_data, new PoiBinder(s_data.Pois)),
        60)
    {
        Swapper = rig.Swapper,
        ReplanQueue = rig.Queue,
    };

    /// <summary>워커는 <c>PendingPlanId</c> 한 칸만 쓴다. 그 밖의 상태는 건드리지 않는다.</summary>
    [Fact]
    public async Task Worker_OnlyWritesPendingPlanId()
    {
        Rig rig = NewRig();
        var compiler = new StubCompiler(SomePlan(rig.Plans));

        var worker = new ReplanWorker(rig.Source, compiler, () => new Tick(100), workers: 1);

        rig.Queue.TryEnqueue(3, 5f);
        rig.Snapshots.Capture(3, rig.Store.Flags[3], new Tick(90), 5f);
        rig.Handoff.Pump(rig.Queue);   // 틱 루프가 하는 일

        ulong before = rig.Store.StateHash();

        Assert.True(await worker.PumpOnceAsync(CancellationToken.None));

        // PendingPlanId 는 StateHash 에 들어가지 않는다 — 아직 아무 상태도 안 바뀌었어야 한다.
        Assert.Equal(before, rig.Store.StateHash());

        // 대여된 개별 플랜 슬롯이 음수 id 로 걸려 있다.
        int pending = Volatile.Read(ref rig.Store.PendingPlanId[3]);
        Assert.True(IndividualPlanPool.IsIndividual(pending), $"PendingPlanId 가 {pending} 다.");
        Assert.Equal(3, rig.Pool.OwnerOf(pending));
        Assert.Equal(1, rig.Pool.Assigned);
        Assert.Equal(1, rig.Swapper.Requested);

        // 다른 NPC 는 손대지 않았다.
        for (int npc = 0; npc < rig.Store.Count; npc++)
        {
            if (npc != 3)
            {
                Assert.Equal(0, Volatile.Read(ref rig.Store.PendingPlanId[npc]));
            }
        }
    }

    [Fact]
    public async Task ParallelSteps_ConsumeOnlyTheRequestedIndividualPlanAtTheBoundary()
    {
        Rig r = NewRig(1024);
        r.Plans.Individual = r.Pool;
        for (int i = 0; i < r.Store.Count; i++) Assert.True(r.Store.Bind(i, i + 1));
        const int Target = 987;
        Assert.True(s_data.Archetypes.TryGet("blacksmith", out ArchetypeDef smith));
        r.Store.ArchetypeCode[Target] = smith.Code.Value;
        r.Store.WorkPoi[Target] = s_data.Pois.OfSubtype("smithy")[0].Value;
        CompiledPlan replacement = s_data.Fallbacks!.Plans.First(entry => entry.Archetype == smith.Code).Plan;
        var worker = new ReplanWorker(r.Source, new StubCompiler(replacement), () => new Tick(0), workers: 1);
        Assert.True(r.Queue.TryEnqueueUrgent(Target, 3));
        r.Handoff.Pump(r.Queue);
        Assert.True(await worker.PumpOnceAsync(CancellationToken.None));
        int id = r.Store.PendingPlanId[Target];
        Assert.True(id < 0);
        // 첫 틱은 기존 Wait의 완료와 보류 플랜 적용, 둘째 틱은 새 스텝의 병렬 발행이다.
        for (int i = 0; i < Target; i++)
        {
            r.Store.StepDeadlineTick[i] = 2;
        }

        r.Store.StepStatus[Target] = (byte)StepStatus.Completed;
        var link = new Fakes.RecordingLink();
        var clock = new GameClock(s_data.Buckets, 60);
        var bands = new LodBandSet(r.Store);
        var loop = new NpcServerLoop(link, clock,
            new EventApplier(s_data, r.Store, clock, new CorrelationTable(r.Store.Count)),
            new InterruptMatcher(s_data, r.Store), new CognitionScheduler(r.Store, bands, r.Plans),
            NewExecutor(r), r.Swapper, bands, r.Queue)
        { NpcWorkers = 4, Handoff = r.Handoff };
        link.Push(new GameEvent { Kind = GameEventKind.TickSync, Sequence = 1, OccurredAt = new Tick(2) });
        link.Complete();
        await loop.RunAsync(CancellationToken.None);

        Assert.True(loop.OffloadedSteps > 0);
        Assert.Equal(id, r.Store.PlanId[Target]);
        Assert.False(r.Swapper.HasPending(Target));
        Assert.Single(r.Store.PlanId, value => value < 0);
        NpcCommand first = link.Commands.First(command => command.Npc.Value == Target + 1);
        Assert.Equal(2, first.IssuedAt.Value);
        Assert.Equal(NpcCommandKind.MoveTo, first.Kind);
        Assert.Equal(r.Store.WorkPoi[Target], first.TargetPoi.Value);
    }

    /// <summary>일감이 없으면 아무 일도 하지 않는다.</summary>
    [Fact]
    public async Task Worker_IdlesOnEmptyQueue()
    {
        Rig rig = NewRig();
        var compiler = new StubCompiler(SomePlan(rig.Plans));
        var worker = new ReplanWorker(rig.Source, compiler, () => new Tick(0), workers: 1);

        Assert.False(await worker.PumpOnceAsync(CancellationToken.None));
        Assert.Equal(0, compiler.Calls);
        Assert.Equal(0, worker.Taken);
    }

    /// <summary>낡은 요청은 꺼내는 자리에서 폐기하고 지금 상태로 다시 넣는다 (T4-04 결선).</summary>
    [Fact]
    public async Task Worker_DiscardsStaleJobAndRequeues()
    {
        Rig rig = NewRig();
        var compiler = new StubCompiler(SomePlan(rig.Plans));
        var worker = new ReplanWorker(rig.Source, compiler, () => new Tick(200), workers: 1);

        rig.Queue.TryEnqueue(2, 4f);
        rig.Snapshots.Capture(2, WorldFlags.AtHome | WorldFlags.IsDawn, new Tick(100), 4f);
        rig.Handoff.Pump(rig.Queue);

        // 상황이 6비트 바뀌었다.
        rig.Store.Flags[2] = WorldFlags.InWilderness | WorldFlags.IsNight | WorldFlags.InCombat
            | WorldFlags.ThreatNearby | WorldFlags.IsInjured | VillageFlags.HasTool;

        // 낡았으므로 폐기한다. <b>여기서 바로 다시 집지 않는다</b> — 워커는 힙을 만지지 않으므로
        // 되돌리기만 하고 끝난다 (ReplanHandoff). 그래서 이번 회차는 일감이 없다.
        Assert.False(await worker.PumpOnceAsync(CancellationToken.None));
        Assert.Equal(1, rig.Source.Discarded);
        Assert.Equal(0, compiler.Calls);
        Assert.Equal(1, rig.Handoff.ReturnCount);

        // 다음 틱: 틱 루프가 되돌아온 것을 힙에 넣고 다시 통로로 보낸다.
        Assert.Equal(1, rig.Handoff.DrainReturns(rig.Queue));
        Assert.Equal(1, rig.Handoff.Pump(rig.Queue));

        // 이제 처리된다. 버킷은 지금 플래그에서 나온다.
        Assert.True(await worker.PumpOnceAsync(CancellationToken.None));
        Assert.Equal(1, compiler.Calls);
        Assert.Equal(1, worker.Applied);
    }

    /// <summary>첫 부름은 시간 초과, 둘째는 플랜, 셋째부터는 끝나라고 할 때까지 답이 없는 엔진.</summary>
    private sealed class HungEngine(CompiledPlan plan) : IPlanCompiler
    {
        private int _calls;

        public int Calls => Volatile.Read(ref _calls);

        public async ValueTask<PlanCompileResult> CompileAsync(PlanRequest request, CancellationToken cancellationToken)
        {
            switch (Interlocked.Increment(ref _calls))
            {
                case 1:
                    throw new TaskCanceledException("The operation was cancelled because it exceeded the configured timeout");

                case 2:
                    return new PlanCompileResult(plan, ValidationResult.Ok, CompileStats.None, "{}");

                default:
                    await Task.Delay(Timeout.Infinite, cancellationToken);
                    throw new InvalidOperationException("여기에 오지 않는다");
            }
        }
    }

    /// <summary>
    /// 엔진의 시간 초과도 취소 예외로 온다. 종료로 알고 워커가 끝나면 엔진이 돌아와도 서버를 다시 띄울 때까지
    /// 로컬 재계획이 없다 — 60초 멎은 엔진 하나로 워커 둘이 다 끝났고 로그에는 아무것도 없었다.
    /// </summary>
    [Fact]
    public async Task Worker_SurvivesEngineTimeoutButStopsOnShutdown()
    {
        Rig rig = NewRig();
        var engine = new HungEngine(SomePlan(rig.Plans));
        var router = new TieredPlanCompiler(engine, engine, new ReplanBudget(ReplanBudgetLimits.Measured with
        {
            T1RequestsPerSecond = 1_000,
        }), () => new Tick(0));
        var worker = new ReplanWorker(rig.Source, router, () => new Tick(0), workers: 1);

        for (int npc = 1; npc <= 3; npc++)
        {
            rig.Queue.TryEnqueue(npc, 5f - npc);
            rig.Snapshots.Capture(npc, rig.Store.Flags[npc], new Tick(0), 5f - npc);
        }

        rig.Handoff.Pump(rig.Queue);
        await worker.StartAsync(CancellationToken.None);

        Assert.True(
            SpinWait.SpinUntil(() => engine.Calls == 3, TimeSpan.FromSeconds(30)),
            $"시간 초과 뒤에 워커가 다음 청을 꺼내지 않았다 (부름 {engine.Calls}번).");
        Assert.Equal(1, worker.Failed);
        Assert.Equal(1, worker.Applied);

        // 진짜 종료는 부르던 중이어도 곧 끝난다.
        await worker.StopAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(30));
        Assert.True(worker.ExecuteTask!.IsCompleted);
        Assert.Equal(1, worker.Failed);
    }

    /// <summary>플랜을 못 만들면 아무것도 반영하지 않는다 — NPC 는 기존 플랜을 계속 쓴다.</summary>
    [Fact]
    public async Task Worker_LeavesPlanAloneOnFailure()
    {
        Rig rig = NewRig();
        var compiler = new StubCompiler(plan: null);
        var worker = new ReplanWorker(rig.Source, compiler, () => new Tick(10), workers: 1);

        rig.Queue.TryEnqueue(1, 3f);
        rig.Handoff.Pump(rig.Queue);   // 틱 루프가 하는 일
        rig.Snapshots.Capture(1, rig.Store.Flags[1], new Tick(10), 3f);

        Assert.True(await worker.PumpOnceAsync(CancellationToken.None));

        Assert.Equal(1, worker.Failed);
        Assert.Equal(0, worker.Applied);
        Assert.Equal(0, Volatile.Read(ref rig.Store.PendingPlanId[1]));
        Assert.Equal(0, rig.Pool.Assigned);

        // 실패를 다시 큐에 넣지 않는다 — 넣으면 실패가 무한 루프가 된다.
        Assert.False(rig.Queue.Contains(1));
    }

    /// <summary>
    /// 이탈은 플랜을 받자마자도 참이다. 간격이 없던 때는 같은 NPC 가 하루에 수십 번 첫 스텝으로 되돌아가
    /// 잠자리에 닿지 못했다 (docs/index.html#reference_metrics §15).
    /// </summary>
    [Fact]
    public async Task Deviation_DoesNotReplanTheSameNpcTwiceADay()
    {
        Rig rig = NewRig();
        var compiler = new StubCompiler(SomePlan(rig.Plans));
        long now = 100;
        var worker = new ReplanWorker(rig.Source, compiler, () => new Tick(now), workers: 1);

        Assert.True(await AskAsync(rig, worker, npc: 3, score: 5f));

        now += Day - 1;
        Assert.False(await AskAsync(rig, worker, npc: 3, score: 5f));
        Assert.True(await AskAsync(rig, worker, npc: 4, score: 5f));

        now += 1;
        Assert.True(await AskAsync(rig, worker, npc: 3, score: 5f));

        // 자는 NPC 는 하루가 지났어도 깨우지 않는다.
        rig.Store.StepStatus[5] = (byte)StepStatus.Holding;
        Assert.False(await AskAsync(rig, worker, npc: 5, score: 5f));
        Assert.Equal(3, compiler.Calls);
    }

    /// <summary>
    /// 인터럽트와 스텝 실패는 간격에도 잠에도 막히지 않는다. 버려질 이탈 요청이 통로에 가득해도 그 뒤에서 기다리지 않는다.
    /// </summary>
    [Theory]
    [InlineData(PlanExecutor.ReplanOnFailScore)]
    [InlineData(ReplanQueue.UrgentBase)]
    public async Task UrgentReplan_IsNotHeldBackByTheDeviationInterval(float score)
    {
        Rig rig = NewRig();
        var compiler = new StubCompiler(SomePlan(rig.Plans));
        var worker = new ReplanWorker(rig.Source, compiler, () => new Tick(100), workers: 1);

        Assert.True(await AskAsync(rig, worker, npc: 3, score: 5f));

        while (rig.Handoff.PendingCount < 200)
        {
            rig.Queue.TryEnqueue(3, 5f);
            rig.Handoff.Pump(rig.Queue);
        }

        rig.Store.StepStatus[3] = (byte)StepStatus.Holding;

        Assert.True(await AskAsync(rig, worker, npc: 3, score));
        Assert.Equal(2, compiler.Calls);
    }

    /// <summary>플랜을 못 받은 NPC 는 하루를 기다리지 않는다 — 예산이 거절했거나, 그 슬롯에 새로 온 NPC 다.</summary>
    [Fact]
    public async Task DeviationInterval_StartsOnlyForWhoGotAPlan()
    {
        Rig rig = NewRig();
        var refused = new ReplanWorker(rig.Source, new StubCompiler(plan: null), () => new Tick(100), workers: 1);
        var worker = new ReplanWorker(rig.Source, new StubCompiler(SomePlan(rig.Plans)), () => new Tick(101), workers: 1);
        Assert.True(rig.Store.Bind(3, 1));

        Assert.True(await AskAsync(rig, refused, npc: 3, score: 5f));
        Assert.True(await AskAsync(rig, worker, npc: 3, score: 5f));

        // 인터럽트가 청한 것이 거절되면, 뒤이은 이탈 요청이 그 NPC 의 유일한 다음 기회다.
        Assert.True(await AskAsync(rig, refused, npc: 3, ReplanQueue.UrgentBase));
        Assert.True(await AskAsync(rig, worker, npc: 3, score: 5f));

        rig.Store.ClearSlot(3);
        Assert.True(rig.Store.Bind(3, 2));
        Assert.True(await AskAsync(rig, worker, npc: 3, score: 5f));
    }

    /// <summary>요청 하나를 틱 루프가 하듯 통로에 놓고 워커를 한 번 돌린다. 모델을 불렀으면 true.</summary>
    private static ValueTask<bool> AskAsync(Rig rig, ReplanWorker worker, int npc, float score)
    {
        rig.Queue.TryEnqueue(npc, score);
        rig.Handoff.Pump(rig.Queue);

        return worker.PumpOnceAsync(CancellationToken.None);
    }

    /// <summary>플래그에서 지역상태·기후를 읽는다. 버킷 키 4차원이 다 채워진다.</summary>
    [Fact]
    public void Worker_BuildsFullBucketKey()
    {
        BucketSpace buckets = s_data.Buckets;

        WorldFlags war = buckets.FlagsOf(RegionState.War);
        WorldFlags storm = buckets.FlagsOf(Climate.Storm);

        Assert.Equal(RegionState.Peace, buckets.RegionStateOf(WorldFlags.RegionPeaceful));
        Assert.Equal(RegionState.War, buckets.RegionStateOf(war));
        Assert.Equal(Climate.Fair, buckets.ClimateOf(WorldFlags.None));
        Assert.Equal(Climate.Storm, buckets.ClimateOf(storm));

        BucketKey key = buckets.KeyOf(new ArchetypeId(7), TimeOfDay.Night, war | storm);

        Assert.Equal(7, key.A.Value);
        Assert.Equal(TimeOfDay.Night, key.T);
        Assert.Equal(RegionState.War, key.R);
        Assert.Equal(Climate.Storm, key.C);
    }
}
