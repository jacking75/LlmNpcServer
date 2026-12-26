using System.Reflection;

namespace Npc.WorldSpec.Overview;

/// <summary>
/// 개념 지도 한 장. 문서(<c>docs/v2/CONCEPTS.md</c>)를 <b>그대로</b> 어셈블리에 담아
/// CLI(<c>npc world explain --overview</c>)와 Studio 첫 화면이 같은 원문을 읽는다 — 사본을 만들지 않는다.
/// </summary>
public static class ConceptMap
{
    private const string Resource = "Npc.WorldSpec.concepts.md";

    /// <summary>문서 전문(markdown).</summary>
    public static string Markdown { get; } = Read();

    /// <summary>그림만. 화면 머리에 놓을 때 쓴다.</summary>
    public static string Diagram { get; } = Between(Markdown, "```text\n", "\n```");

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
