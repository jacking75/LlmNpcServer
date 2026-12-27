using System.Collections.Immutable;
using System.IO.Compression;
using System.Text.Json;
using Npc.WorldSpec.Compile;
using Npc.WorldSpec.Diagnostics;

namespace Npc.WorldSpec.Packaging;

/// <summary>묶음 안의 파일 하나.</summary>
/// <param name="Bytes">크기.</param>
/// <param name="Sha256">바이트의 SHA-256.</param>
public sealed record PackageFile(long Bytes, string Sha256);

/// <summary><c>package.json</c>. 형식은 <c>docs/index.html#manual-design</c> §3.1 이 정한다.</summary>
public sealed record PackageManifest
{
    /// <summary>형식 이름.</summary>
    public const string SchemaName = "npc.world.package/1";

    public string Schema { get; init; } = SchemaName;

    public required string WorldId { get; init; }

    public required string ContentHash { get; init; }

    public required int Npcs { get; init; }

    /// <summary>
    /// 읽는 쪽이 알아야 하는 형식. 하나라도 모르면 열지 않는다 — 모르는 규칙을 빼고 돌리면 다른 세계가 된다.
    /// </summary>
    public required ImmutableArray<string> Requires { get; init; }

    /// <summary>경로(<c>/</c> 구분)와 내용. 묶음에 든 것은 이것이 전부다.</summary>
    public required ImmutableSortedDictionary<string, PackageFile> Files { get; init; }
}

/// <summary>
/// 빌드를 마친 세계를 파일 하나로 옮긴다.
///
/// <b>담을 것을 고른다.</b> 뺄 것을 고르면 회차 기록이나 운영 상태가 새 폴더 이름으로 딸려 나간다.
/// 같은 세계는 같은 바이트가 된다 — 시각을 적지 않는다.
/// </summary>
public static class WorldPackage
{
    /// <summary>묶음 파일의 확장자.</summary>
    public const string Extension = ".npcworld";

    /// <summary>게임이 자기 파일을 같이 싣는 폴더. 엔진은 읽지 않고 나르기만 한다.</summary>
    public const string Extra = "extra";

    /// <summary>풀 때 허용하는 전체 크기. 압축 폭탄을 막는다.</summary>
    public const long MaxBytes = 1L << 30;

    private const string ManifestName = "package.json";
    private const int MaxFiles = 100_000;
    private const int MaxManifestBytes = 32 << 20;

    // zip 이 담을 수 있는 가장 이른 시각. 만든 시각을 적으면 같은 세계가 다른 바이트가 된다.
    private static readonly DateTimeOffset s_epoch = new(1980, 1, 1, 0, 0, 0, TimeSpan.Zero);

    /// <summary>이 버전이 아는 형식.</summary>
    private static readonly ImmutableHashSet<string> s_known =
        [WorldManifest.SchemaName, "npc.world.import/1", "npc.world.sim/1"];

    /// <summary>묶는다. 생성물이 지금 선언의 것이 아니면 묶지 않고 null 을 준다.</summary>
    /// <param name="worldDirectory">세계 폴더.</param>
    /// <param name="output">쓸 파일.</param>
    /// <param name="bag">진단.</param>
    public static PackageManifest? Pack(string worldDirectory, string output, DiagnosticBag bag)
    {
        ArgumentException.ThrowIfNullOrEmpty(output);

        if (WorldBuilder.LoadCurrent(worldDirectory, bag) is not { } world)
        {
            return null;
        }

        string root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(worldDirectory));
        ImmutableArray<string> paths = Collect(root, world, bag);

        if (!bag.HasErrors && paths.Sum(p => new FileInfo(Path.Combine(root, p)).Length) > MaxBytes)
        {
            bag.Error("W670", string.Empty, $"담을 파일이 {MaxBytes >> 20} MB 를 넘는다.");
        }

        if (bag.HasErrors)
        {
            return null;
        }

        var requires = ImmutableSortedSet.CreateBuilder<string>(StringComparer.Ordinal);
        requires.Add(ImportedWorld.Is(root) ? "npc.world.import/1" : WorldManifest.SchemaName);

        if (paths.Any(p => Path.GetFileName(p) == WorldFolder.SimulationFile))
        {
            requires.Add("npc.world.sim/1");
        }

        var contents = paths.ToImmutableSortedDictionary(
            p => p, p => File.ReadAllBytes(Path.Combine(root, p)), StringComparer.Ordinal);
        var manifest = new PackageManifest
        {
            WorldId = world.WorldId,
            ContentHash = world.ContentHash,
            Npcs = world.Npcs,
            Requires = [.. requires],
            Files = contents.ToImmutableSortedDictionary(
                f => f.Key, f => new PackageFile(f.Value.Length, WorldManifest.Sha256(f.Value)), StringComparer.Ordinal),
        };

