using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using Npc.WorldSpec.Diagnostics;

namespace Npc.WorldSpec.Compile;

/// <summary>플랜의 상태.</summary>
/// <param name="Pinned">사람이 고정한 플랜.</param>
/// <param name="Generated">구워 둔 플랜.</param>
/// <param name="Fallback">폴백 플랜. 직업당 하나다.</param>
public sealed record PlanCounts(int Pinned, int Generated, int Fallback);

/// <summary>독립 세계의 규칙 파일.</summary>
/// <param name="File">파일. manifest 가 있는 폴더 기준이다.</param>
/// <param name="Sha256">그 바이트의 SHA-256.</param>
public sealed record SimulationFile(string File, string Sha256);

/// <summary>
/// <c>.npc/generated/manifest.json</c> — 무엇으로 무엇을 만들었는가. 형식은 <c>docs/index.html#manual-design</c> §3 이 정하고
/// <c>Npc.Hosting</c>·<c>Npc.Sdk</c> 가 읽는다. 시각을 적지 않는다.
/// </summary>
public sealed record WorldManifest
{
    /// <summary>형식 이름.</summary>
    public const string SchemaName = "npc.world.manifest/1";

    /// <summary>파일 이름.</summary>
    public const string FileName = "manifest.json";

    public string Schema { get; init; } = SchemaName;

    public required string WorldId { get; init; }

    public required string SourceSha256 { get; init; }

    public required string LockSha256 { get; init; }

    public required int CompilerVersion { get; init; }

    public required int Seed { get; init; }

    public required int TimeScale { get; init; }

    public required int InitialHour { get; init; }

    public required int Npcs { get; init; }

    /// <summary>마스터데이터 폴더. manifest 가 있는 폴더 기준이다.</summary>
    public required string Masterdata { get; init; }

    /// <summary>플랜 폴더. 없으면 null.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public string? Planstore { get; init; }

    /// <summary>독립 세계의 규칙(<c>npc.world.sim/1</c>). 경제를 켠 세계에만 있다.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public SimulationFile? Simulation { get; init; }

    public required string StructuralHash { get; init; }

    public required string ContentHash { get; init; }

    public required PlanCounts Plans { get; init; }

    /// <summary>마스터데이터 폴더 안의 파일과 그 바이트의 SHA-256.</summary>
    public required ImmutableSortedDictionary<string, string> Artifacts { get; init; }

    /// <summary>파일에 쓸 글자.</summary>
    public string Render() => JsonSerializer.Serialize(this, WorldEnvelope.Json) + "\n";

    /// <summary>읽는다. 형식이 다르면 던진다.</summary>
    public static WorldManifest Parse(string json)
    {
        WorldManifest manifest = JsonSerializer.Deserialize<WorldManifest>(json, WorldEnvelope.Json)
            ?? throw new JsonException("manifest 가 비었다.");

        return manifest.Schema == SchemaName
            ? manifest
            : throw new JsonException($"manifest 의 형식이 {manifest.Schema} 다. 이 npc 는 {SchemaName} 을 읽는다.");
    }

    /// <summary>바이트의 SHA-256 (소문자 hex).</summary>
    public static string Sha256(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));
}
