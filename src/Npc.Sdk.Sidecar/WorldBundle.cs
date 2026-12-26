using System.Collections.Frozen;
using System.Collections.Immutable;
using System.Text.Json;
using Npc.Contracts;
using Npc.Wire;

namespace Npc.Sdk.Sidecar;

/// <summary>게임이 띄울 NPC 하나. 번들의 로스터 한 줄이다.</summary>
/// <param name="Id">전역 NPC 번호. 이벤트와 명령이 이 값을 쓴다.</param>
/// <param name="Name">사람이 부르는 이름(<c>blacksmith_02</c>). 번들이 싣지 않았으면 빈 문자열이다.</param>
/// <param name="Archetype">직업.</param>
/// <param name="Zone">사는 존.</param>
/// <param name="Home">집.</param>
/// <param name="Workplace">일터.</param>
/// <param name="Spawn">처음 서 있을 자리.</param>
/// <param name="Faction">세력. 0 은 미지정이다.</param>
/// <param name="Instance">채널·던전 인스턴스. 0 은 기본 월드다.</param>
public sealed record BundleNpc(
    NpcId Id, string Name, ArchetypeId Archetype, ZoneId Zone, PoiId Home, PoiId Workplace,
    WorldPos Spawn, FactionId Faction, InstanceId Instance);

/// <summary>장소 하나.</summary>
/// <param name="Id">번호.</param>
/// <param name="Name">세계 정의의 이름.</param>
/// <param name="Zone">속한 존.</param>
/// <param name="Type">종류(<c>market</c> · <c>smithy</c> …).</param>
/// <param name="Position">좌표.</param>
/// <param name="Capacity">정원.</param>
public sealed record BundlePoi(PoiId Id, string Name, ZoneId Zone, string Type, WorldPos Position, int Capacity);

/// <summary>존 하나. 두 기본값은 재동기화에 쓰인다.</summary>
/// <param name="Id">번호.</param>
/// <param name="Name">이름.</param>
/// <param name="DefaultRegionState">평소 지역 상태(<c>ZoneStateChanged</c> 의 <c>Code</c>).</param>
/// <param name="DefaultClimate">평소 날씨(<c>WeatherChanged</c> 의 <c>Code</c>).</param>
public sealed record BundleZone(ZoneId Id, string Name, byte DefaultRegionState, byte DefaultClimate);

/// <summary>제작법 하나.</summary>
/// <param name="Item">만들어지는 아이템. <c>Interact</c> 의 <c>Item</c> 으로 온다.</param>
/// <param name="DurationSeconds">한 번에 걸리는 게임 초.</param>
/// <param name="Inputs">드는 재료.</param>
/// <param name="Outputs">나오는 것.</param>
public sealed record BundleRecipe(
    ItemId Item, int DurationSeconds,
    ImmutableArray<BundleStack> Inputs, ImmutableArray<BundleStack> Outputs);

/// <summary>아이템과 개수.</summary>
/// <param name="Item">아이템.</param>
/// <param name="Count">개수.</param>
public readonly record struct BundleStack(ItemId Item, int Count);

/// <summary>
/// 연동 번들. <c>npc world export-link &lt;세계 폴더&gt;</c> 또는 <c>npc export link-bundle</c> 이 만든다.
///
/// <para>
/// <b>해시와 번호를 게임 쪽에서 다시 계산하지 않는다.</b> 핸드셰이크에 필요한 값과
/// 이름 ↔ 번호 표가 전부 여기 들어 있다. NPC 서버가 읽는 세계가 바뀌면 번들도 다시 뽑는다 —
/// 어긋나면 연결이 <see cref="LinkRejectCode.MasterDataMismatch"/> 로 거절된다.
/// </para>
/// </summary>
public sealed class WorldBundle
{
    /// <summary>읽을 수 있는 번들 형식 번호.</summary>
    public const int SupportedVersion = 1;

