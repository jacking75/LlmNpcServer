using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Nodes;
using Npc.Contracts;
using Npc.Core;
using Npc.Core.Plan;
using Npc.MasterData;
using Npc.WorldSpec.Diagnostics;
using Npc.WorldSpec.Locking;
using Npc.WorldSpec.Spec;

namespace Npc.WorldSpec.Compile;

/// <summary>
/// 선언의 이름을 풀고, v1 이 받지 못하는 것을 걸러낸다. 걸린 것을 모아 두고 계속 본다 —
/// 고칠 것이 다섯이면 다섯을 한 번에 보인다.
/// </summary>
internal sealed class WorldResolver
{
    /// <summary>행동의 상한. 넘으면 v1 의 프롬프트와 카탈로그가 받지 않는다.</summary>
    public const int MaxActions = 40;

    /// <summary>
    /// 아직 만들지 않은 기능. <b>켜져 있으면 실패한다</b> — 무시하면 적은 것이 듣지 않는 이유를 알 수 없다.
    /// 기능을 만든 사람이 여기서 한 줄을 지운다.
    /// </summary>
    private static readonly (string Code, string Name, Func<SimulationSpec, bool> Enabled)[] s_unsupported =
    [
        ("W502", "social", s => s.Social),
        ("W503", "history", s => s.History),
    ];

    private static readonly ImmutableDictionary<string, string> s_categoryGrants = new Dictionary<string, string>
    {
        ["raw"] = "HasRawMaterial",
        ["product"] = "HasProduct",
        ["food"] = "HasFood",
        ["drink"] = "HasWater",
        ["tool"] = "HasTool",
        ["weapon"] = "HasWeapon",
        ["currency"] = "HasCoin",
    }.ToImmutableDictionary(StringComparer.Ordinal);

    private readonly WorldSource _source;
    private readonly WorldSpecDocument _doc;
    private readonly DiagnosticBag _bag;
    private readonly PlaceSpec[] _places;
    private readonly HashSet<string> _itemIds;
    private readonly Dictionary<string, string> _recipeOutputs = new(StringComparer.Ordinal);
    private readonly HashSet<string> _placeFlags = new(StringComparer.Ordinal);
    private readonly HashSet<string> _itemFlags = new(StringComparer.Ordinal);

    private WorldResolver(WorldSource source, DiagnosticBag bag)
    {
        _source = source;
        _doc = source.Document;
        _bag = bag;
        _places = [.. _doc.Regions.SelectMany(r => r.Places)];
        _itemIds = [.. _doc.Items.Select(i => i.Id)];
    }

    /// <summary>이름을 푼다. 하나라도 걸리면 null 이고 이유는 <paramref name="bag"/> 에 있다.</summary>
    public static ResolvedWorld? Resolve(WorldSource source, WorldLock @lock, DiagnosticBag bag)
    {
        var resolver = new WorldResolver(source, bag);
        int before = bag.Items.Count(d => d.Severity == DiagnosticSeverity.Error);
        ResolvedWorld world = resolver.Run(@lock);

        return bag.Items.Count(d => d.Severity == DiagnosticSeverity.Error) == before ? world : null;
    }

    private ResolvedWorld Run(WorldLock @lock)
    {
        CheckUnsupported(_source, _bag);
        CheckRegions();
        CheckStates();
        CheckPlaces();

        ImmutableArray<ResolvedRecipe> recipes = ResolveRecipes();
        ImmutableArray<ResolvedItem> items = ResolveItems();
        CheckActions(items);
        ImmutableArray<ResolvedProfession> professions = [.. _doc.Professions.Select(ResolveProfession)];
        CheckRaisedStates();
        CheckCapacity(professions);

        return new ResolvedWorld(_source, @lock, items, recipes, professions, UsedActions(professions))
        {
            Simulation = EconomyCompiler.Compile(_source, recipes, _bag),
        };
    }

    // ---------------------------------------------------------------- 구역 · 상태 · 장소

