using System.Collections.Immutable;
using System.Text;
using System.Text.Json;
using Npc.MasterData;
using Npc.MasterData.Validation;
using Npc.WorldSpec.Diagnostics;
using Npc.WorldSpec.Spec;

namespace Npc.WorldSpec.Compile;

/// <summary>들여온 결과. 원본과 견준 값이다.</summary>
/// <param name="Manifest">들여온 세계를 읽은 것.</param>
/// <param name="Copied">복사한 파일 수. 참조만 했으면 0 이다.</param>
/// <param name="SourceContentHash">원본의 콘텐츠 해시.</param>
/// <param name="SourceStructuralHash">원본의 구조 해시.</param>
/// <param name="Different">원본과 바이트가 다른 파일. 비어 있어야 한다.</param>
public sealed record WorldImport(
    WorldManifest Manifest, int Copied, string SourceContentHash, string SourceStructuralHash, ImmutableArray<string> Different)
{
    /// <summary>원본과 같은 세계인가. 파일이 바이트까지 같으면 번호도 프롬프트 프리픽스도 같다.</summary>
    public bool Identical => Different.IsEmpty
        && Manifest.ContentHash == SourceContentHash && Manifest.StructuralHash == SourceStructuralHash;
}

/// <summary>
/// v1 마스터데이터를 원천으로 쓰는 세계 (<c>docs/index.html#manual-design</c> §2). 컴파일하지 않는다 — 파일을 옮겨 적으면
/// 해시가 달라지고, 해시가 달라지면 구워 둔 플랜과 게임서버가 떨어져 나간다.
/// </summary>
public static class ImportedWorld
{
    /// <summary>가져오지 않는 플랜 폴더. 다시 만들 수 있고 읽는 쪽이 없다.</summary>
    private static readonly ImmutableArray<string> s_leftBehind = ["prefix", "rejected"];

    /// <summary>들여온 세계인가. 선언을 읽지 못하면 아니라고 한다 — 이유는 컴파일러가 말한다.</summary>
    public static bool Is(string worldDirectory) =>
        WorldSpecReader.Load(worldDirectory, new DiagnosticBag()) is { Document.Import: not null };

    /// <summary>v1 의 검증에 통과시키고 manifest 를 만든다. 아무것도 쓰지 않는다. 실패하면 null 이다.</summary>
    /// <param name="worldDirectory">세계 폴더.</param>
    /// <param name="bag">진단.</param>
    public static WorldManifest? Check(string worldDirectory, DiagnosticBag bag)
    {
        ArgumentException.ThrowIfNullOrEmpty(worldDirectory);
        ArgumentNullException.ThrowIfNull(bag);

        if (WorldSpecReader.Load(worldDirectory, bag) is not { Document.Import: { } import } source)
        {
            return null;
        }

        foreach ((bool on, string name) in new[] { (source.Document.Simulation.Social, "social"), (source.Document.Simulation.History, "history") })
        {
            if (on)
            {
                bag.Error("W412", $"/simulation/{name}", $"들여온 세계의 `{name}` 은 여기서 켜지지 않는다.",
                    $"`{WorldFolder.SimulationFile}` 의 `features.{name}` 을 `true` 로 하고 이 줄은 지운다. 들여온 세계의 규칙은 그 파일이 원천이다.",
                    source.LineOf($"/simulation/{name}"));
            }
        }

        string simulation = Path.Combine(worldDirectory, WorldFolder.SimulationFile);

        if (source.Document.Simulation.Economy && !File.Exists(simulation))
        {
            bag.Error("W412", "/simulation/economy", $"경제를 켰는데 {WorldFolder.SimulationFile} 이 없다.",
                $"들여온 세계의 경제 규칙은 `world.json` 옆의 {WorldFolder.SimulationFile} 에 적는다. 본보기는 `samples/worlds/market-town` 이다.",
                source.LineOf("/simulation/economy"));
        }

        string masterdata = Path.GetFullPath(Path.Combine(worldDirectory, import.Masterdata));

        if (Load(masterdata, "/import/masterdata", source.LineOf("/import/masterdata"), bag) is not { } data || bag.HasErrors)
        {
            return null;
        }

        string? planstore = import.Planstore is { } relative ? Path.GetFullPath(Path.Combine(worldDirectory, relative)) : null;
        WorldHead world = source.Document.World;

        return new WorldManifest
        {
            WorldId = world.Id,
            SourceSha256 = source.Sha256,

            // 번호는 마스터데이터 파일에 적혀 있다. 잠금이 따로 없다.
            LockSha256 = string.Empty,
            CompilerVersion = 0,
            Seed = world.Seed,
            TimeScale = world.Time.Scale,
            InitialHour = world.Time.InitialHour,
            Npcs = NpcInstanceTable.Load(Path.Combine(masterdata, "npc_instances.json"), data).Count,
            Masterdata = masterdata,
            Planstore = Directory.Exists(planstore) ? planstore : null,
            Simulation = File.Exists(simulation)
                ? new SimulationFile(Path.GetFullPath(simulation), WorldManifest.Sha256(File.ReadAllBytes(simulation)))
                : null,
            StructuralHash = data.StructuralHash,
            ContentHash = data.ContentHash,
            Plans = WorldBuilder.CountPlans(planstore, data.ContentHash, data.Archetypes.Archetypes.Length),
            Artifacts = Hashes(masterdata),
        };
    }

