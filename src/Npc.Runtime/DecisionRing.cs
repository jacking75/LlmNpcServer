using Npc.Contracts;
using Npc.Core;
using Npc.Core.Plan;
using Npc.Planning;

namespace Npc.Runtime;

/// <summary>
/// 결정 한 건. <b>고정 크기 값 타입이다</b> — 틱 루프가 할당 없이 적는다.
/// 이름으로 바꾸는 일은 루프 밖의 소비자가 한다.
/// </summary>
/// <param name="Id">순증 번호. 1 부터. 같은 입력이면 같은 번호다.</param>
/// <param name="Parent">이 결정을 부른 결정의 번호. 0 = 없음.</param>
/// <param name="Tick">결정한 틱. 이벤트가 원인이면 그 이벤트의 발생 틱이다.</param>
/// <param name="Sequence">원인 이벤트의 시퀀스. 0 = 이벤트가 원인이 아니다.</param>
/// <param name="Flags">결정한 순간의 월드 플래그.</param>
/// <param name="Npc">전역 NPC id.</param>
/// <param name="Plan">결정한 뒤의 플랜 id. 음수는 개체 플랜이다.</param>
/// <param name="PreviousPlan">교체 전 플랜 id. 교체가 아니면 <paramref name="Plan"/> 과 같다.</param>
/// <param name="Correlation">
/// 관련 명령의 상관 ID. <see cref="DecisionKind.PlanSwap"/> · <see cref="DecisionKind.FailPolicy"/> ·
/// <see cref="DecisionKind.RetryDelayed"/> 는 아직 명령이 없으므로
/// <b>다음에 발급될 번호</b>를 담는다 — 이 값 이상인 그 NPC 의 첫 명령이 이 결정의 첫 명령이다.
/// </param>
/// <param name="Action">
/// 행동 code. 교체·정책은 <b>다음에 할</b> 행동, 실패는 <b>실패한</b> 행동, 인터럽트는 강제한 행동이다.
/// </param>
/// <param name="Detail">
/// 종류별 세부 — 인터럽트는 규칙 순번, 버킷 전환은 버킷 번호, 실패는 <see cref="ActionFailReason"/>,
/// 정책은 <see cref="StepFailPolicy"/>, 미룬 것은 쉬는 틱 수.
/// </param>
/// <param name="Code">
/// 인터럽트는 원인 이벤트 종류(<see cref="GameEventKind"/>), 미룬 것은 이어진 실패 수. 그 밖에는 0.
/// </param>
/// <param name="Step">스텝 번호. 뜻은 <paramref name="Action"/> 과 같다.</param>
/// <param name="Kind">종류.</param>
/// <param name="Cause">직접 원인.</param>
public readonly record struct DecisionRecord(
    long Id,
    long Parent,
    long Tick,
    long Sequence,
    WorldFlags Flags,
    int Npc,
    int Plan,
    int PreviousPlan,
    uint Correlation,
    ushort Action,
    ushort Detail,
    byte Code,
    byte Step,
    DecisionKind Kind,
    DecisionCause Cause);

/// <summary>
/// 결정 기록 링 (V2-110 · 결정 D5). <b>단일 생산자(틱 루프) · 단일 소비자(호스트)</b>다.
///
/// <para>
/// <b>붙이지 않으면 비용이 0 이다.</b> 각 결정 지점은 null 검사 하나만 한다. 붙여도 할당이 없다 —
/// 배열은 기동 때 잡고, 이후에는 구조체를 칸에 복사할 뿐이다 (AGENTS.md §2.1).
/// </para>
///
/// <para>
/// <b>넘치면 오래된 것을 덮어쓴다.</b> 생산자가 소비자를 기다리면 틱이 밀린다. 대신
/// <see cref="Lost"/> 가 몇 건을 잃었는지 말한다 — 잃은 기록을 "없었던 일" 로 읽으면 안 된다.
/// </para>
///
/// <para>
/// 기록은 게임 상태를 읽기만 한다. 붙이든 떼든 명령 열이 같다(<c>DecisionRecordingTests</c>).
/// </para>
/// </summary>
public sealed class DecisionRing
{
    /// <summary>기본 칸 수. NPC 5,000 의 첫 틱 배정과 스파이크를 담는다.</summary>
    public const int DefaultCapacity = 1 << 16;

    private readonly NpcStore _store;
    private readonly PlanStore _plans;
    private readonly CorrelationTable _correlations;
    private readonly DecisionRecord[] _slots;
    private readonly int _mask;

    // ── NPC 별 보조 표. 원인을 잇는 데만 쓴다. 틱 루프만 만진다 ──
    private readonly int[] _pendingPlan;        // 버킷 전환이 요청해 둔 플랜
    private readonly long[] _pendingDecision;   // 그 요청의 결정 번호
    private readonly long[] _failure;           // 마지막 실패의 결정 번호
    private readonly uint[] _forcedCorrelation; // 인터럽트가 강제한 명령
    private readonly ushort[] _forcedAction;
    private readonly bool[] _deviated;          // 지금 플랜에서 이탈을 이미 적었는가

