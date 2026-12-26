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

    /// <summary>해시는 앞 여덟 자만 보인다. 전부는 <c>--json</c> 에 있다.</summary>
    private static string Short(string? value) =>
        value is null ? "없음" : value.Length == 64 && value.All(char.IsAsciiHexDigit) ? value[..8] : value;

    private static string Render(RunRecord left, RunRecord right, RunComparison comparison)
    {
        var text = new StringBuilder();

        text.Append($"왼쪽    {left.Name}\n오른쪽  {right.Name}\n\n");

        if (!comparison.Comparable)
        {
            text.Append("! 시나리오 말고도 다른 조건이 있다. 아래의 차이를 시나리오 탓으로 돌릴 수 없다.\n");
        }

        if (!comparison.Reproducible)
        {
            text.Append("! 모델이 답했거나 게임서버에 붙인 회차다. 조건이 같아도 다시 돌리면 달라질 수 있어 차이의 원인을 조건에서 찾지 않는다.\n");
        }

        string? unknown = RunComparison.UnknownConditionOf(left.Manifest, right.Manifest);

        text.Append(!comparison.Conditions.IsEmpty ? "다른 조건\n"
            : unknown is null ? "조건이 같다.\n"
            : "적혀 있는 조건은 같다.\n");

        foreach (ConditionDifference condition in comparison.Conditions)
        {
            text.Append($"  {condition.Name}  {Short(condition.Left)} → {Short(condition.Right)}\n");
        }

        if (unknown is not null)
        {
            text.Append($"? {unknown}\n");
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

        if (comparison.Economy is { Shifts.IsEmpty: false } economy)
        {
            Append(text, economy, RunTimeline.TicksPerDay(left.Manifest));
        }

        if (comparison.Society is { } society)
        {
            Append(text, society);
        }

        return text.ToString().TrimEnd();
    }

    private static void Append(StringBuilder text, SocietyComparison society)
    {
        text.Append($"\n사회  관계 {society.Left.Relations} → {society.Right.Relations}줄 · 달라진 관계 {society.BondsChanged}줄");
        text.Append($" · 대화 {society.Left.TalksByDay.Values.Sum()} → {society.Right.TalksByDay.Values.Sum()}");
        text.Append($" · 나눔 {society.Left.HelpsByDay.Values.Sum()} → {society.Right.HelpsByDay.Values.Sum()}\n");
        Append(text, "고른 까닭", society.Reasons);
        Append(text, "역사", society.Facts);

        foreach ((string side, ImmutableArray<SocietyFact> facts) in new[] { ("왼쪽", society.OnlyLeft), ("오른쪽", society.OnlyRight) })
        {
            if (!facts.IsEmpty)
            {
                text.Append($"  {side}에만 있는 사건\n");
            }

            foreach (SocietyFact fact in facts.Take(Shown))
            {
                string who = string.Join(" ↔ ", new[] { fact.Npc, fact.Other }.Where(n => n is not null));
                string what = fact.Kind == "Befriended" ? who : string.Join(" · ", new[] { fact.What, who }.Where(n => n.Length > 0));
                text.Append($"    {fact.Tick}틱  {fact.Kind}  {what} · 원장 {fact.Cause}\n");
            }
        }
    }

    private static void Append(StringBuilder text, EconomyComparison economy, long ticksPerDay)
    {
        text.Append("\n경제  먼저 달라진 순서다. 순서이지 인과의 증명이 아니다\n");

        if (economy.Shock is { } shock)
        {
            text.Append($"  {shock.AtTick}틱  {shock.Line ?? $"{shock.Directive} {shock.Target}"}\n");
        }

        foreach (EconomyShift shift in economy.Shifts)
        {
            text.Append($"  {shift.First.Tick}틱  {NameOf(shift)}  {shift.First.Left} → {shift.First.Right}");
            text.Append($" · 가장 클 때 {shift.Largest.Left} → {shift.Largest.Right} ({shift.Largest.Tick}틱)");
            text.Append(shift.Last.Left == shift.Last.Right ? " · 끝에는 같다\n" : $" · 끝 {shift.Last.Left} → {shift.Last.Right}\n");
        }

        text.Append("  날마다 (왼쪽 → 오른쪽)\n");

        foreach ((EconomyDay a, EconomyDay b) in economy.LeftDays.Zip(economy.RightDays))
        {
            string markets = string.Join(" · ", a.Markets.Join(
                b.Markets, m => m.Market, m => m.Market, (x, y) => $"{x.Market} 값 {x.Price} → {y.Price}"));
            text.Append($"    {(a.Day * ticksPerDay) + 1}틱부터  {markets} · 거절 {a.Refused} → {b.Refused} · 굶은 주민 {a.Hungry} → {b.Hungry}\n");
        }
    }

    private static string NameOf(EconomyShift shift) => shift.What switch
    {
        "price" => $"{shift.Subject} 값",
        "stock" => $"{shift.Subject} 재고",
        "produced" => $"{shift.Subject} 생산",
        "consumed" => $"{shift.Subject} 소비",
        "trades" => "성립한 거래",
        "refused" => "성립하지 않은 거래",
        "hungry" => "굶은 주민",
        _ => shift.What,
    };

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
