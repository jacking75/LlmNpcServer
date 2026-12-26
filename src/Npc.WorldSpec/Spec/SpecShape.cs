using System.Collections.Immutable;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Npc.WorldSpec.Diagnostics;

namespace Npc.WorldSpec.Spec;

/// <summary>
/// 선언의 구조 규칙 한 토막. <b>검사와 <c>world.schema.json</c> 이 같은 원천에서 나온다</b> —
/// 둘로 쓰면 에디터는 통과시키고 명령은 거절하는 선언이 생긴다.
/// </summary>
internal abstract record SpecShape(string Desc)
{
    /// <summary>값을 본다. 참조·의미는 보지 않는다.</summary>
    public abstract void Check(SpecNode node, DiagnosticBag bag);

    /// <summary>JSON Schema 로 옮긴다.</summary>
    public JsonObject ToSchema()
    {
        JsonObject schema = Describe();

        if (Desc.Length > 0)
        {
            schema["description"] = Desc;
        }

        return schema;
    }

    protected abstract JsonObject Describe();

    protected static void Mismatch(SpecNode node, string expected, DiagnosticBag bag) =>
        bag.Error("W104", node.Pointer, $"{expected} 이어야 하는데 {node.TypeName} 이다.", line: node.Line);
}

/// <summary>문자열. 허용 값이 있으면 그 안에서만, 패턴이 있으면 그 모양만.</summary>
internal sealed record TextShape(string Desc) : SpecShape(Desc)
{
    public ImmutableArray<string> Allowed { get; init; } = [];

    /// <summary>모양과, 사람에게 하는 말.</summary>
    public (string Regex, string Words)? Pattern { get; init; }

    public override void Check(SpecNode node, DiagnosticBag bag)
    {
        if (node.Type != JsonTokenType.String)
        {
            Mismatch(node, "문자열", bag);
            return;
        }

        if (!Allowed.IsEmpty && !Allowed.Contains(node.Text, StringComparer.Ordinal))
        {
            bag.Error(
                "W107", node.Pointer, $"'{node.Text}' 는 쓸 수 없는 값이다.",
                $"{Suggest.Phrase(node.Text, Allowed)}쓸 수 있는 값: {string.Join(" · ", Allowed)}.", node.Line);
        }

        if (Pattern is { } pattern && !Regex.IsMatch(node.Text, pattern.Regex, RegexOptions.CultureInvariant))
        {
            bag.Error("W106", node.Pointer, $"'{node.Text}' 는 이름으로 쓸 수 없다. {pattern.Words}", line: node.Line);
        }
    }

    protected override JsonObject Describe()
    {
        var schema = new JsonObject { ["type"] = "string" };

        if (!Allowed.IsEmpty)
        {
            schema["enum"] = new JsonArray([.. Allowed.Select(a => (JsonNode?)a)]);
        }

        if (Pattern is { } pattern)
        {
            schema["pattern"] = pattern.Regex;
        }

        return schema;
    }
}

/// <summary>숫자. 정수만 받을 수도 있다.</summary>
internal sealed record NumberShape(string Desc, double Min, double Max, bool Integer = true) : SpecShape(Desc)
{
    public override void Check(SpecNode node, DiagnosticBag bag)
    {
        if (node.Type != JsonTokenType.Number)
        {
            Mismatch(node, Integer ? "정수" : "숫자", bag);
            return;
        }

        double value = double.Parse(node.Text, CultureInfo.InvariantCulture);

        if (Integer && !int.TryParse(node.Text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out _))
        {
            bag.Error("W104", node.Pointer, $"정수여야 하는데 {node.Text} 이다.", line: node.Line);
        }
        else if (value < Min || value > Max)
        {
            bag.Error(
                "W105", node.Pointer,
                string.Create(CultureInfo.InvariantCulture, $"{node.Text} 는 범위({Min}~{Max})를 벗어난다."), line: node.Line);
        }
    }

