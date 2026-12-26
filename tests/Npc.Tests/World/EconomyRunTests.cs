using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Builder;
using Npc.MasterData;
using Npc.Studio;
using Npc.Tests.WorldSpec;
using Npc.WorldSpec.Runs;
using Npc.WorldSpec.Scenarios;

namespace Npc.Tests.World;

/// <summary>농장 길이 막힌 회차와 대조군. 서버를 실제로 띄워 돌린 기록이고 시험들이 나눠 읽는다.</summary>
public sealed class MarketTownRuns : IAsyncLifetime
{
    private readonly string _root = Directory.CreateTempSubdirectory("npc-town-runs-").FullName;

    /// <summary>길이 막혔다 열린 회차.</summary>
    public RunRecord Closed { get; private set; } = null!;

    /// <summary>막지 않은 회차.</summary>
    public RunRecord Control { get; private set; } = null!;

    public async Task InitializeAsync()
    {
        Closed = await RunAsync("road-closed");
        Control = await RunAsync("road-closed-negative");
    }

    public Task DisposeAsync()
    {
        Directory.Delete(_root, recursive: true);
        return Task.CompletedTask;
    }

    /// <summary>회차 폴더를 베낀다. 기록을 고쳐 보는 시험이 쓴다.</summary>
    public string CopyOf(RunRecord run, string name)
    {
        string copy = Directory.CreateDirectory(Path.Combine(_root, name)).FullName;

        foreach (string file in Directory.EnumerateFiles(run.Folder, "*", SearchOption.AllDirectories))
        {
            string target = Path.Combine(copy, Path.GetRelativePath(run.Folder, file));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target);
        }

        return copy;
    }

    private Task<RunRecord> RunAsync(string scenario)
    {
        RunTarget target = RunTarget.Open(Town.MasterDataPath);

        return WorldRunner.RunAsync(
            new RunRequest
            {
                Target = target,
                Output = Path.Combine(_root, scenario),
                Server = ServerLocator.Find(null, null, AppContext.BaseDirectory),
                Scenario = ScenarioFile.Load(
                    Path.Combine(Town.Root, "scenarios", $"{scenario}.jsonl"), Town.Root, MasterDataLoader.Load(target.Masterdata)),
                Npcs = 40,
                Days = 6,
            },
            CancellationToken.None);
    }
}

/// <summary>
/// V2-405 — 끝난 회차에서 값과 재고가 왜 달라졌는지를 읽는다. 사람이 화면에서 보는 수치는 전부 여기의 읽기 모델에서 온다.
/// </summary>
public sealed class EconomyRunTests(MarketTownRuns runs) : IClassFixture<MarketTownRuns>
{
    /// <summary>
    /// 표본에 딸린 시나리오가 <c>npc world test</c> 의 길로 통과하고 대조군은 기대가 깨진다.
    /// 회차가 규칙 파일을 안 넘기면 세계 지시가 갈 곳이 없어 서버가 실패한다.
    /// </summary>
    [Fact]
    public void SampleScenarios_PassThroughTheRunner()
    {
        foreach ((RunRecord run, bool control) in new[] { (runs.Closed, false), (runs.Control, true) })
        {
            ScenarioScore score = ScenarioScorer.Score(run);
            Assert.Equal(control, score.NegativeControl);
            Assert.True(score.Passed, string.Join('\n', score.Verdicts.Select(v => $"{v.Outcome} {v.Expectation.Text}")));
        }
    }

    /// <summary>
    /// 읽는 쪽의 타입은 서버의 것과 따로 있다(참조할 수 없다). 서버가 쓴 것을 한 칸이라도 놓치거나 바꿔 읽으면
    /// 화면과 비교가 보고서와 다른 수치를 말한다.
    /// </summary>
    [Fact]
    public void Report_IsReadWithoutLoss()
    {
        JsonObject written = JsonNode.Parse(File.ReadAllText(Path.Combine(runs.Closed.Folder, RunFiles.Simulation)))!.AsObject();
        JsonObject read = JsonSerializer.SerializeToNode(runs.Closed.Economy, EconomyReport.Json)!.AsObject();

        foreach (string part in new[] { "economy", "series", "trips", "refusals", "groups", "broken", "stateHash", "residents" })
        {
            Assert.True(JsonNode.DeepEquals(written[part], read[part]), part);
        }

        // 일부만 뽑은 회차에서 안의 첨자와 id 는 다르다. 원장이 다른 기록과 같은 번호로 말해야 이어 볼 수 있다.
        EconomyLedger ledger = runs.Closed.Ledger!;
        HashSet<int> npcs = [.. runs.Closed.Link.Rows.Select(r => r.Npc)];
        Assert.Equal(1, ledger.Oldest);
        Assert.All(ledger.Entries, e => Assert.True(e.Npc is null || npcs.Contains(e.Npc.Value)));
        Assert.Equal(ledger.Last, ledger.Entries[^1].Seq);
    }

