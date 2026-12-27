using System.Security.Cryptography;
using System.Text.Json;

namespace Npc.Hosting;

/// <summary>
/// 세계 폴더에서 런타임이 읽을 v1 형식 폴더를 찾는다. 형식은 <c>docs/index.html#manual-design</c> §2 · §3 에 있다.
///
/// <b>선언(<c>world.json</c>)을 해석하지 않는다.</b> 컴파일은 <c>npc world build</c> 의 일이고,
/// 여기서는 그 결과가 지금 선언의 것인지만 본다. 기동 경로에 선언 파서가 끼면
/// "선언은 통과했는데 런타임은 다른 것을 읽는다" 가 생길 자리가 는다.
/// </summary>
public sealed record WorldSource
{
    /// <summary>생성물 manifest 의 스키마 이름.</summary>
    public const string ManifestSchema = "npc.world.manifest/1";

    private const string SpecFile = "world.json";
    private const string ManifestFile = "manifest.json";
    private const string MasterDataFolder = "masterdata";
    private const string PlanStoreFolder = "planstore";
    private const string FlagsFile = "world_flags.json";

    /// <summary>세계 이름. v1 폴더를 직접 열면 폴더 이름이다.</summary>
    public required string WorldId { get; init; }

    /// <summary>v1 형식 마스터데이터 폴더.</summary>
    public required string MasterData { get; init; }

    /// <summary>플랜 스토어. 없으면 null — 직업별 기본 행동으로 돈다.</summary>
    public string? PlanStore { get; init; }

    /// <summary>선언이 정한 NPC 수. 모르면 null.</summary>
    public int? Npcs { get; init; }

    /// <summary>선언이 정한 배속. 모르면 null.</summary>
    public int? TimeScale { get; init; }

    /// <summary>선언이 정한 시작 시각. 모르면 null.</summary>
    public int? InitialHour { get; init; }

    /// <summary>
    /// 세계를 찾는다. 받는 것은 넷이다 — 세계 폴더, 그 안의 <c>world.json</c>, 생성물 폴더(배포할 때),
    /// v1 <c>masterdata</c> 폴더나 그것을 담은 폴더.
    /// </summary>
    /// <param name="path">폴더나 <c>world.json</c>.</param>
    /// <exception cref="InvalidDataException">생성물이 없거나 낡았거나 형식이 다르다.</exception>
    /// <exception cref="DirectoryNotFoundException">세계로 볼 것이 없다.</exception>
    public static WorldSource Locate(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        string full = Path.GetFullPath(path);
        string folder = File.Exists(full) ? Path.GetDirectoryName(full)! : full;

        if (!Directory.Exists(folder))
        {
            throw new DirectoryNotFoundException($"세계 폴더가 없다: {full}");
        }

        string spec = Path.Combine(folder, SpecFile);

        if (File.Exists(spec))
        {
            return FromSpec(folder, spec);
        }

        if (File.Exists(Path.Combine(folder, ManifestFile)) && !File.Exists(Path.Combine(folder, FlagsFile)))
        {
            return FromManifest(folder, expectedSource: null);
        }

        if (File.Exists(Path.Combine(folder, FlagsFile)))
        {
            return FromV1(folder, Path.Combine(Path.GetDirectoryName(folder) ?? folder, PlanStoreFolder));
        }

        if (File.Exists(Path.Combine(folder, MasterDataFolder, FlagsFile)))
        {
            return FromV1(Path.Combine(folder, MasterDataFolder), Path.Combine(folder, PlanStoreFolder));
        }

        throw new DirectoryNotFoundException(
            $"{folder} 에서 세계를 찾지 못했다. {SpecFile} 이 있는 세계 폴더, "
            + $"`npc world build` 가 만든 .npc/generated 폴더, v1 {MasterDataFolder} 폴더 가운데 하나를 준다.");
    }

