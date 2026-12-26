using System.Collections.Immutable;
using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using Npc.Contracts;
using Npc.MasterData;
using Npc.WorldSpec.Diagnostics;
using Npc.WorldSpec.Locking;
using Npc.WorldSpec.Spec;

namespace Npc.WorldSpec.Compile;

/// <summary>
/// 푼 세계를 v1 마스터데이터 파일로 적는다. 검사하지 않는다 — 여기 오기 전에 끝났고, 쓴 결과는 v1 검증기가 본다.
/// 파생물(명단·거리표)과 폴백은 <see cref="WorldCompiler"/> 가 이 파일들 위에서 만든다.
/// </summary>
internal static class MasterDataWriter
{
    /// <summary>
    /// 지운 직업이 갖는 행동. 번호를 비울 수 없어 인구 0 으로 남기는데, 허용 행동과 폴백은 있어야 로더가 받는다.
    /// </summary>
    public static readonly ImmutableArray<string> RetiredActions = ["MoveTo", "Rest", "Sleep", "Wait", "Wander"];

    private const string Comment = "`npc world build` 가 world.json 에서 만든다. 손으로 고치지 않는다.";

    private const int SecondsPerMinute = 60;

    /// <summary>파일 이름과 내용. 이름은 마스터데이터 폴더 기준이고 구분자는 <c>/</c> 다.</summary>
    public static SortedDictionary<string, string> Render(ResolvedWorld world)
    {
        var files = new SortedDictionary<string, string>(StringComparer.Ordinal)
        {
            ["world_flags.json"] = Text(Flags(world)),
            ["items.json"] = Text(Items(world)),
            ["actions.json"] = Text(Actions(world)),
            ["zones.json"] = Text(Zones(world)),
            ["pois.json"] = Text(Pois(world)),
            ["archetypes.json"] = Text(Archetypes(world)),
            ["context_buckets.json"] = Text(Buckets(world)),
            ["interrupts.json"] = Text(FromPreset("interrupts.json")),
            ["dialogue_lines.json"] = Text(FromPreset("dialogue_lines.json")),
            ["factions.json"] = Text(FromPreset("factions.json")),
            [$"{LocalizationTable.FolderName}/{LocalizationTable.DefaultLocale}.json"] = Text(Localization(world)),
        };

        foreach ((string name, string text) in PresetBase.Prompt)
        {
            files[name] = text;
        }

        return files;
    }

    /// <summary>폴백 플랜 파일. 플랜 id 는 <c>fb_&lt;직업&gt;</c> 다.</summary>
    public static string Fallbacks(ResolvedWorld world)
    {
        IEnumerable<JsonObject> active = world.Professions
            .OrderBy(p => world.Lock.CodeOf(LockSection.Professions, p.Spec.Id))
            .Select(p => Plan(p.Spec.Id, p.Spec.Goals[0], p.Fallback));

        ResolvedStep[] idle =
        [
            new("MoveTo", new JsonObject { ["poi"] = "$home" }, 300),
            new("Rest", [], 3600),
            new("Sleep", [], 7200),
        ];

        IEnumerable<JsonObject> retired = world.Lock.Retired(LockSection.Professions).Select(p => Plan(p.Key, "rest", idle));

        return Text(File("plans", active.Concat(retired)));

        static JsonObject Plan(string profession, string goal, IEnumerable<ResolvedStep> steps) => new()
        {
            ["id"] = $"fb_{profession}",
            ["archetype"] = profession,
            ["goal"] = goal,
            ["steps"] = List(steps.Select(s => new JsonObject
            {
                ["action"] = s.Action,
                ["args"] = s.Args.DeepClone(),
                ["timeout_s"] = s.TimeoutSeconds,
            })),
            ["on_step_fail"] = "skip",
            ["loop"] = true,
        };
    }

    /// <summary>세계 정의 행동의 v1 파라미터. 가리키는 장소가 있으면 <c>poi</c> 하나다.</summary>
    public static JsonObject ParametersOf(ActionSpec action) => action.Target is null
        ? []
        : new JsonObject { ["poi"] = new JsonObject { ["type"] = "poi_ref", ["required"] = true } };

    /// <summary>답을 기다리는 하한(게임 초). 예상 시간의 두 배고 1분 밑으로는 내려가지 않는다.</summary>
    public static int TimeoutOf(ActionSpec action) => Math.Max(60, action.GameMinutes * SecondsPerMinute * 2);

    // ---------------------------------------------------------------- 파일

