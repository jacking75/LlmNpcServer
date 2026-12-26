using System.Text.Json;
using Npc.WorldSpec.Compile;
using Npc.WorldSpec.Diagnostics;

namespace Npc.WorldSpec.Runs;

/// <summary>
/// 무엇을 돌리는가. 세계 폴더이거나 v1 마스터데이터 폴더다.
/// 둘 다 결국 마스터데이터와 플랜 스토어의 경로로 풀린다.
/// </summary>
public sealed record RunTarget
{
    /// <summary>이름. 폴더 이름이나 세계 id 다.</summary>
    public required string Name { get; init; }

    /// <summary>준 폴더의 절대경로.</summary>
    public required string Folder { get; init; }

    /// <summary>마스터데이터 폴더.</summary>
    public required string Masterdata { get; init; }

    /// <summary>플랜 스토어 폴더. 없으면 폴백만 쓴다.</summary>
    public string? Planstore { get; init; }

    /// <summary>독립 세계의 규칙 파일(<c>npc.world.sim/1</c>). 있으면 회차가 재고와 거래를 세계에 맡긴다.</summary>
    public string? Simulation { get; init; }

    /// <summary>세계 선언의 SHA-256. v1 폴더면 null 이고 콘텐츠 해시가 대신한다.</summary>
    public string? SourceSha256 { get; init; }

    /// <summary>세계가 정한 NPC 수.</summary>
    public int? Npcs { get; init; }

    /// <summary>세계가 정한 시드.</summary>
    public int? Seed { get; init; }

    /// <summary>세계가 정한 배속.</summary>
    public int? TimeScale { get; init; }

    /// <summary>세계가 정하지 않았을 때(v1 폴더) 회차와 예상이 시작하는 시각.</summary>
    public const int DefaultStartHour = 6;

    /// <summary>세계가 정한 시작 시각.</summary>
    public int? StartHour { get; init; }

    /// <summary>폴더를 연다.</summary>
    /// <exception cref="WorldSpecException">세계 폴더도 마스터데이터 폴더도 아니거나 생성물이 낡았다.</exception>
    public static RunTarget Open(string folder)
    {
        ArgumentException.ThrowIfNullOrEmpty(folder);

        string full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
        string spec = Path.Combine(full, WorldFolder.SpecFile);

        if (File.Exists(spec))
        {
            return OpenWorld(full, spec);
        }

        if (!File.Exists(Path.Combine(full, "archetypes.json")))
        {
            throw Fail("W100", $"세계 폴더도 마스터데이터 폴더도 아니다: {full}");
        }

        string planstore = Path.Combine(Path.GetDirectoryName(full)!, "planstore");

        return new RunTarget
        {
            Name = Path.GetFileName(full),
            Folder = full,
            Masterdata = full,
            Planstore = Directory.Exists(planstore) ? planstore : null,
            Simulation = SimulationOf(Path.GetDirectoryName(full)!),
        };
    }

    private static RunTarget OpenWorld(string folder, string spec)
    {
        using JsonDocument source = Parse(spec);

        // v1 에서 들여온 세계는 원천이 마스터데이터다. 생성물 폴더가 없다.
        if (source.RootElement.TryGetProperty("import", out JsonElement import))
        {
            string? planstore = Text(import, "planstore");

            return new RunTarget
            {
                Name = Path.GetFileName(folder),
                Folder = folder,
                Masterdata = Under(folder, Text(import, "masterdata") ?? "masterdata"),
                Planstore = planstore is null ? null : Existing(Under(folder, planstore)),
                Simulation = SimulationOf(folder),
                SourceSha256 = RunRecord.HashOf(spec),
            };
        }

        var bag = new DiagnosticBag();

        if (WorldBuilder.LoadCurrent(folder, bag) is not { } manifest)
        {
            throw new WorldSpecException(bag.Items);
        }

        string generated = WorldBuilder.GeneratedOf(folder);

        return new RunTarget
        {
            Name = manifest.WorldId,
            Folder = folder,
            Masterdata = Under(generated, manifest.Masterdata),
            Planstore = manifest.Planstore is { } plans ? Existing(Under(generated, plans)) : null,
            Simulation = manifest.Simulation is { } rules ? Under(generated, rules.File) : null,
            SourceSha256 = manifest.SourceSha256,
            Npcs = manifest.Npcs,
            Seed = manifest.Seed,
            TimeScale = manifest.TimeScale,
            StartHour = manifest.InitialHour,
        };
    }

    private static JsonDocument Parse(string path)
    {
        try
        {
            return JsonDocument.Parse(File.ReadAllBytes(path));
        }
        catch (JsonException e)
        {
            throw Fail("W101", $"{path}: {e.Message}");
        }
    }

    private static string Under(string folder, string relative) => Path.GetFullPath(Path.Combine(folder, relative));

    private static string? SimulationOf(string folder) =>
        Path.Combine(folder, WorldFolder.SimulationFile) is var path && File.Exists(path) ? path : null;

    private static string? Existing(string folder) => Directory.Exists(folder) ? folder : null;

    private static string? Text(JsonElement element, string name) =>
        element.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    private static WorldSpecException Fail(string code, string message)
    {
        var bag = new DiagnosticBag();
        bag.Error(code, string.Empty, message);

        return new WorldSpecException(bag.Items);
    }
}