    private static WorldSource FromV1(string masterData, string planStore) => new()
    {
        WorldId = Path.GetFileName(Path.TrimEndingDirectorySeparator(masterData)) is MasterDataFolder
            ? Path.GetFileName(Path.GetDirectoryName(masterData)) ?? MasterDataFolder
            : Path.GetFileName(Path.TrimEndingDirectorySeparator(masterData)),
        MasterData = masterData,
        PlanStore = Directory.Exists(planStore) ? planStore : null,
    };

    private static WorldSource FromSpec(string folder, string spec)
    {
        byte[] bytes = File.ReadAllBytes(spec);

        using (JsonDocument document = Parse(bytes, spec))
        {
            // v1 에서 들여온 세계는 원천이 masterdata/ 다. 생성물 폴더가 없다.
            if (document.RootElement.ValueKind == JsonValueKind.Object
                && document.RootElement.TryGetProperty("import", out JsonElement import)
                && import.ValueKind == JsonValueKind.Object)
            {
                string kind = Text(import, "kind") ?? string.Empty;

                if (kind != "v1")
                {
                    throw new InvalidDataException($"{spec}: import.kind '{kind}' 를 모른다. 있는 것: v1");
                }

                string masterData = Path.Combine(folder, Text(import, "masterdata") ?? MasterDataFolder);
                string planStore = Path.Combine(folder, Text(import, "planstore") ?? PlanStoreFolder);

                return FromV1(masterData, planStore) with
                {
                    WorldId = Path.GetFileName(Path.TrimEndingDirectorySeparator(folder)),
                };
            }
        }

        string generated = Path.Combine(folder, ".npc", "generated");

        if (!File.Exists(Path.Combine(generated, ManifestFile)))
        {
            throw new InvalidDataException(
                $"{folder} 의 생성물이 없다. `npc world build {folder}` 를 먼저 한다.");
        }

        return FromManifest(generated, Convert.ToHexStringLower(SHA256.HashData(bytes)));
    }

    private static WorldSource FromManifest(string generated, string? expectedSource)
    {
        string path = Path.Combine(generated, ManifestFile);

        using JsonDocument document = Parse(File.ReadAllBytes(path), path);
        JsonElement root = document.RootElement;
        string schema = root.ValueKind == JsonValueKind.Object ? Text(root, "schema") ?? string.Empty : string.Empty;

        if (schema != ManifestSchema)
        {
            throw new InvalidDataException(
                $"{path}: schema '{schema}' 를 읽을 수 없다. 이 버전이 읽는 것은 {ManifestSchema} 다. "
                + "같은 버전의 `npc world build` 로 다시 만든다.");
        }

        if (expectedSource is not null
            && !string.Equals(Text(root, "sourceSha256"), expectedSource, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException(
                $"{path}: 생성물이 낡았다 — {SpecFile} 이 바뀐 뒤 다시 만들지 않았다. "
                + $"`npc world build {Path.GetFullPath(Path.Combine(generated, "..", ".."))}` 를 한다.");
        }

        string masterData = Path.Combine(generated, Text(root, "masterdata") ?? MasterDataFolder);
        string? planStore = Text(root, "planstore") is { Length: > 0 } relative
            ? Path.Combine(generated, relative)
            : null;

        return new WorldSource
        {
            WorldId = Text(root, "worldId") ?? string.Empty,
            MasterData = masterData,
            PlanStore = planStore,
            Npcs = Number(root, "npcs"),
            TimeScale = Number(root, "timeScale"),
            InitialHour = Number(root, "initialHour"),
        };
    }

    private static JsonDocument Parse(byte[] bytes, string path)
    {
        try
        {
            return JsonDocument.Parse(
                bytes.AsMemory(bytes.AsSpan().StartsWith((ReadOnlySpan<byte>)[0xEF, 0xBB, 0xBF]) ? 3 : 0),
                new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
        }
        catch (JsonException e)
        {
            throw new InvalidDataException($"{path}: JSON 이 아니다 — {e.Message}", e);
        }
    }

    private static string? Text(JsonElement element, string name) =>
        element.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    private static int? Number(JsonElement element, string name) =>
        element.TryGetProperty(name, out JsonElement value) && value.TryGetInt32(out int number) ? number : null;
}