    /// <summary>아직 없는 기능을 켰는가. 들여온 v1 세계도 같은 목록을 본다.</summary>
    internal static void CheckUnsupported(WorldSource source, DiagnosticBag bag)
    {
        foreach ((string code, string name, Func<SimulationSpec, bool> enabled) in s_unsupported)
        {
            if (enabled(source.Document.Simulation))
            {
                string pointer = $"/simulation/{name}";
                bag.Error(code, pointer, $"`simulation.{name}` 은 아직 없다.", line: source.LineOf(pointer));
            }
        }
    }

    private void CheckRegions()
    {
        string[] names = [.. _doc.Regions.Select(r => r.Id)];

        for (int r = 0; r < _doc.Regions.Length; r++)
        {
            for (int a = 0; a < _doc.Regions[r].Adjacent.Length; a++)
            {
                string adjacent = _doc.Regions[r].Adjacent[a];

                if (!names.Contains(adjacent, StringComparer.Ordinal))
                {
                    Unknown("W206", $"/regions/{r}/adjacent/{a}", "구역", adjacent, names);
                }
            }
        }

        ILookup<string, string> neighbours = Neighbours(_doc);
        var seen = new HashSet<string>(StringComparer.Ordinal) { names[0] };
        var queue = new Queue<string>(seen);

        while (queue.TryDequeue(out string? current))
        {
            foreach (string next in neighbours[current].Where(seen.Add))
            {
                queue.Enqueue(next);
            }
        }

        for (int r = 0; r < names.Length; r++)
        {
            if (!seen.Contains(names[r]))
            {
                Error("W206", $"/regions/{r}", $"구역 '{names[r]}' 으로 가는 길이 없다.",
                    $"`adjacent` 에 맞닿은 구역을 적는다. 한쪽에만 적어도 된다 (예: `\"adjacent\": [\"{names[0]}\"]`).", "V11");
            }
        }
    }

    /// <summary>맞닿은 구역. 한쪽에만 적었어도 양쪽으로 본다.</summary>
    public static ILookup<string, string> Neighbours(WorldSpecDocument document) => document.Regions
        .SelectMany(r => r.Adjacent.SelectMany(a => new[] { (From: r.Id, To: a), (From: a, To: r.Id) }))
        .Where(p => p.From != p.To)
        .Distinct()
        .ToLookup(p => p.From, p => p.To, StringComparer.Ordinal);

    private void CheckStates()
    {
        for (int s = 0; s < _doc.States.Length; s++)
        {
            if (PresetBase.Flags.ContainsKey(_doc.States[s].Id))
            {
                Error("W305", $"/states/{s}/id", $"상태 '{_doc.States[s].Id}' 은 이미 내장돼 있다.",
                    "선언에서 지우고 그대로 쓴다. 뜻이 다르면 다른 이름을 준다.");
            }
        }
    }

    private void CheckPlaces()
    {
        for (int r = 0; r < _doc.Regions.Length; r++)
        {
            for (int p = 0; p < _doc.Regions[r].Places.Length; p++)
            {
                PlaceSpec place = _doc.Regions[r].Places[p];
                string pointer = $"/regions/{r}/places/{p}";

                CheckGrants(place.Grants, $"{pointer}/grants", _placeFlags);

                // 이름 하나가 장소와 남의 묶음을 같이 가리키면 직업이 어디로 가는지 정해지지 않는다. CheckCapacity 도 이것에 기댄다.
                if (_places.Any(other => other.Group == place.Id && other.Group != place.Group))
                {
                    Error("W109", $"{pointer}/id", $"장소 '{place.Id}' 의 이름이 다른 장소의 `type` 과 같다.");
                }

                for (int i = 0; i < place.Resources.Length; i++)
                {
                    RequireItem(place.Resources[i], $"{pointer}/resources/{i}");
                }
            }
        }

        _placeFlags.UnionWith(AliasRegistry.Places.Select(p => p.Grants));
    }

    private void CheckGrants(ImmutableArray<string> grants, string pointer, HashSet<string> into)
    {
        for (int g = 0; g < grants.Length; g++)
        {
            if (!RequireState(grants[g], $"{pointer}/{g}"))
            {
                continue;
            }

            if (PresetBase.IsEngineOwned(grants[g]))
            {
                Error("W410", $"{pointer}/{g}", $"상태 '{grants[g]}' 은 엔진이 세우고 내린다. 장소나 아이템이 세울 수 없다.");
                continue;
            }

            into.Add(grants[g]);
        }
    }

