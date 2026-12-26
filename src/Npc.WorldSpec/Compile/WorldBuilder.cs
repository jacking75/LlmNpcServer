using System.Collections.Immutable;
using System.Text;
using System.Text.Json;
using Npc.WorldSpec.Diagnostics;
using Npc.WorldSpec.Locking;

namespace Npc.WorldSpec.Compile;

/// <summary>빌드 결과.</summary>
/// <param name="Manifest">무엇으로 무엇을 만들었는가.</param>
/// <param name="Changed">이번에 내용이 바뀐 파일. 지운 파일도 든다.</param>
/// <param name="PlanBuckets">전부 구우면 몇 건인가. 직업 수 × 72 다.</param>
public sealed record WorldBuild(WorldManifest Manifest, ImmutableArray<string> Changed, int PlanBuckets);

/// <summary>
/// 컴파일한 세계를 폴더에 반영한다. <b>전부 만들어 검증한 뒤에야 폴더를 만진다</b> — 실패한 빌드는
/// 앞선 생성물을 그대로 둔다. 반영하다 멈추면 되돌리고, 되돌리지도 못하고 죽었으면 manifest 가 없어서
/// 읽는 쪽이 멈춘다.
/// </summary>
public static class WorldBuilder
{
    internal const string MasterdataFolder = "masterdata";

    private const string PlanstoreFolder = "planstore";

    /// <summary>생성물 폴더.</summary>
    public static string GeneratedOf(string worldDirectory) => Path.Combine(worldDirectory, WorldFolder.Generated);

    /// <summary>컴파일하고 반영한다. 실패하면 null 이고 폴더는 그대로다.</summary>
    public static WorldBuild? Build(string worldDirectory, DiagnosticBag bag)
    {
        ArgumentException.ThrowIfNullOrEmpty(worldDirectory);

        if (ImportedWorld.Is(worldDirectory))
        {
            // 원천이 v1 파일 자체다. 만들 것이 없고, 맞는지만 본다.
            return ImportedWorld.Check(worldDirectory, bag) is { } imported
                ? new WorldBuild(imported, [], imported.Plans.Fallback * WorldCompiler.BucketsPerProfession)
                : null;
        }

        return WorldCompiler.Compile(worldDirectory, bag) is { } world ? Commit(worldDirectory, world) : null;
    }

    /// <summary>
    /// 지금 원천에서 나온 생성물의 manifest. 없거나 낡았으면 null 이고 이유는 <paramref name="bag"/> 에 있다.
    /// </summary>
    public static WorldManifest? LoadCurrent(string worldDirectory, DiagnosticBag bag)
    {
        ArgumentException.ThrowIfNullOrEmpty(worldDirectory);
        ArgumentNullException.ThrowIfNull(bag);

        string spec = Path.Combine(worldDirectory, WorldFolder.SpecFile);

        if (!File.Exists(spec))
        {
            bag.Error("W100", string.Empty, $"{spec} 가 없다.");
            return null;
        }

        if (ImportedWorld.Is(worldDirectory))
        {
            return ImportedWorld.Check(worldDirectory, bag);
        }

        string path = Path.Combine(GeneratedOf(worldDirectory), WorldManifest.FileName);

        if (!File.Exists(path))
        {
            bag.Error("W603", string.Empty, "생성물이 없다.");
            return null;
        }

        WorldManifest manifest;

        try
        {
            manifest = WorldManifest.Parse(File.ReadAllText(path));
        }
        catch (JsonException e)
        {
            bag.Error("W603", string.Empty, $"{path} 를 읽지 못했다. {e.Message}");
            return null;
        }

        if (manifest.SourceSha256 != WorldManifest.Sha256(File.ReadAllBytes(spec)))
        {
            bag.Error("W603", string.Empty, $"생성물이 낡았다. {WorldFolder.SpecFile} 이 그 뒤에 바뀌었다.");
            return null;
        }

        string root = Path.Combine(GeneratedOf(worldDirectory), manifest.Masterdata);

        foreach ((string name, string sha) in manifest.Artifacts)
        {
            string file = Path.Combine(root, name);

            if (!File.Exists(file) || WorldManifest.Sha256(File.ReadAllBytes(file)) != sha)
            {
                bag.Error("W603", string.Empty, $"생성물 {MasterdataFolder}/{name} 이 만든 그대로가 아니다.",
                    "생성물은 고치지 않는다. `world.json` 을 고치고 `npc world build <폴더>` 를 한다.");
                return null;
            }
        }

        if (manifest.Simulation is { } simulation)
        {
            string file = Path.Combine(GeneratedOf(worldDirectory), simulation.File);

            if (!File.Exists(file) || WorldManifest.Sha256(File.ReadAllBytes(file)) != simulation.Sha256)
            {
                bag.Error("W603", string.Empty, $"생성물 {simulation.File} 이 만든 그대로가 아니다.",
                    "생성물은 고치지 않는다. `world.json` 의 `economy` 를 고치고 `npc world build <폴더>` 를 한다.");
                return null;
            }
        }

        return manifest;
    }

