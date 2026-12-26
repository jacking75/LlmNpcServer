using System.Collections.Immutable;
using System.Globalization;
using System.Text;
using Npc.WorldSpec;
using Npc.WorldSpec.Compile;
using Npc.WorldSpec.Diagnostics;
using Npc.WorldSpec.Spec;

namespace Npc.Studio.Services;

/// <summary>화면들이 읽는 폴더.</summary>
/// <param name="MasterData">마스터데이터.</param>
/// <param name="PlanStore">플랜 스토어. 없을 수 있다.</param>
/// <param name="Generated">
/// 세계 선언에서 만든 것인가. 그러면 폼이 고치지 않는다 — 다음 빌드가 덮어쓰므로 고친 것이 조용히 사라진다.
/// </param>
public sealed record StudioSource(string MasterData, string PlanStore, bool Generated)
{
    /// <summary>세계 폴더가 가리키는 곳. 들여온 세계는 v1 파일이 원천이라 그 폴더다.</summary>
    /// <param name="world">세계 폴더.</param>
    public static StudioSource OfWorld(string world)
    {
        if (WorldSpecReader.Load(world, new DiagnosticBag()) is { Document.Import: { } import })
        {
            return new StudioSource(
                Path.GetFullPath(Path.Combine(world, import.Masterdata)),
                import.Planstore is { } plans ? Path.GetFullPath(Path.Combine(world, plans)) : string.Empty,
                Generated: false);
        }

        string generated = WorldBuilder.GeneratedOf(world);

        return new StudioSource(Path.Combine(generated, "masterdata"), Path.Combine(generated, "planstore"), Generated: true);
    }
}

/// <summary>세계 폴더의 형편.</summary>
public enum WorldPhase
{
    /// <summary>선언이 없다. 새로 만들 수 있다.</summary>
    Empty,

    /// <summary>선언이 틀렸다.</summary>
    Invalid,

    /// <summary>선언은 맞는데 생성물이 없거나 낡았다.</summary>
    Stale,

    /// <summary>생성물이 지금 선언에서 나온 것이다.</summary>
    Current,
}

/// <summary>세계 폴더를 읽은 결과.</summary>
/// <param name="Phase">형편.</param>
/// <param name="Imported">v1 에서 들여온 세계인가.</param>
/// <param name="Manifest">지금 선언에서 나온 생성물. 없으면 null.</param>
/// <param name="Diagnostics">선언의 문제.</param>
public sealed record StudioWorldState(
    WorldPhase Phase, bool Imported, WorldManifest? Manifest, ImmutableArray<WorldDiagnostic> Diagnostics);

/// <summary>선언 원문과 읽은 때의 지문.</summary>
/// <param name="Text">원문.</param>
/// <param name="Sha256">지문. 저장할 때 디스크가 그대로인지 본다.</param>
public sealed record StudioSpec(string Text, string Sha256);

/// <summary>초안을 검사한 결과. 아무것도 쓰지 않았다.</summary>
/// <param name="Diagnostics">문제.</param>
/// <param name="ContentHash">만들면 나올 콘텐츠 해시. 틀렸으면 null.</param>
/// <param name="Diff">지금 생성물에서 달라지는 것. 틀렸거나 들여온 세계면 null.</param>
public sealed record StudioSpecCheck(ImmutableArray<WorldDiagnostic> Diagnostics, string? ContentHash, WorldDiff? Diff)
{
    /// <summary>빌드할 수 있는가.</summary>
    public bool Ok => Diagnostics.All(d => d.Severity != DiagnosticSeverity.Error);
}

/// <summary>선언에서 이름이 붙은 자리.</summary>
/// <param name="Kind">갈래 (<c>직업</c>).</param>
/// <param name="Id">id.</param>
/// <param name="Name">화면에 쓸 이름. 따로 없으면 id 다.</param>
/// <param name="Line">원문의 줄.</param>
public sealed record SpecEntry(string Kind, string Id, string Name, int Line);

