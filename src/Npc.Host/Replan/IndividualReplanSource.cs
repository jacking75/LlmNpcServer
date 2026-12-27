using Npc.Contracts;
using Npc.Core;
using Npc.Core.Plan;
using Npc.Llm;
using Npc.MasterData;
using Npc.Planning;
using Npc.Runtime;

namespace Npc.Host.Replan;

/// <summary>
/// 개별 NPC 재계획 공급원. docs/14 §2·§4.
///
/// <see cref="ReplanQueue"/>(점수순 힙)에서 가장 급한 NPC 를 꺼내 <see cref="PlanRequest"/> 를 만든다.
/// 품질은 항상 <see cref="PlanQuality.Individual"/> 이라 티어 라우터가 T1(로컬·저지연·무비용)로 보낸다 —
/// 1회용 플랜에 T2 예산을 쓰지 않는다 (AGENTS.md §8).
///
/// <b>낡은 요청은 꺼내는 자리에서 폐기한다</b> (T4-04). 큐 대기 + 생성이 실측 37~51틱이라
/// 그 사이 상황이 바뀐 요청을 그대로 처리하면 LLM 예산이 왕복만 하고 진전이 없다.
///
/// <b>보류 ID만 원자적으로 게시한다.</b>
/// 실제 스왑은 실행기가 스텝 경계에서 한다 (docs/03 §6).
/// </summary>
internal sealed class IndividualReplanSource : IReplanSource
{
    private readonly NpcStore _store;
    private readonly ReplanQueue _queue;
    private readonly ReplanHandoff _handoff;
    private readonly ReplanSnapshots _snapshots;
    private readonly IndividualPlanPool _pool;
    private readonly PlanSwapper _swapper;
    private readonly MasterDataSet _data;
    private readonly Func<TimeOfDay> _timeOfDay;

    // 워커 전용이다. 틱은 이 잠금을 사용하지 않고 요청 인계와 보류 ID 교환만 한다.
    private readonly object _claims = new();
    private readonly long[] _servedTick;
    private readonly long[] _servedGeneration;
    private readonly long[] _active;
    private long _serial;

    private long _discarded;

    /// <summary>공급원을 만든다. 기동 시 1회.</summary>
    public IndividualReplanSource(
        NpcStore store,
        ReplanQueue queue,
        ReplanHandoff handoff,
        ReplanSnapshots snapshots,
        IndividualPlanPool pool,
        PlanSwapper swapper,
        MasterDataSet data,
        Func<TimeOfDay> timeOfDay)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(queue);
        ArgumentNullException.ThrowIfNull(handoff);
        ArgumentNullException.ThrowIfNull(snapshots);
        ArgumentNullException.ThrowIfNull(pool);
        ArgumentNullException.ThrowIfNull(swapper);
        ArgumentNullException.ThrowIfNull(data);
        ArgumentNullException.ThrowIfNull(timeOfDay);

