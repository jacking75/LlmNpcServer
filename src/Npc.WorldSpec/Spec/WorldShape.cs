using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Nodes;
using Npc.Contracts;
using Npc.Core;
using Npc.Core.Plan;
using Npc.WorldSpec.Diagnostics;

namespace Npc.WorldSpec.Spec;

/// <summary>
/// <c>world.json</c> 의 구조. 항목을 더하려면 여기에 더하고 <see cref="WorldSpecDocument"/> 에 받을 자리를 둔다 —
/// 한쪽만 고치면 <c>WorldSpecReaderTests</c> 가 잡는다.
/// </summary>
internal static partial class WorldShape
{
    /// <summary>지금 읽는 판.</summary>
    public const int SchemaVersion = 2;

    /// <summary>장소의 종류. v1 의 POI 역할로 풀리는 것만 있다.</summary>
    public static readonly ImmutableArray<string> PlaceKinds =
        ["home", "workplace", "market", "tavern", "temple", "gate", "field", "wilderness"];

    /// <summary>아이템 갈래. v1 <c>items.json</c> 의 <c>category</c> 다.</summary>
    public static readonly ImmutableArray<string> ItemCategories =
        ["raw", "product", "food", "drink", "tool", "weapon", "currency"];

    /// <summary>
    /// 행동 하나가 낼 수 있는 명령. 나머지는 두지 않는다 — 스폰·정지·어그로는 서버가 내고,
    /// <c>FaceTo</c>·<c>CombatAction</c> 은 상대 NPC 를 골라야 하는데 선언에는 그 자리가 없다.
    /// </summary>
    public static readonly ImmutableArray<string> ActionCommands =
    [
        nameof(NpcCommandKind.MoveTo), nameof(NpcCommandKind.Interact), nameof(NpcCommandKind.InventoryChange),
        nameof(NpcCommandKind.SetVisualState), nameof(NpcCommandKind.PlayAnimation), nameof(NpcCommandKind.Speak),
    ];

    /// <summary><c>SetVisualState</c> 에 실을 수 있는 모습.</summary>
    public static readonly ImmutableArray<string> Visuals =
        [nameof(VisualState.Idle), nameof(VisualState.Working), nameof(VisualState.Sitting), nameof(VisualState.Sleeping)];

    private static readonly ImmutableArray<string> s_times = [.. Enum.GetNames<TimeOfDay>()];

    private static readonly ImmutableArray<string> s_symbols = [.. PoiSymbols.Names.Skip(1)];

    private static readonly (string, string) s_slug =
        ("^[a-z][a-z0-9_]{0,47}$", "영어 소문자로 시작하고 소문자·숫자·밑줄만 쓴다 (예: `iron_ore`).");

    private static readonly (string, string) s_flag =
        ("^[A-Z][A-Za-z0-9]{0,47}$", "영어 대문자로 시작하고 글자와 숫자만 쓴다 (예: `HasOrder`).");

    private static readonly (string, string) s_worldId =
        ("^[a-z][a-z0-9_-]{0,47}$", "영어 소문자로 시작하고 소문자·숫자·밑줄·붙임표만 쓴다 (예: `my-village`).");

    /// <summary>문서 전체.</summary>
    public static ObjectShape Root { get; } = new(
        "세계 선언. 이 파일 하나가 원천이고 나머지는 `npc world build` 가 만든다.",
        new("schemaVersion", new NumberShape("선언 형식의 판. 지금은 2 다.", 1, int.MaxValue), Required: true),
        new("world", World(), Required: true),
        new("import", Import()),
        new("regions", new ListShape("구역. 장소는 구역 안에 둔다.", Region(), Min: 1)),
        new("states", new ListShape("이 세계가 정의하는 상태. 아이템이나 장소가 세워야 한다.", State())),
        new("items", new ListShape("아이템.", Item())),
        new("recipes", new ListShape("만드는 법.", Recipe())),
        new("actions", new ListShape("내장 행동에 없는 행동. 내장 행동과 합쳐 40개까지다.", Action())),
        new("professions", new ListShape("직업과 인원.", Profession(), Min: 1)),
        new("simulation", Simulation()),
        new("economy", Economy()),
        new("llm", Llm()));

    /// <summary><c>world.schema.json</c>. 에디터가 자동완성과 밑줄에 쓴다.</summary>
    public static string RenderSchema()
    {
        JsonObject body = Root.ToSchema();

        var schema = new JsonObject
        {
            ["$schema"] = "https://json-schema.org/draft/2020-12/schema",
            ["title"] = "world.json — 세계 선언",
            ["$comment"] = "생성물이다. `npc world schema --out <경로>` 가 만든다. 참조와 정원은 `npc world validate` 가 본다.",
        };

        foreach ((string name, JsonNode? value) in body.ToArray())
        {
            body.Remove(name);
            schema[name] = value;
        }

        schema["properties"]!["$schema"] = new JsonObject { ["description"] = "이 스키마의 경로. 읽지 않는다." };

        return schema.ToJsonString(WorldEnvelope.Json) + "\n";
    }

