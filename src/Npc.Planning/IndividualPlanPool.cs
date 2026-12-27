using Npc.Core.Plan;

namespace Npc.Planning;

/// <summary>
/// 개별 오버라이드 플랜 풀. docs/13 §2.
///
/// 버킷 플랜과 별개로, 특정 NPC 에게만 붙는 1회성 플랜이 있다.
/// <b>링 버퍼 512개이고 꽉 차면 LRU 로 회수한다.</b> 512 는 "동시에 특별 대우를 받는 NPC 수"의
/// 상한이고, 이게 곧 docs/14 의 재계획 예산과 맞물린다.
///
/// <para><b>id 인코딩.</b> <c>NpcStore.PlanId</c> 한 칸이 두 표를 가리킨다:</para>
/// <list type="bullet">
///   <item><c>&gt; 0</c> — <see cref="PlanStore"/> 레지스트리 id. <b>버킷 인덱스가 아니다</b></item>
///   <item><c>== 0</c> — 최후 플랜 (<see cref="PlanStore.IdlePlanId"/>)</item>
///   <item><c>&lt; 0</c> — 세대를 포함한 대여 ID. 반전한 값의 하위 9비트가 슬롯이다</item>
/// </list>
/// <para>
/// <c>~slot</c> 이라 슬롯 0 이 <c>-1</c> 이 된다 — <c>NpcStore.PendingPlanId</c> 도
/// <c>0 = 없음</c> 이므로 개별 슬롯은 <b>반드시</b> 음수여야 하고, <c>-slot</c> 이면 슬롯 0 이 겹친다.
/// </para>
///
/// <para>
/// <b>락이 없다.</b> 워커는 대여 레코드를 원자적으로 교체하고
/// 읽기는 <see cref="Volatile"/> 읽기뿐이다. 읽는 쪽은 틱 루프다 (AGENTS.md §2.1).
/// </para>
///
/// <para>
/// 개별 플랜은 <b>수명이 짧다.</b> 완료되거나 다음 버킷 전환 시 버킷 플랜으로 되돌아간다 —
/// 회수된 슬롯을 예전 주인이 다시 읽으면 <see cref="TryGet"/> 이 거짓을 돌려주고,
/// 호출부는 버킷 플랜으로 되돌아간다.
/// </para>
/// </summary>
public sealed class IndividualPlanPool
{
    /// <summary>슬롯 수. docs/13 §2 의 512.</summary>
    public const int Capacity = 512;

    /// <summary>빈 슬롯의 주인 값.</summary>
    private const int Free = -1;
    private const int VersionsPerSlot = (int.MaxValue / Capacity) + 1;

    // 대여마다 새 객체를 게시한다. 이전 독자가 LRU를 갱신해도 다음 주인의 기록에는 닿지 않는다.
    private sealed class Lease(int id, int owner, long generation, CompiledPlan plan, long tick)
    {
        public readonly int Id = id;
        public readonly int Owner = owner;
        public readonly long Generation = generation;
        public readonly CompiledPlan Plan = plan;
        public long Touched = tick;
    }

    private readonly Lease?[] _leases = new Lease?[Capacity];
    private readonly int[] _versions = new int[Capacity];
    private long _assigned;
    private long _evicted;
    private int _cursor;

    /// <summary>배정 누계. 회전율의 분자다.</summary>
    public long Assigned => Volatile.Read(ref _assigned);

    /// <summary>LRU 로 밀려난 누계. 이게 크면 개별 재계획이 과다하다 (docs/13 §6).</summary>
    public long Evicted => Volatile.Read(ref _evicted);

    /// <summary>
    /// 회전율 — 링을 몇 바퀴 돌았나. <c>Evicted / Capacity</c> 다.
    /// docs/13 §6 이 "히트율 98% 가 안 나오는 원인" 표에서 보라고 한 값이다.
    /// </summary>
    public double TurnoverRate => (double)Evicted / Capacity;

    /// <summary>지금 살아 있는 개별 플랜 수.</summary>
    public int Live
    {
        get
        {
            int live = 0;

            for (int i = 0; i < Capacity; i++)
            {
                if (Volatile.Read(ref _leases[i]) is not null)
                {
                    live++;
                }
            }

            return live;
        }
    }