    private readonly FrozenDictionary<string, PoiId> _poiIds;
    private readonly FrozenDictionary<string, ItemId> _itemIds;
    private readonly FrozenDictionary<string, ZoneId> _zoneIds;
    private readonly FrozenDictionary<string, ArchetypeId> _archetypeIds;
    private readonly FrozenDictionary<string, NpcId> _npcIds;
    private readonly FrozenDictionary<int, BundleNpc> _npcs;
    private readonly FrozenDictionary<ushort, BundlePoi> _pois;
    private readonly FrozenDictionary<ushort, string> _items;
    private readonly FrozenDictionary<ushort, string> _archetypes;
    private readonly FrozenDictionary<ushort, BundleRecipe> _recipes;
    private readonly ImmutableArray<(byte Code, int From, int To)> _timeOfDay;

    private WorldBundle(JsonElement root)
    {
        JsonElement contract = root.GetProperty("contract");
        JsonElement hashes = root.GetProperty("hashes");
        JsonElement roster = root.GetProperty("roster");
        JsonElement time = root.GetProperty("time");

        ContractMajor = contract.GetProperty("major").GetUInt16();
        ContractMinor = contract.GetProperty("minor").GetUInt16();
        TickRate = root.GetProperty("tick_rate_hz").GetInt32();
        Structural = WireHash.FromHex(hashes.GetProperty("structural").GetString()!);
        Content = WireHash.FromHex(hashes.GetProperty("content").GetString()!);
        RosterHash = WireHash.FromHex(hashes.GetProperty("roster").GetString()!);
        Shard = roster.GetProperty("shard").GetUInt16();
        ZoneMask = roster.GetProperty("zone_mask").GetUInt64();
        DynamicRoster = roster.GetProperty("dynamic").GetBoolean();

        Npcs = [.. roster.GetProperty("npcs").EnumerateArray().Select(n => new BundleNpc(
            new NpcId(n.GetProperty("npc_id").GetInt32()),
            n.TryGetProperty("name", out JsonElement name) ? name.GetString() ?? string.Empty : string.Empty,
            new ArchetypeId(n.GetProperty("archetype").GetUInt16()),
            new ZoneId(n.GetProperty("zone").GetUInt16()),
            new PoiId(n.GetProperty("home_poi").GetUInt16()),
            new PoiId(n.GetProperty("work_poi").GetUInt16()),
            Position(n.GetProperty("spawn")),
            new FactionId(n.GetProperty("faction").GetUInt16()),
            new InstanceId(n.GetProperty("instance").GetUInt16())))];
        Zones = [.. root.GetProperty("zones").EnumerateArray().Select(z => new BundleZone(
            new ZoneId(z.GetProperty("code").GetUInt16()),
            z.GetProperty("id").GetString()!,
            z.GetProperty("default_region_state").GetByte(),
            z.GetProperty("default_climate").GetByte()))];
        Pois = [.. root.GetProperty("pois").EnumerateArray().Select(p => new BundlePoi(
            new PoiId(p.GetProperty("code").GetUInt16()),
            p.GetProperty("id").GetString()!,
            new ZoneId(p.GetProperty("zone").GetUInt16()),
            p.GetProperty("type").GetString()!,
            Position(p.GetProperty("pos")),
            p.GetProperty("capacity").GetInt32()))];
        Recipes = [.. root.GetProperty("recipes").EnumerateArray().Select(r => new BundleRecipe(
            new ItemId(r.GetProperty("item").GetUInt16()),
            r.GetProperty("duration_s").GetInt32(),
            Stacks(r.GetProperty("inputs")),
            Stacks(r.GetProperty("outputs"))))];

        StartGameHour = time.GetProperty("start_game_hour").GetInt32();

        // 시간대의 번호는 적힌 순서다. 번들을 만드는 쪽이 열거형 순서대로 적는다.
        _timeOfDay = [.. time.GetProperty("time_of_day_hours").EnumerateObject().Select((p, i) =>
            ((byte)i, p.Value[0].GetInt32(), p.Value[1].GetInt32()))];

        _items = Names(root.GetProperty("items"));
        _archetypes = Names(root.GetProperty("archetypes"));
        _itemIds = _items.ToFrozenDictionary(p => p.Value, p => new ItemId(p.Key), StringComparer.Ordinal);
        _archetypeIds = _archetypes.ToFrozenDictionary(
            p => p.Value, p => new ArchetypeId(p.Key), StringComparer.Ordinal);
        _poiIds = Pois.ToFrozenDictionary(p => p.Name, p => p.Id, StringComparer.Ordinal);
        _zoneIds = Zones.ToFrozenDictionary(z => z.Name, z => z.Id, StringComparer.Ordinal);
        _npcIds = Npcs.Where(n => n.Name.Length > 0)
            .ToFrozenDictionary(n => n.Name, n => n.Id, StringComparer.Ordinal);
        _npcs = Npcs.ToFrozenDictionary(n => n.Id.Value);
        _pois = Pois.ToFrozenDictionary(p => p.Id.Value);
        _recipes = Recipes.Where(r => r.Item.Value != 0).ToFrozenDictionary(r => r.Item.Value);
    }

