using System.Text;
using System.Text.Json.Nodes;
using Npc.WorldSpec.Spec;

namespace Npc.Cli.World;

/// <summary><c>npc world schema</c> — <c>world.json</c> 의 JSON Schema.</summary>
internal static class SchemaVerb
{
    /// <summary>저장소에 커밋하는 사본의 자리.</summary>
    public const string DocumentPath = "docs/schema/world.schema.json";

    public static int Run(WorldContext context)
    {
        string schema = WorldSpecReader.RenderSchema();

        if (context.Option("--out") is { } path)
        {
            File.WriteAllText(path, schema, new UTF8Encoding(false));
            return context.Complete(new JsonObject { ["path"] = path }, $"스키마: {path}");
        }

        return context.Complete(new JsonObject { ["jsonSchema"] = JsonNode.Parse(schema) }, schema.TrimEnd());
    }
}