/// <summary>
/// Studio 가 연 세계 폴더. <b>고치는 것은 <c>world.json</c> 하나다.</b> 판정과 생성은 <c>npc world</c> 와
/// 같은 <c>Npc.WorldSpec</c> 이 한다.
///
/// 저장은 초안을 메모리에서 끝까지 컴파일해 본 뒤에만 한다. 디스크가 읽은 때와 다르면 거절하고,
/// 쓴 뒤에 생성물을 만들지 못하면 선언도 되돌린다.
/// </summary>
public sealed class StudioWorld(StudioOptions options, StudioWorkspace workspace)
{
    private readonly object _gate = new();
    private string _stateKey = string.Empty;
    private StudioWorldState? _state;

    /// <summary>세계 폴더. 비면 v1 마스터데이터를 직접 연 것이다.</summary>
    public string Folder => options.World;

    /// <summary>세계를 열었는가.</summary>
    public bool Active => Folder.Length > 0;

    private string SpecPath => Path.Combine(Folder, WorldFolder.SpecFile);

    /// <summary>지금 형편. 선언이나 생성물이 바뀌었을 때만 다시 읽는다.</summary>
    public StudioWorldState State()
    {
        lock (_gate)
        {
            string key = StateKey();

            if (_state is null || key != _stateKey)
            {
                _state = Read();
                _stateKey = key;
            }

            return _state;
        }
    }

    /// <summary>다음에 다시 읽게 한다.</summary>
    public void Forget()
    {
        lock (_gate)
        {
            _state = null;
        }
    }

    /// <summary>선언 원문.</summary>
    public StudioSpec Load()
    {
        byte[] bytes = File.ReadAllBytes(SpecPath);

        return new StudioSpec(new UTF8Encoding(false).GetString(bytes), WorldManifest.Sha256(bytes));
    }

    /// <summary>디스크의 선언에서 그 이름이 적힌 줄. 없으면 0.</summary>
    /// <param name="kind">갈래 (<c>직업</c>).</param>
    /// <param name="id">id.</param>
    public int LineOf(string kind, string id)
    {
        if (!File.Exists(SpecPath))
        {
            return 0;
        }

        return Outline(File.ReadAllText(SpecPath)).FirstOrDefault(e => e.Kind == kind && e.Id == id)?.Line ?? 0;
    }

    /// <summary>초안을 검사한다. <c>npc world validate</c> · <c>diff</c> 와 같은 답이다.</summary>
    /// <param name="text">초안.</param>
    public StudioSpecCheck Check(string text)
    {
        ArgumentNullException.ThrowIfNull(text);

        lock (_gate)
        {
            return CheckLocked(Encoding.UTF8.GetBytes(text));
        }
    }

    /// <summary>초안에서 이름이 붙은 자리. 읽을 수 없으면 비어 있다.</summary>
    /// <param name="text">초안.</param>
    public static ImmutableArray<SpecEntry> Outline(string text)
    {
        ArgumentNullException.ThrowIfNull(text);

        if (WorldSpecReader.Parse(Encoding.UTF8.GetBytes(text), new DiagnosticBag()) is not { } source)
        {
            return [];
        }

        WorldSpecDocument spec = source.Document;
        var entries = ImmutableArray.CreateBuilder<SpecEntry>();

        Add("직업", "professions", spec.Professions.Select(p => (p.Id, p.Name)));
        Add("지역", "regions", spec.Regions.Select(r => (r.Id, r.Name)));

        for (int i = 0; i < spec.Regions.Length; i++)
        {
            Add("장소", $"regions/{i}/places", spec.Regions[i].Places.Select(p => (p.Id, p.Name)));
        }

        Add("상태", "states", spec.States.Select(s => (s.Id, (string?)null)));
        Add("아이템", "items", spec.Items.Select(x => (x.Id, x.Name)));
        Add("레시피", "recipes", spec.Recipes.Select(r => (r.Id, (string?)null)));
        Add("행동", "actions", spec.Actions.Select(a => (a.Id, (string?)null)));

        return entries.ToImmutable();

        void Add(string kind, string section, IEnumerable<(string Id, string? Name)> items)
        {
            int index = 0;

            foreach ((string id, string? name) in items)
            {
                entries.Add(new SpecEntry(kind, id, name ?? id, source.LineOf($"/{section}/{index++}")));
            }
        }
    }

