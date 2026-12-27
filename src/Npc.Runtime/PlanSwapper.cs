using System.Numerics;
using System.Threading;
using Npc.Contracts;
using Npc.Planning;

namespace Npc.Runtime;

/// <summary>
/// 플랜 스왑. docs/03 §6 스왑 규약.
///
/// 규약:
/// <list type="number">
///   <item>재계획 워커가 <c>PendingPlanId[i]</c> 에 새 PlanId 를 원자적으로 게시한다.</item>
///   <item>실행기가 <b>스텝 경계에서만</b> 확인하고 스왑한다. StepIndex 는 0 으로 돌아간다.</item>
///   <item>인터럽트 시에는 즉시 스왑을 허용한다 — 진행 중 명령은 상관 ID 로 무시된다.</item>
/// </list>
///
/// <b>스텝 중간에 바꾸면 상관 ID 가 꼬인다.</b> 직전 스텝의 응답이 새 스텝의 완료로 오인된다.
///
/// 워커는 별도 스레드다. <c>lock</c> 을 쓰지 않고 <see cref="Volatile"/> 읽기/쓰기와
/// 원자 교환만으로 주고받는다 (AGENTS.md §2.1).
/// </summary>
public sealed class PlanSwapper
{
    private readonly NpcStore _store;
    private readonly long[] _pendingBits;

    /// <summary>스왑기를 만든다. 기동 시 1회.</summary>
    public PlanSwapper(NpcStore store)
    {
        ArgumentNullException.ThrowIfNull(store);

        _store = store;
        _pendingBits = new long[(store.Count + 63) / 64];
    }

    /// <summary>워커가 요청한 스왑 수.</summary>
    public long Requested => Volatile.Read(ref _requested);
    private long _requested;

    /// <summary>개별 플랜 대여를 소비 시점에 확인한다.</summary>
    public IndividualPlanPool? Individuals { get; set; }

    /// <summary>실제로 적용된 스왑 수.</summary>
    public long Applied { get; private set; }

    /// <summary>스텝이 진행 중이라 다음 경계로 미룬 횟수.</summary>
    public long Deferred { get; private set; }

    /// <summary>인터럽트로 즉시 적용한 스왑 수.</summary>
    public long Immediate { get; private set; }

    /// <summary>
    /// 버킷 전환이나 세계가 채택한 플랜을 건다.
    /// 거주 세대를 확인해야 하는 개별 워커는 RequestIndividual을 쓴다.
    /// </summary>
    public void Request(int npc, PlanId plan)
    {
        if ((uint)npc >= (uint)_store.Count)
        {
            return;
        }

        int previous = Interlocked.Exchange(ref _store.PendingPlanId[npc], plan.Value);
        if (previous != plan.Value && previous < 0) Individuals?.Release(previous, npc);
        MarkPending(npc);
        Interlocked.Increment(ref _requested);
    }

    /// <summary>거주자 확인과 게시 사이에 다른 요청이 들어오면 새 값을 덮지 않는다.</summary>
    public bool RequestIndividual(int npc, int planId, long generation)
    {
        ref int pending = ref _store.PendingPlanId[npc];
        int prior = Volatile.Read(ref pending);
        if (Volatile.Read(ref _store.ResidentGeneration[npc]) != generation
            || Individuals is not { } pool || !pool.Matches(planId, npc, generation))
        {
            Individuals?.Release(planId, npc);
            return false;
        }

        int observed = Interlocked.CompareExchange(ref pending, planId, prior);
        if (observed != prior)
        {
            // 틱이 기존 요청을 가져갔으면 빈 칸에만 다시 시도한다. 새 요청은 덮어쓰지 않는다.
            if (observed != 0 || Volatile.Read(ref _store.ResidentGeneration[npc]) != generation
                || Interlocked.CompareExchange(ref pending, planId, 0) != 0)
            {
                pool.Release(planId, npc);
                return false;
            }
        }
        else if (prior < 0 && prior != planId)
        {
            pool.Release(prior, npc);
        }

        if (Volatile.Read(ref _store.ResidentGeneration[npc]) != generation)
        {
            Interlocked.CompareExchange(ref pending, 0, planId);
            Individuals?.Release(planId, npc);
            return false;
        }

        MarkPending(npc);
        Interlocked.Increment(ref _requested);
        return true;
    }

    private void MarkPending(int npc) => Interlocked.Or(ref _pendingBits[npc >> 6], 1L << (npc & 63));

    /// <summary>대기 중인 스왑이 있는가.</summary>
    public bool HasPending(int npc) => Volatile.Read(ref _store.PendingPlanId[npc]) != 0;

    /// <summary>
    /// 스텝 경계에서 실행기가 부른다. 대기 중인 플랜이 있으면 꺼내고 슬롯을 비운다.
    /// 원자 교환이라 워커와 경쟁해도 플랜을 잃거나 두 번 적용하지 않는다.
    /// </summary>
    public bool TryTake(int npc, out PlanId plan)
    {
        int pending = Interlocked.Exchange(ref _store.PendingPlanId[npc], 0);

        if (pending < 0 && Individuals is { } pool
            && !pool.Matches(pending, npc, _store.ResidentGeneration[npc]))
        {
            pool.Release(pending, npc);
            pending = 0;
        }

        if (pending == 0)
        {
            plan = default;
            return false;
        }

        plan = new PlanId(pending);
        Applied++;
        return true;
    }

    /// <summary>
    /// 스텝 경계에 있지 않아 미룬 것들을 처리한다. 틱 루프가 실행기 뒤에 부른다 (docs/11 §5).
    /// 대기 중이지만 명령을 기다리고 있는 NPC 는 건드리지 않는다.
    /// </summary>
    /// <returns>이번 틱에 적용한 스왑 수.</returns>
    public int ApplyPendingSwaps(PlanExecutor executor)
    {
        ArgumentNullException.ThrowIfNull(executor);

        int applied = 0;

        for (int word = 0; word < _pendingBits.Length; word++)
        {
            if (Volatile.Read(ref _pendingBits[word]) == 0) continue;

            // 먼저 가져가야 순회 중 새로 게시된 비트가 다음 틱까지 남는다.
            ulong bits = (ulong)Interlocked.Exchange(ref _pendingBits[word], 0);
            while (bits != 0)
            {
                int npc = (word << 6) + BitOperations.TrailingZeroCount(bits);
                bits &= bits - 1;
                if (!HasPending(npc)) continue;
                if ((StepStatus)_store.StepStatus[npc] == StepStatus.Waiting)
                {
                    MarkPending(npc);
                    Deferred++;
                    continue;
                }

                if (TryTake(npc, out PlanId plan))
                {
                    executor.AssignPlan(npc, plan);
                    applied++;
                }
            }
        }

        return applied;
    }

    /// <summary>
    /// 인터럽트가 요구하는 즉시 스왑. 스텝 경계를 기다리지 않는다.
    /// 진행 중 명령의 상관 ID 는 <see cref="PlanExecutor.AssignPlan"/> 이 무효화한다.
    /// </summary>
    public void SwapNow(int npc, PlanId plan, PlanExecutor executor)
    {
        ArgumentNullException.ThrowIfNull(executor);

        int previous = Interlocked.Exchange(ref _store.PendingPlanId[npc], 0);
        if (previous < 0 && previous != plan.Value) Individuals?.Release(previous, npc);
        executor.AssignPlan(npc, plan);
        Immediate++;
    }
}
