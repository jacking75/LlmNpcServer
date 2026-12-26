using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Npc.WorldSpec.Compile;
using Npc.WorldSpec.Diagnostics;
using Npc.WorldSpec.Runs;

namespace Npc.Cli.World;

/// <summary>
/// <c>npc world inspect</c> — 생성물과 돌고 있는 서버의 상태. 읽기만 한다. 서버가 돌고 있지 않은 것도, 생성물이
/// 낡은 것도 실패가 아니라 답이다.
/// </summary>
internal static class InspectVerb
{
    public static int Run(WorldContext context)
    {
        string directory = context.Positional[0];
        var reasons = new DiagnosticBag();
        WorldManifest? manifest = WorldBuilder.LoadCurrent(directory, reasons);

        foreach (WorldDiagnostic reason in reasons.Items)
        {
            if (reason.Code != "W603")
            {
                context.Diagnostics.Add(reason);
                return context.Complete(ok: false);
            }

            context.Diagnostics.Add(reason with { Severity = DiagnosticSeverity.Warning });
        }

        LiveServer? live = LiveServer.Read(directory);
        JsonNode? status = live?.Status();
        int buckets = manifest is null ? 0 : manifest.Plans.Fallback * WorldCompiler.BucketsPerProfession;

        var payload = new JsonObject
        {
            ["generated"] = manifest is null ? "stale" : "current",
            ["manifest"] = manifest is null ? null : JsonSerializer.SerializeToNode(manifest, WorldEnvelope.Json),
            ["cost"] = manifest is null ? null : JsonSerializer.SerializeToNode(PlanCost.Of(buckets), WorldEnvelope.Json),
            ["server"] = new JsonObject
            {
                ["running"] = status is not null,
                ["url"] = status is null ? null : live!.Url,
                ["shard"] = status is null ? null : live!.Shard,
                ["externalLlm"] = status is null ? null : (string?)status["tier"] is "t2" or "all",
                ["status"] = status?.DeepClone(),
            },
        };

        return context.Complete(payload, Describe(manifest, live, status, buckets));
    }

    private static string Describe(WorldManifest? manifest, LiveServer? live, JsonNode? status, int buckets)
    {
        var text = new StringBuilder();

        if (manifest is not null)
        {
            text.Append($"{manifest.WorldId} — NPC {manifest.Npcs} · 배속 {manifest.TimeScale} · {manifest.InitialHour}시 시작 · 콘텐츠 해시 {manifest.ContentHash[..12]}\n");
            text.Append($"플랜: 고정 {manifest.Plans.Pinned} · 생성 {manifest.Plans.Generated} / {buckets} · 폴백 {manifest.Plans.Fallback}\n");
        }

        if (status is null)
        {
            return text.Append("서버: 돌고 있지 않다. `npc world run <폴더>` 로 띄운다").ToString();
        }

        text.Append($"서버: {live!.Url}/dashboard\n");
        text.Append($"  게임 {status["gameDay"]}일째 {status["gameHour"]}시 ({status["timeOfDay"]}) · 틱 {status["tick"]} · NPC {status["npcs"]} · 샤드 {live.Shard}\n");
        text.Append($"  명령 {status["commandsEmitted"]} · 끝낸 일 {status["stepsAdvanced"]} · 타임아웃 {status["timeoutsSynthesized"]} · 인터럽트 {status["interruptsForced"]}\n");
        text.Append($"  LLM 티어 {status["tier"]} · 호출 {status["llmCalls"]}");

        return text.ToString();
    }
}