    // ---------------------------------------------------------------- 레시피 · 아이템

    private ImmutableArray<ResolvedRecipe> ResolveRecipes()
    {
        var recipes = ImmutableArray.CreateBuilder<ResolvedRecipe>();

        for (int r = 0; r < _doc.Recipes.Length; r++)
        {
            RecipeSpec recipe = _doc.Recipes[r];

            foreach (string item in recipe.Inputs.Keys)
            {
                RequireItem(item, $"/recipes/{r}/inputs/{item}");
            }

            foreach (string item in recipe.Outputs.Keys)
            {
                RequireItem(item, $"/recipes/{r}/outputs/{item}");
            }

            if (recipe.Outputs.Count != 1)
            {
                Error("W306", $"/recipes/{r}/outputs", $"레시피 '{recipe.Id}' 의 결과가 {recipe.Outputs.Count}가지다. 한 가지여야 한다.");
                continue;
            }

            string output = recipe.Outputs.Keys.First();

            if (recipes.FirstOrDefault(other => other.Output == output) is { } twin)
            {
                Error("W306", $"/recipes/{r}/outputs/{output}", $"'{output}' 을 만드는 레시피가 이미 있다 ('{twin.Spec.Id}').");
                continue;
            }

            _recipeOutputs[recipe.Id] = output;
            recipes.Add(new ResolvedRecipe(recipe, output));
        }

        return recipes.ToImmutable();
    }

    private ImmutableArray<ResolvedItem> ResolveItems()
    {
        var items = ImmutableArray.CreateBuilder<ResolvedItem>();
        HashSet<string> outputs = [.. _doc.Recipes.SelectMany(r => r.Outputs.Keys)];
        HashSet<string> inputs = [.. _doc.Recipes.SelectMany(r => r.Inputs.Keys)];

        for (int i = 0; i < _doc.Items.Length; i++)
        {
            ItemSpec item = _doc.Items[i];
            JsonObject? known = PresetBase.Items.GetValueOrDefault(item.Id);
            string? knownCategory = known?["category"]!.GetValue<string>();

            // 적은 것 → preset 이 아는 것 → 레시피에서의 자리. 어느 것도 아니면 묻는다.
            string? category = item.Category
                ?? knownCategory
                ?? (outputs.Contains(item.Id) ? "product" : inputs.Contains(item.Id) ? "raw" : null)
                ?? (item.Grants is null ? null : "product");

            if (category is null)
            {
                Error("W202", $"/items/{i}", $"아이템 '{item.Id}' 의 갈래를 알 수 없다.",
                    $"`category` 를 적는다: {string.Join(" · ", WorldShape.ItemCategories)}.");
                continue;
            }

            if (item.Grants is { } declared)
            {
                CheckGrants(declared, $"/items/{i}/grants", _itemFlags);
            }

            ImmutableArray<string> grants = item.Grants
                ?? (category == knownCategory
                    ? [.. known!["grants"]?.AsArray().Select(g => g!.GetValue<string>()) ?? []]
                    : [s_categoryGrants[category]]);

            _itemFlags.UnionWith(grants);
            items.Add(new ResolvedItem(item, category, grants, item.StackLimit ?? known?["stack"]?.GetValue<int>() ?? 99));
        }

        // 인벤토리가 바뀌면 아이템의 상태를 전부 다시 계산하고, 도착하면 장소의 상태를 갈아 끼운다.
        // 둘이 한 상태를 맡으면 서로의 값을 지운다.
        for (int i = 0; i < _doc.Items.Length; i++)
        {
            ImmutableArray<string> grants = _doc.Items[i].Grants ?? [];

            for (int g = 0; g < grants.Length; g++)
            {
                if (_placeFlags.Contains(grants[g]))
                {
                    Error("W407", $"/items/{i}/grants/{g}", $"상태 '{grants[g]}' 을 아이템과 장소가 함께 세운다.");
                }
            }
        }

        return items.ToImmutable();
    }

