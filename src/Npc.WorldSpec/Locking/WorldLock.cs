using System.Collections.Immutable;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Npc.WorldSpec.Diagnostics;
using Npc.WorldSpec.Spec;

namespace Npc.WorldSpec.Locking;

/// <summary>번호를 붙잡는 이름의 갈래.</summary>
public enum LockSection
{
    /// <summary>구역 → 존 code. 1 부터.</summary>
    Regions,

    /// <summary>장소 → POI code. 1 부터.</summary>
    Places,

    /// <summary>아이템 code. 1 부터 (0 은 "없음" 이다).</summary>
    Items,

    /// <summary>직업 → 아키타입 code. 0 부터 — 버킷 키의 첨자다.</summary>
    Professions,

    /// <summary>세계 정의 상태 → bit. 예약 구간에서 고른다.</summary>
    States,

    /// <summary>세계 정의 행동 code. 내장 행동 뒤부터.</summary>
    Actions,
}

/// <summary>번호를 고를 때 비워 둬야 하는 자리. preset 이 정한다.</summary>
/// <param name="StateBits">상태에 줄 수 있는 bit. 이 순서대로 쓴다.</param>
/// <param name="FirstActionCode">첫 세계 정의 행동의 code.</param>
public readonly record struct LockSpace(ImmutableArray<int> StateBits, int FirstActionCode);

/// <summary>
/// <c>world.lock.json</c> — 이름과 번호의 대응. 커밋한다.
///
/// <b>한 번 준 번호는 회수하지 않는다.</b> 플랜·저장된 상태·게임이 번호로 적혀 있어서, 지운 이름의
/// 번호를 새 이름이 받으면 옛 기록이 엉뚱한 것을 가리킨다. 지운 이름은 <c>tombstones</c> 에 남고,
/// 같은 이름이 돌아오면 그 번호를 돌려준다.
/// </summary>
public sealed class WorldLock
{
    /// <summary>지금 쓰는 형식의 판.</summary>
    public const int LockVersion = 1;

    /// <summary>
    /// 행동과 직업 번호의 끝. 허용 목록이 64비트 마스크라 그 밖의 번호는 담기지 않는다
    /// (<c>ArchetypeDef.AllowedMask</c> · <c>PoiDef.AllowedArchetypeMask</c>).
    /// </summary>
    public const int MaskLimit = 63;

    private static readonly (LockSection Section, string Key, string Word)[] s_sections =
    [
        (LockSection.Regions, "regions", "구역"),
        (LockSection.Places, "places", "장소"),
        (LockSection.Items, "items", "아이템"),
        (LockSection.Professions, "professions", "직업"),
        (LockSection.States, "states", "상태"),
        (LockSection.Actions, "actions", "행동"),
    ];

    private readonly ImmutableDictionary<LockSection, Table> _tables;

    private WorldLock(string worldId, PresetRef preset, ImmutableDictionary<LockSection, Table> tables)
    {
        WorldId = worldId;
        Preset = preset;
        _tables = tables;
    }

    /// <summary>세계의 이름.</summary>
    public string WorldId { get; }

    /// <summary>어느 preset 의 번호 위에 얹었는가.</summary>
    public PresetRef Preset { get; }

    /// <summary>CLI 와 파일이 쓰는 갈래 이름.</summary>
    public static ImmutableArray<string> SectionKeys { get; } = [.. s_sections.Select(s => s.Key)];

    /// <summary>쓰고 있는 이름과 번호. 번호 순이다.</summary>
    public IEnumerable<KeyValuePair<string, int>> Active(LockSection section) =>
        _tables[section].Active.OrderBy(p => p.Value);

    /// <summary>지운 이름과 번호. 번호 순이다.</summary>
    public IEnumerable<KeyValuePair<string, int>> Retired(LockSection section) =>
        _tables[section].Retired.OrderBy(p => p.Value);

    /// <summary>번호. 없으면 던진다 — 배정 뒤에 부른다.</summary>
    public int CodeOf(LockSection section, string name) => _tables[section].Active[name];

    /// <summary>빈 잠금.</summary>
    public static WorldLock Empty(string worldId, PresetRef preset) => new(
        worldId, preset, s_sections.ToImmutableDictionary(s => s.Section, _ => Table.Empty));

    /// <summary>갈래 이름을 읽는다.</summary>
    public static bool TryParseSection(string key, out LockSection section)
    {
        foreach ((LockSection candidate, string name, _) in s_sections)
        {
            if (string.Equals(name, key, StringComparison.OrdinalIgnoreCase))
            {
                section = candidate;
                return true;
            }
        }

        section = default;
        return false;
    }

