using System.Collections.Immutable;
using System.Text;
using System.Text.Json.Nodes;
using Npc.WorldSpec.Runs;
using Npc.WorldSpec.Scenarios;

namespace Npc.Cli.World;

/// <summary>
/// <c>npc world preview</c> — 원본을 건드리지 않고 하루를 실제로 돌려 본다.
/// 정의에서 셈한 예측이 아니라 런타임이 낸 결과다.
/// </summary>
internal static class PreviewVerb
{
    public static int Run(WorldContext context)
    {
        if (RunOptions.Read(context) is not { } options)
        {
            return Program.BadUsage;
        }

        ScenarioFile? scenario = context.Option("--scenario") is { } id ? options.Load(id) : null;
        string output = context.Option("--out") is { } given
            ? Path.GetFullPath(given)
            : Path.Combine(options.Reports, scenario?.Id ?? "preview");

        context.Say("격리해서 하루를 돌린다. 원본 세계와 상태에는 쓰지 않는다…");

        RunRecord run = options.Run(scenario, output);
        RunSummary summary = RunSummary.Of(run);

        return context.Complete(
            new JsonObject { ["run"] = RunOptions.Describe(run), ["summary"] = Describe(summary), ["society"] = Society(run) },
            Render(run, summary));
    }

    /// <summary>요약의 JSON.</summary>
    public static JsonObject Describe(RunSummary summary) => new()
    {
        ["commands"] = summary.Commands,
        ["completed"] = summary.Completed,
        ["failed"] = summary.Failed,
        ["decisions"] = summary.Decisions,
        ["professions"] = new JsonArray([.. summary.Professions.Select(p => (JsonNode?)new JsonObject
        {
            ["id"] = p.Profession,
            ["npcs"] = p.Npcs,
            ["arrivals"] = Counts(p.Arrivals),
            ["actions"] = Counts(p.Actions),
            ["failures"] = Counts(p.Failures),
        })]),
    };

    /// <summary>관계와 역사와 고른 까닭의 요약. 기록하지 않은 회차면 null.</summary>
    private static JsonObject? Society(RunRecord run) => run is not { Economy.Social: { } social, History: { } history, Choices: { } choices }
        ? null
        : new JsonObject
        {
            ["relations"] = social.Relations,
            ["talks"] = social.TalksByDay.Values.Sum(),
            ["helps"] = social.HelpsByDay.Values.Sum(),
            ["facts"] = Tally(history.Facts.Where(f => f.Kind != "DayPassed").Select(f => f.Kind)),
            ["reasons"] = Tally(choices.Rows.Select(c => $"{c.Outcome}/{c.Because}")),
        };

    private static JsonObject Tally(IEnumerable<string> names) =>
        new(names.CountBy(n => n).OrderByDescending(c => c.Value).ThenBy(c => c.Key, StringComparer.Ordinal)
            .Select(c => KeyValuePair.Create(c.Key, (JsonNode?)c.Value)));

    private static JsonObject Counts(ImmutableArray<RunCount> counts) =>
        new(counts.Select(c => KeyValuePair.Create(c.Name, (JsonNode?)c.Count)));

    private static string Render(RunRecord run, RunSummary summary)
    {
        RunManifest manifest = run.Manifest;
        var text = new StringBuilder();

        text.Append($"세계 {manifest.World} · 시나리오 {manifest.Scenario?.Id ?? "없음"} · 시드 {manifest.Seed} · ");
        text.Append($"NPC {manifest.Npcs} · {manifest.Ticks}틱 · LLM 호출 {manifest.LlmCalls}\n\n");

        foreach (ProfessionSummary profession in summary.Professions)
        {
            text.Append($"{profession.Profession} ({profession.Npcs}명)\n");
            text.Append($"  간 곳  {Join(profession.Arrivals)}\n");

            if (!profession.Failures.IsEmpty)
            {
                text.Append($"  실패  {Join(profession.Failures)}\n");
            }
        }

        text.Append($"\n행동 완료 {summary.Completed} · 실패 {summary.Failed} · 결정 {summary.Decisions}\n");

        if (Society(run) is { } society)
        {
            text.Append($"사회 관계 {society["relations"]}줄 · 대화 {society["talks"]} · 나눔 {society["helps"]}\n");
            text.Append($"  고른 까닭  {string.Join(" · ", society["reasons"]!.AsObject().Select(r => $"{r.Key} {r.Value}"))}\n");
            text.Append($"  역사  {string.Join(" · ", society["facts"]!.AsObject().Select(f => $"{f.Key} {f.Value}"))}\n");
        }

        text.Append($"결과 해시 {manifest.ResultHash}\n");
        text.Append($"회차 {run.Folder}\n");
        text.Append($"다음: npc world explain \"{run.Folder}\" --npc <이름> · npc world compare \"{run.Folder}\" <다른 회차>");

        return text.ToString();
    }

    private static string Join(ImmutableArray<RunCount> counts)
    {
        const int Shown = 5;

        if (counts.IsEmpty)
        {
            return "없음";
        }

        string shown = string.Join(" · ", counts.Take(Shown).Select(c => $"{c.Name} {c.Count}"));
        return counts.Length > Shown ? $"{shown} · 그 밖 {counts.Length - Shown}곳" : shown;
    }
}
