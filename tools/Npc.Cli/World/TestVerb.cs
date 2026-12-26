using System.Text;
using System.Text.Json.Nodes;
using Npc.WorldSpec;
using Npc.WorldSpec.Runs;
using Npc.WorldSpec.Scenarios;

namespace Npc.Cli.World;

/// <summary><c>npc world test</c> — 시나리오를 격리해서 돌리고 기대를 채점한다.</summary>
internal static class TestVerb
{
    public static int Run(WorldContext context)
    {
        if (RunOptions.Read(context) is not { } options)
        {
            return Program.BadUsage;
        }

        string[] names = NamesOf(context, options);
        string reports = context.Option("--out") is { } given ? Path.GetFullPath(given) : options.Reports;

        // 돌리기 전에 전부 읽는다. 하루를 돌린 뒤에 두 번째 파일의 오타를 알리지 않는다.
        ScenarioFile[] scenarios = [.. names.Select(options.Load)];

        var results = new JsonArray();
        var text = new StringBuilder();
        int failed = 0;

        foreach (ScenarioFile scenario in scenarios)
        {
            context.Say($"{scenario.Id} 를 돌린다…");

            RunRecord run = options.Run(scenario, Path.Combine(reports, scenario.Id));
            ScenarioScore score = ScenarioScorer.Score(run);

            Report(text, scenario, run, score);
            results.Add(Describe(scenario, run, score));

            if (!score.Passed)
            {
                failed++;
                context.Diagnostics.Error(
                    "W654", string.Empty, $"{scenario.Id}: {ReasonOf(score)}");
            }
        }

        text.Append($"시나리오 {scenarios.Length}개 · 통과 {scenarios.Length - failed} · 실패 {failed}");

        return context.Complete(new JsonObject { ["scenarios"] = results }, text.ToString());
    }

    /// <summary>
    /// 고르지 않으면 세계가 가진 것 전부, 가진 것이 없으면 내장 시나리오 전부다.
    /// </summary>
    private static string[] NamesOf(WorldContext context, RunOptions options)
    {
        if (context.Option("--scenario") is { } chosen)
        {
            return chosen.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        }

        string folder = Path.Combine(options.Target.Folder, WorldFolder.Scenarios);
        string[] own = Directory.Exists(folder)
            ? [.. Directory.EnumerateFiles(folder, "*.jsonl")
                .Select(f => Path.GetFileNameWithoutExtension(f)!)
                .Order(StringComparer.Ordinal)]
            : [];

        return own.Length > 0 ? own : [.. ScenarioFile.Presets];
    }

    private static string ReasonOf(ScenarioScore score)
    {
        if (score.Problems.Length > 0)
        {
            return string.Join(' ', score.Problems);
        }

        if (score.Verdicts.FirstOrDefault(v => v.Outcome == ExpectationOutcome.Unjudged) is { } unjudged)
        {
            return $"판정하지 못한 기대가 있다. {unjudged.Expectation.Line}번째 줄: {unjudged.Detail}";
        }

        if (score.NegativeControl)
        {
            return "대조군인데 기대가 하나도 깨지지 않았다. 이 기대는 조건을 바꿔도 통과한다.";
        }

        ExpectationVerdict broken = score.Verdicts.First(v => v.Outcome == ExpectationOutcome.Broken);
        return $"{broken.Expectation.Line}번째 줄의 기대가 깨졌다: {broken.Expectation.Text} — {broken.Detail}";
    }

    private static void Report(StringBuilder text, ScenarioFile scenario, RunRecord run, ScenarioScore score)
    {
        text.Append(score.Passed ? "통과 " : "실패 ").Append(scenario.Id);

        if (score.NegativeControl)
        {
            text.Append(" (대조군 — 기대가 깨져야 통과)");
        }

        text.Append($" · {run.Link.Ticks}틱 · 명령 {run.Link.Commands} · 해시 {run.Manifest.ResultHash[..12]}\n");

        foreach (string problem in score.Problems)
        {
            text.Append("  ! ").Append(problem).Append('\n');
        }

        foreach (ExpectationVerdict verdict in score.Verdicts)
        {
            string mark = verdict.Outcome switch
            {
                ExpectationOutcome.Met => "맞음",
                ExpectationOutcome.Broken => "깨짐",
                _ => "미판정",
            };

            text.Append($"  {mark}  {verdict.Expectation.Text}\n        {verdict.Detail}\n");
        }

        text.Append($"  회차: {run.Folder}\n");
    }

    private static JsonObject Describe(ScenarioFile scenario, RunRecord run, ScenarioScore score) => new()
    {
        ["id"] = scenario.Id,
        ["passed"] = score.Passed,
        ["negativeControl"] = score.NegativeControl,
        ["problems"] = new JsonArray([.. score.Problems.Select(p => (JsonNode?)p)]),
        ["expectations"] = new JsonArray([.. score.Verdicts.Select(v => (JsonNode?)new JsonObject
        {
            ["line"] = v.Expectation.Line,
            ["expectation"] = JsonNode.Parse(v.Expectation.Text),
            ["outcome"] = v.Outcome.ToString(),
            ["detail"] = v.Detail,
        })]),
        ["run"] = RunOptions.Describe(run),
    };
}
