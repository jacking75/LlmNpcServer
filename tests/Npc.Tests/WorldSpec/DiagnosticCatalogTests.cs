using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Npc.Cli.World;
using Npc.MasterData.Validation;
using Npc.WorldSpec.Diagnostics;
using CliProgram = Npc.Cli.Program;

namespace Npc.Tests.WorldSpec;

/// <summary>V2-112 — 세계 선언 진단의 사전, <c>--json</c> 봉투, 종료 코드.</summary>
public sealed partial class DiagnosticCatalogTests
{
    /// <summary>
    /// 코드가 쓰는 번호와 사전의 번호가 <b>양쪽 다</b> 같다. 사전에 없으면 이유 없는 실패가 되고,
    /// 아무도 내지 않는 번호가 사전에 남으면 문서가 없는 기능을 설명한다.
    /// </summary>
    [Fact]
    public void Codes_InSourceMatchTheCatalog()
    {
        var used = new SortedSet<string>(StringComparer.Ordinal);

        foreach (string folder in new[] { TestPaths.At("src", "Npc.WorldSpec"), TestPaths.At("tools", "Npc.Cli", "World") })
        {
            foreach (string file in Directory.EnumerateFiles(folder, "*.cs", SearchOption.AllDirectories)
                .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                    && !f.EndsWith("DiagnosticCatalog.cs", StringComparison.Ordinal)))
            {
                used.UnionWith(CodePattern().Matches(File.ReadAllText(file)).Select(m => m.Groups[1].Value));
            }
        }

        Assert.Equal(DiagnosticCatalog.Entries.Select(e => e.Code), used);
    }

    [Fact]
    public void Hints_SayWhatToDoAndPointAtKnownRules()
    {
        foreach (DiagnosticEntry entry in DiagnosticCatalog.Entries)
        {
            Assert.True(entry.Hint.Length >= 20, $"{entry.Code} 의 힌트가 너무 짧다: {entry.Hint}");

            foreach (string related in entry.Related)
            {
                Assert.True(
                    FixHints.For(related) is not null || File.Exists(TestPaths.At(related.Split('#')[0].Split('/'))),
                    $"{entry.Code} 의 관련 항목 '{related}' 이 V 코드도 문서도 아니다.");
            }
        }
    }

    [Fact]
    public void GeneratedDocument_IsUpToDate()
    {
        string path = TestPaths.At(DiagnosticCatalog.DocumentPath.Split('/'));

        Assert.True(
            File.Exists(path) && File.ReadAllText(path).ReplaceLineEndings("\n") == DiagnosticCatalog.RenderDocument(),
            $"{DiagnosticCatalog.DocumentPath} 가 낡았다. "
            + $"dotnet run --project tools/Npc.Cli -- world codes --out {DiagnosticCatalog.DocumentPath}");
    }

    /// <summary>
    /// 봉투의 모양은 다른 도구가 파싱하는 계약이다. 이름과 순서가 바뀌면 여기서 걸린다.
    /// </summary>
    [Fact]
    public void Envelope_MatchesTheGoldenFixture()
    {
        var bag = new DiagnosticBag();
        bag.Error("W601", "/professions/0/workplace", "본문 \"인용\"", hint: "고칠 일.", line: 12);
        bag.Warn("W602", string.Empty, "경고 본문", hint: "볼 일.");

        string actual = WorldEnvelope.Render("validate", ok: false, bag.Items, new JsonObject { ["worldId"] = "my-village" });

        Assert.Equal(
            File.ReadAllText(TestPaths.At("tests", "golden", "world", "envelope.json")).ReplaceLineEndings("\n").TrimEnd(),
            actual);
    }

    /// <summary>v1 검증에 위임한 진단은 v1 사전의 힌트를 그대로 잇는다. 두 사전이 다른 말을 하지 않는다.</summary>
    [Fact]
    public void DelegatedDiagnostics_CarryTheV1Hint()
    {
        var bag = new DiagnosticBag();
        bag.Error("W900", string.Empty, "생성물이 정원 검증에 걸렸다", related: "V10");

        WorldDiagnostic diagnostic = Assert.Single(bag.Items);
        Assert.Contains("V10", diagnostic.Related);
        Assert.EndsWith(FixHints.HintOf("V10"), diagnostic.Hint, StringComparison.Ordinal);
    }

    /// <summary>표준출력에는 봉투 하나만 나간다. 진단은 봉투에도 표준오류에도 있다.</summary>
    [Fact]
    public void Json_KeepsStandardOutputMachineReadable()
    {
        (int code, string output, string error) = Run("world", "codes", "--json", "--out", TestPaths.At("no-such-folder", "x.md"));

        Assert.Equal(CliProgram.Failed, code);

        using JsonDocument document = JsonDocument.Parse(output);
        Assert.False(document.RootElement.GetProperty("ok").GetBoolean());
        Assert.Equal("W602", document.RootElement.GetProperty("diagnostics")[0].GetProperty("code").GetString());
        Assert.Contains("W602", error, StringComparison.Ordinal);
    }

    /// <summary>한국어 Windows 의 파이프에서도 같은 값으로 읽힌다. cp949 로 나가면 UTF-8 로 읽는 쪽이 깨진다.</summary>
    [Fact]
    public void Ascii_EnvelopeCarriesTheSameValues()
    {
        string envelope = WorldEnvelope.Render("validate", ok: true, [], new JsonObject { ["name"] = "마을 — 🙂 \"인용\"" });
        string ascii = WorldEnvelope.ToAscii(envelope);

        Assert.All(ascii, c => Assert.True(c < 0x80));
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(envelope), JsonNode.Parse(ascii)));
    }

    [Theory]
    [InlineData("world")]
    [InlineData("world", "no-such-verb")]
    [InlineData("world", "codes", "--no-such-option")]
    [InlineData("world", "codes", "--out")]
    public void BadArguments_ExitWithTwo(params string[] args) => Assert.Equal(CliProgram.BadUsage, Run(args).Code);

    /// <summary>표에 이름이 겹치면 뒤의 것은 영영 불리지 않는다.</summary>
    [Fact]
    public void Verbs_AreUniqueAndListedInUsage()
    {
        ImmutableArray<WorldVerb> verbs = WorldCommand.Verbs;

        Assert.Equal(verbs.Length, verbs.Select(v => v.Name).Distinct(StringComparer.Ordinal).Count());
        Assert.All(verbs, v => Assert.Contains($"  {v.Name} ", WorldCommand.Usage(), StringComparison.Ordinal));
    }

    internal static (int Code, string Output, string Error) Run(params string[] args)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();

        return (CliProgram.Run(args, output, error), output.ToString(), error.ToString());
    }

    [GeneratedRegex(@"""(W\d{3})""")]
    private static partial Regex CodePattern();
}