    private static JsonObject Flags(ResolvedWorld world)
    {
        JsonObject file = FromPreset("world_flags.json");
        JsonArray flags = file["flags"]!.AsArray();
        JsonArray reserved = file["reserved_bits"]!.AsArray();

        foreach (StateSpec state in world.Document.States)
        {
            int bit = world.Lock.CodeOf(LockSection.States, state.Id);

            flags.Add(new JsonObject { ["bit"] = bit, ["id"] = state.Id, ["group"] = "world", ["desc"] = state.Desc });
            reserved.Remove(reserved.First(b => b!.GetValue<int>() == bit));
        }

        return file;
    }

    private static JsonObject Items(ResolvedWorld world)
    {
        JsonObject file = File("items", world.Items
            .OrderBy(i => world.Lock.CodeOf(LockSection.Items, i.Spec.Id))
            .Select(i => new JsonObject
            {
                ["id"] = i.Spec.Id,
                ["code"] = world.Lock.CodeOf(LockSection.Items, i.Spec.Id),
                ["category"] = i.Category,
                ["grants"] = Names(i.Grants),
                ["stack"] = i.Stack,
            }));

        file["recipes"] = List(world.Recipes.Select(r => new JsonObject
        {
            ["id"] = r.Output,
            ["workplace_type"] = WorkplaceOf(world, r),
            ["inputs"] = Slots(r.Spec.Inputs),
            ["outputs"] = Slots(r.Spec.Outputs),
            ["duration_s"] = r.Spec.GameMinutes * SecondsPerMinute,
        }));

        return file;
    }

    /// <summary>레시피를 돌리는 곳. v1 은 프롬프트에만 쓴다. 만드는 직업의 일터이고, 없으면 종류 이름이다.</summary>
    private static string WorkplaceOf(ResolvedWorld world, ResolvedRecipe recipe) =>
        world.Professions.FirstOrDefault(p => p.Recipes.Contains(recipe.Output) && !p.Workplaces.IsEmpty)?.Workplaces[0].Group
            ?? "workplace";

    private static JsonObject Actions(ResolvedWorld world) => File(
        "actions",
        world.BuiltinActions.Select(id => PresetBase.Actions[id].DeepClone().AsObject())
            .Concat(world.Document.Actions
                .OrderBy(a => world.Lock.CodeOf(LockSection.Actions, a.Id))
                .Select(a => Action(a, world.Lock.CodeOf(LockSection.Actions, a.Id)))));

    private static JsonObject Action(ActionSpec action, int code)
    {
        NpcCommandKind command = Enum.Parse<NpcCommandKind>(action.Command);
        bool moves = command == NpcCommandKind.MoveTo;
        var map = new JsonObject();

        if (action.Target is not null)
        {
            map["TargetPoi"] = "$poi";
        }

        switch (command)
        {
            case NpcCommandKind.Interact or NpcCommandKind.InventoryChange when action.Item is not null:
                map["Item"] = action.Item;
                map["Amount"] = action.Amount ?? 1;
                break;
            case NpcCommandKind.PlayAnimation:
                map["Animation"] = action.Animation;
                map["Amount"] = 1;
                break;
            case NpcCommandKind.Speak:
                map["Dialogue"] = action.Dialogue;
                break;
            case NpcCommandKind.SetVisualState:
                map["Visual"] = action.Visual ?? nameof(VisualState.Working);
                break;
        }

        // 떠나면 있던 곳의 상태가 내려간다. 내장 이동과 같은 규칙이고, 빠뜨리면 검증이 두 곳에 동시에 있다고 본다.
        IEnumerable<string> clears = moves
            ? action.Clears.Concat(AliasRegistry.Places.Select(p => p.Grants)).Distinct(StringComparer.Ordinal)
            : action.Clears;

        return new JsonObject
        {
            ["id"] = action.Id,
            ["code"] = code,
            ["category"] = command switch
            {
                NpcCommandKind.MoveTo => "movement",
                NpcCommandKind.Speak => "social",
                NpcCommandKind.InventoryChange => "items",
                _ => "misc",
            },
            ["desc"] = action.Target is null ? action.Desc : $"{action.Desc} poi 는 `{action.Target}` 이다.",
            ["params"] = ParametersOf(action),
            ["requires"] = Names(action.Requires),
            ["requires_any"] = Names(action.RequiresAny),
            ["forbids"] = Names(action.Forbids),
            ["grants"] = Names(action.Grants),
            ["clears"] = Names(clears),
            ["duration"] = moves
                ? PresetBase.Actions["MoveTo"]["duration"]!.DeepClone()
                : new JsonObject { ["kind"] = "fixed", ["base_s"] = action.GameMinutes * SecondsPerMinute, ["per_meter_s"] = 0 },
            ["cost"] = 2,
            ["default_timeout_s"] = TimeoutOf(action),
            ["emits"] = new JsonArray(new JsonObject { ["command"] = action.Command, ["priority"] = "Normal", ["map"] = map }),
            ["completes_on"] = new JsonArray(CommandResponses.For(command).Success.ToString()),
            ["fails_on"] = new JsonArray(nameof(GameEventKind.NpcActionFailed)),
        };
    }

