using Npc.Contracts;
using Npc.Core.Plan;
using Npc.MasterData;
using Npc.Planning;
using Npc.Runtime;

namespace Npc.Hosting;

/// <summary>런타임 한 벌을 조립할 때 정하는 값.</summary>
public sealed record RuntimeCoreOptions
{
    /// <summary>1 = 실시간, 60 = 1초에 게임 1분.</summary>
    public required int TimeScale { get; init; }

    /// <summary>시작 게임 시각 0~23. 게임서버가 시각을 알려 주면 그쪽이 이긴다.</summary>
    public int InitialHour { get; init; } = 6;

    /// <summary>
    /// 게임이 이미 지나온 틱. 첫 틱은 이 다음이다. 0 이 아니면 그 틱의 시각에서 시작한다 —
    /// 저장한 게임을 이어 할 때 지난 틱을 전부 다시 돌지 않게 한다.
    /// </summary>
    public long StartTick { get; init; }

    /// <summary>전원이 이미 세계에 있는가. 거짓이면 <c>NpcSpawned</c> 를 받은 NPC 만 움직인다.</summary>
    public bool Spawned { get; init; } = true;

    /// <summary>재계획 점수 가중치.</summary>
    public Weights Weights { get; init; } = Weights.Default;

    /// <summary>틱당 인지 판정 상한. 음수면 기본값이다.</summary>
    public int ScanCap { get; init; } = -1;

    /// <summary>한 세계에서 명령을 계산하는 실행 흐름 수. 틱 작성자 포함.</summary>
    public int NpcWorkers { get; init; } = 1;

    /// <summary>런타임 스폰·디스폰을 받는가 (B-05).</summary>
    public bool DynamicRoster { get; init; }
}

/// <summary>
/// 조립된 런타임 한 벌. <b>링크도 LLM 도 모른다.</b>
///
/// <para>
/// 서비스(<c>Npc.Host</c>)와 인프로세스(<c>Npc.Sdk</c>)가 이것을 같이 쓴다. 조립을 두 벌 두면
/// 한쪽에서만 나는 버그가 생기고, 부하·리플레이 게이트는 서비스 쪽만 보므로 아무도 모른다.
/// </para>
///
/// <para>
/// 순서가 규약이다. <see cref="Build"/>(배열을 잡고 인구를 시드한다) → 스냅샷 복원(하는 쪽만) →
/// <see cref="Connect"/>(밴드를 세우고 루프를 만든다). 복원은 시드 위에 덮는 형태여야
/// 스냅샷이 담지 않는 값이 항상 채워진다.
/// </para>
/// </summary>
public sealed class NpcRuntimeCore
{
    private readonly EventApplier _applier;
    private readonly int _npcWorkers;

    private NpcRuntimeCore(
        MasterDataSet data,
        RosterPlan roster,
        PlanStoreBoot plans,
        RuntimeCoreOptions options)
    {
        _npcWorkers = options.NpcWorkers;
        Data = data;
        Roster = roster;
        Plans = plans.Store;

        Store = new NpcStore();

        // A-08 — 전역 id 역방향 표의 용량. <b>로스터가 아니라 인스턴스 표 전체</b>가 기준이다:
        // 동적 로스터면 아직 안 앉은 id 가 나중에 오고, 샤드를 나누면 우리 로스터의 id 는
        // 1..N 이 아니라 듬성듬성하다.
        Store.Allocate(roster.Capacity, data.Items.MaxCode + 1, roster.MaxInstanceId());

        Clock = new GameClock(data.Buckets, options.TimeScale, options.InitialHour);

        if (options.StartTick > 0)
        {
            Clock.RestoreTo(new Tick(options.StartTick), options.StartTick);
        }

        Correlations = new CorrelationTable(roster.Capacity);
        ZoneStates = new ZoneStateTable(data);

        var lodUpdater = new LodUpdater(Store) { ZoneStates = ZoneStates };

        _applier = new EventApplier(data, Store, Clock, Correlations, lodUpdater);

        // A-08 — 바인딩 후보를 샤드 존으로 제한한다. 0 이면 전체다.
        var emitter = new CommandEmitter(data, new PoiBinder(data.Pois) { ZoneMask = roster.ZoneMask });

        Swapper = new PlanSwapper(Store);
        ReplanQueue = new ReplanQueue(roster.Capacity);
        ReplanSnapshots = new ReplanSnapshots(roster.Capacity);
        IndividualPlans = new IndividualPlanPool();

        // 개별 재계획 플랜은 레지스트리가 아니라 512칸 링에서 온다 (T4-12).
        Plans.Individual = IndividualPlans;
        Swapper.Individuals = IndividualPlans;

        Executor = new PlanExecutor(data, Store, Plans, Correlations, emitter, options.TimeScale, Clock)
        {
            Swapper = Swapper,
            ReplanQueue = ReplanQueue,
        };

        Bands = new LodBandSet(Store);
        Cognition = new CognitionScheduler(Store, Bands, Plans, options.Weights)
        {
            Snapshots = ReplanSnapshots,
            ScanBudgetPerTick = options.ScanCap >= 0
                ? options.ScanCap
                : CognitionScheduler.MaxScansPerTick,
        };
        Interrupts = new InterruptMatcher(data, Store) { Snapshots = ReplanSnapshots };

        for (int i = 0; i < roster.Count; i++)
        {
            NpcInstanceDef def = roster.Roster.Npcs[i];

            _applier.Seed(i, in def);

            // B-05 — 슬롯 거주자를 기록한다. 정적 회차에서도 채운다: 경로를 갈라 두면
            // 한쪽만 나는 버그가 생긴다.
            Store.Bind(i, def.Id);
            Store.StepStatus[i] = (byte)(options.Spawned ? StepStatus.Ready : StepStatus.Unspawned);
            Executor.AssignPlan(i, new PlanId(plans.FallbackOf[def.Archetype.Value]));
            Store.PlanAssignedTick[i] = options.StartTick;
        }

        // B-05 — 켜지 않으면 null 이라 스폰이 슬롯을 새로 배정하지 않는다.
        if (options.DynamicRoster)
        {
            _applier.Roster = new DynamicRoster(
                roster.Instances, Store, _applier, Executor, plans.FallbackOf);
        }
    }