    /// <summary>번들이 쓰인 계약 주 버전.</summary>
    public ushort ContractMajor { get; }

    /// <summary>번들이 쓰인 계약 부 버전.</summary>
    public ushort ContractMinor { get; }

    /// <summary>초당 틱 수. 10 이다.</summary>
    public int TickRate { get; }

    /// <summary>세계의 구조 해시. 핸드셰이크에서 완전히 같아야 한다.</summary>
    public WireHash Structural { get; }

    /// <summary>세계의 내용 해시. 다르면 NPC 서버가 경고하고 받는다.</summary>
    public WireHash Content { get; }

    /// <summary>NPC 목록의 해시.</summary>
    public WireHash RosterHash { get; }

    /// <summary>맡은 샤드. 0 은 단일 샤드다.</summary>
    public ushort Shard { get; }

    /// <summary>맡은 존의 비트마스크. 0 은 전체다.</summary>
    public ulong ZoneMask { get; }

    /// <summary>실행 중에 NPC 를 넣고 빼는 번들인가.</summary>
    public bool DynamicRoster { get; }

    /// <summary>틱 0 의 게임 시각(시).</summary>
    public int StartGameHour { get; }

    /// <summary>띄울 NPC. <b>순서를 바꾸지 않는다</b> — 재동기화가 이 순서로 나간다.</summary>
    public ImmutableArray<BundleNpc> Npcs { get; }

    /// <summary>존 전부.</summary>
    public ImmutableArray<BundleZone> Zones { get; }

    /// <summary>장소 전부.</summary>
    public ImmutableArray<BundlePoi> Pois { get; }

    /// <summary>제작법 전부.</summary>
    public ImmutableArray<BundleRecipe> Recipes { get; }

    /// <summary>파일에서 읽는다.</summary>
    /// <exception cref="InvalidDataException">번들이 아니거나 이 SDK 가 모르는 형식이다.</exception>
    public static WorldBundle Load(string path) => Parse(File.ReadAllText(path));

    /// <summary>JSON 문자열에서 읽는다.</summary>
    /// <exception cref="InvalidDataException">번들이 아니거나 이 SDK 가 모르는 형식이다.</exception>
    public static WorldBundle Parse(string json)
    {
        try
        {
            using JsonDocument document = JsonDocument.Parse(json);
            JsonElement root = document.RootElement;
            int version = root.GetProperty("bundle_version").GetInt32();

            if (version != SupportedVersion)
            {
                throw new InvalidDataException(
                    $"번들 형식 {version} 을 모른다. 이 SDK 는 {SupportedVersion} 을 읽는다.");
            }

            var bundle = new WorldBundle(root);

            return ContractVersion.IsCompatible(bundle.ContractMajor)
                ? bundle
                : throw new InvalidDataException(
                    $"번들의 계약 주 버전이 {bundle.ContractMajor} 다. 이 SDK 는 {ContractVersion.Major} 이다.");
        }
        catch (Exception e) when (e is JsonException or KeyNotFoundException or InvalidOperationException or FormatException)
        {
            throw new InvalidDataException(
                "연동 번들로 읽을 수 없다. npc export link-bundle 이 만든 파일인지 본다: " + e.Message, e);
        }
    }

    /// <summary>NPC 를 번호로 찾는다.</summary>
    public bool TryGetNpc(NpcId id, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out BundleNpc? npc) =>
        _npcs.TryGetValue(id.Value, out npc);

    /// <summary>장소를 번호로 찾는다.</summary>
    public bool TryGetPoi(PoiId id, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out BundlePoi? poi) =>
        _pois.TryGetValue(id.Value, out poi);

    /// <summary>그 아이템의 제작법을 찾는다.</summary>
    public bool TryGetRecipe(ItemId item, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out BundleRecipe? recipe) =>
        _recipes.TryGetValue(item.Value, out recipe);

