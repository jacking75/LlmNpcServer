namespace Npc.Core;

/// <summary>
/// 틱 루프가 내린 결정의 종류. <c>docs/index.html#manual-design</c> §7.
///
/// <b>틱마다 행동 후보를 견주는 기록이 아니다</b> — 런타임은 그런 일을 하지 않는다.
/// 플랜이 바뀌거나, 즉시 반응하거나, 스텝이 실패한 <b>실제 분기</b>만 남긴다.
///
/// 적는 쪽(<c>Npc.Runtime</c>)과 읽는 쪽(<c>Npc.WorldSpec</c>)이 서로 참조하지 않아 여기 둔다.
/// </summary>
public enum DecisionKind : byte
{
    /// <summary>빈 칸.</summary>
    None = 0,

    /// <summary>플랜을 배정했다. 시작 배정·교체·폴백 전환이 전부 이것이고, 이유는 <see cref="DecisionCause"/> 다.</summary>
    PlanSwap = 1,

    /// <summary>버킷이 바뀌어 다른 플랜을 요청했다. 실제 교체는 다음 스텝 경계의 <see cref="PlanSwap"/> 이다.</summary>
    BucketChange = 2,

    /// <summary>인터럽트 규칙이 즉시 행동을 강제했다.</summary>
    Interrupt = 3,

    /// <summary>게임서버가 스텝 실패를 알렸다.</summary>
    StepFailed = 4,

    /// <summary>응답이 없어 실패를 로컬에서 합성했다.</summary>
    StepTimeout = 5,

    /// <summary>스텝 실패 뒤 <c>on_step_fail</c> 을 적용했다.</summary>
    FailPolicy = 6,

    /// <summary>
    /// 재계획을 청했다. 행동을 고른 것이 아니다 — 플랜이 오면 그때 <see cref="PlanSwap"/> 이 된다.
    /// <see cref="DecisionCause.Deviation"/> 은 같은 플랜을 따르는 동안 한 번만 적는다.
    /// </summary>
    ReplanRequested = 7,

    /// <summary>실패가 이어져 다음 명령을 미뤘다. 그동안 가만히 있는 것이 이것 때문이다.</summary>
    RetryDelayed = 8,
}

/// <summary>결정의 직접 원인. 모르면 <see cref="Unknown"/> 이다 — <b>추측해서 채우지 않는다.</b></summary>
public enum DecisionCause : byte
{
    /// <summary>원인이 남지 않았다.</summary>
    Unknown = 0,

    /// <summary>기동할 때 이미 들고 있던 플랜이다.</summary>
    Startup = 1,

    /// <summary>실행 중에 스폰됐다.</summary>
    Spawned = 2,

    /// <summary>버킷 전환이 요청한 플랜이다.</summary>
    BucketChange = 3,

    /// <summary>재계획 워커가 만든 개체 플랜이다.</summary>
    Replan = 4,

    /// <summary>스텝이 실패했다.</summary>
    StepFailed = 5,

    /// <summary>개체 플랜 슬롯이 회수되어 폴백으로 돌아갔다.</summary>
    PlanReclaimed = 6,

    /// <summary>시간대가 바뀌었다.</summary>
    TimeOfDay = 7,

    /// <summary>존 상태가 바뀌었다.</summary>
    ZoneState = 8,

    /// <summary>기후가 바뀌었다.</summary>
    Weather = 9,

    /// <summary>게임서버 이벤트를 받았다.</summary>
    Event = 10,

    /// <summary>응답이 시한 안에 오지 않았다.</summary>
    NoResponse = 11,

    /// <summary>
    /// 지금 상태가 플랜의 전제조건과 어긋났다. 전제조건은 플랜 전체의 것을 모은 것이라, 플랜이 스스로 찾아갈
    /// 장소도 든다 — 어긋났다고 일이 틀어진 것은 아니다.
    /// </summary>
    Deviation = 12,

    /// <summary>인터럽트 규칙이 재계획을 요구했다.</summary>
    Interrupt = 13,
}