    protected override JsonObject Describe() => new()
    {
        ["type"] = Integer ? "integer" : "number",
        ["minimum"] = Min,
        ["maximum"] = Max,
    };
}

/// <summary>참·거짓.</summary>
internal sealed record FlagShape(string Desc) : SpecShape(Desc)
{
    public override void Check(SpecNode node, DiagnosticBag bag)
    {
        if (node.Type is not (JsonTokenType.True or JsonTokenType.False))
        {
            Mismatch(node, "true 나 false", bag);
        }
    }

    protected override JsonObject Describe() => new() { ["type"] = "boolean" };
}

/// <summary>배열.</summary>
internal sealed record ListShape(string Desc, SpecShape Item, int Min = 0) : SpecShape(Desc)
{
    public override void Check(SpecNode node, DiagnosticBag bag)
    {
        if (node.Type != JsonTokenType.StartArray)
        {
            Mismatch(node, "배열", bag);
            return;
        }

        if (node.Items.Count < Min)
        {
            bag.Error("W105", node.Pointer, $"항목이 {Min}개 이상 있어야 하는데 {node.Items.Count}개다.", line: node.Line);
        }

        foreach (SpecNode item in node.Items)
        {
            Item.Check(item, bag);
        }
    }

    protected override JsonObject Describe()
    {
        var schema = new JsonObject { ["type"] = "array", ["items"] = Item.ToSchema() };

        if (Min > 0)
        {
            schema["minItems"] = Min;
        }

        return schema;
    }
}

/// <summary>이름 → 값. 이름은 선언의 다른 자리를 가리킨다.</summary>
internal sealed record MapShape(string Desc, SpecShape Value, int Min = 0) : SpecShape(Desc)
{
    public override void Check(SpecNode node, DiagnosticBag bag)
    {
        if (node.Type != JsonTokenType.StartObject)
        {
            Mismatch(node, "객체", bag);
            return;
        }

        if (node.Members.Count < Min)
        {
            bag.Error("W105", node.Pointer, $"항목이 {Min}개 이상 있어야 하는데 {node.Members.Count}개다.", line: node.Line);
        }

        foreach ((_, SpecNode value) in node.Members)
        {
            Value.Check(value, bag);
        }
    }

    protected override JsonObject Describe()
    {
        var schema = new JsonObject { ["type"] = "object", ["additionalProperties"] = Value.ToSchema() };

        if (Min > 0)
        {
            schema["minProperties"] = Min;
        }

        return schema;
    }
}

/// <summary>무엇이든. 값의 규칙을 다른 정의(액션의 파라미터)가 갖고 있을 때 쓴다.</summary>
internal sealed record AnyShape(string Desc) : SpecShape(Desc)
{
    public override void Check(SpecNode node, DiagnosticBag bag)
    {
    }

    protected override JsonObject Describe() => [];
}

/// <summary>문자열이거나 객체. 짧게 쓰는 길과 자세히 쓰는 길을 같이 둘 때 쓴다.</summary>
internal sealed record TextOrObjectShape(string Desc, TextShape Text, ObjectShape Object) : SpecShape(Desc)
{
    public override void Check(SpecNode node, DiagnosticBag bag)
    {
        switch (node.Type)
        {
            case JsonTokenType.String:
                Text.Check(node, bag);
                break;
            case JsonTokenType.StartObject:
                Object.Check(node, bag);
                break;
            default:
                Mismatch(node, "문자열이나 객체", bag);
                break;
        }
    }

    protected override JsonObject Describe() =>
        new() { ["anyOf"] = new JsonArray(Text.ToSchema(), Object.ToSchema()) };
}

/// <summary>객체의 항목 하나.</summary>
/// <param name="Name">이름.</param>
/// <param name="Shape">값의 모양.</param>
/// <param name="Required">없으면 실패인가.</param>
internal sealed record SpecField(string Name, SpecShape Shape, bool Required = false);

