using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Npc.Cli.World;
using Npc.WorldSpec.Overview;

namespace Npc.Tests.WorldSpec;

/// <summary>V2-107 — 개념 지도의 원문은 하나다. 문서와 CLI 와 Studio 가 같은 글자를 보인다.</summary>
public sealed partial class ConceptMapTests
{
    /// <summary>문서를 고치면 명령의 출력도 같이 바뀐다. 사본이 생기면 여기서 갈라진다.</summary>
    [Fact]
    public void Overview_ShowsTheDocumentItself()
    {
        string document = File.ReadAllText(TestPaths.At("docs", "v2", "CONCEPTS.md")).ReplaceLineEndings("\n");

        (int code, string text, _) = DiagnosticCatalogTests.Run("world", "explain", "--overview");
        Assert.Equal(0, code);
        Assert.Contains(document.TrimEnd(), text.ReplaceLineEndings("\n"), StringComparison.Ordinal);

        (code, string json, _) = DiagnosticCatalogTests.Run("world", "explain", "--overview", "--json");
        Assert.Equal(0, code);
        Assert.Equal(document, (string?)JsonNode.Parse(json)!["overview"]);

        Assert.Contains(ConceptMap.Diagram, document, StringComparison.Ordinal);
    }

    /// <summary>개념 지도가 시키는 명령이 실제로 있다. 처음 보는 사람이 그대로 친다.</summary>
    [Fact]
    public void Overview_NamesOnlyCommandsThatExist()
    {
        string[] named = [.. CommandPattern().Matches(ConceptMap.Markdown).Select(m => m.Groups[1].Value).Distinct()];

        Assert.NotEmpty(named);
        Assert.Empty(named.Except(WorldCommand.Verbs.Select(v => v.Name)));
    }

    [Fact]
    public void Explain_WithoutAFolder_IsAUsageError()
    {
        Assert.Equal(2, DiagnosticCatalogTests.Run("world", "explain").Code);
        Assert.Equal(2, DiagnosticCatalogTests.Run("world", "explain", ".").Code);
    }

    [GeneratedRegex(@"npc world ([a-z][a-z0-9-]*)")]
    private static partial Regex CommandPattern();
}