    private static ObjectShape World() => new(
        "세계의 이름과 시간.",
        new("id", new TextShape("세계의 이름.") { Pattern = s_worldId }, Required: true),
        new("seed", new NumberShape("난수 씨앗. 같은 선언·잠금·씨앗이면 같은 생성물이 나온다.", 0, int.MaxValue)),
        new("time", new ObjectShape(
            "게임 시간.",
            new("initialHour", new NumberShape("시작 시각(0~23시).", 0, 23)),
            new("scale", new NumberShape("현실 1초에 흐르는 게임 초.", 1, 3600)))));

    private static ObjectShape Import() => new(
        "v1 마스터데이터를 원천으로 쓰는 세계다. `npc world import-v1` 이 적는다.",
        new("kind", new TextShape("원천의 종류.") { Allowed = ["v1"] }, Required: true),
        new("masterdata", new TextShape("마스터데이터 폴더. 이 파일 기준의 상대 경로."), Required: true),
        new("planstore", new TextShape("플랜 폴더. 없으면 적지 않는다.")));

    private static ObjectShape Region() => new(
        "구역 하나.",
        new("id", Id("구역의 이름."), Required: true),
        new("name", new TextShape("화면에 보일 이름.")),
        new("capacity", new NumberShape("이 구역에 살 수 있는 NPC 수.", 1, 100_000), Required: true),
        new("adjacent", Names("맞닿은 구역. 한쪽에만 적어도 된다. 구역이 하나면 적지 않는다.")),
        new("places", new ListShape("장소.", Place(), Min: 1), Required: true));

    private static ObjectShape Place() => new(
        "장소 하나.",
        new("id", Id("장소의 이름."), Required: true),
        new("name", new TextShape("화면에 보일 이름. 같은 `type` 이면 처음 적은 이름을 묶음의 이름으로 쓴다.")),
        new("kind", new TextShape("장소의 종류.") { Allowed = PlaceKinds }, Required: true),
        new("type", Id("같은 일을 하는 장소들의 묶음 이름. 직업의 `home`·`workplace` 가 이 이름으로 묶음 전체를 가리킨다. 기본은 장소의 이름이다.")),
        new("x", Coordinate("동서 좌표(m)."), Required: true),
        new("z", Coordinate("남북 좌표(m)."), Required: true),
        new("y", Coordinate("높이(m). 기본 0.")),
        new("capacity", new NumberShape("배정할 수 있는 NPC 수. 집이면 사는 수, 일터면 일하는 수.", 1, 100_000), Required: true),
        new("openHours", new ObjectShape(
            "여는 시간대. 안내용이고 문을 잠그지는 않는다.",
            new("from", Time("여는 시간대."), Required: true),
            new("to", Time("닫는 시간대."), Required: true))),
        new("grants", Names("여기 있는 동안 서는 상태. 종류가 주는 것(`AtHome` 등)은 적지 않아도 선다.")),
        new("resources", Names("여기서 나는 아이템.")));

    private static ObjectShape State() => new(
        "이 세계만의 상태 하나.",
        new("id", new TextShape("상태의 이름.") { Pattern = s_flag }, Required: true),
        new("desc", new TextShape("언제 서는지."), Required: true));

    private static ObjectShape Item() => new(
        "아이템 하나.",
        new("id", Id("아이템의 이름."), Required: true),
        new("name", new TextShape("화면에 보일 이름.")),
        new("category", new TextShape("갈래. 레시피의 재료·결과이거나 preset 이 아는 아이템이면 생략할 수 있다.") { Allowed = ItemCategories }),
        new("stackLimit", new NumberShape("한 칸에 쌓이는 수.", 1, 99_999)),
        new("grants", Names("가지고 있는 동안 서는 상태. 생략하면 갈래가 정한다.")));

    private static ObjectShape Recipe() => new(
        "만드는 법 하나.",
        new("id", Id("레시피의 이름."), Required: true),
        new("inputs", new MapShape("재료와 개수.", new NumberShape("개수.", 1, 999), Min: 1), Required: true),
        new("outputs", new MapShape("결과와 개수. 결과 아이템은 한 가지다.", new NumberShape("개수.", 1, 999), Min: 1), Required: true),
        new("gameMinutes", new NumberShape("걸리는 게임 시간(분).", 1, 1440), Required: true));

