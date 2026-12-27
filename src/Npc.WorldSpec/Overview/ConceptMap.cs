using System.Collections.Immutable;
using System.Reflection;
using System.Text;
using Npc.WorldSpec.Compile;

namespace Npc.WorldSpec.Overview;

/// <summary>
/// 개념 지도 한 장. 문서(<c>docs/index.html#manual-concepts</c>)를 <b>그대로</b> 어셈블리에 담아
/// CLI(<c>npc world explain --overview</c>)와 Studio 첫 화면이 같은 원문을 읽는다 — 사본을 만들지 않는다.
/// </summary>
public static class ConceptMap
{
    private const string Resource = "Npc.WorldSpec.concepts.md";

    /// <summary>문서 전문(markdown).</summary>
    public static string Markdown { get; } = Read();

    /// <summary>그림만. 화면 머리에 놓을 때 쓴다.</summary>
    public static string Diagram { get; } = Between(Markdown, "```text\n", "\n```");

    /// <summary>
    /// 선언의 이름과 엔진 이름의 대응. <b>컴파일러가 쓰는 표에서 뽑는다</b> — 문서에 옮겨 적으면
    /// 별칭을 더할 때마다 어긋난다.
    /// </summary>
    public static ImmutableArray<AliasEntry> Aliases { get; } =
    [
        .. AliasRegistry.Places.Select(p => new AliasEntry("place", p.Kind, p.Type.ToString(), p.Grants)),
        .. AliasRegistry.Actions.Select(a => new AliasEntry("action", a.Alias, a.Action, null)),
        .. AliasRegistry.Steps.Select(s => new AliasEntry(
            "step", s.Alias, s.Action, string.Join(", ", s.Args.Select(a => $"{a.Name}={a.Value}")))),
    ];

    /// <summary>사람이 터미널에서 읽는 별칭 표.</summary>
    public static string RenderAliases()
    {
        var text = new StringBuilder("## world.json 에 쓰는 이름\n");

        foreach ((string kind, string title) in
            new[] { ("place", "장소 (kind)"), ("action", "행동 (allowedActions)"), ("step", "짧은 단계 (fallback)") })
        {
            text.Append($"\n{title}\n");

            foreach (AliasEntry entry in Aliases.Where(a => a.Kind == kind))
            {
                text.Append($"  {entry.Name,-14} {entry.Engine,-12} {entry.Detail}".TrimEnd()).Append('\n');
            }
        }

        return text.ToString().TrimEnd();
    }

    private static string Read()
    {
        using Stream stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(Resource)
            ?? throw new InvalidOperationException($"내장 문서가 없다: {Resource}");
        using var reader = new StreamReader(stream);

        // 체크아웃 설정에 따라 줄 끝이 달라진다. 표면마다 같은 글자가 나오게 여기서 맞춘다.
        return reader.ReadToEnd().ReplaceLineEndings("\n");
    }

    private static string Between(string text, string open, string close)
    {
        int start = text.IndexOf(open, StringComparison.Ordinal) + open.Length;
        int end = text.IndexOf(close, start, StringComparison.Ordinal);

        return text[start..end];
    }
}

/// <summary>선언에 쓰는 이름 하나.</summary>
/// <param name="Kind"><c>place</c> · <c>action</c> · <c>step</c>.</param>
/// <param name="Name">선언의 이름.</param>
/// <param name="Engine">엔진의 이름.</param>
/// <param name="Detail">장소면 거기 있는 동안 서는 상태, 단계면 채워 넣는 인자.</param>
public readonly record struct AliasEntry(string Kind, string Name, string Engine, string? Detail);
