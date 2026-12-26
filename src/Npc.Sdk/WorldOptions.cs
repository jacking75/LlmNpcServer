namespace Npc.Sdk;

/// <summary>틱을 어떻게 맞물리는가.</summary>
public enum TickMode
{
    /// <summary>
    /// 잠금 보조. <see cref="NpcWorld.PublishTick"/> 이 그 틱의 명령이 나올 때까지 기다린다.
    /// 명령이 같은 프레임에 나오고, 같은 입력이면 같은 명령이 나온다.
    /// </summary>
    Lockstep = 0,

    /// <summary>
    /// 자유 주행. 기다리지 않는다. 명령은 다음 프레임 이후에 도착하고 몇 프레임 뒤인지는 정해지지 않는다.
    /// 답도 그만큼 늦으므로 배속을 크게 주지 않는다. 600배속이면 한 틱이 게임 시간 1분이라 짧은 마감을 넘긴다.
    /// </summary>
    FreeRun = 1,
}

/// <summary>
/// 세계를 여는 설정. 전부 비워 두면 세계 선언이 정한 값을 쓴다.
/// </summary>
public sealed record WorldOptions
{
    /// <summary>
    /// 돌릴 NPC 수. 비우면 선언의 수이고, 선언이 없는 v1 폴더면 인스턴스 표 전원이다.
    /// 적게 주면 직업이 고르게 섞이도록 균등 간격으로 뽑는다.
    /// </summary>
    public int? Npcs { get; init; }

    /// <summary>게임 시간의 배속. 1 = 실시간, 60 = 1초에 게임 1분. 비우면 선언의 값, 없으면 60 이다.</summary>
    public int? TimeScale { get; init; }

    /// <summary>틱 0 의 게임 시각 0~23. 비우면 선언의 값, 없으면 6 이다.</summary>
    public int? InitialHour { get; init; }

    /// <summary>
    /// 게임이 이미 지나온 틱. 첫 <see cref="NpcWorld.PublishTick"/> 은 이보다 커야 한다.
    /// 저장한 게임을 이어 할 때 준다 — 비우면 지난 틱을 처음부터 다시 돈다.
    /// </summary>
    public long StartTick { get; init; }

    /// <summary>
    /// 전원이 처음부터 세계에 있는가. 거짓이면 <see cref="NpcWorld.ReportSpawned"/> 를 부른 NPC 만 움직인다.
    /// </summary>
    public bool Spawned { get; init; } = true;

    /// <summary>틱 구동 방식.</summary>
    public TickMode TickMode { get; init; } = TickMode.Lockstep;

    /// <summary>플랜 스토어 폴더. 비우면 세계 폴더의 것을 쓰고, 그것도 없으면 직업별 기본 행동으로 돈다.</summary>
    public string? PlanStore { get; init; }

    /// <summary>플랜 회차가 둘 이상일 때 고를 짧은 SHA.</summary>
    public string? PlanStoreSha { get; init; }

    /// <summary>여는 동안의 알림과 경고를 받는 곳. 비우면 버린다.</summary>
    public TextWriter? Log { get; init; }
}
