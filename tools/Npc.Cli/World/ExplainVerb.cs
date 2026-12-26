using System.Collections.Immutable;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Npc.WorldSpec;
using Npc.WorldSpec.Diagnostics;
using Npc.WorldSpec.Overview;
using Npc.WorldSpec.Runs;

namespace Npc.Cli.World;

/// <summary><c>npc world explain</c> — 한 NPC 가 왜 그렇게 했는가.</summary>
internal static class ExplainVerb
{
    /// <summary>결정을 고르지 않았을 때 보여 주는 줄 수.</summary>
    private const int Recent = 8;

    public static int Run(WorldContext context)
    {
        if (context.Has("--overview"))
        {
            return Overview(context);
        }

        if (context.Positional.IsEmpty)
        {
            return context.BadUsage("설명할 회차 폴더나 세계 폴더를 준다. 개념 지도는 --overview 로 본다.");
        }

        if (context.Option("--npc") is not { } npc)
        {
            return context.BadUsage("누구의 결정인지 --npc <이름> 으로 준다. 예: --npc blacksmith_02");
        }

        RunRecord run = RunRecord.Open(FolderOf(context.Positional[0]));
        RunRecord? against = context.Option("--against") is { } other ? RunRecord.Open(other) : null;

        if (!run.IsIntact())
        {
            context.Diagnostics.Warn(
                "W656", string.Empty, $"{RunFiles.Link} 이 {RunFiles.Manifest} 의 결과 해시와 다르다: {run.Folder}");
        }

        DecisionExplanation explanation = DecisionExplainer.Explain(run, npc, context.Option("--decision"), against);
        var payload = new JsonObject { ["run"] = run.Folder };

        foreach ((string name, JsonNode? value) in
            JsonSerializer.SerializeToNode(explanation, WorldEnvelope.Json)!.AsObject().ToArray())
        {
            payload[name] = value?.DeepClone();
        }

        ImmutableArray<ExplainedLink> decisions = DecisionExplainer.ListOf(run, npc);
        payload["decisions"] = JsonSerializer.SerializeToNode(decisions, WorldEnvelope.Json);

        return context.Complete(payload, Render(run, explanation, context.Option("--decision") is null ? decisions : []));
    }

    /// <summary>개념 지도와 선언에 쓰는 이름. 세계도 회차도 필요 없다.</summary>
    private static int Overview(WorldContext context)
    {
        var payload = new JsonObject
        {
            ["overview"] = ConceptMap.Markdown,
            ["aliases"] = JsonSerializer.SerializeToNode(ConceptMap.Aliases, WorldEnvelope.Json),
        };

        return context.Complete(payload, $"{ConceptMap.Markdown.TrimEnd()}\n\n{ConceptMap.RenderAliases()}");
    }

    /// <summary>회차 폴더면 그대로, 세계 폴더면 <c>reports/</c> 에서 마지막에 끝난 회차다.</summary>
    private static string FolderOf(string given)
    {
        string reports = Path.Combine(given, WorldFolder.Reports);

        if (RunRecord.IsRunFolder(given) || !Directory.Exists(reports))
        {
            return given;
        }

        return Directory.EnumerateDirectories(reports)
            .Where(RunRecord.IsRunFolder)
            .OrderByDescending(f => File.GetLastWriteTimeUtc(Path.Combine(f, RunFiles.Manifest)))
            .ThenBy(f => f, StringComparer.Ordinal)
            .FirstOrDefault() ?? given;
    }