    /// <summary>초안을 저장하고 생성물까지 만든다. 어느 하나라도 안 되면 선언도 생성물도 그대로다.</summary>
    /// <param name="text">초안.</param>
    /// <param name="sha256">읽은 때의 지문.</param>
    public StudioSpecCheck Save(string text, string sha256)
    {
        ArgumentNullException.ThrowIfNull(text);
        EnsureWritable();

        StudioSpecCheck check;

        lock (_gate)
        {
            byte[] before = File.ReadAllBytes(SpecPath);

            if (WorldManifest.Sha256(before) != sha256)
            {
                throw new InvalidOperationException(
                    $"{WorldFolder.SpecFile} 이 읽은 뒤에 바뀌었다 — 다시 읽고 고친다. 디스크의 것은 그대로다.");
            }

            byte[] after = Encoding.UTF8.GetBytes(text);
            check = CheckLocked(after);

            if (!check.Ok)
            {
                return check;
            }

            Backup(before);
            Replace(after);

            var bag = new DiagnosticBag();
            bool built = false;

            try
            {
                built = WorldBuilder.Build(Folder, bag) is not null;
            }
            catch (Exception e) when (bag.TryAdd(e))
            {
                // 아래에서 되돌리고 진단으로 알린다.
            }
            finally
            {
                if (!built)
                {
                    Replace(before);
                }

                _state = null;
            }

            if (!built)
            {
                return new StudioSpecCheck(bag.Items, null, null);
            }
        }

        workspace.Open(StudioSource.OfWorld(Folder));

        return check;
    }

    /// <summary>지금 선언으로 생성물을 만든다.</summary>
    public ImmutableArray<WorldDiagnostic> Build()
    {
        EnsureWritable();

        var bag = new DiagnosticBag();

        lock (_gate)
        {
            Try(bag, () => WorldBuilder.Build(Folder, bag));
            _state = null;
        }

        workspace.Open(StudioSource.OfWorld(Folder));

        return bag.Items;
    }

    /// <summary>preset 으로 새 세계를 만들고 생성물까지 낸다.</summary>
    /// <param name="preset">preset 이름.</param>
    /// <param name="worldId">세계 id. 비면 폴더 이름에서 만든다.</param>
    public ImmutableArray<WorldDiagnostic> Create(string preset, string? worldId)
    {
        EnsureWritable();

        var bag = new DiagnosticBag();

        Try(bag, () => WorldScaffold.Create(Folder, preset, string.IsNullOrWhiteSpace(worldId) ? null : worldId.Trim(), bag));

        return bag.HasErrors ? bag.Items : Build();
    }

    /// <summary>v1 마스터데이터를 이 폴더로 복사해 온다. 원본은 읽기만 한다.</summary>
    /// <param name="masterdata">v1 마스터데이터 폴더.</param>
    public ImmutableArray<WorldDiagnostic> Import(string masterdata)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(masterdata);
        EnsureWritable();

        var bag = new DiagnosticBag();

        lock (_gate)
        {
            Try(bag, () => ImportedWorld.Create(
                masterdata.Trim().Trim('"'), planstore: null, Folder, worldId: null, reference: false, bag));
            _state = null;
        }

        workspace.Open(StudioSource.OfWorld(Folder));

