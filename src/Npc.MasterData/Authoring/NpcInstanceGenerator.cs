using System.Buffers;
using System.Collections.Immutable;
using System.Text.Json;

namespace Npc.MasterData.Authoring;

/// <summary>
/// 직업마다 살 수 있는 집과 일할 수 있는 곳을 좁힌다. v1 파일에는 이 정보를 담을 자리가 없어서
/// (<c>home_poi_type</c> 은 전부 <c>home</c> 이다) 세계 선언을 컴파일할 때만 준다.
/// </summary>
/// <param name="Homes">아키타입 id → 허용하는 집의 POI id. 없는 아키타입은 아무 집에나 산다.</param>
/// <param name="Workplaces">아키타입 id → 허용하는 일터의 POI id. 없으면 <c>workplace_poi_type</c> 만 본다.</param>
public sealed record NpcPlacementRules(
    ImmutableDictionary<string, ImmutableHashSet<string>> Homes,
    ImmutableDictionary<string, ImmutableHashSet<string>> Workplaces);

/// <summary>만든 명단.</summary>
/// <param name="Bytes"><c>npc_instances.json</c> 의 내용.</param>
/// <param name="Population">NPC 수.</param>
/// <param name="Zones">존 id · 사는 수 · 정원. 존 code 오름차순.</param>
public sealed record GeneratedRoster(byte[] Bytes, int Population, ImmutableArray<(string Id, int Population, int Capacity)> Zones)
{
    /// <summary>
    /// 정원을 넘긴 존이 있으면 던진다. <b>쓰기 전에 부른다.</b> 세계 선언의 컴파일러는 이것 대신
    /// <see cref="Zones"/> 를 읽어 어느 구역인지를 진단으로 낸다.
    /// </summary>
    public void ThrowIfOverCapacity()
    {
        foreach ((string id, int population, int capacity) in Zones)
        {
            if (population > capacity)
            {
                throw new InvalidDataException($"zones.json: '{id}' 인구 {population} 가 정원 {capacity} 를 넘는다.");
            }
        }
    }
}

/// <summary>
/// <c>npc_instances.json</c> 생성기. <c>tools/gen_npcs.cs</c> 와 <c>npc world build</c> 가 같은 코드를 부른다.
///
/// 순서
///   1) population_weight × 인구를 최대잔여법으로 나눠 합이 정확히 인구가 되게 한다
///   2) 일터가 있는 아키타입을 먼저 배정한다 — 시골 전문직이 자기 일터 근처 집을 먼저 가져가야 한다
///   3) 집은 일터 존에서 존 그래프 홉이 가까운 순으로 찾는다. 일터가 없으면 잔여 정원이 가장 많은 집
///   4) trait_offsets 는 seed 고정 해시로 ±15
///   5) 초기 인벤토리는 아키타입 기본값
///   6) 존 인구는 결과에 싣는다. 넘쳤는지는 부르는 쪽이 본다
///
/// 결정론: Random 을 쓰지 않는다. 개체 편차는 SplitMix64(seed, id, trait) 이고 동률은 전부 code 오름차순으로 깬다.
/// 같은 입력과 seed 면 바이트까지 같은 결과가 나온다.
/// </summary>
public static class NpcInstanceGenerator
{
    /// <summary>저장소의 <c>masterdata/npc_instances.json</c> 이 쓰는 인구. P1 게이트가 이 값을 인용한다.</summary>
    public const int DefaultPopulation = 5_000;

    /// <summary>저장소의 명단이 쓰는 seed.</summary>
    public const int DefaultSeed = 20260725;

    /// <summary>trait_offsets 의 범위 ±15.</summary>
    private const int TraitSpread = 15;

