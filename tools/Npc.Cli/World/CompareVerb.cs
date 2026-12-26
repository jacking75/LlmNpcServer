using System.Collections.Immutable;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Npc.WorldSpec.Diagnostics;
using Npc.WorldSpec.Runs;

namespace Npc.Cli.World;

/// <summary><c>npc world compare</c> — 두 회차의 조건 · 처음 갈라진 곳 · 영향.</summary>
internal static class CompareVerb
{
    /// <summary>한 갈래에서 사람에게 보이는 줄 수.</summary>
    private const int Shown = 8;

    public static int Run(WorldContext context)
    {
        // 둘 다 클 수 있다. 진단은 순서대로 적으려고 여는 것만 같이 한다.
        Task<RunRecord> opening = Task.Run(() => RunRecord.Open(context.Positional[1]));
        RunRecord left = Check(context, RunRecord.Open(context.Positional[0]));
        RunRecord right = Check(context, opening.GetAwaiter().GetResult());
        RunComparison comparison = RunComparison.Of(left, right);

        var payload = new JsonObject
        {
            ["left"] = RunOptions.Describe(left),
            ["right"] = RunOptions.Describe(right),
        };

        foreach ((string name, JsonNode? value) in
            JsonSerializer.SerializeToNode(comparison, WorldEnvelope.Json)!.AsObject().ToArray())
        {
            payload[name] = value?.DeepClone();
        }

        return context.Complete(payload, Render(left, right, comparison));
    }

    private static RunRecord Check(WorldContext context, RunRecord run)
    {
        if (!run.IsIntact())
        {
            context.Diagnostics.Warn(
                "W656", string.Empty, $"{RunFiles.Link} 이 {RunFiles.Manifest} 의 결과 해시와 다르다: {run.Folder}");
        }

        return run;
    }

    private static string Render(RunRecord left, RunRecord right, RunComparison comparison)
    {
        var text = new StringBuilder();

        text.Append($"왼쪽    {left.Name}\n오른쪽  {right.Name}\n\n");

        if (!comparison.Comparable)
        {
            text.Append("! 시나리오 말고도 다른 조건이 있다. 아래의 차이를 시나리오 탓으로 돌릴 수 없다.\n");
        }

        text.Append(comparison.Conditions.IsEmpty ? "조건이 같다.\n" : "다른 조건\n");

        foreach (ConditionDifference condition in comparison.Conditions)
        {
            text.Append($"  {condition.Name}  {condition.Left ?? "없음"} → {condition.Right ?? "없음"}\n");
        }

        if (comparison.FirstDivergence is not { } first)
        {
            return text.Append("\n두 회차의 기록이 같다.").ToString();
        }

        text.Append($"\n처음 갈라진 곳  {first.Tick}틱{(first.Npc is null ? string.Empty : $" · {first.Npc}")}\n");
        text.Append($"  왼쪽    {Text(first.Left)}\n  오른쪽  {Text(first.Right)}\n");
        text.Append($"  원인    {first.Cause.Detail}\n");

        if (first.Cause.Scenario is { } line)
        {
            text.Append($"          {line}\n");
        }

        RunImpact impact = comparison.Impact;
        text.Append($"\n영향  NPC {impact.TotalNpcs}명 중 {impact.AffectedNpcs}명의 하루가 달라졌다\n");
        Append(text, "도착", impact.Arrivals);
        Append(text, "실패", impact.Failures);
        Append(text, "사건", impact.Events);

        return text.ToString().TrimEnd();
    }

    private static string Text(RunRowView? row) => row is null
        ? "대응하는 기록이 없다"
        : string.Join(" · ", new[] { row.What, row.Reason, row.Place, $"{RunFiles.Link} {row.Line}번째 줄" }
            .Where(s => s is not null));

    private static void Append(StringBuilder text, string title, ImmutableArray<CountDifference> differences)
    {
        if (differences.IsEmpty)
        {
            return;
        }

        text.Append($"  {title}\n");

        foreach (CountDifference difference in differences.Take(Shown))
        {
            string who = difference.Profession is null ? string.Empty : $"{difference.Profession} · ";
            text.Append($"    {who}{difference.Name}  {difference.Left} → {difference.Right}\n");
        }

        if (differences.Length > Shown)
        {
            text.Append($"    그 밖 {differences.Length - Shown}줄은 --json 에 있다\n");
        }
    }
}
