using System.Collections.Immutable;
using Npc.MasterData;
using Npc.MasterData.Authoring;

namespace Npc.WorldSpec.Compile;

/// <summary>한 갈래에서 생기고 없어진 이름.</summary>
/// <param name="Kind">선언의 갈래 이름 (<c>professions</c> · <c>places</c> …).</param>
/// <param name="Added">새로 생긴 것.</param>
/// <param name="Removed">없어진 것.</param>
public sealed record NameChange(string Kind, ImmutableArray<string> Added, ImmutableArray<string> Removed);

/// <summary>번호가 바뀐 NPC 하나.</summary>
/// <param name="Name">사람용 이름 (<c>blacksmith_02</c>).</param>
/// <param name="From">옛 번호.</param>
/// <param name="To">새 번호.</param>
public sealed record NpcRenumbering(string Name, int From, int To);

/// <summary>선언을 지금 빌드하면 앞선 생성물에서 무엇이 달라지는가.</summary>
public sealed record WorldDiff
{
    /// <summary>앞선 생성물의 콘텐츠 해시. 견줄 것이 없으면 null.</summary>
    public required string? FromContentHash { get; init; }

    /// <summary>지금 빌드하면 나올 콘텐츠 해시.</summary>
    public required string ToContentHash { get; init; }

    /// <summary>내용이 달라지는 생성물.</summary>
    public required ImmutableArray<string> ChangedFiles { get; init; }

    /// <summary>이름의 변화. 변한 갈래만 있다.</summary>
    public required ImmutableArray<NameChange> Names { get; init; }

    /// <summary>번호가 바뀌는 NPC. 게임이 NPC 번호를 저장해 두었으면 옮겨야 한다.</summary>
    public required ImmutableArray<NpcRenumbering> Renumbered { get; init; }

    /// <summary>지금 NPC 수.</summary>
    public required int FromNpcs { get; init; }

    /// <summary>빌드하면 NPC 수.</summary>
    public required int ToNpcs { get; init; }

    /// <summary>구워 둔 플랜이 어디까지 무효인가.</summary>
    public required InvalidationScope Plans { get; init; }

    /// <summary>프롬프트 프리픽스가 바뀌는가.</summary>
    public required bool PrefixChanged { get; init; }

    /// <summary>구조 해시가 바뀌는가. 바뀌면 게임서버도 새 번들로 다시 띄운다.</summary>
    public required bool StructuralChanged { get; init; }

    /// <summary>전부 구우면 몇 건인가.</summary>
    public required int PlanBuckets { get; init; }

    /// <summary>견준다. 폴더를 바꾸지 않는다.</summary>
    /// <param name="worldDirectory">세계 폴더.</param>
    /// <param name="after">지금 선언을 컴파일한 것.</param>
    public static WorldDiff Of(string worldDirectory, CompiledWorld after)
    {
        ArgumentException.ThrowIfNullOrEmpty(worldDirectory);
        ArgumentNullException.ThrowIfNull(after);

        string masterdata = Path.Combine(WorldBuilder.GeneratedOf(worldDirectory), WorldBuilder.MasterdataFolder);
        bool built = File.Exists(Path.Combine(WorldBuilder.GeneratedOf(worldDirectory), WorldManifest.FileName));
        ImmutableArray<string> changed = WorldBuilder.ChangedFiles(masterdata, after.Files);
        ImmutableArray<string> shown = WorldBuilder.SimulationChanged(WorldBuilder.GeneratedOf(worldDirectory), after.Simulation)
            ? changed.Add(WorldFolder.SimulationFile)
            : changed;
        Dictionary<string, int> newIds = Ids(after.Instances, after.Data);
        int buckets = after.Source.Document.Professions.Length * WorldCompiler.BucketsPerProfession;

        if (!built)
        {
            return new WorldDiff
            {
                FromContentHash = null,
                ToContentHash = after.Data.ContentHash,
                ChangedFiles = shown,
                Names = [],
                Renumbered = [],
                FromNpcs = 0,
                ToNpcs = newIds.Count,
                Plans = InvalidationScope.None,
                PrefixChanged = false,
                StructuralChanged = false,
                PlanBuckets = buckets,
            };
        }

        MasterDataSet before = MasterDataLoader.Load(masterdata);
        Dictionary<string, int> oldIds = Ids(NpcInstanceTable.Load(Path.Combine(masterdata, "npc_instances.json"), before), before);
        Impact impact = ImpactAnalyzer.Of(masterdata, changed);

        return new WorldDiff
        {
            FromContentHash = before.ContentHash,
            ToContentHash = after.Data.ContentHash,
            ChangedFiles = shown,
            Names =
            [
                .. NamesOf(before, oldIds).Zip(NamesOf(after.Data, newIds), (o, n) => new NameChange(
                        o.Kind,
                        [.. n.Names.Except(o.Names, StringComparer.Ordinal).Order(StringComparer.Ordinal)],
                        [.. o.Names.Except(n.Names, StringComparer.Ordinal).Order(StringComparer.Ordinal)]))
                    .Where(c => !c.Added.IsEmpty || !c.Removed.IsEmpty),
            ],
            Renumbered =
            [
                .. newIds.Where(n => oldIds.TryGetValue(n.Key, out int id) && id != n.Value)
                    .OrderBy(n => n.Value).Select(n => new NpcRenumbering(n.Key, oldIds[n.Key], n.Value)),
            ],
            FromNpcs = oldIds.Count,
            ToNpcs = newIds.Count,
            Plans = impact.Scope,
            PrefixChanged = impact.PrefixChanged,
            StructuralChanged = before.StructuralHash != after.Data.StructuralHash,
            PlanBuckets = buckets,
        };
    }

    private static Dictionary<string, int> Ids(NpcInstanceTable instances, MasterDataSet data)
    {
        var names = new NpcNames(instances, data);
        return instances.Instances.ToDictionary(npc => names.Of(npc.Id), npc => npc.Id, StringComparer.Ordinal);
    }

    /// <summary>지운 직업은 인구 0 으로 생성물에 남는다. 그래서 직업은 사는 NPC 가 있는지로 센다.</summary>
    private static IEnumerable<(string Kind, IEnumerable<string> Names)> NamesOf(MasterDataSet data, Dictionary<string, int> npcs) =>
    [
        ("regions", data.Zones.Zones.Select(z => z.Id)),
        ("places", data.Pois.Pois.Select(p => p.Id)),
        ("items", data.Items.Items.Select(i => i.Id)),
        ("states", data.Flags.Names),
        ("actions", data.Actions.Actions.Select(a => a.Id)),
        ("professions", npcs.Keys.Select(name => name[..name.LastIndexOf('_')]).Distinct(StringComparer.Ordinal)),
    ];
}