    /// <summary>명단을 만든다. 정원이 모자라면 <see cref="InvalidDataException"/> 을 던진다.</summary>
    /// <param name="masterDataDirectory"><c>zones.json</c>·<c>pois.json</c>·<c>archetypes.json</c> 이 있는 폴더.</param>
    /// <param name="population">NPC 수.</param>
    /// <param name="seed">개체 편차의 씨앗.</param>
    /// <param name="rules">집·일터를 좁히는 규칙. 없으면 v1 규칙 그대로다.</param>
    public static GeneratedRoster Generate(string masterDataDirectory, int population, int seed, NpcPlacementRules? rules = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(masterDataDirectory);

        using JsonDocument zones = Read(masterDataDirectory, "zones.json");
        using JsonDocument pois = Read(masterDataDirectory, "pois.json");
        using JsonDocument archetypes = Read(masterDataDirectory, "archetypes.json");

        return new Run(zones.RootElement, pois.RootElement, archetypes.RootElement, population, seed, rules).Execute();
    }

    private static JsonDocument Read(string directory, string name) =>
        JsonDocument.Parse(File.ReadAllText(Path.Combine(directory, name)));

    private sealed class Run
    {
        private readonly Zone[] _zones;
        private readonly Dictionary<string, int> _zoneIndex = new(StringComparer.Ordinal);
        private readonly int[][] _hops;
        private readonly Poi[] _pois;
        private readonly int[] _remaining;
        private readonly List<int>[] _homesByZone;
        private readonly List<int> _homes = [];
        private readonly Archetype[] _archetypes;
        private readonly int _population;
        private readonly int _seed;
        private readonly NpcPlacementRules? _rules;

        public Run(
            JsonElement zones, JsonElement pois, JsonElement archetypes, int population, int seed, NpcPlacementRules? rules)
        {
            _population = population;
            _seed = seed;
            _rules = rules;

            _zones = [.. zones.GetProperty("zones").EnumerateArray()
                .Select(z => new Zone(
                    z.GetProperty("id").GetString()!,
                    z.GetProperty("code").GetInt32(),
                    [.. z.GetProperty("adjacent").EnumerateArray().Select(a => a.GetString()!)],
                    z.GetProperty("capacity").GetInt32()))
                .OrderBy(z => z.Code)];

            for (int i = 0; i < _zones.Length; i++)
            {
                _zoneIndex[_zones[i].Id] = i;
            }

            // 존별 홉 거리. 집을 일터에서 가까운 순으로 찾을 때 쓴다.
            _hops = [.. Enumerable.Range(0, _zones.Length).Select(Bfs)];

            _pois = [.. pois.GetProperty("pois").EnumerateArray()
                .Select(p => new Poi(
                    p.GetProperty("id").GetString()!,
                    p.GetProperty("code").GetInt32(),
                    _zoneIndex[p.GetProperty("zone").GetString()!],
                    p.GetProperty("type").GetString()!,
                    p.GetProperty("subtype").GetString()!,
                    p.GetProperty("pos").GetProperty("x").GetDouble(),
                    p.GetProperty("pos").GetProperty("y").GetDouble(),
                    p.GetProperty("pos").GetProperty("z").GetDouble(),
                    p.GetProperty("capacity").GetInt32(),
                    [.. p.GetProperty("allowed_archetypes").EnumerateArray().Select(a => a.GetString()!)]))
                .OrderBy(p => p.Code)];

            _remaining = [.. _pois.Select(p => p.Capacity)];

            // 집은 존별로 묶어 둔다 — 일터 존에서 가까운 순으로 훑는다.
            _homesByZone = [.. Enumerable.Range(0, _zones.Length).Select(_ => new List<int>())];

            for (int i = 0; i < _pois.Length; i++)
            {
                if (_pois[i].Type == "home")
                {
                    _homesByZone[_pois[i].Zone].Add(i);
                    _homes.Add(i);
                }
            }

            _archetypes = [.. archetypes.GetProperty("archetypes").EnumerateArray()
                .Select(a => new Archetype(
                    a.GetProperty("id").GetString()!,
                    a.GetProperty("code").GetInt32(),
                    a.GetProperty("workplace_poi_type").ValueKind == JsonValueKind.Null
                        ? null
                        : a.GetProperty("workplace_poi_type").GetString(),
                    [.. a.GetProperty("traits").EnumerateObject().Select(t => t.Name)],
                    a.GetProperty("population_weight").GetDouble(),
                    a.GetProperty("initial_inventory")))
                .OrderBy(a => a.Code)];
        }