    private long _head;   // 생산자가 다음에 쓸 번호 (0 부터). 결정 id 는 여기에 1 을 더한 값이다
    private long _tail;   // 소비자가 다음에 읽을 번호

    /// <summary>링을 만든다. 기동 시 1회.</summary>
    /// <param name="store">NPC 상태. 읽기만 한다.</param>
    /// <param name="plans">플랜 스토어. 스텝의 행동을 읽는다.</param>
    /// <param name="correlations">상관 ID 표. 다음 번호를 읽는다.</param>
    /// <param name="capacity">칸 수. 2의 거듭제곱으로 올림한다.</param>
    public DecisionRing(
        NpcStore store, PlanStore plans, CorrelationTable correlations, int capacity = DefaultCapacity)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(plans);
        ArgumentNullException.ThrowIfNull(correlations);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(capacity);

        int size = (int)System.Numerics.BitOperations.RoundUpToPowerOf2((uint)capacity);

        _store = store;
        _plans = plans;
        _correlations = correlations;
        _slots = new DecisionRecord[size];
        _mask = size - 1;
        _pendingPlan = new int[store.Count];
        _pendingDecision = new long[store.Count];
        _failure = new long[store.Count];
        _forcedCorrelation = new uint[store.Count];
        _forcedAction = new ushort[store.Count];
        _deviated = new bool[store.Count];
    }

    /// <summary>칸 수.</summary>
    public int Capacity => _slots.Length;

    /// <summary>적은 건수.</summary>
    public long Written => Volatile.Read(ref _head);

    /// <summary>소비자가 읽기 전에 덮인 건수. <b>0 이 아니면 기록이 온전하지 않다.</b></summary>
    public long Lost { get; private set; }

    /// <summary>소비자가 읽을 것이 남았는가.</summary>
    public bool HasUnread => _tail < Volatile.Read(ref _head);

    // ---------------------------------------------------------------- 소비자

    /// <summary>
    /// 밀린 기록을 꺼낸다. <b>소비자 스레드 하나만 부른다.</b>
    /// 0 을 돌려줘도 <see cref="HasUnread"/> 가 참이면 읽는 도중 덮인 것이니 다시 부른다.
    /// </summary>
    public int Drain(Span<DecisionRecord> destination)
    {
        long head = Volatile.Read(ref _head);
        long from = _tail;
        long oldest = head - _slots.Length;

        if (from < oldest)
        {
            Lost += oldest - from;
            from = oldest;
        }

        int count = (int)Math.Min(head - from, destination.Length);

        for (int i = 0; i < count; i++)
        {
            destination[i] = _slots[(int)((from + i) & _mask)];
        }

        // 복사하는 동안 생산자가 앞질러 덮은 칸은 두 기록이 섞였을 수 있다. 쓰는 중인 칸까지 버린다.
        Volatile.ReadBarrier();

        long safe = Volatile.Read(ref _head) + 1 - _slots.Length;
        int torn = (int)Math.Clamp(safe - from, 0, count);

        if (torn > 0)
        {
            destination[torn..count].CopyTo(destination);
            Lost += torn;
        }

        _tail = from + count;
        return count - torn;
    }

    // ---------------------------------------------------------------- 생산자 (틱 루프 전용)

    /// <summary>지금 자리에 있는 NPC 가 들고 시작하는 플랜을 적는다. 기록기를 붙일 때 한 번 부른다.</summary>
    internal void RecordStart(long tick)
    {
        for (int npc = 0; npc < _store.Count; npc++)
        {
            if ((StepStatus)_store.StepStatus[npc] != StepStatus.Unspawned)
            {
                PlanChanged(npc, tick, _store.PlanId[npc], DecisionCause.Startup, parent: 0);
            }
        }
    }

    /// <summary>
    /// 플랜이 배정됐다. <c>PlanExecutor.AssignPlan</c> 이 상태를 바꾼 뒤에 부른다.
    /// </summary>
    internal void PlanChanged(int npc, long tick, int previous, DecisionCause cause, long parent)
    {
        int plan = _store.PlanId[npc];

        _deviated[npc] = false;

        // 스텝 경계의 교체는 누가 요청했는지를 여기서 되짚는다. 워커의 플랜은 음수 id 이고,
        // 버킷 전환은 요청할 때 번호를 남겨 뒀다. 둘 다 아니면 모르는 것이다.
        if (cause == DecisionCause.Unknown)
        {
            if (IndividualPlanPool.IsIndividual(plan))
            {
                cause = DecisionCause.Replan;
            }
            else if (_pendingDecision[npc] != 0 && _pendingPlan[npc] == plan)
            {
                cause = DecisionCause.BucketChange;
                parent = _pendingDecision[npc];
                _pendingDecision[npc] = 0;
            }
        }

        Append(npc, tick, DecisionKind.PlanSwap, cause, parent, 0, previous, _correlations.NextId, 0, 0,
            _store.StepIndex[npc], ActionOf(npc, _store.StepIndex[npc]));
    }

    /// <summary>버킷이 바뀌어 다른 플랜을 요청했다.</summary>
    internal void BucketChanged(
        int npc, long tick, DecisionCause cause, long sequence, BucketKey bucket, int requested)
    {
        _pendingPlan[npc] = requested;
        _pendingDecision[npc] = Append(
            npc, tick, DecisionKind.BucketChange, cause, 0, sequence, _store.PlanId[npc], 0,
            (ushort)bucket.ToIndex(), 0, 0, 0, plan: requested);
    }

    /// <summary>인터럽트가 행동을 강제했다.</summary>
    /// <returns>결정 번호.</returns>
    internal long Interrupted(int npc, in GameEvent ev, int rule, ActionId action)
    {
        uint correlation = _correlations.Current(npc).Value;

        _forcedCorrelation[npc] = correlation;
        _forcedAction[npc] = action.Value;

        return Append(
            npc, ev.OccurredAt.Value, DecisionKind.Interrupt, DecisionCause.Event, 0, ev.Sequence,
            _store.PlanId[npc], correlation, (ushort)rule, (byte)ev.Kind, _store.StepIndex[npc], action.Value);
    }

    /// <summary>스텝이 실패했다. 상관 ID 를 무효화하기 <b>전에</b> 부른다.</summary>
    internal void Failed(int npc, long tick, DecisionKind kind, long sequence, ActionFailReason reason)
    {
        uint correlation = _correlations.Current(npc).Value;
        byte step = _store.StepIndex[npc];

        // 인터럽트가 강제한 명령이 실패한 것이면 플랜의 스텝이 실패한 것이 아니다.
        ushort action = correlation != 0 && correlation == _forcedCorrelation[npc]
            ? _forcedAction[npc]
            : ActionOf(npc, step);

        _failure[npc] = Append(
            npc, tick, kind,
            kind == DecisionKind.StepTimeout ? DecisionCause.NoResponse : DecisionCause.Event,
            0, sequence, _store.PlanId[npc], correlation, (ushort)reason, 0, step, action);
    }

    /// <summary>실패 정책을 적용했다. <c>Action</c> · <c>Step</c> 은 이어서 할 것이다.</summary>
    /// <returns>결정 번호.</returns>
    internal long PolicyApplied(int npc, long tick, StepFailPolicy policy)
    {
        byte step = _store.StepIndex[npc];

        return Append(
            npc, tick, DecisionKind.FailPolicy, DecisionCause.StepFailed, _failure[npc], 0, _store.PlanId[npc],
            _correlations.NextId, (ushort)policy, 0, step, ActionOf(npc, step));
    }

    /// <summary>실패가 이어져 다음 명령을 미뤘다. <c>Action</c> · <c>Step</c> 은 쉬고 나서 할 것이다.</summary>
    internal void RetryDelayed(int npc, long tick, int ticks, int failures, long parent)
    {
        byte step = _store.StepIndex[npc];

        Append(npc, tick, DecisionKind.RetryDelayed, DecisionCause.StepFailed, parent, 0, _store.PlanId[npc],
            _correlations.NextId, (ushort)ticks, (byte)failures, step, ActionOf(npc, step));
    }

    /// <summary>
    /// 재계획 큐에 새로 들어갔다. 이탈은 플랜마다 한 번만 적는다 — 큐의 앞부분은 워커에게 넘기는 통로로 바로
    /// 옮겨지므로, 이탈한 채로 있는 NPC 는 통로가 찰 때까지 스캔마다 "새로" 들어간다.
    /// </summary>
    internal void ReplanRequested(int npc, long tick, DecisionCause cause, long parent)
    {
        if (cause == DecisionCause.Deviation)
        {
            if (_deviated[npc])
            {
                return;
            }

            _deviated[npc] = true;
        }

        byte step = _store.StepIndex[npc];

        Append(npc, tick, DecisionKind.ReplanRequested, cause, parent, 0, _store.PlanId[npc], 0, 0, 0,
            step, ActionOf(npc, step));
    }

    private ushort ActionOf(int npc, int step)
    {
        // TryFor 가 아니라 TryPeekFor 다 — 전자는 조회 시각·적중 통계를 바꾼다.
        return _plans.TryPeekFor(npc, _store.PlanId[npc], out CompiledPlan plan) && !plan.Steps.IsEmpty
            ? plan.Steps[Math.Min(step, plan.Steps.Length - 1)].Action.Value
            : (ushort)0;
    }

    private long Append(
        int npc, long tick, DecisionKind kind, DecisionCause cause, long parent, long sequence, int previous,
        uint correlation, ushort detail, byte code, byte step, ushort action, int? plan = null)
    {
        long index = _head;
        long id = index + 1;

        // 앞 칸의 공개가 이 칸의 덮어쓰기보다 먼저 보여야 소비자가 찢어진 칸을 가려낸다.
        Volatile.WriteBarrier();

        _slots[(int)(index & _mask)] = new DecisionRecord(
            id, parent, tick, sequence, _store.Flags[npc], _store.GlobalOf(npc),
            plan ?? _store.PlanId[npc], previous, correlation, action, detail, code, step, kind, cause);

        Volatile.Write(ref _head, id);
        return id;
    }
}
