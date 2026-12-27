namespace Npc.WorldSpec;

/// <summary>세계 폴더의 고정 이름. 전문은 <c>docs/index.html#manual-design</c> §2 · §4 에 있다.</summary>
public static class WorldFolder
{
    /// <summary>사람이 고치는 유일한 원천.</summary>
    public const string SpecFile = "world.json";

    /// <summary>이름 → 번호 잠금. 커밋 대상이다.</summary>
    public const string LockFile = "world.lock.json";

    /// <summary>입력 스키마. 생성물이다.</summary>
    public const string SchemaFile = "world.schema.json";

    /// <summary>독립 세계의 규칙(<c>npc.world.sim/1</c>). 마스터데이터 폴더와 나란히 놓인다.</summary>
    public const string SimulationFile = "world.sim.json";

    /// <summary>시나리오 폴더.</summary>
    public const string Scenarios = "scenarios";

    /// <summary>회차 폴더가 놓이는 곳.</summary>
    public const string Reports = "reports";

    /// <summary>운영 상태. 커밋하지 않는다.</summary>
    public const string State = "state";

    /// <summary>생성물 폴더.</summary>
    public static readonly string Generated = Path.Combine(".npc", "generated");
}