    private static JsonObject Zones(ResolvedWorld world)
    {
        ILookup<string, string> neighbours = WorldResolver.Neighbours(world.Document);

        return File("zones", world.Document.Regions
            .OrderBy(r => world.Lock.CodeOf(LockSection.Regions, r.Id))
            .Select(r => new JsonObject
            {
                ["id"] = r.Id,
                ["code"] = world.Lock.CodeOf(LockSection.Regions, r.Id),
                ["name_key"] = $"zone.{r.Id}",
                ["adjacent"] = Names(neighbours[r.Id].Order(StringComparer.Ordinal)),
                ["default_region_state"] = "Peace",
                ["default_climate"] = "Fair",
                ["capacity"] = r.Capacity,
            }));
    }

    private static JsonObject Pois(ResolvedWorld world) => File("pois", world.Document.Regions
        .SelectMany(r => r.Places.Select(p => (Region: r.Id, Place: p)))
        .OrderBy(x => world.Lock.CodeOf(LockSection.Places, x.Place.Id))
        .Select(x =>
        {
            PlaceKind kind = AliasRegistry.Place(x.Place.Kind);

            string[] workers = [.. world.Professions.Where(p => p.Workplaces.Contains(x.Place)).Select(p => p.Spec.Id)];

            // 밭이나 장터도 일터가 될 수 있다. 검증은 `$workplace` 로 가면 AtWorkplace 가 선다고 보므로
            // 실행에서도 서게 한다.
            IEnumerable<string> grants = workers.Length > 0
                ? [kind.Grants, "AtWorkplace", .. x.Place.Grants]
                : [kind.Grants, .. x.Place.Grants];

            return new JsonObject
            {
                ["id"] = x.Place.Id,
                ["code"] = world.Lock.CodeOf(LockSection.Places, x.Place.Id),
                ["zone"] = x.Region,
                ["type"] = x.Place.Kind,
                ["subtype"] = x.Place.Group,
                ["pos"] = new JsonObject { ["x"] = x.Place.X, ["y"] = x.Place.Y, ["z"] = x.Place.Z },
                ["capacity"] = x.Place.Capacity,
                ["open_hours"] = new JsonObject
                {
                    ["from"] = x.Place.OpenHours?.From.ToString() ?? kind.OpenFrom,
                    ["to"] = x.Place.OpenHours?.To.ToString() ?? "Night",
                },
                ["grants"] = Names(grants.Distinct(StringComparer.Ordinal)),

                // 작업장은 거기서 일하는 직업만 받는다. 장터·주점처럼 누구나 가는 곳에는 적지 않는다.
                ["allowed_archetypes"] = Names(kind.Type == PoiType.Workplace ? workers : []),
                ["resources"] = Names(x.Place.Resources),
            };
        }));

    private static JsonObject Archetypes(ResolvedWorld world)
    {
        int population = world.Document.Population;

        IEnumerable<(int Code, JsonObject Node)> active = world.Professions.Select(p =>
        {
            int code = world.Lock.CodeOf(LockSection.Professions, p.Spec.Id);
            JsonObject node = Archetype(p.Spec, code, p.Actions, p.Recipes, p.Workplaces.IsEmpty ? null : p.Workplaces[0].Group);
            node["population_weight"] = WeightOf(p.Spec.Count, population);
            return (code, node);
        });

        IEnumerable<(int Code, JsonObject Node)> retired = world.Lock.Retired(LockSection.Professions).Select(p =>
        {
            var gone = new ProfessionSpec { Id = p.Key, Desc = "세계에서 지운 직업. 번호만 지킨다.", Goals = ["rest"] };
            JsonObject node = Archetype(gone, p.Value, RetiredActions, [], null);
            node["population_weight"] = 0;
            return (p.Value, node);
        });

        return File("archetypes", active.Concat(retired).OrderBy(x => x.Code).Select(x => x.Node));
    }

