using System.Collections.Immutable;
using Npc.Contracts;
using Npc.Hosting;
using Npc.MasterData;

namespace Npc.Sdk;

/// <summary>아이템 몇 개.</summary>
/// <param name="Item">아이템.</param>
/// <param name="Count">개수.</param>
public readonly record struct ItemStack(ItemId Item, int Count);

/// <summary>이 세계의 NPC 하나. 게임이 자기 캐릭터를 만들 때 읽는다.</summary>
/// <param name="Id">명령과 이벤트에 실리는 번호.</param>
/// <param name="Name">사람용 이름. <c>직업_두 자리 순번</c> 이다 (<c>farmer_01</c>).</param>
/// <param name="Job">직업 이름.</param>
/// <param name="Home">집.</param>
/// <param name="Workplace">일터. 없는 직업이면 집과 같을 수 있다.</param>
/// <param name="Position">처음 서 있는 자리.</param>
/// <param name="Inventory">처음 가진 것. 인벤토리의 주인은 게임이므로 여기서 시작해 게임이 센다.</param>
public sealed record NpcInfo(
    NpcId Id,
    string Name,
    string Job,
    PoiId Home,
    PoiId Workplace,
    WorldPos Position,
    ImmutableArray<ItemStack> Inventory);

/// <summary>이 세계의 장소 하나.</summary>
/// <param name="Id">명령에 실리는 번호.</param>
/// <param name="Name">이름.</param>
/// <param name="Zone">속한 구역 이름.</param>
/// <param name="Kind">종류 (<c>home</c> · <c>market</c> · <c>field</c> …).</param>
/// <param name="Position">자리.</param>
public sealed record PlaceInfo(PoiId Id, string Name, string Zone, string Kind, WorldPos Position);

/// <summary>이 세계의 아이템 하나.</summary>
/// <param name="Id">명령에 실리는 번호.</param>
/// <param name="Name">이름.</param>
/// <param name="StackLimit">한 칸에 쌓이는 최대 개수.</param>
/// <param name="Ingredients">한 번 만들 때 드는 재료. 제작품이 아니면 비어 있다.</param>
/// <param name="Products">한 번 만들 때 나오는 것. 제작품이 아니면 비어 있다.</param>
public sealed record ItemInfo(
    ItemId Id,
    string Name,
    int StackLimit,
    ImmutableArray<ItemStack> Ingredients,
    ImmutableArray<ItemStack> Products);

/// <summary>
/// 이름과 번호를 잇는 표. 세계를 열 때 한 번 만들고 바뀌지 않는다.
///
/// 번호는 세계가 정하므로 게임 코드에 적어 두지 않는다. 이름으로 찾아 쓴다.
/// </summary>
public sealed class WorldCatalog
{
    private readonly Dictionary<string, NpcInfo> _npcByName;
    private readonly Dictionary<int, NpcInfo> _npcById;
    private readonly Dictionary<string, PlaceInfo> _placeByName;
    private readonly Dictionary<ushort, PlaceInfo> _placeById;
    private readonly Dictionary<string, ItemInfo> _itemByName;
    private readonly Dictionary<ushort, ItemInfo> _itemById;
    private readonly HashSet<ushort> _zones;
    private readonly MasterDataSet _data;

    internal WorldCatalog(MasterDataSet data, RosterPlan roster)
    {
        _data = data;

        // 순번은 인스턴스 표 전체에서 센다. 적게 뽑아 열어도 같은 NPC 는 같은 이름이다.
        var names = new NpcNames(roster.Instances, data);

        Npcs =
        [
            .. roster.Roster.Npcs.Select(def => new NpcInfo(
                new NpcId(def.Id),
                names.Of(def.Id),
                data.Archetypes[def.Archetype].Id,
                def.Home,
                def.Workplace,
                def.Spawn,
                [.. data.Archetypes[def.Archetype].InitialInventory.Select(s => new ItemStack(s.Item, s.Count))])),
        ];

        Places =
        [
            .. data.Pois.Pois.Select(def => new PlaceInfo(
                def.Code, def.Id, data.Zones[def.Zone].Id, def.Type.ToString().ToLowerInvariant(), def.Pos)),
        ];

        Items =
        [
            .. data.Items.Items.Select(def =>
            {
                bool crafted = data.Items.TryGetRecipe(def.Id, out RecipeDef recipe);

                return new ItemInfo(
                    def.Code,
                    def.Id,
                    def.Stack,
                    crafted ? Stacks(recipe.Inputs) : [],
                    crafted ? Stacks(recipe.Outputs) : []);
            }),
        ];

        _npcByName = Npcs.ToDictionary(n => n.Name, StringComparer.Ordinal);
        _npcById = Npcs.ToDictionary(n => n.Id.Value);
        _placeByName = Places.ToDictionary(p => p.Name, StringComparer.Ordinal);
        _placeById = Places.ToDictionary(p => p.Id.Value);
        _itemByName = Items.ToDictionary(i => i.Name, StringComparer.Ordinal);
        _itemById = Items.ToDictionary(i => i.Id.Value);
        _zones = [.. data.Zones.Zones.Select(z => z.Code.Value)];
    }

