using Npc.Contracts;

namespace Npc.Sdk;

/// <summary>세계의 수명.</summary>
public enum WorldState
{
    /// <summary>틱을 받는다.</summary>
    Running = 0,

    /// <summary>닫았다.</summary>
    Stopped = 1,

    /// <summary>런타임이 예외로 멈췄다. 다음 <see cref="NpcWorld.PublishTick"/> 이 원인을 던진다.</summary>
    Faulted = 2,
}

/// <summary>세계가 도는 모양을 숫자로 본다. 전부 연 뒤부터의 누적이다.</summary>
/// <param name="LastPublishedTick">게임이 마지막으로 알린 틱.</param>
/// <param name="LastCommittedTick">명령까지 다 낸 마지막 틱. 자유 주행이면 앞의 값보다 뒤처질 수 있다.</param>
/// <param name="EventsApplied">처리한 이벤트. 낡아서 무시한 답도 센다.</param>
/// <param name="CommandsIssued">낸 명령.</param>
/// <param name="CommandsLost">
/// 게임에 닿지 못한 명령. 0 이 아니면 게임이 명령을 제때 읽지 않은 것이다. 잃은 명령의 NPC 는 시간 초과로 풀린다.
/// </param>
/// <param name="StaleResponses">이미 끝났거나 취소된 요청에 온 답. 무시했다.</param>
/// <param name="Timeouts">게임이 답하지 않아 실패로 처리한 요청.</param>
/// <param name="Fallbacks">직업별 기본 행동으로 돌아간 횟수.</param>
public readonly record struct WorldDiagnostics(
    long LastPublishedTick,
    long LastCommittedTick,
    long EventsApplied,
    long CommandsIssued,
    long CommandsLost,
    long StaleResponses,
    long Timeouts,
    long Fallbacks);

/// <summary>NPC 가 지금 무엇을 하고 있는가.</summary>
public enum NpcActivity
{
    /// <summary>게임의 답을 기다린다.</summary>
    Waiting = 0,

    /// <summary>자세나 시간이 드는 동작을 유지하고 있다. 게임이 할 일은 없다.</summary>
    Holding = 1,

    /// <summary>다음 행동을 고른다. 보통 다음 틱이고, 실패가 이어졌으면 실제 30초 · 게임 30분 안에서 쉬었다가 고른다.</summary>
    Deciding = 2,

    /// <summary>세계에 없다.</summary>
    Absent = 3,

    /// <summary>되풀이하지 않는 계획을 끝내고 서 있다.</summary>
    Idle = 4,
}

/// <summary>
/// NPC 하나의 진단. 개발 화면과 로그에 쓴다. 게임 규칙을 여기에 걸지 않는다 — 판정의 주인은 게임이다.
/// </summary>
/// <param name="Id">번호.</param>
/// <param name="Activity">지금 상태.</param>
/// <param name="Goal">지금 계획의 목표.</param>
/// <param name="Action">지금 계획의 행동 이름. 긴급 반응 중이면 멈춰 둔 계획의 행동이다.</param>
/// <param name="Place">런타임이 아는 자리.</param>
/// <param name="OnDefaultPlan">직업별 기본 행동으로 돌고 있는가.</param>
/// <param name="LastFailure">마지막으로 실패한 이유. 실패한 적이 없으면 <c>None</c>.</param>
public readonly record struct NpcStatus(
    NpcId Id,
    NpcActivity Activity,
    string Goal,
    string Action,
    PoiId Place,
    bool OnDefaultPlan,
    ActionFailReason LastFailure);