    /// <summary>
    /// 날마다의 합이 보고서의 합계와 같고, 막은 줄을 원인으로 대며, 달라진 것은 전부 그 뒤다.
    /// </summary>
    [Fact]
    public void Compare_TracesTheShortageToTheClosedRoad()
    {
        RunComparison comparison = RunComparison.Of(runs.Control, runs.Closed);
        EconomyComparison economy = comparison.Economy!;

        Assert.True(comparison.Comparable);
        Assert.Equal(("CloseRoute", "farm_road"), (economy.Shock!.Directive, economy.Shock.Target));
        Assert.Equal("CloseRoute", comparison.FirstDivergence!.Cause.Kind);
        Assert.Equal(Certainty.Assumed, comparison.FirstDivergence.Cause.Certainty);
        Assert.Contains("farm_road", comparison.FirstDivergence.Cause.Scenario, StringComparison.Ordinal);

        Assert.All(economy.Shifts, s => Assert.True(s.First.Tick > economy.Shock.AtTick));
        EconomyShift price = Assert.Single(economy.Shifts, s => s is { What: "price", Subject: "market/bread" });
        Assert.True(price.Largest.Right > price.Largest.Left);

        foreach (GoodStock good in runs.Closed.Economy!.Economy.Goods)
        {
            Assert.Equal(good.Produced, economy.RightDays.Sum(d => d.Goods.Single(g => g.Good == good.Id).Produced));
            Assert.Equal(good.Consumed, economy.RightDays.Sum(d => d.Goods.Single(g => g.Good == good.Id).Consumed));
        }

        RunComparisonTests.AssertShape("compare.json", "world", "compare", runs.Control.Folder, runs.Closed.Folder, "--json");
    }

    /// <summary>다른 지시가 둘이면 어느 것 때문인지 가를 수 없다. 그럴듯한 쪽을 고르지 않는다.</summary>
    [Fact]
    public void Compare_DoesNotChooseBetweenTwoShocks()
    {
        string copy = runs.CopyOf(runs.Closed, "two-shocks");
        File.AppendAllText(
            Path.Combine(copy, RunFiles.Scenario),
            """{"at_tick": 14400, "world": "StopSource", "target": "wheat_field"}""" + "\n");

        RunComparison comparison = RunComparison.Of(runs.Control, RunRecord.Open(copy));

        Assert.Null(comparison.Economy!.Shock);
        Assert.Equal(Certainty.Unknown, comparison.FirstDivergence!.Cause.Certainty);
    }

    /// <summary>못 산 까닭은 세계가 견준 후보에 있다. 런타임에는 "재료가 모자란다" 로만 닿아 값 때문인지 재고 때문인지 모른다.</summary>
    [Fact]
    public void Explain_ShowsWhatTheBuyerCompared()
    {
        Dictionary<uint, LedgerEntry> refused = runs.Closed.Ledger!.Entries
            .Where(e => e.Kind == "TradeFailed" && e.Candidates.Length > 1)
            .ToDictionary(e => e.Correlation);
        DecisionRow decision = runs.Closed.Decisions!.Rows.First(
            d => d.Kind == Npc.Core.DecisionKind.StepFailed && refused.ContainsKey(d.Correlation));

        DecisionExplanation explanation = DecisionExplainer.Explain(
            runs.Closed, runs.Closed.Names.Of(decision.Npc), DecisionExplainer.IdOf(decision.Id));

        Assert.Equal(decision.Npc, explanation.Trade!.Npc);
        Assert.Equal(refused[decision.Correlation].Seq, explanation.Trade.Seq);
        Assert.All(explanation.Trade.Candidates, c => Assert.NotEqual("None", c.Why));

        RunComparisonTests.AssertShape(
            "explain.json", "world", "explain", runs.Closed.Folder, "--npc", explanation.NpcId,
            "--decision", explanation.DecisionId, "--json");
    }

    /// <summary>
    /// 화면의 수는 보고서의 수다. 화면이 따로 셈하거나 다른 때를 보면, 사람은 시험이 지키지 않는 것을 보고 판단한다.
    /// </summary>
    [Fact]
    public async Task Studio_ShowsTheNumbersOfTheReport()
    {
        await using WebApplication studio = Npc.Studio.Program.Build(
            new StudioOptions(Town.MasterDataPath, "127.0.0.1", 0, ReadOnly: true), []);
        await studio.StartAsync();
        using var http = new HttpClient { BaseAddress = new Uri(studio.Urls.First()) };
        EconomyReport report = runs.Closed.Economy!;

        string page = await http.GetStringAsync($"/economy?run={Uri.EscapeDataString(runs.Closed.Folder)}");

        foreach (GoodStock good in report.Economy.Goods)
        {
            Assert.Equal(
                [good.Initial, good.Produced, good.Consumed, good.Discarded, good.Held], RowOf(page, "data-good", good.Id)[1..]);
        }

        foreach (MarketState market in report.Economy.Markets)
        {
            Assert.Equal(
                [market.Price, market.BasePrice, market.Stock, market.TargetStock, market.Unmet],
                RowOf(page, "data-market", $"{market.Account}/{market.Good}")[2..]);
        }

        string compare = await http.GetStringAsync(
            $"/runs/compare?left={Uri.EscapeDataString(runs.Control.Folder)}&right={Uri.EscapeDataString(runs.Closed.Folder)}");
        Assert.Contains("길을 막았다: farm_road", WebUtility.HtmlDecode(compare), StringComparison.Ordinal);

        await studio.StopAsync();
    }

    /// <summary>표에서 한 줄의 칸들. 수가 아닌 칸은 -1 이다.</summary>
    private static long[] RowOf(string page, string attribute, string value)
    {
        Match row = Regex.Match(page, $"<tr {attribute}=\"{Regex.Escape(value)}\"[^>]*>(.*?)</tr>", RegexOptions.Singleline);
        Assert.True(row.Success, value);

        return [.. Regex.Matches(row.Groups[1].Value, "<td[^>]*>(.*?)</td>", RegexOptions.Singleline)
            .Select(cell => Regex.Replace(cell.Groups[1].Value, "<[^>]*>", string.Empty).Trim())
            .Select(text => long.TryParse(text, NumberStyles.AllowThousands, CultureInfo.InvariantCulture, out long number) ? number : -1)];
    }
}