    // ---------------------------------------------------------------- 행동

    private void CheckActions(ImmutableArray<ResolvedItem> items)
    {
        for (int a = 0; a < _doc.Actions.Length; a++)
        {
            ActionSpec action = _doc.Actions[a];
            string pointer = $"/actions/{a}";

            if (AliasRegistry.ActionOf(action.Id) is not null || AliasRegistry.StepOf(action.Id) is not null)
            {
                Error("W305", $"{pointer}/id", $"행동 '{action.Id}' 은 이미 내장돼 있다.",
                    "선언에서 지우고 내장 행동을 쓴다. 하는 일이 다르면 다른 이름을 준다.");
            }

            foreach ((string field, ImmutableArray<string> states) in new[]
            {
                ("requires", action.Requires), ("requiresAny", action.RequiresAny), ("forbids", action.Forbids),
                ("grants", action.Grants), ("clears", action.Clears),
            })
            {
                for (int s = 0; s < states.Length; s++)
                {
                    RequireState(states[s], $"{pointer}/{field}/{s}");
                }
            }

            if (action.Item is { } item)
            {
                RequireItem(item, $"{pointer}/item");
            }

            if (action.Dialogue is { } dialogue && !PresetBase.Dialogues.Contains(dialogue))
            {
                Error("W207", $"{pointer}/dialogue", $"대사 주제 '{dialogue}' 가 없다.",
                    $"{Suggest.Phrase(dialogue, PresetBase.Dialogues)}고를 수 있는 것: {string.Join(" · ", PresetBase.Dialogues)}.");
            }

            string? missing = Enum.Parse<NpcCommandKind>(action.Command) switch
            {
                NpcCommandKind.MoveTo when action.Target is null => "target",
                NpcCommandKind.InventoryChange when action.Item is null => "item",
                NpcCommandKind.InventoryChange when action.Amount is null => "amount",
                NpcCommandKind.Interact when action.Target is null && action.Item is null => "target",
                NpcCommandKind.PlayAnimation when action.Animation is null => "animation",
                NpcCommandKind.Speak when action.Dialogue is null => "dialogue",
                _ => null,
            };

            if (missing is not null)
            {
                Error("W207", pointer, $"행동 '{action.Id}' 의 명령 `{action.Command}` 에는 `{missing}` 이 있어야 한다.", $"`{missing}` 을 적는다.");
            }

            if (action.Target is { } target)
            {
                RequirePlaceFor(target, $"{pointer}/target", $"행동 '{action.Id}'", workplace: null);
            }

            CheckEffects(action, action.Grants, raise: true, $"{pointer}/grants", items);
            CheckEffects(action, action.Clears, raise: false, $"{pointer}/clears", items);
        }
    }

    /// <summary>
    /// 행동이 적은 효과를 그 명령이 정말 일으키는가. 런타임은 <c>grants</c> 를 적용하지 않고 게임의 이벤트를 기다린다 —
    /// 가진 것이 바뀌거나 도착했을 때다. 플랜 검증은 적힌 것을 믿으므로, 여기서 말해 주지 않으면 검증은 지나고 실행에서
    /// 다음 행동이 조용히 건너뛰어진다. 연결한 게임이 스스로 그 이벤트를 보낼 수는 있어서 오류가 아니라 경고다.
    /// </summary>
    private void CheckEffects(
        ActionSpec action, ImmutableArray<string> states, bool raise, string pointer, ImmutableArray<ResolvedItem> items)
    {
        bool gives = action.Command == nameof(NpcCommandKind.Interact) || action.Amount > 0;
        bool holds = action.Command is nameof(NpcCommandKind.InventoryChange) or nameof(NpcCommandKind.Interact) && gives == raise;

        for (int s = 0; s < states.Length; s++)
        {
            string state = states[s];
            bool happens = _placeFlags.Contains(state)
                ? action.Command == nameof(NpcCommandKind.MoveTo)
                : holds && items.Any(i => i.Spec.Id == action.Item && i.Grants.Contains(state));

            if (!happens && _doc.States.Any(d => d.Id == state))
            {
                _bag.Warn("W411", $"{pointer}/{s}",
                    $"행동 '{action.Id}' 이 상태 '{state}' 을 {(raise ? "세운다" : "내린다")}고 적었지만 명령 `{action.Command}` 은 그것을 {(raise ? "세우지" : "내리지")} 않는다.",
                    line: _source.LineOf($"{pointer}/{s}"));
            }
        }
    }