    /// <summary>슬롯 → <c>NpcStore.PlanId</c> 값. 슬롯 0 은 -1 이다.</summary>
    public static int PlanIdOf(int slot) => ~slot;

    /// <summary><c>NpcStore.PlanId</c> 값 → 슬롯. 음수 id 에만 의미가 있다.</summary>
    public static int SlotOf(int planId) => ~planId & (Capacity - 1);

    /// <summary>이 id 가 개별 플랜을 가리키는가.</summary>
    public static bool IsIndividual(int planId) => planId < 0;

    /// <summary>워커가 플랜을 대여한다. 빈자리가 없으면 가장 오래 사용하지 않은 대여를 교체한다.</summary>
    public int Assign(CompiledPlan plan, int npc, long tick, long generation = 0)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentOutOfRangeException.ThrowIfNegative(npc);

        while (true)
        {
            int start = Volatile.Read(ref _cursor);
            int slot = Free;
            Lease? victim = null;
            long oldest = long.MaxValue;
            for (int i = 0; i < Capacity; i++)
            {
                int index = (start + i) % Capacity;
                // 음수 ID 공간을 다 쓴 슬롯은 재사용하지 않는다. 예전 ID와 겹치면 안 된다.
                if (Volatile.Read(ref _versions[index]) >= VersionsPerSlot) continue;
                Lease? current = Volatile.Read(ref _leases[index]);
                if (current is null)
                {
                    slot = index;
                    victim = null;
                    break;
                }

                long touched = Volatile.Read(ref current.Touched);
                if (victim is null || touched < oldest)
                {
                    oldest = touched;
                    victim = current;
                    slot = index;
                }
            }

            if (slot == Free) throw new InvalidOperationException("Individual plan IDs exhausted.");
            int version = Interlocked.Increment(ref _versions[slot]) - 1;
            if (version >= VersionsPerSlot) continue;
            int id = PlanIdOf(checked(version * Capacity + slot));
            var next = new Lease(id, npc, generation, plan, tick);
            if (Interlocked.CompareExchange(ref _leases[slot], next, victim) != victim)
            {
                continue;
            }

            Volatile.Write(ref _cursor, (slot + 1) % Capacity);
            if (victim is not null)
            {
                Interlocked.Increment(ref _evicted);
            }

            Interlocked.Increment(ref _assigned);
            return id;
        }
    }

    private Lease? Lookup(int planId)
    {
        if (!IsIndividual(planId)) return null;
        Lease? lease = Volatile.Read(ref _leases[SlotOf(planId)]);
        return lease?.Id == planId ? lease : null;
    }

    /// <summary>조회와 최근 사용 시각 갱신이 같은 대여를 대상으로 한다.</summary>
    public bool TryGet(int planId, int npc, long tick, out CompiledPlan plan)
    {
        if (Lookup(planId) is { } lease && lease.Owner == npc)
        {
            Volatile.Write(ref lease.Touched, tick);
            plan = lease.Plan;
            return true;
        }

        plan = null!;
        return false;
    }

    /// <summary>계측과 스냅샷은 LRU를 갱신하지 않는다.</summary>
    public bool TryPeek(int planId, int npc, out CompiledPlan plan)
    {
        Lease? lease = Lookup(planId);
        plan = lease?.Owner == npc ? lease.Plan : null!;
        return plan is not null;
    }

    /// <summary>스텝 경계에서 거주자가 바뀌었거나 회수된 대여를 거른다.</summary>
    public bool Matches(int planId, int npc, long generation) =>
        Lookup(planId) is { } lease && lease.Owner == npc && lease.Generation == generation;

    /// <summary>같은 칸이 이미 재대여되었으면 건드리지 않는다.</summary>
    public bool Release(int planId, int npc) =>
        Lookup(planId) is { } lease && lease.Owner == npc
        && Interlocked.CompareExchange(ref _leases[SlotOf(planId)], null, lease) == lease;

    /// <summary>현재 대여의 소유자. 회수된 ID는 빈 칸으로 본다.</summary>
    public int OwnerOf(int planId) => Lookup(planId)?.Owner ?? Free;
}
