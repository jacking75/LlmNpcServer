using System.Globalization;
using Npc.Narrative;
using Npc.WorldSpec.Runs;

namespace Npc.Studio.Components.Shared;

/// <summary>
/// 회차 기록의 이름을 화면 말로 바꾼다. 판정은 하지 않는다 — 모르는 이름은 그대로 보인다.
/// </summary>
internal static class RunWords
{
    /// <summary>확실성. <c>docs/v2/CONCEPTS.md</c> 의 네 갈래다.</summary>
    public static string Of(Certainty certainty) => certainty switch
    {
        Certainty.Confirmed => "기록에서 확인",
        Certainty.Assumed => "가정 기반",
        Certainty.Unsupported => "미지원",
        _ => "불명",
    };

    /// <summary>게임 쪽 결과를 누가 정했나.</summary>
    public static string JudgeOf(RunManifest manifest) => manifest switch
    {
        { GameServer: true } => "게임서버",
        { SimulationSha256: not null } => "독립 세계",
        _ => "대역",
    };

    /// <summary>게임 시각.</summary>
    public static string Clock(RunManifest manifest, long tick)
    {
        (long day, int second) = RunTimeline.ClockOf(manifest, tick);
        string clock = string.Create(CultureInfo.InvariantCulture, $"{second / 3600:00}:{second / 60 % 60:00}");

        return day == 1 ? clock : string.Create(CultureInfo.InvariantCulture, $"{day}일째 {clock}");
    }

    /// <summary>게임서버에 보낸 명령.</summary>
    public static string Command(string kind) => kind switch
    {
        "Spawn" => "나타나기",
        "Despawn" => "사라지기",
        "MoveTo" => "이동",
        "Stop" => "멈추기",
        "FaceTo" => "바라보기",
        "PlayAnimation" => "몸짓",
        "SetVisualState" => "모습 바꾸기",
        "Interact" => "일하기",
        "Speak" => "말하기",
        "InventoryChange" => "소지품 바꾸기",
        "CombatAction" => "전투",
        "SetAggro" => "적으로 삼기",
        _ => kind,
    };

    /// <summary>명령이나 이벤트의 이름.</summary>
    public static string What(string kind) => kind switch
    {
        "NpcArrived" => "도착했다",
        "NpcActionCompleted" => "끝냈다",
        "NpcActionFailed" => "실패했다",
        "NpcSpawned" => "나타났다",
        "ZoneStateChanged" => "지역 상태가 바뀌었다",
        "WeatherChanged" => "날씨가 바뀌었다",
        "GameTimeChanged" => "시각이 바뀌었다",
        "PlayerProximity" => "플레이어가 다가오거나 떠났다",
        _ => Command(kind),
    };

    /// <summary>실패 사유.</summary>
    public static string Failure(string reason) => reason switch
    {
        "Unreachable" => "갈 수 없다",
        "Timeout" => "답이 없었다",
        "Interrupted" => "끊겼다",
        "PreconditionFailed" => "조건이 안 맞는다",
        "TargetGone" => "대상이 없다",
        "InventoryFull" => "소지품이 가득 찼다",
        "InsufficientResource" => "재료가 모자란다",
        "Dead" => "죽었다",
        "Rejected" => "게임이 거절했다",
        _ => reason,
    };

    /// <summary>결정의 종류.</summary>
    public static string Decision(string kind) => kind switch
    {
        "PlanSwap" => "계획을 갈아탔다",
        "BucketChange" => "상황이 바뀌었다",
        "Interrupt" => "돌발 반응",
        "StepFailed" => "하던 일이 실패했다",
        "StepTimeout" => "답이 없어 실패로 쳤다",
        "FailPolicy" => "실패한 뒤를 정했다",
        "ReplanRequested" => "새 계획을 청했다",
        _ => kind,
    };

    /// <summary>두 회차가 갈라진 원인. 모르는 이름은 시나리오 동작의 이름이라 그대로 보인다.</summary>
    public static string Cause(string kind) => kind == RunCause.UnknownKind ? "원인은 불명" : kind;

    /// <summary>계획의 출처.</summary>
    public static string Origin(string origin) => origin switch
    {
        "fallback" => "하루 일과",
        "interrupt" => "돌발 반응",
        "pinned" => "사람이 고정한 계획",
        "prebaked" => "미리 구운 계획",
        "runtime" => "돌면서 세운 계획",
        _ => origin,
    };

    /// <summary>실패 정책.</summary>
    public static string Policy(string policy) => policy switch
    {
        "Fallback" => "하던 계획을 버리고 하루 일과로 돌아간다",
        "RetryOnce" => "한 번 더 해 본다",
        "Skip" => "건너뛰고 다음 일을 한다",
        _ => policy,
    };

    /// <summary>회차 조건의 이름.</summary>
    public static string Condition(string name) => name switch
    {
        "worldHash" => "세계 선언",
        "contentHash" => "만든 콘텐츠",
        "serverVersion" => "서버 판",
        "seed" => "시드",
        "npcs" => "NPC 수",
        "rosterHash" => "NPC 명단",
        "timeScale" => "배속",
        "startHour" => "시작 시각",
        "days" => "일수",
        "prefixSha256" => "프롬프트",
        "tier" => "LLM",
        "gameServer" => "결과를 정한 쪽",
        "scenario" => "시나리오",
        _ => name,
    };

    /// <summary>해시처럼 긴 값은 앞만 보인다. 전체는 <c>run.json</c> 에 있다.</summary>
    public static string Short(string? value) => value switch
    {
        null => "없음",
        { Length: > 32 } => value[..12] + "…",
        _ => value,
    };

    /// <summary>행동의 이름.</summary>
    public static string Action(string id) => Lexicon.Action(id);
}