    /// <summary>마스터데이터.</summary>
    public MasterDataSet Data { get; }

    /// <summary>고른 로스터.</summary>
    public RosterPlan Roster { get; }

    /// <summary>플랜 스토어.</summary>
    public PlanStore Plans { get; }

    /// <summary>NPC 상태 (SoA). 틱 루프만 쓴다.</summary>
    public NpcStore Store { get; }

    /// <summary>게임 시계.</summary>
    public GameClock Clock { get; }

    /// <summary>상관 ID 표.</summary>
    public CorrelationTable Correlations { get; }

    /// <summary>존 상태.</summary>
    public ZoneStateTable ZoneStates { get; }

    /// <summary>이벤트 적용기. 중복·낡은 응답 계수를 읽는다.</summary>
    public EventApplier Applier => _applier;

    /// <summary>플랜 실행기.</summary>
    public PlanExecutor Executor { get; }

    /// <summary>플랜 스왑.</summary>
    public PlanSwapper Swapper { get; }

    /// <summary>재계획 큐.</summary>
    public ReplanQueue ReplanQueue { get; }

    /// <summary>재계획 요청 스냅샷.</summary>
    public ReplanSnapshots ReplanSnapshots { get; }

    /// <summary>개별 재계획 플랜 링.</summary>
    public IndividualPlanPool IndividualPlans { get; }

    /// <summary>LOD 밴드.</summary>
    public LodBandSet Bands { get; }

    /// <summary>인지 스캐너.</summary>
    public CognitionScheduler Cognition { get; }

    /// <summary>인터럽트.</summary>
    public InterruptMatcher Interrupts { get; }

    /// <summary>
    /// 틱 루프 ↔ 재계획 워커 인계 통로. 힙은 틱 루프만 만지고 워커는 이 통로만 본다 —
    /// 워커가 힙을 직접 꺼내면 데이터 레이스다.
    /// </summary>
    public ReplanHandoff Handoff { get; } = new();

    /// <summary>배열을 잡고 인구를 시드한다. 기동 시 1회.</summary>
    /// <param name="data">마스터데이터.</param>
    /// <param name="roster">고른 로스터.</param>
    /// <param name="plans">올린 플랜 스토어.</param>
    /// <param name="options">설정.</param>
    public static NpcRuntimeCore Build(
        MasterDataSet data, RosterPlan roster, PlanStoreBoot plans, RuntimeCoreOptions options)
    {
        ArgumentNullException.ThrowIfNull(data);
        ArgumentNullException.ThrowIfNull(roster);
        ArgumentNullException.ThrowIfNull(plans);
        ArgumentNullException.ThrowIfNull(options);

        return new NpcRuntimeCore(data, roster, plans, options);
    }

    /// <summary>
    /// 밴드를 세우고 링크에 물린 틱 루프를 만든다. 복원까지 끝난 뒤에 부른다.
    /// </summary>
    /// <param name="link">게임서버로 향하는 포트.</param>
    /// <param name="stopAtTick">이 틱에서 끝낸다. 0 이면 무제한.</param>
    public NpcServerLoop Connect(IGameServerLink link, long stopAtTick = 0)
    {
        ArgumentNullException.ThrowIfNull(link);

        Bands.Rebalance();

        return new NpcServerLoop(
            link, Clock, _applier, Interrupts, Cognition, Executor, Swapper, Bands, ReplanQueue)
        {
            StopAtTick = stopAtTick,
            NpcWorkers = _npcWorkers,
            Transition = new BucketTransition(Store, Plans, Data)
            {
                ZoneStates = ZoneStates,

                // D-04 — schedule_offset_min 은 게임 분이다. 틱으로 바꾸려면 배속을 알아야 한다.
                TimeScale = Clock.TimeScale,
            },
            Handoff = Handoff,
        };
    }
}
