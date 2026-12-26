using System.Text.Json.Nodes;
using Npc.WorldSpec;

namespace Npc.Cli.World;

/// <summary><c>npc world init</c> — preset 으로 새 세계 폴더를 만든다.</summary>
internal static class InitVerb
{
    public static int Run(WorldContext context)
    {
        string directory = context.Positional[0];

        if (WorldScaffold.Create(
                directory, context.Option("--preset") ?? WorldPresets.Default, context.Option("--id"), context.Diagnostics)
            is not { } files)
        {
            return context.Complete(ok: false);
        }

        return context.Complete(
            new JsonObject
            {
                ["directory"] = Path.GetFullPath(directory),
                ["files"] = new JsonArray([.. files.Select(f => (JsonNode)f)]),
            },
            $"""
            만들었다 — {Path.GetFullPath(directory)}
              고칠 파일은 {WorldFolder.SpecFile} 하나다. 편집기가 {WorldFolder.SchemaFile} 로 자동 완성과 설명을 보여 준다.
            다음:
              npc world build {directory}    생성물을 만든다. 틀린 곳이 있으면 줄과 고치는 법을 말한다
              npc world run {directory}      서버를 띄우고 지도 주소를 알려 준다. LLM 은 부르지 않는다
            """);
    }
}