        public GeneratedRoster Execute()
        {
            int[] quota = Apportion(_archetypes, _population);
            var npcs = new Assignment[_population];
            int next = 0;

            for (int a = 0; a < _archetypes.Length; a++)
            {
                for (int i = 0; i < quota[a]; i++)
                {
                    npcs[next] = new Assignment(next + 1, _archetypes[a], -1, -1);
                    next++;
                }
            }

            if (next != _population)
            {
                throw new InvalidDataException($"인구 배분이 {next} 다. {_population} 이어야 한다.");
            }

            int[] order = PlacementOrder(npcs);

            // 1차 — 일터가 있는 NPC. 일터를 먼저 잡고 그 존에서 가까운 집을 찾는다.
            foreach (int i in order)
            {
                if (npcs[i].Archetype.Workplace is null)
                {
                    continue;
                }

                int workplace = TakeWorkplace(npcs[i].Archetype);
                npcs[i] = npcs[i] with { Workplace = workplace, Home = TakeHome(npcs[i].Archetype, _pois[workplace].Zone) };
            }

            // 2차 — 일터가 없는 NPC. 잔여 정원이 가장 많은 집으로 흩는다.
            foreach (int i in order)
            {
                if (npcs[i].Archetype.Workplace is null)
                {
                    npcs[i] = npcs[i] with { Home = TakeHome(npcs[i].Archetype, -1) };
                }
            }

            var zonePopulation = new int[_zones.Length];

            foreach (Assignment npc in npcs)
            {
                zonePopulation[_pois[npc.Home].Zone]++;
            }

            return new GeneratedRoster(
                Write(npcs), npcs.Length, [.. _zones.Select((z, i) => (z.Id, zonePopulation[i], z.Capacity))]);
        }

        /// <summary>
        /// 배정하는 순서. 규칙이 없으면 번호 순이다. 있으면 <b>고를 수 있는 집이 적은 직업부터</b> 한다 —
        /// 아무 데나 살 수 있는 직업이 먼저 가져가면, 한 곳밖에 없는 직업이 정원이 있는데도 집을 못 구한다.
        /// </summary>
        private int[] PlacementOrder(Assignment[] npcs)
        {
            int[] order = [.. Enumerable.Range(0, npcs.Length)];

            return _rules is null
                ? order
                : [.. order.OrderBy(i => _rules.Homes.TryGetValue(npcs[i].Archetype.Id, out ImmutableHashSet<string>? homes)
                    ? homes.Count
                    : int.MaxValue)];
        }

        private byte[] Write(Assignment[] npcs)
        {
            var buffer = new ArrayBufferWriter<byte>(1 << 20);

            using (var writer = new Utf8JsonWriter(buffer, new JsonWriterOptions
            {
                Indented = true,
                NewLine = "\n",   // 윈도우/리눅스에서 바이트가 같아야 한다
            }))
            {
                writer.WriteStartObject();

                // 에디터가 스키마를 찾게 한다 (F-08). 생성물이라 사람이 편집할 일은 없지만,
                // "모든 마스터데이터 파일이 자기 스키마를 가리킨다" 는 예외 없는 규칙이라야
                // 빠뜨린 파일을 테스트가 잡을 수 있다.
                writer.WriteString("$schema", "../docs/schema/npc_instances.schema.json");
                writer.WriteNumber("version", 1);
                writer.WriteNumber("seed", _seed);

                writer.WriteStartArray("_comment");
                writer.WriteStringValue("docs/01 §9 · docs/11 §8. tools/gen_npcs.cs 가 만든다. 손으로 편집하지 않는다.");
                writer.WriteStringValue("trait_offsets 는 플랜 선택에 영향을 주지 않는다 — 같은 버킷의 NPC 는 같은 플랜을 쓴다.");
                writer.WriteStringValue("소요시간·대기시간·경로 랜덤화에만 쓰는 값싼 다양성의 원천이다.");
                writer.WriteEndArray();

                writer.WriteStartArray("npcs");

                foreach (Assignment npc in npcs)
                {
                    Write(writer, npc);
                }

                writer.WriteEndArray();
                writer.WriteEndObject();
            }

            return [.. buffer.WrittenSpan, (byte)'\n'];
        }

