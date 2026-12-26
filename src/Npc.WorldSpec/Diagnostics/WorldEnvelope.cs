using System.Collections.Immutable;
using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Npc.WorldSpec.Diagnostics;

/// <summary>
/// <c>--json</c> 출력의 봉투. <c>{ "schema": "npc.world.&lt;명령&gt;/1", "ok": …, "diagnostics": […], … }</c>.
///
/// 표준출력에는 이것 하나만 나간다. 사람용 문장이 섞이면 기계가 파싱하지 못한다.
/// </summary>
public static class WorldEnvelope
{
    /// <summary>v2 의 JSON 표기. 한글을 이스케이프하지 않고 줄 끝을 LF 로 고정한다.</summary>
    public static JsonSerializerOptions Json { get; } = new()
    {
        WriteIndented = true,
        NewLine = "\n",
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    /// <summary>스키마 이름.</summary>
    public static string SchemaOf(string command) => $"npc.world.{command}/1";

    /// <summary>봉투를 만든다. <paramref name="payload"/> 의 항목은 공통 항목 뒤에 붙는다.</summary>
    public static string Render(string command, bool ok, ImmutableArray<WorldDiagnostic> diagnostics, JsonObject? payload = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(command);

        var root = new JsonObject
        {
            ["schema"] = SchemaOf(command),
            ["ok"] = ok,
            ["diagnostics"] = new JsonArray([.. diagnostics.Select(ToNode)]),
        };

        foreach ((string name, JsonNode? value) in payload?.ToArray() ?? [])
        {
            payload!.Remove(name);
            root.Add(name, value);
        }

        return root.ToJsonString(Json);
    }

    /// <summary>
    /// 같은 JSON 을 ASCII 만으로 쓴다. ASCII 밖의 글자는 문자열 안에만 나오므로 <c>\uXXXX</c> 로 바꿔도 뜻이 같다.
    /// </summary>
    public static string ToAscii(string json)
    {
        ArgumentNullException.ThrowIfNull(json);

        var sb = new StringBuilder(json.Length + 64);

        foreach (char c in json)
        {
            if (c < 0x80)
            {
                sb.Append(c);
            }
            else
            {
                sb.Append(CultureInfo.InvariantCulture, $"\\u{(int)c:x4}");
            }
        }

        return sb.ToString();
    }

    /// <summary>진단 한 건의 JSON. 줄 번호는 싣지 않는다 — 기계는 <c>pointer</c> 를 쓴다.</summary>
    public static JsonNode ToNode(WorldDiagnostic diagnostic)
    {
        ArgumentNullException.ThrowIfNull(diagnostic);

        return new JsonObject
        {
            ["code"] = diagnostic.Code,
            ["severity"] = SeverityOf(diagnostic.Severity),
            ["pointer"] = diagnostic.Pointer,
            ["message"] = diagnostic.Message,
            ["hint"] = diagnostic.Hint,
            ["related"] = new JsonArray([.. diagnostic.Related.Select(r => (JsonNode?)r)]),
        };
    }

    /// <summary>사람용 한 건. 두 줄이다 — 무엇이 어긋났는지, 무엇을 하면 되는지.</summary>
    public static string ToText(WorldDiagnostic diagnostic, string file)
    {
        ArgumentNullException.ThrowIfNull(diagnostic);

        string where = diagnostic.Pointer.Length == 0 && diagnostic.Line == 0
            ? string.Empty
            : $" {file}{(diagnostic.Line > 0 ? $":{diagnostic.Line}" : string.Empty)}"
                + (diagnostic.Pointer.Length > 0 ? $" ({diagnostic.Pointer})" : string.Empty);

        string mark = diagnostic.Severity == DiagnosticSeverity.Error ? "오류" : "경고";

        return $"{mark} {diagnostic.Code}{where}: {diagnostic.Message}\n    → {diagnostic.Hint}";
    }

    private static string SeverityOf(DiagnosticSeverity severity) =>
        severity == DiagnosticSeverity.Error ? "error" : "warning";
}