    private ImmutableArray<string> UsedActions(ImmutableArray<ResolvedProfession> professions)
    {
        // 쓰는 것만 카탈로그에 싣는다. 40개 가운데 자리를 남겨 두려는 것이다.
        HashSet<string> used =
        [
            .. professions.SelectMany(p => p.Actions).Where(PresetBase.Actions.ContainsKey),
            .. CoreVocabulary.Actions,
            .. PresetBase.InterruptActions,
            .. MasterDataWriter.RetiredActions,
        ];

        int total = used.Count + _doc.Actions.Length;

        if (total > MaxActions)
        {
            Error("W302", "/actions",
                $"행동이 {total}개다. 한 세계에 {MaxActions}개까지다 (쓰는 내장 행동 {used.Count}개 + 이 세계의 행동 {_doc.Actions.Length}개).");
        }

        return [.. used.OrderBy(id => PresetBase.Actions[id]["code"]!.GetValue<int>())];
    }

    private ImmutableArray<string> RequiresOf(string action) =>
        PresetBase.Actions.TryGetValue(action, out JsonObject? builtin)
            ? [.. builtin["requires"]!.AsArray().Select(f => f!.GetValue<string>())]
            : _doc.Actions.First(a => a.Id == action).Requires;

    // ---------------------------------------------------------------- 직업

    private ResolvedProfession ResolveProfession(ProfessionSpec profession, int index)
    {
        string pointer = $"/professions/{index}";
        var actions = ImmutableArray.CreateBuilder<string>();

        for (int a = 0; a < profession.AllowedActions.Length; a++)
        {
            string name = profession.AllowedActions[a];

            if (ActionOf(name) is not { } action)
            {
                Unknown("W204", $"{pointer}/allowedActions/{a}", "행동", name, ActionNames());
                continue;
            }

            if (!actions.Contains(action))
            {
                actions.Add(action);
            }

            if (RequiresOf(action).Contains(nameof(WorldFlags.OnDuty)) && profession.DutyHours.IsEmpty)
            {
                Error("W307", $"{pointer}/allowedActions/{a}", $"직업 '{profession.Id}' 에 근무 시간이 없어 '{name}' 을 할 수 없다.",
                    null, "V12");
            }

            RequireLiteralItems(action, name, $"{pointer}/allowedActions/{a}");
        }

        var recipes = ImmutableArray.CreateBuilder<string>();

        for (int r = 0; r < profession.Recipes.Length; r++)
        {
            if (_recipeOutputs.TryGetValue(profession.Recipes[r], out string? output))
            {
                recipes.Add(output);
            }
            else if (!_doc.Recipes.Any(known => known.Id == profession.Recipes[r]))
            {
                Unknown("W203", $"{pointer}/recipes/{r}", "레시피", profession.Recipes[r], _doc.Recipes.Select(known => known.Id));
            }
        }

        foreach (string item in profession.Inventory.Keys)
        {
            RequireItem(item, $"{pointer}/inventory/{item}");
        }

        ImmutableArray<PlaceSpec> homes = PlacesFor(profession.Home, $"{pointer}/home", home: true);
        ImmutableArray<PlaceSpec> workplaces =
            profession.Workplace is { } workplace ? PlacesFor(workplace, $"{pointer}/workplace", home: false) : [];

        if (profession.Fallback.Length is < 3 or > 10)
        {
            Error("W304", $"{pointer}/fallback", $"직업 '{profession.Id}' 의 하루가 {profession.Fallback.Length}단계다. 3~10 단계여야 한다.");
        }

        var steps = ImmutableArray.CreateBuilder<ResolvedStep>();

        for (int s = 0; s < profession.Fallback.Length; s++)
        {
            if (ResolveStep(profession, recipes, actions, profession.Fallback[s], $"{pointer}/fallback/{s}") is { } step)
            {
                steps.Add(step);
            }
        }

        return new ResolvedProfession(
            profession, actions.ToImmutable(), recipes.ToImmutable(), homes, workplaces, steps.ToImmutable());
    }