    private static WorldBuild Commit(string worldDirectory, CompiledWorld world)
    {
        string generated = GeneratedOf(worldDirectory);
        byte[] @lock = Encoding.UTF8.GetBytes(world.Lock.Render());

        var manifest = new WorldManifest
        {
            WorldId = world.Source.Document.World.Id,
            SourceSha256 = world.Source.Sha256,
            LockSha256 = WorldManifest.Sha256(@lock),
            CompilerVersion = WorldCompiler.Version,
            Seed = world.Source.Document.World.Seed,
            TimeScale = world.Source.Document.World.Time.Scale,
            InitialHour = world.Source.Document.World.Time.InitialHour,
            Npcs = world.Source.Document.Population,
            Masterdata = MasterdataFolder,
            Planstore = Directory.Exists(Path.Combine(generated, PlanstoreFolder)) ? PlanstoreFolder : null,
            Simulation = world.Simulation is { } rules
                ? new SimulationFile(WorldFolder.SimulationFile, WorldManifest.Sha256(rules))
                : null,
            StructuralHash = world.Data.StructuralHash,
            ContentHash = world.Data.ContentHash,
            Plans = CountPlans(
                Path.Combine(generated, PlanstoreFolder), world.Data.ContentHash, world.Source.Document.Professions.Length),
            Artifacts = world.Files.ToImmutableSortedDictionary(
                f => f.Key, f => WorldManifest.Sha256(f.Value), StringComparer.Ordinal),
        };

        using var changes = new FileTransaction(Path.Combine(worldDirectory, ".npc", "backup"));

        // 번호가 먼저다. 여기서 멈춰도 다음 빌드가 같은 번호를 준다. 거꾸로면 생성물의 번호가 적힌 곳이 없다.
        changes.Write(Path.Combine(worldDirectory, WorldFolder.LockFile), @lock);

        // manifest 를 먼저 치운다. 반영하다 프로세스가 죽으면 반쯤 바뀐 폴더를 완성품으로 읽지 않는다.
        string manifestPath = Path.Combine(generated, WorldManifest.FileName);
        byte[] manifestBytes = Encoding.UTF8.GetBytes(manifest.Render());
        string masterdata = Path.Combine(generated, MasterdataFolder);
        ImmutableArray<string> changed = ChangedFiles(masterdata, world.Files);
        string simulation = Path.Combine(generated, WorldFolder.SimulationFile);
        bool simulationChanged = SimulationChanged(generated, world.Simulation);

        if (!changed.IsEmpty || simulationChanged || !Same(manifestPath, manifestBytes))
        {
            changes.Delete(manifestPath);

            if (simulationChanged && world.Simulation is { } simulationBytes)
            {
                changes.Write(simulation, simulationBytes);
            }
            else if (simulationChanged)
            {
                changes.Delete(simulation);
            }

            foreach (string name in changed)
            {
                string path = Path.Combine(masterdata, name);

                if (world.Files.TryGetValue(name, out byte[]? bytes))
                {
                    changes.Write(path, bytes);
                }
                else
                {
                    changes.Delete(path);
                }
            }

            changes.Write(manifestPath, manifestBytes);
        }

        changes.Complete();

        return new WorldBuild(
            manifest, simulationChanged ? changed.Add(WorldFolder.SimulationFile) : changed,
            world.Source.Document.Professions.Length * WorldCompiler.BucketsPerProfession);
    }

    /// <summary>폴더가 이 내용이 되려면 바뀌어야 하는 파일. 지울 것도 든다.</summary>
    internal static ImmutableArray<string> ChangedFiles(string masterdata, ImmutableSortedDictionary<string, byte[]> files) =>
    [
        .. files.Where(f => !Same(Path.Combine(masterdata, f.Key), f.Value)).Select(f => f.Key)
            .Concat(Existing(masterdata).Where(name => !files.ContainsKey(name)))
            .Order(StringComparer.Ordinal),
    ];

