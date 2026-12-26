using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Npc.WorldSpec.Compile;
using Npc.WorldSpec.Diagnostics;

namespace Npc.Cli.World;

/// <summary><c>npc world validate</c> · <c>npc world build</c>.</summary>
internal static class BuildVerbs
{
    /// <summary>
    /// 2,880건을 $5.12 에 구운 실측을 나눈 값이다. 세계마다 다르므로 어림으로만 낸다 (<c>docs/ADOPTION.md</c>).
    /// </summary>
    private const double MeasuredCostPerBucket = 5.12 / 2_880;

    /// <summary>전부 구울 때의 비용 어림. 무엇에 근거했는지를 값과 같이 낸다.</summary>
    public static JsonObject Cost(int buckets) => new()
    {
        ["planBuckets"] = buckets,
        ["estimatedUsd"] = Math.Round(buckets * MeasuredCostPerBucket, 2),
        ["basis"] = "예제 마을 2,880건 $5.12 의 실측 단가. 세계마다 다르다",
    };

    /// <summary>폴더에 쓰지 않고 끝까지 컴파일해 본다.</summary>
    public static int Validate(WorldContext context)
    {
        if (ImportedWorld.Is(context.Positional[0]))
        {
            return Imported(context);
        }

        if (WorldCompiler.Compile(context.Positional[0], context.Diagnostics) is not { } world)
        {
            return context.Complete(ok: false);
        }

        return context.Complete(
            new JsonObject
            {
                ["worldId"] = world.Source.Document.World.Id,
                ["npcs"] = world.Source.Document.Population,
                ["contentHash"] = world.Data.ContentHash,
            },
            $"맞다 — {world.Source.Document.World.Id} · NPC {world.Source.Document.Population} · 직업 {world.Source.Document.Professions.Length} · 장소 {world.Data.Pois.Count}");
    }

    /// <summary>들여온 v1 세계. 만들 것이 없으므로 검사만 한다.</summary>
    private static int Imported(WorldContext context) =>
        ImportedWorld.Check(context.Positional[0], context.Diagnostics) is not { } manifest
            ? context.Complete(ok: false)
            : context.Complete(
                new JsonObject { ["manifest"] = JsonSerializer.SerializeToNode(manifest, WorldEnvelope.Json) },
                $"맞다 — {manifest.WorldId} · NPC {manifest.Npcs} · 콘텐츠 해시 {manifest.ContentHash[..12]}\n"
                + $"들여온 v1 세계라 따로 만들 것이 없다. 원천은 {manifest.Masterdata} 다.");

    /// <summary>생성물을 만든다.</summary>
    public static int Build(WorldContext context)
    {
        string directory = context.Positional[0];

        if (ImportedWorld.Is(directory))
        {
            return Imported(context);
        }

        if (WorldBuilder.Build(directory, context.Diagnostics) is not { } build)
        {
            context.Say("만들지 않았다. 앞선 생성물이 있으면 그대로다.");
            return context.Complete(ok: false);
        }

        WorldManifest manifest = build.Manifest;

        var text = new StringBuilder();
        text.Append(CultureInfo.InvariantCulture, $"만들었다 — {WorldBuilder.GeneratedOf(directory)}\n");
        text.Append(CultureInfo.InvariantCulture, $"  NPC {manifest.Npcs} · 바뀐 파일 {build.Changed.Length} / {manifest.Artifacts.Count} · 콘텐츠 해시 {manifest.ContentHash[..12]}\n");
        text.Append(CultureInfo.InvariantCulture, $"  플랜: 고정 {manifest.Plans.Pinned} · 생성 {manifest.Plans.Generated} · 폴백 {manifest.Plans.Fallback}");
        text.Append(manifest.Plans.Pinned + manifest.Plans.Generated == 0 ? " — 하루는 `fallback` 대로 돈다\n" : "\n");
        text.Append(CultureInfo.InvariantCulture, $"  LLM 으로 전부 구우면 {build.PlanBuckets}건, 예제 마을의 실측 단가로 어림하면 ${build.PlanBuckets * MeasuredCostPerBucket:F2} (세계마다 다르다. 보장이 아니다)");

        return context.Complete(
            new JsonObject
            {
                ["generated"] = WorldBuilder.GeneratedOf(directory),
                ["changed"] = new JsonArray([.. build.Changed.Select(name => (JsonNode)name)]),
                ["cost"] = Cost(build.PlanBuckets),
                ["manifest"] = JsonSerializer.SerializeToNode(manifest, WorldEnvelope.Json),
            },
            text.ToString());
    }
}