    private ImmutableArray<PlaceSpec> PlacesFor(string name, string pointer, bool home)
    {
        ImmutableArray<PlaceSpec> found = [.. _places.Where(p => p.Answers(name))];
        string what = home ? "집" : "일터";

        if (found.IsEmpty)
        {
            Unknown("W201", pointer, what, name, _places.Where(p => p.Kind == "home" == home).SelectMany(p => new[] { p.Id, p.Group }));
            return [];
        }

        if (found.Any(p => p.Kind == "home" != home))
        {
            Error("W401", pointer, home ? $"'{name}' 은 집이 아니다." : $"'{name}' 은 집이라 일터로 쓸 수 없다.",
                home ? "`kind` 가 `home` 인 장소나 그 묶음(`type`)을 적는다." : "`kind` 가 `home` 이 아닌 장소나 그 묶음(`type`)을 적는다.");
            return [];
        }

        return found;
    }

    // ---------------------------------------------------------------- 하루

    private ResolvedStep? ResolveStep(
        ProfessionSpec profession,
        ImmutableArray<string>.Builder recipes,
        ImmutableArray<string>.Builder allowed,
        FallbackStepSpec step,
        string pointer)
    {
        (string Action, JsonObject Args)? shorthand = AliasRegistry.StepOf(step.Action);
        string? action = shorthand?.Action ?? ActionOf(step.Action);
        string actionPointer = step.IsShort ? pointer : $"{pointer}/action";

        if (action is null)
        {
            Unknown("W204", actionPointer, "행동", step.Action, ActionNames().Concat(AliasRegistry.Steps.Select(s => s.Alias)));
            return null;
        }

        if (!allowed.Contains(action))
        {
            Error("W409", actionPointer, $"직업 '{profession.Id}' 에 허용하지 않은 행동 '{step.Action}' 이 하루에 있다.",
                $"`allowedActions` 에 `{AliasRegistry.AliasOf(action)}` 을 더하거나 이 단계를 뺀다.", "V8");
        }

        JsonObject args = shorthand?.Args ?? [];
        JsonObject parameters = ParametersOf(action);

        foreach ((string name, JsonElement value) in step.Args ?? ImmutableSortedDictionary<string, JsonElement>.Empty)
        {
            string argPointer = $"{pointer}/args/{name}";

            if (parameters[name] is not JsonObject parameter)
            {
                Error("W207", argPointer, $"행동 '{step.Action}' 에는 인자 '{name}' 이 없다.",
                    parameters.Count == 0
                        ? "이 행동은 인자를 받지 않는다."
                        : $"{Suggest.Phrase(name, parameters.Select(p => p.Key))}받는 인자: {string.Join(" · ", parameters.Select(p => p.Key))}.");
                continue;
            }

            args[name] = ResolveArg(parameter["type"]!.GetValue<string>(), name, value, argPointer);
        }

        foreach ((string name, JsonNode? parameter) in parameters)
        {
            if (args.ContainsKey(name) || parameter!["required"]?.GetValue<bool>() != true)
            {
                continue;
            }

            if (name == "recipe" && recipes.Count > 0)
            {
                args[name] = PlanTable.PrimarySymbol;
            }
            else if (_doc.Actions.FirstOrDefault(a => a.Id == action) is { Target: { } target } && name == "poi")
            {
                args[name] = target;
            }
            else
            {
                Error("W207", pointer, $"행동 '{step.Action}' 에는 인자 '{name}' 이 있어야 한다.",
                    $"자세히 쓴다: `{{ \"action\": \"{step.Action}\", \"args\": {{ \"{name}\": … }} }}`.");
            }
        }

        foreach ((string name, JsonNode? parameter) in parameters)
        {
            if (parameter!["type"]!.GetValue<string>() is "poi_ref" or "route" && args[name] is JsonValue symbol)
            {
                RequirePlaceFor(
                    symbol.ToString(), step.Args?.ContainsKey(name) == true ? $"{pointer}/args/{name}" : pointer,
                    $"직업 '{profession.Id}'", workplace: profession.Workplace is not null);
            }
        }

        return new ResolvedStep(action, args, step.TimeoutSeconds ?? TimeoutOf(action));
    }