        // 옆에 다 쓴 다음 바꾼다. 쓰다 멈춘 묶음이 온전한 이름으로 남지 않는다.
        string target = Path.GetFullPath(output);
        string partial = target + ".partial";
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);

        try
        {
            using (FileStream stream = File.Create(partial))
            using (var archive = new ZipArchive(stream, ZipArchiveMode.Create))
            {
                Write(archive, ManifestName, JsonSerializer.SerializeToUtf8Bytes(manifest, WorldEnvelope.Json));

                foreach ((string path, byte[] bytes) in contents)
                {
                    Write(archive, path, bytes);
                }
            }

            File.Move(partial, target, overwrite: true);
        }
        finally
        {
            File.Delete(partial);
        }

        return manifest;
    }

    /// <summary>
    /// 새 폴더에 푼다. 파일이 하나라도 적힌 것과 다르면 폴더를 만들지 않는다.
    /// 해시는 옮기다 깨진 것을 잡는다. <b>누가 만들었는지는 말해 주지 않는다.</b>
    /// </summary>
    /// <param name="package">묶음 파일.</param>
    /// <param name="worldDirectory">새 폴더. 이미 있으면 비어 있어야 한다.</param>
    /// <param name="bag">진단.</param>
    public static PackageManifest? Unpack(string package, string worldDirectory, DiagnosticBag bag)
    {
        ArgumentException.ThrowIfNullOrEmpty(package);
        ArgumentException.ThrowIfNullOrEmpty(worldDirectory);
        ArgumentNullException.ThrowIfNull(bag);

        string target = Path.TrimEndingDirectorySeparator(Path.GetFullPath(worldDirectory));

        if (File.Exists(target) || (Directory.Exists(target) && Directory.EnumerateFileSystemEntries(target).Any()))
        {
            bag.Error("W605", string.Empty, $"{target} 이 비어 있지 않다.");
            return null;
        }

        string staging = target + ".unpacking-" + Environment.ProcessId;

        try
        {
            using ZipArchive archive = ZipFile.OpenRead(package);

            if (ReadManifest(archive, bag) is not { } manifest || !Extract(archive, manifest, staging, bag))
            {
                return null;
            }

            // 묶음의 목록과 별개로, 풀린 세계가 스스로 맞는지 본다.
            if (WorldBuilder.LoadCurrent(staging, bag) is not { } world)
            {
                return null;
            }

            if (world.ContentHash != manifest.ContentHash)
            {
                bag.Error("W671", "/contentHash", "묶음에 적힌 콘텐츠 해시가 안에 든 세계의 것과 다르다.");
                return null;
            }

            // 묶는 규칙으로 다시 골라 본다. 풀린 폴더에 담지 않는 것이 섞였거나, 선언이 폴더 밖을 가리키면 걸린다.
            ImmutableArray<string> expected = Collect(staging, world, bag);

            if (bag.HasErrors || !expected.Order(StringComparer.Ordinal).SequenceEqual(manifest.Files.Keys))
            {
                bag.Error("W671", "/files", "세계에 속하지 않는 파일이 들어 있다.");
                return null;
            }

            if (Directory.Exists(target))
            {
                Directory.Delete(target);
            }

            Directory.Move(staging, target);
            return manifest;
        }
        catch (InvalidDataException e)
        {
            bag.Error("W671", string.Empty, $"{package} 를 읽지 못했다. {e.Message}");
            return null;
        }
        finally
        {
            if (Directory.Exists(staging))
            {
                Directory.Delete(staging, recursive: true);
            }
        }
    }

    private static ImmutableArray<string> Collect(string root, WorldManifest world, DiagnosticBag bag)
    {
        var paths = ImmutableArray.CreateBuilder<string>();

        foreach (string name in (ReadOnlySpan<string>)[WorldFolder.SpecFile, WorldFolder.LockFile, WorldFolder.SchemaFile])
        {
            if (File.Exists(Path.Combine(root, name)))
            {
                paths.Add(name);
            }
        }

        var folders = new List<string> { WorldFolder.Scenarios, Extra };

        if (ImportedWorld.Is(root))
        {
            foreach (string folder in new[] { world.Masterdata, world.Planstore }.OfType<string>())
            {
                string relative = Path.GetRelativePath(root, folder);

                if (relative.StartsWith("..", StringComparison.Ordinal) || Path.IsPathRooted(relative))
                {
                    bag.Error("W670", "/import", $"{folder} 가 세계 폴더 밖에 있다.");
                    continue;
                }

                folders.Add(relative);
            }
        }
        else
        {
            folders.Add(WorldFolder.Generated);
        }

        foreach (string folder in folders)
        {
            string full = Path.Combine(root, folder);

            if (Directory.Exists(full))
            {
                paths.AddRange(Directory.EnumerateFiles(full, "*", SearchOption.AllDirectories)
                    .Select(p => Path.GetRelativePath(root, p).Replace('\\', '/')));
            }
        }

        return paths.ToImmutable();
    }

    private static void Write(ZipArchive archive, string path, byte[] bytes)
    {
        ZipArchiveEntry entry = archive.CreateEntry(path, CompressionLevel.Optimal);
        entry.LastWriteTime = s_epoch;
        entry.ExternalAttributes = 0;

        using Stream stream = entry.Open();
        stream.Write(bytes);
    }

    private static PackageManifest? ReadManifest(ZipArchive archive, DiagnosticBag bag)
    {
        if (archive.GetEntry(ManifestName) is not { } entry || entry.Length > MaxManifestBytes)
        {
            bag.Error("W671", string.Empty, $"{ManifestName} 이 없거나 너무 크다. `npc world pack` 이 만든 파일이 아니다.");
            return null;
        }

        PackageManifest? manifest;

        try
        {
            using Stream stream = entry.Open();
            manifest = JsonSerializer.Deserialize<PackageManifest>(ReadExactly(stream, entry.Length), WorldEnvelope.Json);
        }
        catch (JsonException e)
        {
            bag.Error("W671", string.Empty, $"{ManifestName} 을 읽지 못했다. {e.Message}");
            return null;
        }

        if (manifest is not { Schema: PackageManifest.SchemaName, Files: not null } || manifest.Requires.IsDefault)
        {
            bag.Error("W671", "/schema", $"형식이 {manifest?.Schema} 다. 이 npc 는 {PackageManifest.SchemaName} 을 읽는다.");
            return null;
        }

        if (manifest.Requires.Where(r => !s_known.Contains(r)).ToArray() is { Length: > 0 } unknown)
        {
            bag.Error("W672", "/requires", $"이 npc 가 모르는 형식을 쓰는 세계다: {string.Join(", ", unknown)}");
            return null;
        }

        return manifest;
    }

    private static bool Extract(ZipArchive archive, PackageManifest manifest, string staging, DiagnosticBag bag)
    {
        var entries = archive.Entries.Where(e => e.FullName != ManifestName).ToArray();

        // 목록과 실제가 하나라도 다르면 열지 않는다. 이름이 겹친 항목도 여기서 걸린다.
        if (entries.Length > MaxFiles
            || entries.DistinctBy(e => e.FullName, StringComparer.OrdinalIgnoreCase).Count() != entries.Length
            || !entries.Select(e => e.FullName).Order(StringComparer.Ordinal).SequenceEqual(manifest.Files.Keys))
        {
            bag.Error("W671", "/files", "묶음에 든 파일이 목록과 다르다.");
            return false;
        }

        if (manifest.Files.Values.Aggregate(0L, (sum, f) => f.Bytes is < 0 or > MaxBytes ? MaxBytes + 1 : Math.Min(sum + f.Bytes, MaxBytes + 1)) > MaxBytes)
        {
            bag.Error("W671", "/files", $"푼 크기가 {MaxBytes >> 20} MB 를 넘는다.");
            return false;
        }

        foreach (ZipArchiveEntry entry in entries)
        {
            if (!IsSafe(entry.FullName))
            {
                bag.Error("W671", "/files", $"폴더 밖을 가리키는 경로가 있다: {entry.FullName}");
                return false;
            }

            PackageFile expected = manifest.Files[entry.FullName];

            // 머리에 적힌 크기를 믿지 않는다. 적힌 만큼만 읽고, 더 나오면 틀린 것이다.
            using Stream stream = entry.Open();
            byte[] bytes = ReadExactly(stream, expected.Bytes);

            if (WorldManifest.Sha256(bytes) != expected.Sha256)
            {
                bag.Error("W671", "/files", $"{entry.FullName} 의 내용이 적힌 해시와 다르다.");
                return false;
            }

            string path = Path.Combine(staging, entry.FullName);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllBytes(path, bytes);
        }

        return true;
    }

    /// <summary>
    /// 세계 폴더 안의 평범한 상대 경로인가. 윈도우가 다르게 읽는 이름(드라이브, 대체 스트림, 끝의 점과 공백)은
    /// 어느 운영체제에서 풀든 거절한다.
    /// </summary>
    private static bool IsSafe(string path) =>
        path.Length is > 0 and < 512
        && path.AsSpan().IndexOfAny("\\:*?\"<>|\0") < 0
        && path.Split('/').All(part => part.Length > 0 && part[^1] is not ('.' or ' '));

    private static byte[] ReadExactly(Stream stream, long length)
    {
        byte[] bytes = new byte[length];
        int read = stream.ReadAtLeast(bytes, bytes.Length, throwOnEndOfStream: false);

        return read == bytes.Length && stream.ReadByte() < 0
            ? bytes
            : throw new InvalidDataException("적힌 크기와 실제 크기가 다르다.");
    }
}