    private static ObjectShape Action() => new(
        "이 세계만의 행동 하나.",
        new("id", Id("행동의 이름."), Required: true),
        new("desc", new TextShape("무엇을 하는지. LLM 을 켜면 이 문장을 읽는다."), Required: true),
        new("requires", Names("전부 서 있어야 하는 상태.")),
        new("requiresAny", Names("하나는 서 있어야 하는 상태.")),
        new("forbids", Names("서 있으면 못 하는 상태.")),
        new("grants", Names("하고 나면 서리라고 기대하는 상태. 실제로 세우는 것은 아이템이나 장소다.")),
        new("clears", Names("하고 나면 내려가리라고 기대하는 상태.")),
        new("command", new TextShape("게임에 내보내는 명령.") { Allowed = ActionCommands }, Required: true),
        new("target", new TextShape("명령이 가리키는 장소.") { Allowed = s_symbols }),
        new("item", Id("명령에 싣는 아이템.")),
        new("amount", new NumberShape("명령에 싣는 수량. 아이템을 잃으면 음수다.", -999, 999)),
        new("visual", new TextShape("`SetVisualState` 에 싣는 모습. 기본 `Working`.") { Allowed = Visuals }),
        new("animation", Id("`PlayAnimation` 에 싣는 동작 이름.")),
        new("dialogue", Id("`Speak` 에 싣는 대사 주제.")),
        new("gameMinutes", new NumberShape("걸리는 게임 시간(분). 예상과 기다리는 한도에 쓴다. `MoveTo` 는 거리가 정하고, 게임 대역은 연출(`SetVisualState` · `PlayAnimation` · `Speak`)을 곧바로 끝낸다.", 1, 1440), Required: true));

    private static ObjectShape Profession() => new(
        "직업 하나.",
        new("id", Id("직업의 이름."), Required: true),
        new("name", new TextShape("화면에 보일 이름.")),
        new("desc", new TextShape("어떤 사람인지. LLM 을 켜면 이 문장을 읽는다.")),
        new("count", new NumberShape("이 직업의 NPC 수.", 1, 100_000), Required: true),
        new("home", Id("사는 집. 장소의 이름이나 `type`."), Required: true),
        new("workplace", Id("일터. 장소의 이름이나 `type`. 일터가 없는 직업은 적지 않는다.")),
        new("goals", new ListShape("무엇을 하려는 사람인지.", Id("목표."), Min: 1), Required: true),
        new("recipes", Names("만들 줄 아는 것. 첫 번째가 주로 만드는 것이다.")),
        new("allowedActions", new ListShape("할 수 있는 행동. 내장 행동의 별칭이나 `actions` 의 이름.", new TextShape("행동."), Min: 1), Required: true),
        new("dutyHours", new ListShape("근무하는 시간대. `guard`·`patrol` 을 하는 직업은 꼭 적는다.", Time("시간대."))),
        new("traits", new ObjectShape(
            "성향. 0~100 이고 기본은 50 이다.",
            new("diligence", Trait("부지런함.")),
            new("sociability", Trait("사교성.")),
            new("courage", Trait("용기. 40 보다 작으면 위협에서 달아난다.")),
            new("greed", Trait("욕심.")))),
        new("combatCapable", new FlagShape("싸울 줄 아는가. 기본 false.")),
        new("inventory", new MapShape("처음에 가진 아이템과 개수.", new NumberShape("개수.", 1, 99_999))),
        new("fallback", new ListShape(
            "LLM 없이도 도는 하루. 끝나면 처음부터 다시 한다. 3~10 단계.",
            new TextOrObjectShape(
                "한 단계.",
                new TextShape("짧게 쓰는 이름 (`go_work` · `work` · `sleep` …)."),
                new ObjectShape(
                    "자세히 쓰는 단계.",
                    new("action", new TextShape("행동."), Required: true),
                    new("args", new MapShape("행동의 인자.", new AnyShape("값."))),
                    new("timeoutSeconds", new NumberShape("이만큼 기다려도 답이 없으면 실패로 본다(게임 초).", 1, 86_400))))),
            Required: true));

    private static ObjectShape Simulation() => new(
        "독립 세계의 기능.",
        new("economy", new FlagShape("생산·거래·재고. 켜면 규칙을 `economy` 에 적는다. `npc world run` · `preview` · `test` 가 그 규칙으로 돈다.")),
        new("social", new FlagShape("주민 사이의 관계와 기억, 세력의 평판. `economy` 를 켜야 켤 수 있다. 세부는 `economy.social` 이고 비워 두면 기본값이다.")),
        new("history", new FlagShape("일어난 일의 연표. `economy` 를 켜야 켤 수 있다.")),
        new("mode", new TextShape("누가 세계를 소유하는가. `embedded` · `sidecar` 는 연결한 게임이고, 그때는 경제를 켤 수 없다.") { Allowed = ["embedded", "sidecar", "standalone"] }));

    private static ObjectShape Llm() => new(
        "LLM 사용. 기본은 쓰지 않는다.",
        new SpecField("profile", new TextShape("쓸 티어. `none` 이 아니면 비용이 들 수 있다.") { Allowed = ["none", "t1", "t2", "all"] }));

    private static TextShape Id(string desc) => new(desc) { Pattern = s_slug };

    private static TextShape Time(string desc) => new(desc) { Allowed = s_times };

    private static ListShape Names(string desc) => new(desc, new TextShape("이름."));

    private static NumberShape Coordinate(string desc) => new(desc, -100_000, 100_000, Integer: false);

    private static NumberShape Trait(string desc) => new(desc, 0, 100);
}