    private static JsonObject Archetype(
        ProfessionSpec spec, int code, ImmutableArray<string> actions, ImmutableArray<string> recipes, string? workplace)
    {
        var node = new JsonObject
        {
            ["id"] = spec.Id,
            ["code"] = code,
            ["name_key"] = $"npc.{spec.Id}",
            ["desc"] = spec.Desc ?? spec.Name ?? spec.Id,
            ["allowed_actions"] = Names(actions.Order(StringComparer.Ordinal)),
            ["home_poi_type"] = "home",
            ["workplace_poi_type"] = workplace,
            ["primary_recipes"] = Names(recipes),
            ["traits"] = new JsonObject
            {
                ["diligence"] = spec.Traits.Diligence,
                ["sociability"] = spec.Traits.Sociability,
                ["courage"] = spec.Traits.Courage,
                ["greed"] = spec.Traits.Greed,
            },
            ["default_goals"] = Names(spec.Goals),
            ["initial_inventory"] = Slots(spec.Inventory),
            ["fallback_plan"] = $"fb_{spec.Id}",
            ["combat_capable"] = spec.CombatCapable,
        };

        if (!spec.DutyHours.IsEmpty)
        {
            node["duty_hours"] = Names(spec.DutyHours.Select(t => t.ToString()));
        }

        return node;
    }

    /// <summary>
    /// 인원에서 비중을 되짚는다. v1 은 <c>ceil(비중 × 인구)</c> 로 정원을 보므로, 나눗셈의 반올림이
    /// 한 사람을 더 만들지 않게 필요하면 한 눈금 내린다. 명단 생성기는 최대잔여법이라 인원이 그대로 나온다.
    /// </summary>
    private static double WeightOf(int count, int population)
    {
        double weight = (double)count / population;

        while (Math.Ceiling(weight * population) > count)
        {
            weight = Math.BitDecrement(weight);
        }

        return weight;
    }

    private static JsonObject Buckets(ResolvedWorld world)
    {
        JsonObject file = FromPreset("context_buckets.json");
        int professions = world.Professions.Length + world.Lock.Retired(LockSection.Professions).Count();

        file["total_keys"] = professions * WorldCompiler.BucketsPerProfession;
        file["key_example"] = $"{world.Professions[0].Spec.Id}@Evening.War.Cold";

        return file;
    }

    /// <summary>화면에 보일 문구. 선언에 이름이 없으면 preset 의 문구, 그것도 없으면 id 다.</summary>
    private static JsonObject Localization(ResolvedWorld world)
    {
        JsonObject preset = PresetBase.Json($"{LocalizationTable.FolderName}/{LocalizationTable.DefaultLocale}.json");
        var text = new SortedDictionary<string, string>(StringComparer.Ordinal);

        foreach (string dialogue in PresetBase.Dialogues)
        {
            Put($"dialogue.{dialogue}", null, dialogue);
        }

        foreach (ItemSpec item in world.Document.Items)
        {
            Put($"item.{item.Id}", item.Name, item.Id);
        }

        foreach (RegionSpec region in world.Document.Regions)
        {
            Put($"zone.{region.Id}", region.Name, region.Id);
        }

        foreach (IGrouping<string, PlaceSpec> group in world.Document.Regions.SelectMany(r => r.Places).GroupBy(p => p.Group))
        {
            Put($"poi.{group.Key}", group.Select(p => p.Name).FirstOrDefault(n => n is not null), group.Key);
        }

        foreach (ProfessionSpec profession in world.Document.Professions)
        {
            Put($"npc.{profession.Id}", profession.Name, profession.Id);
        }

        foreach ((string retired, _) in world.Lock.Retired(LockSection.Professions))
        {
            Put($"npc.{retired}", null, retired);
        }

        var root = new JsonObject { ["_comment"] = new JsonArray(Comment) };

        foreach ((string key, string value) in text)
        {
            root[key] = value;
        }

        return root;

        void Put(string key, string? declared, string id) =>
            text[key] = declared ?? (preset[key] is JsonValue known ? known.GetValue<string>() : id);
    }

    // ---------------------------------------------------------------- 헬퍼

    /// <summary>
    /// preset 의 파일. <c>$schema</c> 는 뗀다 — 저장소 안의 상대 경로라 세계 폴더에서는 아무것도 가리키지 않는다.
    /// </summary>
    private static JsonObject FromPreset(string name)
    {
        JsonObject file = PresetBase.Json(name);
        file.Remove("$schema");
        file["_comment"] = new JsonArray(Comment);
        return file;
    }

    private static JsonObject File(string array, IEnumerable<JsonObject> rows) =>
        new() { ["version"] = 1, ["_comment"] = new JsonArray(Comment), [array] = List(rows) };

    private static JsonArray List(IEnumerable<JsonObject> rows) => [.. rows];

    internal static JsonArray Names(IEnumerable<string> names) => [.. names.Select(n => (JsonNode)n)];

    private static JsonArray Slots(ImmutableSortedDictionary<string, int> slots) =>
        List(slots.Select(s => new JsonObject { ["item"] = s.Key, ["count"] = s.Value }));

    internal static string Text(JsonObject node) => node.ToJsonString(WorldEnvelope.Json) + "\n";
}