    /// <summary>
    /// v1 폴더에서 새 세계를 만든다. <b>원본은 읽기만 한다.</b>
    /// </summary>
    /// <param name="masterdata">v1 마스터데이터 폴더.</param>
    /// <param name="planstore">플랜 스토어. null 이면 마스터데이터 옆의 <c>planstore</c> 를 찾는다.</param>
    /// <param name="worldDirectory">새 세계 폴더.</param>
    /// <param name="worldId">세계 id. null 이면 폴더 이름에서 만든다.</param>
    /// <param name="reference">복사하지 않고 원본을 가리키는가.</param>
    /// <param name="bag">진단.</param>
    public static WorldImport? Create(
        string masterdata, string? planstore, string worldDirectory, string? worldId, bool reference, DiagnosticBag bag)
    {
        ArgumentException.ThrowIfNullOrEmpty(masterdata);
        ArgumentException.ThrowIfNullOrEmpty(worldDirectory);
        ArgumentNullException.ThrowIfNull(bag);

        string source = Path.TrimEndingDirectorySeparator(Path.GetFullPath(masterdata));
        string root = Path.GetFullPath(worldDirectory);

        // 원본이 틀렸으면 아무것도 만들지 않는다.
        if (Load(source, string.Empty, 0, bag) is not { } original)
        {
            return null;
        }

        string plans = Path.GetFullPath(planstore ?? Path.Combine(Path.GetDirectoryName(source)!, "planstore"));

        if (planstore is not null && !Directory.Exists(plans))
        {
            bag.Error("W606", string.Empty, $"플랜 스토어가 없다: {plans}", "`--planstore` 의 경로를 본다.");
            return null;
        }

        if (!WorldScaffold.CanCreate(root, bag))
        {
            return null;
        }

        ImmutableSortedDictionary<string, string> before = Hashes(source);
        bool hasPlans = Directory.Exists(plans);
        int copied = 0;

        if (!reference)
        {
            copied += Copy(source, Path.Combine(root, "masterdata"), []);
            copied += hasPlans ? Copy(plans, Path.Combine(root, "planstore"), s_leftBehind) : 0;
        }

        Directory.CreateDirectory(root);

        var spec = new
        {
            SchemaVersion = 2,
            World = new { Id = worldId ?? WorldScaffold.IdOf(root), Seed = 42, Time = new { InitialHour = 6, Scale = 60 } },
            Import = new
            {
                Kind = "v1",
                Masterdata = reference ? Relative(root, source) : "masterdata",
                Planstore = hasPlans ? reference ? Relative(root, plans) : "planstore" : null,
            },
        };

        File.WriteAllText(
            Path.Combine(root, WorldFolder.SpecFile), JsonSerializer.Serialize(spec, WorldSpecReader.Json) + "\n", new UTF8Encoding(false));
        File.WriteAllText(Path.Combine(root, ".gitignore"), "/state/\n/reports/\n", new UTF8Encoding(false));

        if (Check(root, bag) is not { } manifest)
        {
            return null;
        }

        return new WorldImport(
            manifest, copied, original.ContentHash, original.StructuralHash,
            [.. before.Keys.Union(manifest.Artifacts.Keys, StringComparer.Ordinal)
                .Where(name => before.GetValueOrDefault(name) != manifest.Artifacts.GetValueOrDefault(name))
                .Order(StringComparer.Ordinal)]);
    }

    /// <summary>v1 의 검증을 통과한 것만 읽는다.</summary>
    private static MasterDataSet? Load(string masterdata, string pointer, int line, DiagnosticBag bag)
    {
        if (!File.Exists(Path.Combine(masterdata, "archetypes.json")))
        {
            bag.Error("W606", pointer, $"v1 마스터데이터 폴더가 아니다: {masterdata}",
                "`archetypes.json` 이 있는 폴더를 가리킨다.", line);
            return null;
        }

        ImmutableArray<MasterDataViolation> violations;

        try
        {
            violations = [.. MasterDataValidator.Validate(masterdata).Violations];
        }
        catch (Exception e) when (e is JsonException or InvalidDataException or KeyNotFoundException or InvalidOperationException or FileNotFoundException)
        {
            // v1 검증기는 파일을 읽지 못하면 던진다. 원본의 문제이지 우리 결함(W900)이 아니다.
            bag.Error("W606", pointer, $"마스터데이터를 읽지 못했다. {e.Message}", line: line);
            return null;
        }

        foreach (MasterDataViolation violation in violations)
        {
            bag.Error("W606", pointer, violation.Detail, null, line, violation.Code);
        }

        if (!violations.IsEmpty)
        {
            return null;
        }

        MasterDataSet data = MasterDataLoader.Load(masterdata);

        if (data.StaleArtifacts.IsEmpty)
        {
            return data;
        }

        bag.Error("W606", pointer, $"파생물이 낡았다: {string.Join(" · ", data.StaleArtifacts.Select(s => s.ToString()))}",
            $"`npc regen --masterdata {masterdata}` 를 한다.", line);
        return null;
    }

    private static ImmutableSortedDictionary<string, string> Hashes(string directory) =>
        Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories).ToImmutableSortedDictionary(
            path => Path.GetRelativePath(directory, path).Replace('\\', '/'),
            path => WorldManifest.Sha256(File.ReadAllBytes(path)), StringComparer.Ordinal);

    private static int Copy(string from, string to, ImmutableArray<string> except)
    {
        int count = 0;

        foreach (string path in Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories))
        {
            string relative = Path.GetRelativePath(from, path);

            if (relative.Split(Path.DirectorySeparatorChar).Any(part => except.Contains(part)))
            {
                continue;
            }

            string target = Path.Combine(to, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(path, target);
            count++;
        }

        return count;
    }

    private static string Relative(string from, string to) => Path.GetRelativePath(from, to).Replace('\\', '/');
}
