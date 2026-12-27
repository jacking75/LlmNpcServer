using System.Text.Json;
using System.Text.Json.Serialization;
using Npc.WorldSpec.Diagnostics;

namespace Npc.WorldSpec.Runs;

/// <summary>회차가 쓴 시나리오.</summary>
/// <param name="Id">이름. 파일 이름에서 확장자를 뺀 것이다.</param>
/// <param name="Sha256">내용의 SHA-256.</param>
public sealed record RunScenario(string Id, string Sha256);

/// <summary>회차가 쓴 플랜 묶음. 폴백은 콘텐츠 해시가 가리키므로 세지 않는다.</summary>
/// <param name="Generated">생성한 플랜으로 채운 버킷 수.</param>
/// <param name="Pinned">사람이 고정한 버킷 수.</param>
/// <param name="Sha256">버킷과 플랜 내용의 해시.</param>
public sealed record RunPlans(int Generated, int Pinned, string Sha256)
{
    /// <summary>건수와 해시 앞 여덟 자. 건수가 같아도 내용이 다르면 달라 보여야 한다.</summary>
    public override string ToString() => $"생성 {Generated} · 고정 {Pinned} · {Sha256[..Math.Min(8, Sha256.Length)]}";
}

/// <summary>
/// 회차의 조건과 결과 해시 (<c>run.json</c>). 형식은 <c>docs/index.html#manual-design</c> §4.
/// <b>시각을 적지 않는다</b> — 같은 조건의 두 회차가 같은 파일이어야 한다.
/// </summary>
public sealed record RunManifest
{
    /// <summary>파일 형식 이름.</summary>
    public const string CurrentSchema = "npc.world.run/1";

    /// <summary>파일 형식 이름.</summary>
    public string Schema { get; init; } = CurrentSchema;

    /// <summary>세계 이름.</summary>
    public required string World { get; init; }

    /// <summary>세계 선언의 SHA-256. v1 마스터데이터를 바로 돌렸으면 콘텐츠 해시다.</summary>
    public required string WorldHash { get; init; }

    /// <summary>컴파일된 마스터데이터의 해시.</summary>
    public required string ContentHash { get; init; }

    /// <summary>구조 해시.</summary>
    public required string StructuralHash { get; init; }

    /// <summary>프롬프트 프리픽스의 해시.</summary>
    public required string PrefixSha256 { get; init; }

    /// <summary>로스터 해시.</summary>
    public required string RosterHash { get; init; }

    /// <summary>마스터데이터 폴더. 이 파일이 있는 폴더 기준이다.</summary>
    public required string Masterdata { get; init; }

    /// <summary>플랜 스토어 폴더. 없으면 폴백만 쓴 회차다.</summary>
    public string? Planstore { get; init; }

    /// <summary>기동 때 올린 플랜 묶음. 이 칸이 없던 때의 기록은 null 이고, 어느 플랜으로 돌았는지 모른다.</summary>
    public RunPlans? Plans { get; init; }

    /// <summary>독립 세계 규칙 파일의 SHA-256. 없으면 대역의 규칙으로 돈 회차다.</summary>
    public string? SimulationSha256 { get; init; }

    /// <summary>회차를 돌린 서버의 판. 판이 다르면 같은 조건이라도 결과가 다를 수 있다.</summary>
    public required string ServerVersion { get; init; }

    /// <summary>난수 시드.</summary>
    public required int Seed { get; init; }

    /// <summary>NPC 수.</summary>
    public required int Npcs { get; init; }

    /// <summary>시간 배속.</summary>
    public required int TimeScale { get; init; }

    /// <summary>시작 게임 시각.</summary>
    public required int StartHour { get; init; }

    /// <summary>되살려 이어 돈 회차가 시작한 틱. 처음부터 돈 회차와 이 칸이 없는 기록은 0 이다.</summary>
    public long StartTick { get; init; }

    /// <summary>끝난 틱. 기록과 결정의 틱은 여기까지다.</summary>
    [JsonIgnore]
    public long EndTick => StartTick + Ticks;

    /// <summary>게임 일수.</summary>
    public required int Days { get; init; }

    /// <summary>돌아간 틱 수.</summary>
    public required long Ticks { get; init; }

    /// <summary>LLM 티어. <c>none</c> 이면 호출이 없다.</summary>
    public required string Tier { get; init; }

    /// <summary>LLM 호출 수.</summary>
    public required long LlmCalls { get; init; }

    /// <summary>시나리오. 없으면 null.</summary>
    public RunScenario? Scenario { get; init; }

    /// <summary>
    /// 게임서버에 붙여 돌렸는가. 아니면 이동·행동의 결과는 대역이 정한 것이다. 없는 필드는 false 로 읽는다.
    /// </summary>
    public bool GameServer { get; init; }

    /// <summary>
    /// 이 회차의 이동·행동 결과를 얼마나 믿을 수 있는가. 게임이나 독립 세계가 정했으면 그것이 사실이고,
    /// 대역이 정했으면 실제 게임이 다르게 답할 수 있으므로 가정이다.
    /// </summary>
    [JsonIgnore]
    public Certainty ResultCertainty =>
        GameServer || SimulationSha256 is not null ? Certainty.Confirmed : Certainty.Assumed;

    /// <summary>
    /// 같은 조건으로 다시 돌리면 같은 결과가 나오는가. 모델이 한 번이라도 답했으면 아니다 — 같은 것을 물어도 다른 답이 온다.
    /// 게임서버에 붙인 회차도 명령이 닿는 때가 그때그때 달라 아니다. 기록을 재생하면 둘 다 같다.
    /// </summary>
    [JsonIgnore]
    public bool Reproducible => LlmCalls == 0 && !GameServer;

    /// <summary>서버의 종료 코드.</summary>
    public required int ExitCode { get; init; }

    /// <summary><c>link.jsonl</c> 의 SHA-256. 같은 조건이면 같다.</summary>
    public required string ResultHash { get; init; }

    /// <summary>읽는다.</summary>
    public static RunManifest Read(string path)
    {
        RunManifest manifest = JsonSerializer.Deserialize<RunManifest>(File.ReadAllBytes(path), s_json)
            ?? throw new InvalidDataException($"{path}: 비어 있다.");

        return manifest.Schema == CurrentSchema
            ? manifest
            : throw new InvalidDataException($"{path}: 모르는 형식 '{manifest.Schema}'. 읽는 것은 {CurrentSchema} 다.");
    }

    /// <summary>쓴다.</summary>
    public void Write(string path) => File.WriteAllText(path, JsonSerializer.Serialize(this, s_json) + "\n");

    private static readonly JsonSerializerOptions s_json = new(WorldEnvelope.Json)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.Never,
    };
}
