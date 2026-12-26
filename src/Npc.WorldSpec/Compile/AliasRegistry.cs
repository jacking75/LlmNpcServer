using System.Collections.Immutable;
using System.Text.Json.Nodes;
using Npc.MasterData;

namespace Npc.WorldSpec.Compile;

/// <summary>장소 종류 하나가 v1 에서 무엇인가.</summary>
/// <param name="Kind">선언의 <c>kind</c>.</param>
/// <param name="Type">v1 POI 종류.</param>
/// <param name="Grants">여기 있는 동안 서는 코어 플래그.</param>
/// <param name="OpenFrom">기본으로 여는 시간대.</param>
public readonly record struct PlaceKind(string Kind, PoiType Type, string Grants, string OpenFrom);

/// <summary>하루의 한 단계를 짧게 쓴 이름.</summary>
/// <param name="Alias">별칭.</param>
/// <param name="Action">v1 액션 id.</param>
/// <param name="Args">채워 넣는 인자.</param>
public readonly record struct StepAlias(string Alias, string Action, ImmutableArray<(string Name, string Value)> Args);

/// <summary>
/// 선언의 이름을 v1 의 이름으로 잇는 표. <b>여기 없는 이름은 풀지 않는다</b> —
/// 비슷한 것으로 짐작해 바꾸면 사용자가 적지 않은 행동이 나간다.
/// </summary>
public static class AliasRegistry
{
    /// <summary>장소의 종류.</summary>
    public static ImmutableArray<PlaceKind> Places { get; } =
    [
        new("home", PoiType.Home, "AtHome", "Night"),
        new("workplace", PoiType.Workplace, "AtWorkplace", "Dawn"),
        new("market", PoiType.Market, "AtMarket", "Dawn"),
        new("tavern", PoiType.Tavern, "AtTavern", "Dawn"),
        new("temple", PoiType.Temple, "AtTemple", "Dawn"),
        new("gate", PoiType.Gate, "AtGate", "Dawn"),
        new("field", PoiType.Field, "AtField", "Dawn"),
        new("wilderness", PoiType.Wilderness, "InWilderness", "Dawn"),
    ];

    /// <summary>행동의 별칭 → v1 액션 id. v1 id 를 그대로 적어도 된다.</summary>
    public static ImmutableArray<(string Alias, string Action)> Actions { get; } =
    [
        ("move", "MoveTo"), ("follow", "Follow"), ("wander", "Wander"), ("flee", "Flee"), ("patrol", "Patrol"),
        ("work", "Work"), ("gather", "Gather"), ("mine", "Mine"), ("farm", "Farm"), ("fish", "Fish"),
        ("craft", "Craft"), ("cook", "Cook"), ("repair", "Repair"),
        ("talk", "Talk"), ("trade", "Trade"), ("greet", "Greet"), ("gossip", "Gossip"), ("pray", "Pray"), ("perform", "Perform"),
        ("eat", "Eat"), ("drink", "Drink"), ("sleep", "Sleep"), ("rest", "Rest"), ("bathe", "Bathe"),
        ("attack", "Attack"), ("defend", "Defend"), ("guard", "Guard"), ("call_for_help", "CallForHelp"), ("retreat", "Retreat"),
        ("pick_up", "PickUp"), ("drop", "Drop"), ("store", "Store"), ("withdraw", "Withdraw"), ("equip", "Equip"),
        ("wait", "Wait"), ("observe", "Observe"), ("emote", "Emote"),
    ];

    /// <summary>폴백에만 쓰는 짧은 단계. 나머지 단계는 행동의 별칭을 그대로 쓴다.</summary>
    public static ImmutableArray<StepAlias> Steps { get; } =
    [
        new("go_home", "MoveTo", [("poi", "$home")]),
        new("go_work", "MoveTo", [("poi", "$workplace")]),
        new("go_market", "MoveTo", [("poi", "$market")]),
        new("go_tavern", "MoveTo", [("poi", "$tavern")]),
        new("go_temple", "MoveTo", [("poi", "$temple")]),
        new("go_gate", "MoveTo", [("poi", "$gate")]),
        new("go_field", "MoveTo", [("poi", "$nearest_field")]),
    ];

    /// <summary>장소 종류를 찾는다. 구조 검사를 지난 이름만 온다.</summary>
    public static PlaceKind Place(string kind) => Places.First(p => string.Equals(p.Kind, kind, StringComparison.Ordinal));

    /// <summary>행동의 v1 id. 모르는 이름이면 null.</summary>
    public static string? ActionOf(string name)
    {
        foreach ((string alias, string action) in Actions)
        {
            if (string.Equals(alias, name, StringComparison.Ordinal) || string.Equals(action, name, StringComparison.Ordinal))
            {
                return action;
            }
        }

        return null;
    }

    /// <summary>v1 액션 id 의 별칭. 내장 액션이 아니면 그 이름 그대로다.</summary>
    public static string AliasOf(string action)
    {
        foreach ((string alias, string id) in Actions)
        {
            if (string.Equals(id, action, StringComparison.Ordinal))
            {
                return alias;
            }
        }

        return action;
    }

    /// <summary>짧은 단계를 푼다. 표에 없으면 null.</summary>
    public static (string Action, JsonObject Args)? StepOf(string name)
    {
        foreach (StepAlias step in Steps)
        {
            if (string.Equals(step.Alias, name, StringComparison.Ordinal))
            {
                return (step.Action, new JsonObject(step.Args.Select(a => KeyValuePair.Create(a.Name, (JsonNode?)a.Value))));
            }
        }

        return null;
    }
}