    private static string Render(RunRecord run, DecisionExplanation e, ImmutableArray<ExplainedLink> decisions)
    {
        var text = new StringBuilder();

        text.Append($"{e.NpcId} · {e.Tick}틱 · {e.Kind} · 결정 {e.DecisionId} (회차 {run.Name})\n\n");
        text.Append($"왜      {e.Cause.Detail}\n");

        if (e.Cause.Scenario is { } line)
        {
            text.Append($"        {line}\n");
        }

        foreach (ExplainedLink link in e.Chain)
        {
            text.Append($"        ← {link.DecisionId} {link.Tick}틱 {link.Kind} ({link.Cause})\n");
        }

        if (e.Wait is { } wait)
        {
            text.Append($"기다림  실패가 {wait.Failures}번 이어져 {wait.UntilTick}틱까지 쉰다. ");
            text.Append("플랜이 바뀌거나 돌발 반응이 오면 그 전에 움직인다\n");
        }

        text.Append($"목표    {e.Goal ?? "없음"}\n");
        text.Append($"고른 것 {Text(e.Chosen)}\n");
        text.Append($"결과    {Text(e.Result)}\n");

        if (e.Result is { Certainty: Certainty.Assumed })
        {
            text.Append("        게임서버 대신 대역이 정한 결과다 (가정 기반). 실제 게임은 다르게 답할 수 있다\n");
        }

        if (e.Trade is { } trade)
        {
            text.Append($"거래    {trade.Good} · {trade.Why ?? "성립했다"} · 원장 {trade.Seq}. 세계가 그 순간에 견준 것이다\n");

            foreach (LedgerCandidate offer in trade.Candidates)
            {
                text.Append($"        {offer.Good} · {offer.Seller} · 값 {offer.Price} · 살 수 있던 양 {offer.Amount} · 점수 {offer.Cost} · {offer.Why}\n");
            }
        }

        if (e.Choice is { } choice)
        {
            text.Append($"까닭    {choice.Because} · 목표 {choice.Goal ?? "모름"} · 급한 정도 {choice.Urgency}");
            text.Append(choice.Affinities.Any(a => a != 0) ? $" · 파는 이에게 가진 호감 {string.Join(" · ", choice.Affinities)}\n" : "\n");

            foreach (StoppedPlace stopped in choice.Upstream)
            {
                text.Append($"        그때 {stopped.What} 이 멈춰 있었다 ({stopped.Tick}틱부터). 원인일 수 있는 것이지 증명은 아니다\n");
            }
        }

        if (e.Answer is { } answer)
        {
            text.Append($"답      {Text(answer)}\n");
        }

        if (!e.Reproducible)
        {
            text.Append("재현    모델이 돌면서 세운 계획이다. 같은 조건으로 다시 돌리면 다른 계획이 올 수 있다\n");
        }

        text.Append($"상태    {string.Join(" · ", e.Facts.Where(f => f.Source == "state").Select(f => f.Fact))}\n");

        ExplainedCandidate[] blocked = [.. e.Candidates.Where(c => !c.Allowed)];
        text.Append($"후보    할 수 있던 행동 {e.Candidates.Length - blocked.Length} · 막힌 행동 {blocked.Length} ");
        text.Append("(정의에서 셈한 것. 런타임이 견준 것이 아니다)\n");

        foreach (ExplainedCandidate candidate in blocked)
        {
            text.Append($"        {candidate.Action}  {candidate.Reason}\n");
        }

        if (e.Divergence is { } divergence)
        {
            text.Append($"갈라짐  {divergence.Against} 와는 {divergence.FirstTick}틱에 처음 갈라졌다 ({divergence.Cause})\n");
        }

        text.Append($"확실성  {JsonSerializer.Serialize(e.Certainty).Trim('"')}\n");

        if (!decisions.IsEmpty)
        {
            text.Append($"\n할 일을 정한 마지막 결정을 설명했다. 이 NPC 의 결정 {decisions.Length}건 중 뒤에서 {Math.Min(Recent, decisions.Length)}건:\n");

            foreach (ExplainedLink link in decisions.TakeLast(Recent))
            {
                text.Append($"  --decision {link.DecisionId}  {link.Tick}틱 {link.Kind} ({link.Cause})\n");
            }
        }

        return text.ToString().TrimEnd();
    }

    private static string Text(ExplainedAnswer answer) => answer.Status switch
    {
        "adopted" => $"{answer.Tick}틱에 새 계획으로 갈아탔다",
        "rejected" => $"{answer.Tick}틱에 답을 버렸다 ({answer.Reason})",
        "notAsked" => "이 회차는 모델을 부르지 않았다. 하던 계획을 그대로 따른다",
        _ => "미확정 — 회차가 끝날 때까지 답이 오지 않았다. 거절된 것이 아니다",
    };

    private static string Text(ExplainedChoice? chosen) => chosen is null
        ? "없음 — 고른 것이 아니라 겪은 일이다"
        : string.Join(" · ", new[] { chosen.Action, chosen.Target, chosen.Policy, chosen.Rule, chosen.Origin }.Where(s => s is not null));

    private static string Text(ExplainedResult? result) => result is null
        ? "회차 안에 돌아온 결과가 없다"
        : string.Join(" · ", new[] { result.Event, result.Reason, $"{result.Tick}틱" }.Where(s => s is not null));
}
