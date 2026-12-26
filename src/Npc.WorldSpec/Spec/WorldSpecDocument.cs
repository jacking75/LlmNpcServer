using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Serialization;
using Npc.Core;

namespace Npc.WorldSpec.Spec;

/// <summary>
/// 읽어 들인 <c>world.json</c>. 항목의 뜻은 <c>world.schema.json</c> 의 설명이 전문이다.
/// 배열의 순서는 파일에 적힌 순서다 — 진단의 JSON Pointer 가 첨자를 쓴다.
/// </summary>
public sealed record WorldSpecDocument
{
    public int SchemaVersion { get; init; }

    public WorldHead World { get; init; } = new();

    public ImportSpec? Import { get; init; }

    public ImmutableArray<RegionSpec> Regions { get; init; } = [];

    public ImmutableArray<StateSpec> States { get; init; } = [];

    public ImmutableArray<ItemSpec> Items { get; init; } = [];

    public ImmutableArray<RecipeSpec> Recipes { get; init; } = [];

    public ImmutableArray<ActionSpec> Actions { get; init; } = [];

    public ImmutableArray<ProfessionSpec> Professions { get; init; } = [];

    public SimulationSpec Simulation { get; init; } = new();

    /// <summary>독립 세계의 경제 규칙. 적지 않았으면 null 이다.</summary>
    public EconomySpec? Economy { get; init; }

    public LlmSpec Llm { get; init; } = new();

    /// <summary>NPC 수.</summary>
    [JsonIgnore]
    public int Population => Professions.Sum(p => p.Count);
}

/// <summary>세계의 이름과 시간.</summary>
public sealed record WorldHead
{
    public string Id { get; init; } = string.Empty;

    public int Seed { get; init; } = 42;

    public TimeSpec Time { get; init; } = new();
}

/// <summary>게임 시간.</summary>
public sealed record TimeSpec
{
    public int InitialHour { get; init; } = 7;

    public int Scale { get; init; } = 60;
}

/// <summary>v1 마스터데이터를 원천으로 쓰는 세계.</summary>
public sealed record ImportSpec
{
    public string Kind { get; init; } = string.Empty;

    public string Masterdata { get; init; } = string.Empty;

    public string? Planstore { get; init; }
}

/// <summary>구역.</summary>
public sealed record RegionSpec
{
    public string Id { get; init; } = string.Empty;

    public string? Name { get; init; }

    public int Capacity { get; init; }

    public ImmutableArray<string> Adjacent { get; init; } = [];

    public ImmutableArray<PlaceSpec> Places { get; init; } = [];
}

/// <summary>장소.</summary>
public sealed record PlaceSpec
{
    public string Id { get; init; } = string.Empty;

    public string? Name { get; init; }

    public string Kind { get; init; } = string.Empty;

    public string? Type { get; init; }

    public double X { get; init; }

    public double Z { get; init; }

    public double Y { get; init; }

    public int Capacity { get; init; }

    public HoursSpec? OpenHours { get; init; }

    public ImmutableArray<string> Grants { get; init; } = [];

    public ImmutableArray<string> Resources { get; init; } = [];

    /// <summary>묶음 이름. 적지 않았으면 장소의 이름이다.</summary>
    [JsonIgnore]
    public string Group => Type ?? Id;

    /// <summary><paramref name="name"/> 이 이 장소를 가리키는가. 이름이거나 묶음이다.</summary>
    public bool Answers(string name) =>
        string.Equals(Id, name, StringComparison.Ordinal) || string.Equals(Group, name, StringComparison.Ordinal);
}

/// <summary>여는 시간대.</summary>
public sealed record HoursSpec(TimeOfDay From, TimeOfDay To);

/// <summary>세계가 정의하는 상태.</summary>
public sealed record StateSpec
{
    public string Id { get; init; } = string.Empty;

    public string Desc { get; init; } = string.Empty;
}

/// <summary>아이템.</summary>
public sealed record ItemSpec
{
    public string Id { get; init; } = string.Empty;

    public string? Name { get; init; }

    public string? Category { get; init; }

    public int? StackLimit { get; init; }

    public ImmutableArray<string>? Grants { get; init; }
}

/// <summary>만드는 법.</summary>
public sealed record RecipeSpec
{
    public string Id { get; init; } = string.Empty;