    private JsonNode? ResolveArg(string type, string name, JsonElement value, string pointer)
    {
        string? text = value.ValueKind == JsonValueKind.String ? value.GetString() : null;

        if (type == "item_ref" && text is not null && text != PlanTable.PrimarySymbol)
        {
            if (_recipeOutputs.TryGetValue(text, out string? output))
            {
                return output;
            }

            if (name == "recipe" && !_recipeOutputs.ContainsValue(text))
            {
                Unknown("W203", pointer, "레시피", text, _doc.Recipes.Select(r => r.Id));
            }
            else
            {
                RequireItem(text, pointer);
            }
        }
        else if (type == "npc_ref" && text?.StartsWith("nearest:", StringComparison.Ordinal) == true)
        {
            string profession = text["nearest:".Length..];

            if (!_doc.Professions.Any(p => p.Id == profession))
            {
                Unknown("W207", pointer, "직업", profession, _doc.Professions.Select(p => p.Id));
            }
        }

        return JsonNode.Parse(value.GetRawText());
    }

    /// <summary>그 역할을 맡을 장소가 있는가.</summary>
    /// <param name="workplace">직업에 일터가 있는가. 직업과 무관하면 null.</param>
    private void RequirePlaceFor(string symbol, string pointer, string who, bool? workplace)
    {
        if (!PoiSymbols.Names.Skip(1).Contains(symbol, StringComparer.Ordinal))
        {
            Error("W207", pointer, $"'{symbol}' 은 장소의 역할이 아니다.",
                $"장소의 이름이 아니라 역할을 적는다: {string.Join(" · ", PoiSymbols.Names.Skip(1))}. 어느 곳인지는 NPC 마다 실행할 때 정해진다.");
            return;
        }

        bool found = symbol switch
        {
            "$workplace" => workplace ?? _doc.Professions.Any(p => p.Workplace is not null),
            "$market" => Any("market"),
            "$tavern" => Any("tavern"),
            "$temple" => Any("temple"),
            "$gate" => Any("gate"),
            "$nearest_field" => Any("field"),
            _ => true,
        };

        if (!found)
        {
            Error("W401", pointer, symbol == "$workplace" ? $"{who} 에 일터가 없어 `{symbol}` 로 갈 수 없다." : $"{who} 이 갈 `{symbol}` 이 세계에 없다.",
                symbol == "$workplace" ? "직업에 `workplace` 를 적는다." : $"`kind` 가 `{symbol.TrimStart('$').Replace("nearest_", string.Empty, StringComparison.Ordinal)}` 인 장소를 더하거나 다른 역할을 적는다.");
        }

        bool Any(string kind) => _places.Any(p => p.Kind == kind);
    }

    private JsonObject ParametersOf(string action) =>
        PresetBase.Actions.TryGetValue(action, out JsonObject? builtin)
            ? builtin["params"]!.AsObject()
            : MasterDataWriter.ParametersOf(_doc.Actions.First(a => a.Id == action));

    private int TimeoutOf(string action) =>
        PresetBase.Actions.TryGetValue(action, out JsonObject? builtin)
            ? builtin["default_timeout_s"]!.GetValue<int>()
            : MasterDataWriter.TimeoutOf(_doc.Actions.First(a => a.Id == action));

    // ---------------------------------------------------------------- 상태 · 정원

    /// <summary>
    /// 선언한 상태마다 세우는 것이 있는가. 행동의 <c>grants</c> 는 기대일 뿐 실제로 세우지 않는다 —
    /// 세우는 것이 없으면 플랜은 검증을 지나고 실행에서는 영영 성립하지 않는다.
    /// </summary>
    private void CheckRaisedStates()
    {
        for (int s = 0; s < _doc.States.Length; s++)
        {
            if (!_itemFlags.Contains(_doc.States[s].Id) && !_placeFlags.Contains(_doc.States[s].Id))
            {
                Error("W406", $"/states/{s}", $"상태 '{_doc.States[s].Id}' 을 세우는 아이템이나 장소가 없다.");
            }
        }
    }

