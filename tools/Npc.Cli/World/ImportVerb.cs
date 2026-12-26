using System.Text.Json;
using System.Text.Json.Nodes;
using Npc.WorldSpec.Compile;
using Npc.WorldSpec.Diagnostics;

namespace Npc.Cli.World;

/// <summary><c>npc world import-v1</c> — 기존 v1 마스터데이터를 세계 폴더로 가져온다. 원본은 읽기만 한다.</summary>
internal static class ImportVerb
{
    public static int Run(WorldContext context)
    {
        (string masterdata, string directory) = (context.Positional[0], context.Positional[1]);
        bool reference = context.Has("--reference");

        if (ImportedWorld.Create(masterdata, context.Option("--planstore"), directory, context.Option("--id"), reference, context.Diagnostics)
            is not { } import)
        {
            return context.Complete(ok: false);
        }

        WorldManifest manifest = import.Manifest;

        return context.Complete(
            new JsonObject
            {
                ["directory"] = Path.GetFullPath(directory),
                ["mode"] = reference ? "reference" : "copy",
                ["copied"] = import.Copied,
                ["compare"] = new JsonObject
                {
                    ["identical"] = import.Identical,
                    ["different"] = new JsonArray([.. import.Different.Select(name => (JsonNode)name)]),
                    ["contentHash"] = Pair(import.SourceContentHash, manifest.ContentHash),
                    ["structuralHash"] = Pair(import.SourceStructuralHash, manifest.StructuralHash),
                },
                ["manifest"] = JsonSerializer.SerializeToNode(manifest, WorldEnvelope.Json),
            },
            $"""
            {(reference ? "가리키게 했다" : "가져왔다")} — {Path.GetFullPath(directory)}
              NPC {manifest.Npcs} · 플랜: 고정 {manifest.Plans.Pinned} · 생성 {manifest.Plans.Generated} · 폴백 {manifest.Plans.Fallback}
              원본과 {(import.Identical ? "같다 — 파일이 바이트까지 같아 번호·프리픽스·구운 플랜이 그대로 맞는다" : $"다르다: {string.Join(" · ", import.Different)}")}
              콘텐츠 해시 {manifest.ContentHash[..12]} · 구조 해시 {manifest.StructuralHash[..12]}
            {(reference ? "원본을 같이 쓴다. 원본을 고치면 이 세계도 바뀐다." : "앞으로 고칠 것은 이 폴더의 masterdata/ 다. 원본은 건드리지 않았다.")}
            다음: npc world run {directory}
            """,
            import.Identical);
    }

    private static JsonObject Pair(string source, string world) => new() { ["source"] = source, ["world"] = world };
}