    /// <summary>이름으로 장소 번호를 찾는다.</summary>
    /// <exception cref="KeyNotFoundException">그런 장소가 없다.</exception>
    public PoiId Poi(string name) => Find(_poiIds, name, "장소");

    /// <summary>이름으로 아이템 번호를 찾는다.</summary>
    /// <exception cref="KeyNotFoundException">그런 아이템이 없다.</exception>
    public ItemId Item(string name) => Find(_itemIds, name, "아이템");

    /// <summary>이름으로 존 번호를 찾는다.</summary>
    /// <exception cref="KeyNotFoundException">그런 존이 없다.</exception>
    public ZoneId Zone(string name) => Find(_zoneIds, name, "존");

    /// <summary>이름으로 직업 번호를 찾는다.</summary>
    /// <exception cref="KeyNotFoundException">그런 직업이 없다.</exception>
    public ArchetypeId Archetype(string name) => Find(_archetypeIds, name, "직업");

    /// <summary>이름(<c>blacksmith_02</c>)으로 NPC 번호를 찾는다.</summary>
    /// <exception cref="KeyNotFoundException">그런 NPC 가 이 번들에 없다.</exception>
    public NpcId Npc(string name) => Find(_npcIds, name, "NPC");

    /// <summary>장소의 이름. 모르는 번호면 <c>poi#번호</c>.</summary>
    public string NameOf(PoiId id) => _pois.TryGetValue(id.Value, out BundlePoi? poi) ? poi.Name : $"poi#{id.Value}";

    /// <summary>아이템의 이름. 모르는 번호면 <c>item#번호</c>.</summary>
    public string NameOf(ItemId id) => _items.GetValueOrDefault(id.Value) ?? $"item#{id.Value}";

    /// <summary>직업의 이름. 모르는 번호면 <c>archetype#번호</c>.</summary>
    public string NameOf(ArchetypeId id) => _archetypes.GetValueOrDefault(id.Value) ?? $"archetype#{id.Value}";

    /// <summary>NPC 의 이름. 모르는 번호면 <c>npc#번호</c>.</summary>
    public string NameOf(NpcId id) =>
        _npcs.TryGetValue(id.Value, out BundleNpc? npc) && npc.Name.Length > 0 ? npc.Name : $"npc#{id.Value}";

    /// <summary>하루의 그 분이 어느 시간대인가. <c>GameTimeChanged</c> 의 <c>Code</c> 다.</summary>
    public byte TimeOfDayAt(int minuteOfDay)
    {
        int hour = minuteOfDay / 60;

        foreach ((byte code, int from, int to) in _timeOfDay)
        {
            if (from <= to ? hour >= from && hour < to : hour >= from || hour < to)
            {
                return code;
            }
        }

        throw new InvalidDataException($"번들의 시간대 표에 {hour}시가 없다.");
    }

    /// <summary>그 틱의 게임 시각(하루의 몇 분째).</summary>
    public int MinuteOfDayAt(Tick tick, int timeScale) =>
        (int)(((StartGameHour * 3600L) + (tick.Value * timeScale / TickRate)) / 60 % 1440);

    private static T Find<T>(FrozenDictionary<string, T> table, string name, string what) =>
        table.TryGetValue(name, out T? value)
            ? value
            : throw new KeyNotFoundException(
                $"번들에 {what} '{name}' 이 없다."
                + (table.Count == 0 ? string.Empty : $" 있는 것의 예: {string.Join(", ", table.Keys.Order(StringComparer.Ordinal).Take(5))}"));

    private static FrozenDictionary<ushort, string> Names(JsonElement array) =>
        array.EnumerateArray().ToFrozenDictionary(
            e => e.GetProperty("code").GetUInt16(), e => e.GetProperty("id").GetString()!);

    private static ImmutableArray<BundleStack> Stacks(JsonElement array) =>
        [.. array.EnumerateArray().Select(s => new BundleStack(
            new ItemId(s.GetProperty("item").GetUInt16()), s.GetProperty("count").GetInt32()))];

    private static WorldPos Position(JsonElement pos) => new(
        pos.GetProperty("x").GetSingle(), pos.GetProperty("y").GetSingle(), pos.GetProperty("z").GetSingle());
}