    /// <summary>독립 세계의 규칙 파일이 바뀌는가. 경제를 끄면 앞선 파일을 지워야 한다.</summary>
    internal static bool SimulationChanged(string generated, byte[]? simulation) =>
        Path.Combine(generated, WorldFolder.SimulationFile) is var path
        && (simulation is null ? File.Exists(path) : !Same(path, simulation));

    private static IEnumerable<string> Existing(string directory) => Directory.Exists(directory)
        ? Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories)
            .Select(path => Path.GetRelativePath(directory, path).Replace('\\', '/'))
        : [];

    private static bool Same(string path, byte[] bytes) =>
        File.Exists(path) && File.ReadAllBytes(path).AsSpan().SequenceEqual(bytes);

    /// <summary>
    /// 플랜을 센다. 구워 둔 플랜은 <b>지금 콘텐츠 해시로 구운 것만</b> 센다 — 세계를 고치면 옛 플랜은 맞지 않는다.
    /// </summary>
    internal static PlanCounts CountPlans(string? planstore, string contentHash, int professions)
    {
        int generated = 0;

        if (Directory.Exists(planstore))
        {
            foreach (string manifest in Directory.EnumerateFiles(planstore, "manifest.json", SearchOption.AllDirectories))
            {
                using JsonDocument json = JsonDocument.Parse(File.ReadAllText(manifest));

                if (json.RootElement.TryGetProperty("masterdata_hash", out JsonElement hash)
                    && hash.GetString() == contentHash)
                {
                    generated += Count(Path.Combine(Path.GetDirectoryName(manifest)!, "plans"));
                }
            }
        }

        return new PlanCounts(planstore is null ? 0 : Count(Path.Combine(planstore, "pinned")), generated, professions);

        static int Count(string directory) =>
            Directory.Exists(directory) ? Directory.EnumerateFiles(directory, "*.json", SearchOption.AllDirectories).Count() : 0;
    }
}

/// <summary>
/// 파일 여럿을 함께 바꾼다. <see cref="Complete"/> 를 부르기 전에 벗어나면 전부 되돌린다.
/// </summary>
internal sealed class FileTransaction(string backupDirectory) : IDisposable
{
    private readonly List<(string Path, string? Backup)> _done = [];
    private bool _complete;

    /// <summary>파일을 쓴다. 옆에 쓴 뒤 바꿔치기한다 — 읽는 쪽이 반만 쓰인 파일을 보지 않는다.</summary>
    public void Write(string path, byte[] bytes)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);

        string temporary = path + ".tmp";
        File.WriteAllBytes(temporary, bytes);

        try
        {
            string? backup = Backup(path);
            File.Move(temporary, path, overwrite: true);
            _done.Add((path, backup));
        }
        catch
        {
            File.Delete(temporary);
            throw;
        }
    }

    /// <summary>파일을 지운다. 없으면 아무것도 하지 않는다.</summary>
    public void Delete(string path)
    {
        if (File.Exists(path))
        {
            string? backup = Backup(path);
            File.Delete(path);
            _done.Add((path, backup));
        }
    }

    /// <summary>바꾼 것을 확정한다.</summary>
    public void Complete() => _complete = true;

    public void Dispose()
    {
        if (!_complete)
        {
            RollBack();
        }

        if (Directory.Exists(backupDirectory))
        {
            Directory.Delete(backupDirectory, recursive: true);
        }
    }

    /// <summary>
    /// 나중에 바꾼 것부터 되돌린다. 하나라도 되돌리지 못하면 거기서 멈춘다 — 먼저 치운 manifest 가 돌아오지
    /// 않으므로 읽는 쪽은 이 폴더를 완성품으로 보지 않는다.
    /// </summary>
    private void RollBack()
    {
        for (int i = _done.Count - 1; i >= 0; i--)
        {
            (string path, string? backup) = _done[i];

            try
            {
                if (backup is null)
                {
                    File.Delete(path);
                }
                else
                {
                    File.Move(backup, path, overwrite: true);
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                return;
            }
        }
    }

    private string? Backup(string path)
    {
        if (!File.Exists(path))
        {
            return null;
        }

        Directory.CreateDirectory(backupDirectory);
        string backup = Path.Combine(backupDirectory, _done.Count.ToString(System.Globalization.CultureInfo.InvariantCulture));
        File.Copy(path, backup, overwrite: true);

        return backup;
    }
}