/// <summary>정해진 항목만 갖는 객체. 모르는 항목은 무시하지 않고 실패시킨다.</summary>
internal sealed record ObjectShape(string Desc, params ImmutableArray<SpecField> Fields) : SpecShape(Desc)
{
    public override void Check(SpecNode node, DiagnosticBag bag)
    {
        if (node.Type != JsonTokenType.StartObject)
        {
            Mismatch(node, "객체", bag);
            return;
        }

        foreach ((string name, SpecNode value) in node.Members)
        {
            if (SpecNode.IsAnnotation(name))
            {
                continue;
            }

            if (Fields.FirstOrDefault(f => string.Equals(f.Name, name, StringComparison.Ordinal)) is { } field)
            {
                field.Shape.Check(value, bag);
                continue;
            }

            string[] names = [.. Fields.Select(f => f.Name)];
            bag.Error(
                "W103", value.Pointer, $"'{name}' 은 여기에 쓸 수 없는 항목이다.",
                $"{Suggest.Phrase(name, names)}쓸 수 있는 항목: {string.Join(" · ", names)}.", value.Line);
        }

        foreach (SpecField field in Fields)
        {
            if (field.Required && !node.Members.Exists(m => string.Equals(m.Name, field.Name, StringComparison.Ordinal)))
            {
                bag.Error(
                    "W102", node.Pointer, $"'{field.Name}' 이 없다.",
                    $"`{field.Name}` 을 더한다 — {field.Shape.Desc}", node.Line);
            }
        }
    }

    protected override JsonObject Describe()
    {
        var properties = new JsonObject { ["_comment"] = new JsonObject { ["description"] = "메모. 읽지 않는다." } };

        foreach (SpecField field in Fields)
        {
            properties[field.Name] = field.Shape.ToSchema();
        }

        var schema = new JsonObject { ["type"] = "object", ["properties"] = properties, ["additionalProperties"] = false };
        JsonNode?[] required = [.. Fields.Where(f => f.Required).Select(f => (JsonNode?)f.Name)];

        if (required.Length > 0)
        {
            schema["required"] = new JsonArray(required);
        }

        return schema;
    }
}

/// <summary>오타로 보이면 가까운 이름을 말해 준다.</summary>
internal static class Suggest
{
    /// <summary>힌트 머리에 붙일 문장. 가까운 이름이 없으면 빈 문자열.</summary>
    public static string Phrase(string written, IEnumerable<string> candidates) =>
        Closest(written, candidates) is { } name ? $"혹시 `{name}` 인가? " : string.Empty;

    /// <summary>가장 가까운 이름. 글자 셋에 하나 넘게 다르면 짐작하지 않는다.</summary>
    public static string? Closest(string written, IEnumerable<string> candidates)
    {
        string? best = null;
        int bestDistance = int.MaxValue;

        foreach (string candidate in candidates.Order(StringComparer.Ordinal))
        {
            int distance = Distance(written, candidate);

            if (distance < bestDistance)
            {
                best = candidate;
                bestDistance = distance;
            }
        }

        return best is not null && bestDistance <= Math.Max(1, Math.Max(written.Length, best.Length) / 3) ? best : null;
    }

    private static int Distance(string a, string b)
    {
        int[] previous = [.. Enumerable.Range(0, b.Length + 1)];

        for (int i = 1; i <= a.Length; i++)
        {
            int[] current = new int[b.Length + 1];
            current[0] = i;

            for (int j = 1; j <= b.Length; j++)
            {
                int cost = char.ToUpperInvariant(a[i - 1]) == char.ToUpperInvariant(b[j - 1]) ? 0 : 1;
                current[j] = Math.Min(Math.Min(current[j - 1], previous[j]) + 1, previous[j - 1] + cost);
            }

            previous = current;
        }

        return previous[b.Length];
    }
}
