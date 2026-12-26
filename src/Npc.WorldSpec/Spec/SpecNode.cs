using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Npc.WorldSpec.Diagnostics;

namespace Npc.WorldSpec.Spec;

/// <summary>
/// 위치를 아는 JSON 값. <c>JsonDocument</c> 는 몇째 줄이었는지를 버리므로 따로 읽는다 —
/// 위치가 없는 오류는 고칠 자리를 사람이 다시 찾게 만든다.
/// </summary>
internal sealed class SpecNode
{
    public required JsonTokenType Type { get; init; }

    /// <summary>1 부터 센 줄 번호.</summary>
    public required int Line { get; init; }

    /// <summary>원천 파일의 JSON Pointer (RFC 6901).</summary>
    public required string Pointer { get; init; }

    /// <summary>값이 시작하는 바이트. 문자열이면 여는 따옴표다. BOM 을 뺀 자리에서 센다.</summary>
    public int Start { get; init; }

    /// <summary>값의 바이트 수. 문자열이면 따옴표까지다. 객체와 배열은 0 이다.</summary>
    public int Length { get; init; }

    /// <summary>문자열 값. 숫자면 원문 글자.</summary>
    public string Text { get; init; } = string.Empty;

    /// <summary>객체의 항목. 적힌 순서다.</summary>
    public List<(string Name, SpecNode Value)> Members { get; } = [];

    /// <summary>항목 이름의 자리. <see cref="Members"/> 와 첨자가 같다.</summary>
    public List<(int Start, int Length)> MemberNames { get; } = [];

    /// <summary>배열의 항목.</summary>
    public List<SpecNode> Items { get; } = [];

    /// <summary>사람이 읽는 형식 이름.</summary>
    public string TypeName => Type switch
    {
        JsonTokenType.StartObject => "객체",
        JsonTokenType.StartArray => "배열",
        JsonTokenType.String => "문자열",
        JsonTokenType.Number => "숫자",
        JsonTokenType.True or JsonTokenType.False => "true/false",
        _ => "null",
    };

    /// <summary>JSON Pointer 의 한 토막을 이스케이프한다.</summary>
    public static string Escape(string segment) =>
        segment.Replace("~", "~0", StringComparison.Ordinal).Replace("/", "~1", StringComparison.Ordinal);

    /// <summary>주석 성격의 항목인가. 스키마가 모르는 이름이어도 받는다.</summary>
    public static bool IsAnnotation(string name) => name is "$schema" or "_comment";

    /// <summary>읽는다. 구문 오류는 진단으로 남기고 null 을 준다.</summary>
    public static SpecNode? Parse(byte[] utf8, DiagnosticBag bag)
    {
        ReadOnlySpan<byte> text = utf8.AsSpan(PreambleLength(utf8));

        var lines = new List<long> { 0 };

        for (int i = 0; i < text.Length; i++)
        {
            if (text[i] == (byte)'\n')
            {
                lines.Add(i + 1);
            }
        }

        var reader = new Utf8JsonReader(text, new JsonReaderOptions { MaxDepth = 32 });

        try
        {
            reader.Read();
            SpecNode root = Read(ref reader, string.Empty, lines, bag);

            // 뒤에 남은 글자가 있으면 여기서 던진다.
            reader.Read();

            return root;
        }
        catch (JsonException e)
        {
            int line = (int)(e.LineNumber ?? 0) + 1;

            bag.Error(
                "W101", string.Empty,
                string.Create(CultureInfo.InvariantCulture, $"JSON 을 읽지 못했다 ({line}번째 줄, {(e.BytePositionInLine ?? 0) + 1}번째 바이트)."),
                line: line);

            return null;
        }
    }

    /// <summary>파일 머리의 BOM 바이트 수.</summary>
    public static int PreambleLength(ReadOnlySpan<byte> utf8) =>
        utf8.StartsWith(Encoding.UTF8.Preamble) ? Encoding.UTF8.Preamble.Length : 0;

    /// <summary>주석 항목을 뺀 JSON 으로 되돌린다. 바인딩에 쓴다.</summary>
    public JsonNode? ToJson()
    {
        switch (Type)
        {
            case JsonTokenType.StartObject:
                var obj = new JsonObject();

                foreach ((string name, SpecNode value) in Members)
                {
                    if (!IsAnnotation(name))
                    {
                        obj[name] = value.ToJson();
                    }
                }

                return obj;

            case JsonTokenType.StartArray:
                return new JsonArray([.. Items.Select(i => i.ToJson())]);

            case JsonTokenType.String:
                return JsonValue.Create(Text);

            case JsonTokenType.Null:
                return null;

            default:
                return JsonNode.Parse(Text);
        }
    }

    /// <summary>포인터마다 줄 번호를 모은다.</summary>
    public void CollectLines(Dictionary<string, int> lines)
    {
        lines.TryAdd(Pointer, Line);

        foreach ((_, SpecNode value) in Members)
        {
            value.CollectLines(lines);
        }

        foreach (SpecNode item in Items)
        {
            item.CollectLines(lines);
        }
    }

    private static SpecNode Read(ref Utf8JsonReader reader, string pointer, List<long> lines, DiagnosticBag bag)
    {
        int at = lines.BinarySearch(reader.TokenStartIndex);
        int line = at >= 0 ? at + 1 : ~at;

        var node = new SpecNode
        {
            Type = reader.TokenType,
            Line = line,
            Pointer = pointer,
            Start = (int)reader.TokenStartIndex,
            Length = reader.TokenType switch
            {
                JsonTokenType.String => reader.ValueSpan.Length + 2,
                JsonTokenType.StartObject or JsonTokenType.StartArray => 0,
                _ => reader.ValueSpan.Length,
            },
            Text = reader.TokenType switch
            {
                JsonTokenType.String => reader.GetString()!,
                JsonTokenType.StartObject or JsonTokenType.StartArray => string.Empty,
                _ => Encoding.UTF8.GetString(reader.ValueSpan),
            },
        };

        if (node.Type == JsonTokenType.StartObject)
        {
            while (reader.Read() && reader.TokenType != JsonTokenType.EndObject)
            {
                string name = reader.GetString()!;
                string child = $"{pointer}/{Escape(name)}";
                (int, int) nameRange = ((int)reader.TokenStartIndex, reader.ValueSpan.Length + 2);
                reader.Read();
                SpecNode value = Read(ref reader, child, lines, bag);

                if (node.Members.Exists(m => string.Equals(m.Name, name, StringComparison.Ordinal)))
                {
                    // 조용히 뒤의 값을 쓰면 사람이 고친 앞줄이 먹히지 않는다.
                    bag.Error("W109", child, $"'{name}' 이 같은 객체에 두 번 있다.", line: value.Line);
                    continue;
                }

                node.Members.Add((name, value));
                node.MemberNames.Add(nameRange);
            }
        }
        else if (node.Type == JsonTokenType.StartArray)
        {
            while (reader.Read() && reader.TokenType != JsonTokenType.EndArray)
            {
                node.Items.Add(Read(
                    ref reader,
                    string.Create(CultureInfo.InvariantCulture, $"{pointer}/{node.Items.Count}"),
                    lines,
                    bag));
            }
        }

        return node;
    }
}
