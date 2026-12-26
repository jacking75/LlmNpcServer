using System.Text.Json;
using System.Text.Json.Nodes;
using Npc.WorldSpec.Diagnostics;
using Npc.WorldSpec.Packaging;

namespace Npc.Cli.World;

/// <summary><c>npc world pack</c> · <c>npc world unpack</c>.</summary>
internal static class PackageVerbs
{
    /// <summary>묶는다.</summary>
    public static int Pack(WorldContext context)
    {
        string folder = context.Positional[0];
        string output = Path.GetFullPath(
            context.Option("--out")
            ?? Path.GetFileName(Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder))) + WorldPackage.Extension);

        if (WorldPackage.Pack(folder, output, context.Diagnostics) is not { } manifest)
        {
            return context.Complete(ok: false);
        }

        return context.Complete(
            Describe(manifest, output),
            $"묶었다 — {output}\n"
            + $"  {manifest.WorldId} · NPC {manifest.Npcs} · 파일 {manifest.Files.Count} · {new FileInfo(output).Length / 1024} KB\n"
            + "  회차 기록과 운영 상태는 담지 않았다.");
    }

    /// <summary>푼다.</summary>
    public static int Unpack(WorldContext context)
    {
        string folder = Path.GetFullPath(context.Positional[1]);

        if (WorldPackage.Unpack(context.Positional[0], folder, context.Diagnostics) is not { } manifest)
        {
            context.Say("풀지 않았다. 폴더를 만들지 않았다.");
            return context.Complete(ok: false);
        }

        return context.Complete(
            Describe(manifest, folder),
            $"풀었다 — {folder}\n  {manifest.WorldId} · NPC {manifest.Npcs} · 파일 {manifest.Files.Count}\n다음: npc world run \"{folder}\"");
    }

    private static JsonObject Describe(PackageManifest manifest, string path) => new()
    {
        ["path"] = path,
        ["worldId"] = manifest.WorldId,
        ["contentHash"] = manifest.ContentHash,
        ["requires"] = JsonSerializer.SerializeToNode(manifest.Requires, WorldEnvelope.Json),
        ["files"] = manifest.Files.Count,
    };
}
