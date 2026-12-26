using System.Collections.Immutable;
using System.Text;
using Npc.Core;
using Npc.Core.Validation;
using Npc.MasterData;
using Npc.MasterData.Authoring;
using Npc.MasterData.Validation;
using Npc.WorldSpec.Diagnostics;
using Npc.WorldSpec.Locking;
using Npc.WorldSpec.Spec;

namespace Npc.WorldSpec.Compile;

/// <summary>컴파일한 세계.</summary>
/// <param name="Source">원천.</param>
/// <param name="Lock">번호. 디스크의 잠금과 다를 수 있다 — <see cref="WorldBuilder"/> 만 쓴다.</param>
/// <param name="Data">생성물을 v1 로더로 읽은 것.</param>
/// <param name="Instances">NPC 명단.</param>
/// <param name="Files">마스터데이터 폴더의 파일. 이름의 구분자는 <c>/</c> 다.</param>
public sealed record CompiledWorld(
    WorldSource Source, WorldLock Lock, MasterDataSet Data, NpcInstanceTable Instances,
    ImmutableSortedDictionary<string, byte[]> Files)
{
    /// <summary>독립 세계의 규칙 <c>world.sim.json</c>. 마스터데이터 폴더와 나란히 놓인다. 경제를 켜지 않았으면 null 이다.</summary>
    public byte[]? Simulation { get; init; }
}

/// <summary>
/// 세계 선언 → v1 마스터데이터. 검사를 새로 만들지 않는다 — 만든 것을 v1 의 로더와 검증기에 그대로 통과시키고,
/// 여기서는 그 결과를 선언의 어느 자리인지로 옮긴다.
///
/// 원천·잠금·컴파일러가 같으면 파일이 바이트까지 같다. 시각도 난수도 기계 설정(줄 끝)도 섞이지 않는다.
/// </summary>
public static class WorldCompiler
{
    /// <summary>생성물의 모양이 바뀌면 올린다. manifest 에 적힌다.</summary>
    public const int Version = 2;

    /// <summary>직업 하나의 버킷 수.</summary>
    public const int BucketsPerProfession = BucketKey.PerArchetype;

    /// <summary>폴더를 읽고 컴파일한다. 세계 폴더에는 아무것도 쓰지 않는다. 실패하면 null 이다.</summary>
    /// <param name="worldDirectory">세계 폴더.</param>
    /// <param name="bag">진단.</param>
    public static CompiledWorld? Compile(string worldDirectory, DiagnosticBag bag) =>
        WorldSpecReader.Load(worldDirectory, bag) is { } source
            ? Compile(source, WorldLock.Load(worldDirectory), bag)
            : null;

    /// <summary>읽어 둔 원천을 컴파일한다.</summary>
    /// <param name="source">원천.</param>
    /// <param name="existing">지금 잠금. 처음이면 null.</param>
    /// <param name="bag">진단.</param>
    public static CompiledWorld? Compile(WorldSource source, WorldLock? existing, DiagnosticBag bag)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(bag);

        if (source.Document.Import is not null)
        {
            bag.Error("W607", "/import", "v1 에서 들여온 세계다. 선언에서 만들 것이 없다.", line: source.LineOf("/import"));
            return null;
        }

        if (existing is not null && existing.Preset != PresetBase.Ref)
        {
            bag.Error("W110", string.Empty,
                $"{WorldFolder.LockFile} 은 preset {existing.Preset.Id} 판 {existing.Preset.Version} 의 번호다. 이 npc 의 preset 은 {PresetBase.Ref.Id} 판 {PresetBase.Ref.Version} 이다.",
                "잠금을 만든 판의 npc 를 쓴다. 번호가 달라지면 고정 플랜과 저장된 상태가 어긋난다.");
            return null;
        }

        // 잠금은 문서만 보고 번호를 매긴다. 몇 번째 줄인지는 원천이 안다.
        var numbering = new DiagnosticBag();
        WorldLock @lock = (existing ?? WorldLock.Empty(source.Document.World.Id, PresetBase.Ref))
            .Assign(source.Document, PresetBase.Space, numbering);

        bag.AddRange(numbering.Items.Select(d => d.Pointer.Length == 0 ? d : d with { Line = source.LineOf(d.Pointer) }));

        if (WorldResolver.Resolve(source, @lock, bag) is not { } world || bag.HasErrors)
        {
            return null;
        }

        DirectoryInfo staging = Directory.CreateTempSubdirectory("npc-world-");