        _store = store;
        _queue = queue;
        _handoff = handoff;
        _snapshots = snapshots;
        _pool = pool;
        _swapper = swapper;
        _data = data;
        _timeOfDay = timeOfDay;
        _servedTick = new long[store.Count];
        _servedGeneration = new long[store.Count];
        _active = new long[store.Count];
        _queue.TrackResidents(store.ResidentGeneration, snapshots);
        _swapper.Individuals = pool;
        Array.Fill(_servedTick, Never);
    }

    private const long Never = -1;

    /// <summary>
    /// 이탈만으로 청한 재계획을 같은 NPC 에게 다시 해 주기까지의 틱. 호스트는 게임 하루를 준다.
    ///
    /// 이탈 판정은 플랜 안의 장소 조건을 한꺼번에 요구해 여러 곳을 도는 플랜이면 거의 늘 참이다. 간격이 없으면
    /// 받은 플랜도 곧바로 이탈로 보여 다시 줄을 서고, 갈아탈 때마다 첫 스텝부터라 뒤쪽 스텝(귀가 · 자기)에
    /// 닿지 못한다. 사람이 적고 배속이 낮을수록 심하다.
    ///
    /// 인터럽트와 스텝 실패가 청한 것은 이 간격을 보지 않는다.
    /// </summary>
    public required long DeviationInterval { get; init; }

    /// <summary>
    /// 존 상태 표. 붙이면 버킷 키의 지역상태·기후가 정확해진다 (T4-13).
    /// 없으면 플래그에서 추정하므로 <c>Alert</c>·<c>Disaster</c>·<c>Cold</c> 버킷을 찾지 못한다.
    /// </summary>
    public ZoneStateTable? ZoneStates { get; init; }

    /// <inheritdoc />
    public string Name => "individual";

    /// <summary>
    /// 대기 깊이. <b>힙과 통로를 합친다</b> — 스필오버 판정(docs/14 §4)이 보는 것은
    /// "지금 T1 에 얼마나 밀려 있나" 이고, 통로에 놓인 것도 아직 처리 전이다.
    ///
    /// <c>_queue.Count</c> 를 워커 스레드에서 읽는 것은 안전하다. 한 필드 읽기이고
    /// 한 틱 낡은 값을 봐도 임계(64) 판정이 흔들릴 뿐 메모리 안전과 무관하다.
    /// </summary>
    public int Depth => _queue.Count + _handoff.PendingCount;

    /// <summary>낡아서 폐기하고 재삽입한 요청 수 (T4-04).</summary>
    public long Discarded => Interlocked.Read(ref _discarded);

    /// <inheritdoc />
    public bool TryTake(Tick now, out ReplanJob job)
    {
        // 같은 슬롯의 긴급 요청이 앞 요청을 추월해도 인출 순서와 소유권 변경은 일치해야 한다.
        lock (_claims)
        {
            while (_handoff.TryClaim(out ReplanTicket ticket))
            {
                int npc = ticket.Npc;
                long generation = ticket.Generation;
                if (GenerationOf(npc) != generation) continue;

                bool deviation = ticket.Score < PlanExecutor.ReplanOnFailScore;
                if (deviation && ((StepStatus)_store.StepStatus[npc] == StepStatus.Holding
                    || (_servedGeneration[npc] == generation && (_active[npc] != 0
                        || (_servedTick[npc] != Never && now.Value - _servedTick[npc] < DeviationInterval)))))
                {
                    continue;
                }

                WorldFlags flags = _store.Flags[npc];
                int global = _store.GlobalOf(npc);
                int subject = _store.RecentPlayer[npc];
                var archetype = new ArchetypeId(_store.ArchetypeCode[npc]);
                var zone = new ZoneId(_store.ZoneCode[npc]);
                if (GenerationOf(npc) != generation) continue;

                if (!_snapshots.Accept(ticket.Snapshot, flags))
                {
                    Interlocked.Increment(ref _discarded);
                    _handoff.TryReturn(ticket with { Snapshot = new ReplanRequestSnapshot(flags, now.Value, ticket.Score) });
                    continue;
                }

                BucketKey bucket = BucketOf(_data, ZoneStates, archetype, zone, flags, _timeOfDay());
                long serial = ++_serial;
                Volatile.Write(ref _active[npc], serial);
                _servedGeneration[npc] = generation;
                job = new ReplanJob(npc, bucket, flags, PlanQuality.Individual, ticket.Score,
                    ticket.Snapshot.QueuedTick, global, subject, Generation: generation, Serial: serial);
                return true;
            }
        }

        job = default;
        return false;
    }

    private long GenerationOf(int npc) => Volatile.Read(ref _store.ResidentGeneration[npc]);

    public bool IsCurrent(in ReplanJob job) =>
        Volatile.Read(ref _active[job.Npc]) == job.Serial
        && GenerationOf(job.Npc) == job.Generation && _store.GlobalOf(job.Npc) == job.GlobalNpc;

    /// <summary>
    /// 이 NPC 의 버킷 키. 아키타입과 시간대는 밖에서 오고, 지역상태·기후는 존 상태 표가 있으면
    /// 그쪽이 정확하다 — 플래그만으로는 <c>Alert</c>·<c>Disaster</c>·<c>Cold</c> 를 가를 수 없다.
    /// </summary>
    internal static BucketKey BucketOf(
        NpcStore store, MasterDataSet data, ZoneStateTable? zones, int npc, WorldFlags flags, TimeOfDay time) =>
        BucketOf(data, zones, new ArchetypeId(store.ArchetypeCode[npc]),
            new ZoneId(store.ZoneCode[npc]), flags, time);

    private static BucketKey BucketOf(
        MasterDataSet data, ZoneStateTable? zones, ArchetypeId archetype, ZoneId zone, WorldFlags flags, TimeOfDay time) =>
        zones is { } states
            ? new BucketKey(archetype, time, states.RegionOf(zone), states.ClimateOf(zone))
            : data.Buckets.KeyOf(archetype, time, flags);

    public void Apply(in ReplanJob job, CompiledPlan plan, Tick now)
    {
        ArgumentNullException.ThrowIfNull(plan);

        lock (_claims)
        {
            if (!IsCurrent(job)) return;
            int npc = job.Npc;
            int planId = _pool.Assign(plan, npc, now.Value, job.Generation);
            _servedTick[npc] = _swapper.RequestIndividual(npc, planId, job.Generation) ? now.Value : Never;
            Volatile.Write(ref _active[npc], 0);
        }
    }

    /// <inheritdoc />
    public void Abandon(in ReplanJob job, Tick now)
    {
        _ = now;
        lock (_claims)
        {
            if (!IsCurrent(job)) return;
            Volatile.Write(ref _active[job.Npc], 0);
            _servedTick[job.Npc] = Never;
        }
    }
}
