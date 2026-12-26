using System.Collections;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Npc.WorldSpec;
using Npc.WorldSpec.Diagnostics;
using Npc.WorldSpec.Spec;

namespace Npc.Tests.WorldSpec;

/// <summary>V2-102 — <c>world.json</c> 의 구조 검사와 스키마.</summary>
public sealed class WorldSpecReaderTests
{
    /// <summary>preset 은 이 형식의 본보기다. 구조부터 틀리면 첫 실행이 실패한다.</summary>
    [Fact]
    public void Preset_IsAValidDeclaration()
    {
        var bag = new DiagnosticBag();
        WorldSource? source = WorldSpecReader.Parse(Bytes(WorldPresets.Read(WorldPresets.Default)!), bag);

        Assert.Empty(bag.Items);
        Assert.InRange(source!.Document.Population, 50, 70);
    }

    /// <summary>
    /// 구조 규칙과 받는 타입이 같은 항목을 안다. 한쪽에만 더하면 검사는 통과했는데 값이 버려지거나,
    /// 스키마가 모르는 항목을 코드가 기다린다.
    /// </summary>
    [Fact]
    public void Schema_AndDocumentTypesKnowTheSameFields()
    {
        JsonNode schema = JsonNode.Parse(WorldSpecReader.RenderSchema())!;

        Compare(schema, typeof(WorldSpecDocument), string.Empty);

        static void Compare(JsonNode schema, Type type, string at)
        {
            string[] declared = [.. schema["properties"]!.AsObject().Select(p => p.Key)
                .Where(n => n is not ("_comment" or "$schema")).Order(StringComparer.Ordinal)];
            PropertyInfo[] members = [.. type.GetProperties(BindingFlags.Public | BindingFlags.Instance)
                .Where(p => p.CanWrite && p.GetCustomAttribute<System.Text.Json.Serialization.JsonIgnoreAttribute>() is null)];

            Assert.Equal(declared, members.Select(m => JsonNamingPolicy.CamelCase.ConvertName(m.Name)).Order(StringComparer.Ordinal));

            foreach (PropertyInfo member in members)
            {
                JsonNode child = schema["properties"]![JsonNamingPolicy.CamelCase.ConvertName(member.Name)]!;
                Type inner = Nullable.GetUnderlyingType(member.PropertyType) ?? member.PropertyType;

                if (inner.IsGenericType && typeof(IEnumerable).IsAssignableFrom(inner) && child["items"] is { } items)
                {
                    (child, inner) = (items, inner.GetGenericArguments()[0]);
                }

                if (child["properties"] is not null)
                {
                    Compare(child, inner, $"{at}/{member.Name}");
                }
            }
        }
    }

    [Fact]
    public void Schema_CommittedCopyIsUpToDate() => Assert.True(
        File.ReadAllText(TestPaths.At("docs", "schema", "world.schema.json")).ReplaceLineEndings("\n") == WorldSpecReader.RenderSchema(),
        "docs/schema/world.schema.json 이 낡았다. dotnet run --project tools/Npc.Cli -- world schema --out docs/schema/world.schema.json");

    /// <summary>틀린 자리마다 코드·위치·줄이 나온다. 위치가 틀리면 사용자는 엉뚱한 곳을 고친다.</summary>
    [Theory]
    [InlineData("\"kind\": \"market\"", "\"kind\": \"bazaar\"", "W107", "/regions/0/places/5/kind")]
    [InlineData("\"stackLimit\": 20", "\"stackLimit\": \"20\"", "W104", "/items/2/stackLimit")]
    [InlineData("\"initialHour\": 7", "\"initialHour\": 24", "W105", "/world/time/initialHour")]
    [InlineData("\"id\": \"smithy\"", "\"id\": \"Smithy Shop\"", "W106", "/regions/0/places/6/id")]
    [InlineData("\"workplace\": \"smithy\"", "\"workspace\": \"smithy\"", "W103", "/professions/1/workspace")]
    [InlineData("\"id\": \"bakery\", ", "", "W102", "/regions/0/places/7")]
    [InlineData("\"id\": \"bakery\"", "\"id\": \"smithy\"", "W109", "/regions/0/places/7/id")]
    [InlineData("\"seed\": 42", "\"seed\": 42, \"seed\": 43", "W109", "/world/seed")]
    [InlineData("\"schemaVersion\": 2", "\"schemaVersion\": 3", "W108", "/schemaVersion")]
    [InlineData("\"professions\": [", "\"professions\": [,", "W101", "")]
    public void Mistakes_AreReportedWhereTheyAre(string from, string to, string code, string pointer)
    {
        string text = WorldPresets.Read(WorldPresets.Default)!;
        int at = text.IndexOf(from, StringComparison.Ordinal);
        Assert.True(at >= 0, $"preset 에 '{from}' 이 없다.");

        var bag = new DiagnosticBag();
        WorldSource? source = WorldSpecReader.Parse(Bytes(text[..at] + to + text[(at + from.Length)..]), bag);

        Assert.Null(source);
        WorldDiagnostic diagnostic = Assert.Single(bag.Items);
        Assert.Equal((code, pointer), (diagnostic.Code, diagnostic.Pointer));

        // 객체를 가리키는 진단은 객체가 시작하는 줄이다. 나머지는 고친 바로 그 줄이다.
        Assert.Equal(text[..at].Count(c => c == '\n') + 1, diagnostic.Line);
    }

    /// <summary>오타는 가까운 이름을 말해 주고, 닮은 것이 없으면 지어내지 않는다.</summary>
    [Fact]
    public void UnknownField_SuggestsOnlyCloseNames()
    {
        var bag = new DiagnosticBag();
        WorldSpecReader.Parse(Bytes("""{ "schemaVersion": 2, "world": { "id": "w", "sead": 1, "weather": 1 }, "import": { "kind": "v1", "masterdata": "m" } }"""), bag);

        Assert.Contains("`seed`", bag.Items[0].Hint, StringComparison.Ordinal);
        Assert.DoesNotContain("혹시", bag.Items[1].Hint, StringComparison.Ordinal);
    }

    [Fact]
    public void Import_CannotBeMixedWithADeclaration()
    {
        var bag = new DiagnosticBag();
        WorldSpecReader.Parse(
            Bytes("""{ "schemaVersion": 2, "world": { "id": "w" }, "import": { "kind": "v1", "masterdata": "m" }, "items": [] }"""), bag);

        Assert.Equal("/items", Assert.Single(bag.Items).Pointer);
    }

    internal static byte[] Bytes(string text) => Encoding.UTF8.GetBytes(text);
}