    public ImmutableSortedDictionary<string, int> Inputs { get; init; } = ImmutableSortedDictionary<string, int>.Empty;

    public ImmutableSortedDictionary<string, int> Outputs { get; init; } = ImmutableSortedDictionary<string, int>.Empty;

    public int GameMinutes { get; init; }
}

/// <summary>세계가 정의하는 행동.</summary>
public sealed record ActionSpec
{
    public string Id { get; init; } = string.Empty;

    public string Desc { get; init; } = string.Empty;

    public ImmutableArray<string> Requires { get; init; } = [];

    public ImmutableArray<string> RequiresAny { get; init; } = [];

    public ImmutableArray<string> Forbids { get; init; } = [];

    public ImmutableArray<string> Grants { get; init; } = [];

    public ImmutableArray<string> Clears { get; init; } = [];

    public string Command { get; init; } = string.Empty;

    public string? Target { get; init; }

    public string? Item { get; init; }

    public int? Amount { get; init; }

    public string? Visual { get; init; }

    public string? Animation { get; init; }

    public string? Dialogue { get; init; }

    public int GameMinutes { get; init; }
}

/// <summary>직업.</summary>
public sealed record ProfessionSpec
{
    public string Id { get; init; } = string.Empty;

    public string? Name { get; init; }

    public string? Desc { get; init; }

    public int Count { get; init; }

    public string Home { get; init; } = string.Empty;

    public string? Workplace { get; init; }

    public ImmutableArray<string> Goals { get; init; } = [];

    public ImmutableArray<string> Recipes { get; init; } = [];

    public ImmutableArray<string> AllowedActions { get; init; } = [];

    public ImmutableArray<TimeOfDay> DutyHours { get; init; } = [];

    public TraitSpec Traits { get; init; } = new();

    public bool CombatCapable { get; init; }

    public ImmutableSortedDictionary<string, int> Inventory { get; init; } = ImmutableSortedDictionary<string, int>.Empty;

    public ImmutableArray<FallbackStepSpec> Fallback { get; init; } = [];
}

/// <summary>성향.</summary>
public sealed record TraitSpec
{
    public int Diligence { get; init; } = 50;

    public int Sociability { get; init; } = 50;

    public int Courage { get; init; } = 50;

    public int Greed { get; init; } = 50;
}

/// <summary>하루의 한 단계. 짧게 쓴 것이면 <see cref="Args"/> 가 null 이다.</summary>
[JsonConverter(typeof(FallbackStepConverter))]
public sealed record FallbackStepSpec(string Action, ImmutableSortedDictionary<string, JsonElement>? Args, int? TimeoutSeconds)
{
    /// <summary>문자열로 짧게 썼는가.</summary>
    public bool IsShort { get; init; }
}

/// <summary>독립 세계의 기능.</summary>
public sealed record SimulationSpec
{
    public bool Economy { get; init; }

    public bool Social { get; init; }

    public bool History { get; init; }

    public string? Mode { get; init; }
}

/// <summary>LLM 사용.</summary>
public sealed record LlmSpec
{
    public string Profile { get; init; } = "none";
}

/// <summary>문자열이거나 <c>{ action, args, timeoutSeconds }</c>.</summary>
internal sealed class FallbackStepConverter : JsonConverter<FallbackStepSpec>
{
    public override FallbackStepSpec Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.String)
        {
            return new FallbackStepSpec(reader.GetString()!, null, null) { IsShort = true };
        }

        Long body = JsonSerializer.Deserialize<Long>(ref reader, options)!;

        return new FallbackStepSpec(body.Action, body.Args, body.TimeoutSeconds);
    }

    public override void Write(Utf8JsonWriter writer, FallbackStepSpec value, JsonSerializerOptions options)
    {
        if (value.IsShort)
        {
            writer.WriteStringValue(value.Action);
            return;
        }

        JsonSerializer.Serialize(
            writer, new Long { Action = value.Action, Args = value.Args, TimeoutSeconds = value.TimeoutSeconds }, options);
    }

    private sealed record Long
    {
        public string Action { get; init; } = string.Empty;

        public ImmutableSortedDictionary<string, JsonElement>? Args { get; init; }

        public int? TimeoutSeconds { get; init; }
    }
}
