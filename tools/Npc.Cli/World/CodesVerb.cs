using System.Text;
using System.Text.Json.Nodes;
using Npc.WorldSpec.Diagnostics;

namespace Npc.Cli.World;

/// <summary><c>npc world codes</c> — 진단 사전. 문서 <c>docs/index.html#manual-diagnostics</c> 는 이 출력이다.</summary>
internal static class CodesVerb
{
    public static int Run(WorldContext context)
    {
        string document = DiagnosticCatalog.RenderDocument();

        if (context.Option("--out") is { } path)
        {
            File.WriteAllText(path, document, new UTF8Encoding(false));
            return context.Complete(new JsonObject { ["path"] = path }, $"진단 사전: {path}");
        }

        var codes = new JsonArray([.. DiagnosticCatalog.Entries.Select(e => (JsonNode?)new JsonObject
        {
            ["code"] = e.Code,
            ["title"] = e.Title,
            ["hint"] = e.Hint,
            ["related"] = new JsonArray([.. e.Related.Select(r => (JsonNode?)r)]),
        })]);

        return context.Complete(new JsonObject { ["codes"] = codes }, document.TrimEnd());
    }
}