    /// <summary>폴더의 잠금을 읽는다. 없으면 null, 깨졌으면 <c>W110</c> 으로 던진다.</summary>
    public static WorldLock? Load(string worldDirectory)
    {
        ArgumentException.ThrowIfNullOrEmpty(worldDirectory);

        string path = Path.Combine(worldDirectory, WorldFolder.LockFile);

        return File.Exists(path) ? Parse(File.ReadAllText(path)) : null;
    }

    /// <summary>글자에서 읽는다.</summary>
    public static WorldLock Parse(string json)
    {
        try
        {
            JsonObject root = JsonNode.Parse(json)!.AsObject();
            int version = root["lockVersion"]!.GetValue<int>();

            if (version != LockVersion)
            {
                throw Broken($"lockVersion {version} 은 이 npc 가 읽는 판({LockVersion})이 아니다.");
            }

            JsonObject preset = root["preset"]!.AsObject();
            var tables = ImmutableDictionary.CreateBuilder<LockSection, Table>();

            foreach ((LockSection section, string key, string word) in s_sections)
            {
                var table = new Table(Read(root[key]), Read(root["tombstones"]?[key]));
                tables[section] = table;

                if (table.All.GroupBy(p => p.Value).FirstOrDefault(g => g.Count() > 1) is { } twice)
                {
                    throw Broken($"{word} 번호 {twice.Key} 를 {string.Join(" · ", twice.Select(p => p.Key).Order(StringComparer.Ordinal))} 가 같이 쓴다.");
                }
            }

            return new WorldLock(
                root["worldId"]!.GetValue<string>(),
                new PresetRef(preset["id"]!.GetValue<string>(), preset["version"]!.GetValue<int>()),
                tables.ToImmutable());
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or NullReferenceException
            or FormatException or ArgumentException)
        {
            throw Broken("형식이 다르다.");
        }

        static ImmutableSortedDictionary<string, int> Read(JsonNode? node) => node is null
            ? ImmutableSortedDictionary<string, int>.Empty.WithComparers(StringComparer.Ordinal)
            : node.AsObject().ToImmutableSortedDictionary(p => p.Key, p => p.Value!.GetValue<int>(), StringComparer.Ordinal);

        static WorldSpecException Broken(string message)
        {
            var bag = new DiagnosticBag();
            bag.Error("W110", string.Empty, $"{WorldFolder.LockFile} 을 읽지 못했다. {message}");
            return new WorldSpecException(bag.Items);
        }
    }

    /// <summary>파일에 쓸 글자. 시각을 적지 않는다 — 같은 입력이면 같은 파일이어야 diff 로 검토한다.</summary>
    public string Render()
    {
        var root = new JsonObject
        {
            ["lockVersion"] = LockVersion,
            ["worldId"] = WorldId,
            ["preset"] = new JsonObject { ["id"] = Preset.Id, ["version"] = Preset.Version },
        };

        var tombstones = new JsonObject();

        foreach ((LockSection section, string key, _) in s_sections)
        {
            root[key] = Write(Active(section));

            if (Retired(section).Any())
            {
                tombstones[key] = Write(Retired(section));
            }
        }

        root["tombstones"] = tombstones;

        return root.ToJsonString(WorldEnvelope.Json) + "\n";

        static JsonObject Write(IEnumerable<KeyValuePair<string, int>> entries) =>
            new(entries.Select(e => KeyValuePair.Create(e.Key, (JsonNode?)e.Value)));
    }

    /// <summary>
    /// 선언에 맞춘 새 잠금을 만든다. 있던 이름은 번호를 지키고, 없어진 이름은 <c>tombstones</c> 로 가고,
    /// 새 이름은 뒤의 번호를 받는다.
    /// </summary>
    public WorldLock Assign(WorldSpecDocument document, LockSpace space, DiagnosticBag bag)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(bag);

        var tables = ImmutableDictionary.CreateBuilder<LockSection, Table>();

        foreach ((LockSection section, string key, string word) in s_sections)
        {
            tables[section] = Assign(section, key, word, Declared(document, section), space, bag);
        }