    /// <summary>
    /// 정원. 직업이 가리키는 묶음마다, 그 안에서만 살 수 있는 사람이 자리보다 많은지 본다. 묶음은 이름 하나이거나
    /// <c>type</c> 전체라 서로 겹치지 않거나 한쪽이 다른 쪽을 품는다. 그래서 묶음마다 보는 것으로 충분하다.
    /// </summary>
    private void CheckCapacity(ImmutableArray<ResolvedProfession> professions)
    {
        Check("W403", "home", "살", p => p.Homes);
        Check("W402", "workplace", "일할", p => p.Workplaces);

        void Check(string code, string field, string verb, Func<ResolvedProfession, ImmutableArray<PlaceSpec>> places)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);

            for (int i = 0; i < professions.Length; i++)
            {
                ImmutableArray<PlaceSpec> group = places(professions[i]);
                string name = (field == "home" ? professions[i].Spec.Home : professions[i].Spec.Workplace) ?? string.Empty;

                if (group.IsEmpty || !seen.Add(name))
                {
                    continue;
                }

                HashSet<string> ids = [.. group.Select(p => p.Id)];
                ResolvedProfession[] inside =
                    [.. professions.Where(p => !places(p).IsEmpty && places(p).All(place => ids.Contains(place.Id)))];
                int need = inside.Sum(p => p.Spec.Count);
                int have = group.Sum(p => p.Capacity);

                if (need > have)
                {
                    Error(code, $"/professions/{i}/{field}",
                        $"'{name}' 에 {verb} 자리가 {have}인데 {string.Join(" · ", inside.Select(p => $"{p.Spec.Id} {p.Spec.Count}"))} 로 {need}명이다.",
                        null, "V10");
                }
            }
        }
    }

    // ---------------------------------------------------------------- 헬퍼

    private string? ActionOf(string name) =>
        AliasRegistry.ActionOf(name) ?? _doc.Actions.FirstOrDefault(a => a.Id == name)?.Id;

    private IEnumerable<string> ActionNames() => AliasRegistry.Actions.Select(a => a.Alias).Concat(_doc.Actions.Select(a => a.Id));

    /// <summary>내장 행동이 정해진 아이템을 쓰면 그 아이템이 세계에 있어야 한다 (<c>fish</c> → <c>raw_fish</c>).</summary>
    private void RequireLiteralItems(string action, string name, string pointer)
    {
        if (!PresetBase.Actions.TryGetValue(action, out JsonObject? builtin))
        {
            return;
        }

        foreach (JsonNode? emit in builtin["emits"]!.AsArray())
        {
            if (emit!["map"]?["Item"] is JsonValue value && value.ToString() is { } item
                && !item.StartsWith('$') && !_itemIds.Contains(item))
            {
                Error("W202", pointer, $"행동 '{name}' 이 쓰는 아이템 '{item}' 이 없다.", $"`items` 에 `{item}` 을 더한다.");
            }
        }
    }

    private bool RequireState(string state, string pointer)
    {
        if (PresetBase.Flags.ContainsKey(state) || _doc.States.Any(s => s.Id == state))
        {
            return true;
        }

        Unknown("W205", pointer, "상태", state, PresetBase.Flags.Keys.Concat(_doc.States.Select(s => s.Id)));
        return false;
    }

    private void RequireItem(string item, string pointer)
    {
        if (!_itemIds.Contains(item))
        {
            Unknown("W202", pointer, "아이템", item, _itemIds);
        }
    }

    private void Unknown(string code, string pointer, string what, string name, IEnumerable<string> candidates)
    {
        string suggestion = Suggest.Phrase(name, candidates);

        Error(code, pointer, $"{what} '{name}' 이 없다.", suggestion.Length == 0 ? null : suggestion + DiagnosticCatalog.Get(code).Hint);
    }

    private void Error(string code, string pointer, string message, string? hint = null, params string[] related) =>
        _bag.Error(code, pointer, message, hint, _source.LineOf(pointer), related);
}