        return bag.Items;
    }

    private StudioWorldState Read()
    {
        if (!File.Exists(SpecPath))
        {
            return new StudioWorldState(WorldPhase.Empty, false, null, []);
        }

        bool imported = ImportedWorld.Is(Folder);
        var bag = new DiagnosticBag();

        WorldManifest? manifest = null;
        Try(bag, () => manifest = WorldBuilder.LoadCurrent(Folder, bag));

        if (manifest is not null)
        {
            return new StudioWorldState(WorldPhase.Current, imported, manifest, bag.Items);
        }

        if (imported)
        {
            return new StudioWorldState(WorldPhase.Invalid, true, null, bag.Items);
        }

        // 생성물이 없거나 낡았다. 선언이 틀려서 못 만든 것인지, 만들면 되는 것인지를 가른다.
        StudioSpecCheck check = CheckLocked(File.ReadAllBytes(SpecPath));

        return check.Ok
            ? new StudioWorldState(WorldPhase.Stale, false, null, bag.Items)
            : new StudioWorldState(WorldPhase.Invalid, false, null, check.Diagnostics);
    }

    private StudioSpecCheck CheckLocked(byte[] utf8)
    {
        var bag = new DiagnosticBag();
        StudioSpecCheck? check = null;
        Try(bag, () => check = CheckLocked(utf8, bag));

        return check ?? new StudioSpecCheck(bag.Items, null, null);
    }

    /// <summary>돌리고, 난 예외를 <c>npc world</c> 와 같은 진단으로 옮긴다.</summary>
    private static void Try(DiagnosticBag bag, Action work)
    {
        try
        {
            work();
        }
        catch (Exception e) when (bag.TryAdd(e))
        {
            // 진단으로 옮겼다. 부른 쪽이 목록을 보인다.
        }
    }

    private StudioSpecCheck CheckLocked(byte[] utf8, DiagnosticBag bag)
    {
        if (WorldSpecReader.Parse(utf8, bag) is not { } source)
        {
            return new StudioSpecCheck(bag.Items, null, null);
        }

        if (source.Document.Import is not null)
        {
            // 들여온 세계는 v1 파일이 원천이라 디스크의 폴더를 봐야 안다.
            return File.Exists(SpecPath) && ImportedWorld.Check(Folder, bag) is { } manifest
                ? new StudioSpecCheck(bag.Items, manifest.ContentHash, null)
                : new StudioSpecCheck(bag.Items, null, null);
        }

        return WorldCompiler.Compile(source, Npc.WorldSpec.Locking.WorldLock.Load(Folder), bag) is { } world
            ? new StudioSpecCheck(bag.Items, world.Data.ContentHash, WorldDiff.Of(Folder, world))
            : new StudioSpecCheck(bag.Items, null, null);
    }

    private string StateKey()
    {
        var key = new StringBuilder();

        foreach (string path in new[] { SpecPath, Path.Combine(WorldBuilder.GeneratedOf(Folder), WorldManifest.FileName) })
        {
            var file = new FileInfo(path);
            key.Append(file.Exists ? file.LastWriteTimeUtc.Ticks : 0).Append(':').Append(file.Exists ? file.Length : 0).Append('|');
        }

        return key.ToString();
    }

    private void Replace(byte[] bytes)
    {
        string temporary = SpecPath + ".studio.tmp";
        File.WriteAllBytes(temporary, bytes);
        File.Move(temporary, SpecPath, overwrite: true);
    }

    /// <summary>저장 직전의 선언을 남긴다. 되돌리는 것은 그 파일을 다시 열어 저장하는 것이다.</summary>
    private void Backup(byte[] bytes)
    {
        string folder = workspace.BackupFolderOf(Folder);
        Directory.CreateDirectory(folder);

        string stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss-fff", CultureInfo.InvariantCulture);
        File.WriteAllBytes(Path.Combine(folder, $"{stamp}.{WorldFolder.SpecFile}"), bytes);

        foreach (string old in Directory.GetFiles(folder, "*." + WorldFolder.SpecFile)
            .OrderDescending(StringComparer.Ordinal).Skip(StudioWorkspace.WorldBackups))
        {
            File.Delete(old);
        }
    }

    /// <summary>저장 직전의 선언들 (최신 순).</summary>
    public ImmutableArray<string> Backups()
    {
        string folder = workspace.BackupFolderOf(Folder);

        return Directory.Exists(folder)
            ? [.. Directory.GetFiles(folder, "*." + WorldFolder.SpecFile).OrderDescending(StringComparer.Ordinal)]
            : [];
    }

    private void EnsureWritable()
    {
        if (options.ReadOnly)
        {
            throw new InvalidOperationException("읽기 전용 모드에서는 저장할 수 없다.");
        }
    }
}