        return new WorldLock(document.World.Id, Preset, tables.ToImmutable());
    }

    /// <summary>이름만 바꾼다. 번호는 그대로다.</summary>
    public WorldLock Rename(LockSection section, string from, string to)
    {
        Table table = _tables[section];
        (_, _, string word) = s_sections.First(s => s.Section == section);
        var bag = new DiagnosticBag();

        if (!table.Active.TryGetValue(from, out int code))
        {
            bag.Error(
                "W111", string.Empty, $"잠금에 {word} '{from}' 이 없다.",
                Suggest.Phrase(from, table.Active.Keys) + "이름을 바꾸기 전에 `npc world build` 로 번호를 먼저 받는다.");
        }
        else if (table.Active.ContainsKey(to) || table.Retired.ContainsKey(to))
        {
            bag.Error("W111", string.Empty, $"{word} '{to}' 은 이미 다른 번호를 갖고 있다.", "쓰지 않은 이름을 고른다. 지운 이름도 번호를 갖고 있다.");
        }

        bag.ThrowIfErrors();

        return new WorldLock(
            WorldId, Preset, _tables.SetItem(section, table with { Active = table.Active.Remove(from).Add(to, code) }));
    }

    /// <summary>선언이 그 갈래에 적은 이름. 적힌 순서다 — 처음 배정하는 번호가 이 순서를 따른다.</summary>
    private static IEnumerable<string> Declared(WorldSpecDocument document, LockSection section) => section switch
    {
        LockSection.Regions => document.Regions.Select(r => r.Id),
        LockSection.Places => document.Regions.SelectMany(r => r.Places).Select(p => p.Id),
        LockSection.Items => document.Items.Select(i => i.Id),
        LockSection.Professions => document.Professions.Select(p => p.Id),
        LockSection.States => document.States.Select(s => s.Id),
        _ => document.Actions.Select(a => a.Id),
    };

    private Table Assign(
        LockSection section, string key, string word, IEnumerable<string> declared, LockSpace space, DiagnosticBag bag)
    {
        Table old = _tables[section];
        string[] names = [.. declared];
        var active = ImmutableSortedDictionary.CreateBuilder<string, int>(StringComparer.Ordinal);
        var used = new HashSet<int>(old.All.Select(p => p.Value));
        var added = new List<string>();

        for (int i = 0; i < names.Length; i++)
        {
            string name = names[i];

            if (old.Active.TryGetValue(name, out int code) || old.Retired.TryGetValue(name, out code))
            {
                active[name] = code;
                continue;
            }

            if (Next(section, used, space) is not { } next)
            {
                if (section == LockSection.Actions && old.Retired.IsEmpty)
                {
                    // 지운 이름 탓이 아니라 그냥 많은 것이다. 번호 이야기를 하면 엉뚱한 것을 고친다.
                    bag.Error("W302", $"/{key}", $"행동을 {names.Length}개 적었다. 이 세계가 더할 수 있는 번호는 {i}개뿐이다.");
                    break;
                }

                bag.Error(
                    section == LockSection.States ? "W303" : "W308",
                    section == LockSection.Places ? string.Empty : $"/{key}/{i}",
                    $"{word} '{name}' 에 줄 번호가 남지 않았다. 지운 이름이 {old.Retired.Count}개의 번호를 갖고 있다.");
                continue;
            }

            used.Add(next);
            active[name] = next;
            added.Add(name);
        }

        ImmutableSortedDictionary<string, int> retired = old.All
            .Where(p => !active.ContainsKey(p.Key))
            .ToImmutableSortedDictionary(StringComparer.Ordinal);

        string[] removed = [.. old.Active.Keys.Where(retired.ContainsKey)];

        // 하나가 사라지고 하나가 생겼으면 이름을 바꾼 것일 수 있다. 짐작해서 번호를 옮기지는 않는다 —
        // 틀리면 옛 기록이 새것을 가리킨다.
        if (removed.Length == 1 && added.Count == 1)
        {
            bag.Warn(
                "W408", string.Empty, $"{word} '{removed[0]}' 이 사라지고 '{added[0]}' 이 생겼다. 새 번호를 준다.",
                $"이름만 바꾼 것이면 되돌린 뒤 `npc world rename <폴더> {key} {removed[0]} {added[0]}` 로 바꾼다 — 번호가 그대로라 플랜과 저장된 상태가 산다.");
        }

        return new Table(active.ToImmutable(), retired);
    }

    private static int? Next(LockSection section, HashSet<int> used, LockSpace space)
    {
        if (section == LockSection.States)
        {
            foreach (int bit in space.StateBits)
            {
                if (!used.Contains(bit))
                {
                    return bit;
                }
            }

            return null;
        }

        int first = section switch
        {
            LockSection.Professions => 0,
            LockSection.Actions => space.FirstActionCode,
            _ => 1,
        };

        int next = used.Count == 0 ? first : Math.Max(first, used.Max() + 1);
        int limit = section is LockSection.Professions or LockSection.Actions ? MaskLimit : ushort.MaxValue;

        return next <= limit ? next : null;
    }

    private sealed record Table(ImmutableSortedDictionary<string, int> Active, ImmutableSortedDictionary<string, int> Retired)
    {
        public static Table Empty { get; } = new(
            ImmutableSortedDictionary.Create<string, int>(StringComparer.Ordinal),
            ImmutableSortedDictionary.Create<string, int>(StringComparer.Ordinal));

        public IEnumerable<KeyValuePair<string, int>> All => Active.Concat(Retired);
    }
}

/// <summary>preset 의 이름과 판.</summary>
public readonly record struct PresetRef(string Id, int Version);