        try
        {
            return Generate(world, staging.FullName, bag) is { } data
                ? new CompiledWorld(
                    source, @lock, data, NpcInstanceTable.Load(Path.Combine(staging.FullName, "npc_instances.json"), data),
                    ReadBack(staging.FullName))
                {
                    Simulation = world.Simulation is { } rules
                        ? Encoding.UTF8.GetBytes(rules.ToJsonString(WorldEnvelope.Json) + "\n")
                        : null,
                }
                : null;
        }
        finally
        {
            staging.Delete(recursive: true);
        }
    }

    private static MasterDataSet? Generate(ResolvedWorld world, string directory, DiagnosticBag bag)
    {
        foreach ((string name, string text) in MasterDataWriter.Render(world))
        {
            Write(directory, name, Encoding.UTF8.GetBytes(text));
        }

        try
        {
            if (!Derive(world, directory, bag))
            {
                return null;
            }

            // 폴백 없이 먼저 읽는다. 폴백까지 한 번에 읽으면 처음 걸린 하나에서 던져 나머지를 볼 수 없다.
            string fallbacks = MasterDataWriter.Fallbacks(world);

            MasterDataSet vocabulary = MasterDataLoader.Load(directory);

            if (!CheckFallbacks(world, fallbacks, vocabulary, bag))
            {
                return null;
            }

            Write(directory, "fallback_plans.json", Encoding.UTF8.GetBytes(fallbacks));

            foreach ((string name, string text) in FewShotWriter.Render(world, fallbacks, vocabulary))
            {
                Write(directory, name, Encoding.UTF8.GetBytes(text));
            }

            foreach (MasterDataViolation violation in MasterDataValidator.Validate(directory).Violations)
            {
                bag.Error("W901", string.Empty, $"생성물이 v1 검증에 걸렸다: {violation.Detail}", null, 0, violation.Code);
            }

            return bag.HasErrors ? null : MasterDataLoader.Load(directory);
        }
        catch (PoiDistanceRangeException e)
        {
            (string from, _) = PlaceOf(world, e.From);
            (string to, string pointer) = PlaceOf(world, e.To);

            bag.Error("W309", pointer,
                $"{from} 에서 {to} 까지 {Math.Ceiling(e.Distance):F0}m 다. 거리표에 담을 수 있는 것은 {PoiDistanceGenerator.Limit:F0}m 까지다.",
                line: world.Source.LineOf(pointer));
            return null;
        }
        catch (Exception e) when (e is InvalidDataException or MasterDataValidationException or KeyNotFoundException
            or InvalidOperationException or IndexOutOfRangeException or System.Text.Json.JsonException)
        {
            bag.Error("W902", string.Empty, $"생성물을 v1 로더가 받지 않았다: {e.Message}");
            return null;
        }
    }

    /// <summary>장소를 부르는 말과 선언에서의 자리.</summary>
    private static (string Name, string Pointer) PlaceOf(ResolvedWorld world, string id)
    {
        (int r, int p) = world.Document.Regions
            .SelectMany((region, r) => region.Places.Select((place, p) => (place.Id, At: (r, p))))
            .First(x => x.Id == id).At;

        return ($"구역 '{world.Document.Regions[r].Id}' 의 '{id}'", $"/regions/{r}/places/{p}");
    }

    /// <summary>파생물 둘과 그 잠금.</summary>
    private static bool Derive(ResolvedWorld world, string directory, DiagnosticBag bag)
    {
        Write(directory, "poi_distances.bin", PoiDistanceGenerator.Generate(directory).Bytes);

        GeneratedRoster roster = NpcInstanceGenerator.Generate(
            directory, world.Document.Population, world.Document.World.Seed, RulesOf(world));

        Write(directory, "npc_instances.json", roster.Bytes);

        foreach ((string zone, int population, int capacity) in roster.Zones)
        {
            if (population > capacity)
            {
                int index = world.Document.Regions.IndexOf(world.Document.Regions.First(r => r.Id == zone));
                string pointer = $"/regions/{index}/capacity";

                bag.Error("W404", pointer, $"구역 '{zone}' 에 {population}명이 사는데 정원은 {capacity} 다.",
                    line: world.Source.LineOf(pointer));
            }
        }

        DerivedArtifacts.Record(directory, "poi_distances.bin");
        DerivedArtifacts.Record(directory, "npc_instances.json");

        // v1 의 잠금은 그 기계의 줄 끝으로 쓴다. 생성물은 어디서 만들어도 같아야 한다.
        string path = Path.Combine(directory, DerivedArtifacts.FileName);
        File.WriteAllText(path, File.ReadAllText(path).ReplaceLineEndings("\n"));

        return !bag.HasErrors;
    }

    private static NpcPlacementRules RulesOf(ResolvedWorld world) => new(
        world.Professions.ToImmutableDictionary(p => p.Spec.Id, p => p.Homes.Select(h => h.Id).ToImmutableHashSet()),
        world.Professions.Where(p => !p.Workplaces.IsEmpty)
            .ToImmutableDictionary(p => p.Spec.Id, p => p.Workplaces.Select(w => w.Id).ToImmutableHashSet()));

    /// <summary>하루가 이어지는가. v1 검증기 1~3단의 말을 선언의 단계로 옮긴다.</summary>
    private static bool CheckFallbacks(ResolvedWorld world, string json, MasterDataSet data, DiagnosticBag bag)
    {
        foreach ((string plan, ValidationResult result) in PlanTable.Validate(json, data))
        {
            if (result.IsValid)
            {
                continue;
            }

            int index = world.Document.Professions.ToList().FindIndex(p => $"fb_{p.Id}" == plan);
            string pointer = result.StepIndex >= 0
                ? $"/professions/{index}/fallback/{result.StepIndex}"
                : $"/professions/{index}/fallback";

            // 1·2단은 인자가, 3단은 순서가 어긋난 것이다.
            bool order = result.FailedAt == ValidationStage.Coherence;

            bag.Error(
                order ? "W405" : "W207", pointer,
                order
                    ? $"직업 '{plan["fb_".Length..]}' 의 하루가 여기서 막힌다. {result.Detail}"
                    : $"직업 '{plan["fb_".Length..]}' 의 하루에 받지 않는 인자가 있다. {result.Detail}",
                line: world.Source.LineOf(pointer), related: result.Code ?? string.Empty);
        }

        return !bag.HasErrors;
    }

    private static void Write(string directory, string name, byte[] bytes)
    {
        string path = Path.Combine(directory, name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, bytes);
    }

    private static ImmutableSortedDictionary<string, byte[]> ReadBack(string directory) =>
        Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories).ToImmutableSortedDictionary(
            path => Path.GetRelativePath(directory, path).Replace('\\', '/'), File.ReadAllBytes, StringComparer.Ordinal);
}