        private void Write(Utf8JsonWriter writer, in Assignment npc)
        {
            Poi home = _pois[npc.Home];

            writer.WriteStartObject();
            writer.WriteNumber("id", npc.Id);
            writer.WriteString("archetype", npc.Archetype.Id);
            writer.WriteString("zone", _zones[home.Zone].Id);
            writer.WriteString("home_poi", home.Id);

            if (npc.Workplace >= 0)
            {
                writer.WriteString("workplace_poi", _pois[npc.Workplace].Id);
            }
            else
            {
                writer.WriteNull("workplace_poi");
            }

            // 스폰은 집 앞이다. 같은 집의 NPC 가 한 점에 겹치지 않게 결정론적으로 흩는다.
            writer.WriteStartObject("spawn_pos");
            writer.WriteNumber("x", Math.Round(home.X + Offset(npc.Id, 11, 4), 1));
            writer.WriteNumber("y", Math.Round(home.Y, 1));
            writer.WriteNumber("z", Math.Round(home.Z + Offset(npc.Id, 12, 4), 1));
            writer.WriteEndObject();

            writer.WriteStartObject("trait_offsets");

            for (int t = 0; t < npc.Archetype.Traits.Length; t++)
            {
                writer.WriteNumber(npc.Archetype.Traits[t], Offset(npc.Id, t, TraitSpread));
            }

            writer.WriteEndObject();

            writer.WritePropertyName("initial_inventory");
            npc.Archetype.Inventory.WriteTo(writer);

            writer.WriteEndObject();
        }

        // 최대잔여법. weight × 인구의 정수부를 나눠주고 남은 자리는 소수부가 큰 순으로 준다.
        // 그냥 반올림하면 합이 어긋난다. 결과의 첨자는 archetypes 의 첨자다.
        private static int[] Apportion(Archetype[] archetypes, int total)
        {
            var quota = new int[archetypes.Length];
            var remainder = new (double Fraction, int Index)[archetypes.Length];
            int assigned = 0;

            for (int i = 0; i < archetypes.Length; i++)
            {
                double exact = archetypes[i].Weight * total;
                quota[i] = (int)Math.Floor(exact);
                remainder[i] = (exact - Math.Floor(exact), i);
                assigned += quota[i];
            }

            // 동률이면 code 오름차순 — 결정론.
            Array.Sort(remainder, (a, b) => b.Fraction != a.Fraction
                ? b.Fraction.CompareTo(a.Fraction)
                : a.Index.CompareTo(b.Index));

            for (int i = 0; assigned < total; i++, assigned++)
            {
                quota[remainder[i % remainder.Length].Index]++;
            }

            return quota;
        }

        private int TakeWorkplace(Archetype archetype)
        {
            ImmutableHashSet<string>? allowed = _rules?.Workplaces.GetValueOrDefault(archetype.Id);
            int best = -1;

            for (int i = 0; i < _pois.Length; i++)
            {
                if (!string.Equals(_pois[i].Subtype, archetype.Workplace, StringComparison.Ordinal)
                    || _remaining[i] <= 0
                    || !_pois[i].Allows(archetype.Id)
                    || allowed?.Contains(_pois[i].Id) == false)
                {
                    continue;
                }

                // 잔여가 가장 많은 곳 → 존 사이가 고르게 찬다. 동률은 code 작은 쪽.
                if (best < 0 || _remaining[i] > _remaining[best])
                {
                    best = i;
                }
            }

            if (best < 0)
            {
                throw new InvalidDataException(
                    $"pois.json: '{archetype.Workplace}' 정원이 모자라 {archetype.Id} 를 배정할 수 없다.");
            }

            _remaining[best]--;
            return best;
        }