    /// <summary>이 회차의 NPC 전원.</summary>
    public ImmutableArray<NpcInfo> Npcs { get; }

    /// <summary>장소 전부.</summary>
    public ImmutableArray<PlaceInfo> Places { get; }

    /// <summary>아이템 전부.</summary>
    public ImmutableArray<ItemInfo> Items { get; }

    /// <summary>이름으로 NPC 를 찾는다.</summary>
    /// <param name="name">NPC 이름.</param>
    /// <exception cref="KeyNotFoundException">그런 NPC 가 없다.</exception>
    public NpcInfo Npc(string name) => Find(_npcByName, name, "NPC");

    /// <summary>번호로 NPC 를 찾는다.</summary>
    /// <param name="id">명령에 실린 번호.</param>
    /// <exception cref="KeyNotFoundException">그런 NPC 가 없다.</exception>
    public NpcInfo Npc(NpcId id) => Find(_npcById, id.Value, "NPC");

    /// <summary>이름으로 장소를 찾는다.</summary>
    /// <param name="name">장소 이름.</param>
    /// <exception cref="KeyNotFoundException">그런 장소가 없다.</exception>
    public PlaceInfo Place(string name) => Find(_placeByName, name, "장소");

    /// <summary>번호로 장소를 찾는다.</summary>
    /// <param name="id">명령에 실린 번호.</param>
    /// <exception cref="KeyNotFoundException">그런 장소가 없다. 0 은 "장소 없음" 이다.</exception>
    public PlaceInfo Place(PoiId id) => Find(_placeById, id.Value, "장소");

    /// <summary>이름으로 아이템을 찾는다.</summary>
    /// <param name="name">아이템 이름.</param>
    /// <exception cref="KeyNotFoundException">그런 아이템이 없다.</exception>
    public ItemInfo Item(string name) => Find(_itemByName, name, "아이템");

    /// <summary>번호로 아이템을 찾는다.</summary>
    /// <param name="id">명령에 실린 번호.</param>
    /// <exception cref="KeyNotFoundException">그런 아이템이 없다. 0 은 "아이템 없음" 이다.</exception>
    public ItemInfo Item(ItemId id) => Find(_itemById, id.Value, "아이템");

    /// <summary>구역 이름을 번호로 바꾼다. 구역 상태나 날씨를 알릴 때 쓴다.</summary>
    /// <param name="name">구역 이름.</param>
    /// <exception cref="KeyNotFoundException">그런 구역이 없다.</exception>
    public ZoneId Zone(string name) => _data.Zones.TryGet(name, out ZoneDef zone)
        ? zone.Code
        : throw Missing("구역", name);

    /// <summary>대사 번호의 이름. 게임은 이 이름으로 자기 대사를 고른다.</summary>
    /// <param name="id">명령에 실린 번호.</param>
    public string NameOf(DialogueId id) => NameAt(_data.Actions.Dialogues, id.Value);

    /// <summary>동작 번호의 이름. 게임은 이 이름으로 자기 애니메이션을 고른다.</summary>
    /// <param name="id">명령에 실린 번호.</param>
    public string NameOf(AnimationId id) => NameAt(_data.Actions.Animations, id.Value);

    internal bool Has(PoiId id) => _placeById.ContainsKey(id.Value);

    internal bool Has(ItemId id) => _itemById.ContainsKey(id.Value);

    internal bool Has(ZoneId id) => _zones.Contains(id.Value);

    private static ImmutableArray<ItemStack> Stacks(ImmutableArray<RecipeSlot> slots) =>
        [.. slots.Select(s => new ItemStack(s.Item, s.Count))];

    private static string NameAt(ImmutableArray<string> table, int index) =>
        (uint)index < (uint)table.Length ? table[index] : string.Empty;

    private static TValue Find<TKey, TValue>(Dictionary<TKey, TValue> table, TKey key, string kind)
        where TKey : notnull =>
        table.TryGetValue(key, out TValue? value) ? value : throw Missing(kind, key);

    private static KeyNotFoundException Missing(string kind, object key) =>
        new($"이 세계에 없는 {kind}: '{key}'");
}