        // fromZone 이 -1 이면 전 존에서 잔여가 가장 많은 집. 아니면 홉이 가까운 존부터 훑는다.
        private int TakeHome(Archetype archetype, int fromZone)
        {
            ImmutableHashSet<string>? allowed = _rules?.Homes.GetValueOrDefault(archetype.Id);

            if (fromZone < 0)
            {
                int any = TryTake(_homes, allowed);

                return any >= 0 ? any : throw new InvalidDataException("주거 정원이 모자란다.");
            }

            int[] distance = _hops[fromZone];

            foreach (int zone in Enumerable.Range(0, _zones.Length)
                .Where(z => distance[z] >= 0)
                .OrderBy(z => distance[z])
                .ThenBy(z => _zones[z].Code))
            {
                int home = TryTake(_homesByZone[zone], allowed);

                if (home >= 0)
                {
                    return home;
                }
            }

            throw new InvalidDataException($"주거 정원이 모자란다 ('{_zones[fromZone].Id}' 에서 출발).");
        }

        private int TryTake(List<int> candidates, ImmutableHashSet<string>? allowed)
        {
            int best = -1;

            foreach (int i in candidates)
            {
                if (_remaining[i] > 0
                    && allowed?.Contains(_pois[i].Id) != false
                    && (best < 0 || _remaining[i] > _remaining[best]))
                {
                    best = i;
                }
            }

            if (best >= 0)
            {
                _remaining[best]--;
            }

            return best;
        }

        private int[] Bfs(int start)
        {
            var distance = new int[_zones.Length];
            Array.Fill(distance, -1);
            distance[start] = 0;

            var queue = new Queue<int>();
            queue.Enqueue(start);

            while (queue.Count > 0)
            {
                int current = queue.Dequeue();

                foreach (string neighbour in _zones[current].Adjacent)
                {
                    int index = _zoneIndex[neighbour];

                    if (distance[index] < 0)
                    {
                        distance[index] = distance[current] + 1;
                        queue.Enqueue(index);
                    }
                }
            }

            return distance;
        }

        // SplitMix64. Random 을 쓰면 리플레이가 깨진다 (AGENTS.md §2.3).
        private int Offset(int id, int salt, int spread)
        {
            ulong z = unchecked(((ulong)(uint)_seed * 0x9E3779B97F4A7C15UL)
                + ((ulong)(uint)id * 0xBF58476D1CE4E5B9UL)
                + ((ulong)(uint)salt * 0x94D049BB133111EBUL));

            z = unchecked((z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL);
            z = unchecked((z ^ (z >> 27)) * 0x94D049BB133111EBUL);
            z ^= z >> 31;

            return (int)(z % (ulong)((2 * spread) + 1)) - spread;
        }
    }

    private sealed record Zone(string Id, int Code, string[] Adjacent, int Capacity);

    private sealed record Poi(
        string Id,
        int Code,
        int Zone,
        string Type,
        string Subtype,
        double X,
        double Y,
        double Z,
        int Capacity,
        string[] AllowedArchetypes)
    {
        // 빈 목록은 제한 없음이다.
        public bool Allows(string archetype) =>
            AllowedArchetypes.Length == 0 || Array.IndexOf(AllowedArchetypes, archetype) >= 0;
    }

    private sealed record Archetype(
        string Id, int Code, string? Workplace, string[] Traits, double Weight, JsonElement Inventory);

    private readonly record struct Assignment(int Id, Archetype Archetype, int Home, int Workplace);
}
