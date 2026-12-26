using System.Collections.Immutable;
using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Npc.Contracts;
using Npc.Core;
using Npc.Core.Plan;
using Npc.MasterData;
using Npc.Planning;
using Npc.Studio;
using Npc.Studio.Components.Pages;
using Npc.Tests.World;
using Npc.WorldSpec.Diagnostics;
using Npc.WorldSpec.Runs;

namespace Npc.Tests.WorldSpec;

/// <summary>회차 비교와 결정 설명. 모르는 것을 안다고 하지 않는지를 같이 본다.</summary>
[Collection(WorldRunCollection.Name)]
public sealed class RunComparisonTests(WorldRunFixture fixture)
{
    /// <summary>같은 조건의 두 회차는 갈라지지 않는다.</summary>
    [Fact]
    public void Compare_SameConditionsDoNotDiverge()
    {
        RunComparison comparison = RunComparison.Of(fixture.Normal, fixture.NormalAgain);

        Assert.True(comparison.Same);
        Assert.Empty(comparison.Conditions);
        Assert.Null(comparison.FirstDivergence);
        Assert.Equal(0, comparison.Impact.AffectedNpcs);
    }

    /// <summary>시장이 닫힌 날은 닫은 줄 때문에 갈라진다. 어느 쪽에 놓아도 같은 원인이다.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Compare_NamesTheClosureAsTheCause(bool swapped)
    {
        RunComparison comparison = swapped
            ? RunComparison.Of(fixture.Closed, fixture.Normal)
            : RunComparison.Of(fixture.Normal, fixture.Closed);

        RunDivergence first = comparison.FirstDivergence!;
        RunRowView refused = (swapped ? first.Left : first.Right)!;

        Assert.True(comparison.Comparable);
        Assert.Equal("scenario", Assert.Single(comparison.Conditions).Name);
        Assert.Equal("ClosePlace", first.Cause.Kind);
        Assert.Equal(Certainty.Confirmed, first.Cause.Certainty);
        Assert.Contains("\"market\"", first.Cause.Scenario, StringComparison.Ordinal);
        Assert.Equal(nameof(ActionFailReason.Unreachable), refused.Reason);
        Assert.NotEmpty(comparison.Impact.Arrivals);
        Assert.InRange(comparison.Impact.AffectedNpcs, 1, comparison.Impact.TotalNpcs);
    }

    /// <summary>
    /// 근거를 치우면 설명도 사라진다. 시기가 맞는다는 이유로 원인을 지어내지 않는다.
    /// </summary>
    [Fact]
    public void Compare_WithoutEvidenceSaysUnknown()
    {
        string copy = fixture.CopyOf(fixture.Closed, "no-evidence");
        File.Copy(
            Path.Combine(fixture.Normal.Folder, RunFiles.Scenario), Path.Combine(copy, RunFiles.Scenario), overwrite: true);

        RunCause cause = RunComparison.Of(fixture.Normal, RunRecord.Open(copy)).FirstDivergence!.Cause;

        Assert.Equal(RunCause.UnknownKind, cause.Kind);
        Assert.Equal(Certainty.Unknown, cause.Certainty);
        Assert.Contains("설명 불가", cause.Detail, StringComparison.Ordinal);
    }

    /// <summary>시드가 다르면 그것을 먼저 말하고, 시나리오가 맞아떨어져도 원인을 단정하지 않는다.</summary>
    [Fact]
    public void Compare_OtherConditionsComeFirstAndBlockTheCause()
    {
        string copy = fixture.CopyOf(fixture.Closed, "other-seed");
        string path = Path.Combine(copy, RunFiles.Manifest);
        RunManifest manifest = RunManifest.Read(path);
        (manifest with { Seed = manifest.Seed + 1 }).Write(path);

        RunComparison comparison = RunComparison.Of(fixture.Normal, RunRecord.Open(copy));

        Assert.False(comparison.Comparable);
        Assert.Equal("seed", comparison.Conditions[0].Name);
        Assert.Equal(Certainty.Unknown, comparison.FirstDivergence!.Cause.Certainty);
    }

    /// <summary>
    /// 세계를 고친 뒤에도 고치기 전의 회차와 견준다. 회차가 세계를 가리키기만 하던 때에는 고치는 순간 앞 회차를 읽지 못했다.
    /// 대장장이를 늘리면 뒤 직업의 번호가 밀리는데, 그래도 농부는 농부와 견준다. 원인은 단정하지 않는다.
    /// </summary>
    [Fact]
    public void Compare_WorksAcrossAnEditOfTheWorld()
    {
        using var world = new WorldFixture();
        world.Build();
        RunRecord before = Preview(world, "before");

        world.Edit(root =>
        {
            root.Set("professions/1/count", "8");
            root.Set("regions/0/places/6/capacity", "8");
        });
        world.Build();
        RunRecord after = Preview(world, "after");

        Assert.NotEqual(before.Names.Of(31), after.Names.Of(31));

        RunComparison comparison = RunComparison.Of(before, after);

        Assert.Contains(comparison.Conditions, c => c is { Name: "npcs", Left: "60", Right: "62" });
        Assert.DoesNotContain(comparison.Conditions, c => c.Name == "serverVersion");
        Assert.Equal(Certainty.Unknown, comparison.FirstDivergence!.Cause.Certainty);
        Assert.Equal(62, comparison.Impact.TotalNpcs);
        Assert.Contains(comparison.Impact.Arrivals, d => d is { Profession: "blacksmith", Name: "smithy" } && d.Right > d.Left);
        Assert.All(
            comparison.Impact.FirstAffected.Where(d => d is { Left: not null, Right: not null }),
            d => Assert.Equal(d.Left!.Npc, d.Right!.Npc));

        // 새로 온 사람은 오른쪽에만 있다.
        RunDivergence joined = RunComparison.DivergenceOf(before, after, "blacksmith_08")!;
        Assert.Equal("blacksmith_08", joined.Npc);
        Assert.Null(joined.Left);
        Assert.NotNull(joined.Right);
    }

    private static RunRecord Preview(WorldFixture world, string name)
    {
        string folder = Path.Combine(world.Directory, "reports", name);
        (int code, _, string error) = DiagnosticCatalogTests.Run("world", "preview", world.Directory, "--out", folder);
        Assert.True(code == 0, error);

        return RunRecord.Open(folder);
    }

    /// <summary>막힌 이동 뒤의 결정을 시장 폐쇄까지 거슬러 설명한다.</summary>
    [Fact]
    public void Explain_TracesTheDecisionToTheClosure()
    {
        DecisionRow decision = FailPolicyAfterClosure();
        string npc = fixture.Closed.Names.Of(decision.Npc);

        DecisionExplanation explanation = DecisionExplainer.Explain(
            fixture.Closed, npc, DecisionExplainer.IdOf(decision.Id), fixture.Normal);

        Assert.Equal("ClosePlace", explanation.Cause.Kind);
        Assert.Equal(Certainty.Confirmed, explanation.Certainty);
        Assert.Contains(explanation.Facts, f => f is { Fact: "NpcActionFailed=Unreachable", Source: "event", Sequence: > 0 });
        Assert.Contains(explanation.Facts, f => f.Source == "scenario");
        Assert.Contains(explanation.Candidates, c => c.Action == decision.Action);
        Assert.Equal(decision.Action, explanation.Chosen!.Action);
        Assert.Equal("ClosePlace", explanation.Divergence!.Cause);
        Assert.True(explanation.Divergence.FirstTick <= decision.Tick);
    }

    /// <summary>
    /// 실패가 이어져 가만히 서 있는 NPC 에게 "왜 안 움직이나" 를 물으면 언제까지 쉬는지와 무엇 때문인지가 나온다 (V2-912).
    /// 기록이 말하는 때에 실제로 다시 움직였는지도 견준다.
    /// </summary>
    [Fact]
    public void Explain_SaysWhyAnNpcStandsStill()
    {
        DecisionLog log = fixture.Closed.Decisions!;
        DecisionRow resting = log.Rows.First(d => d.Kind == DecisionKind.RetryDelayed
            && log.Rows.FirstOrDefault(n => n.Npc == d.Npc && n.Id > d.Id) is { } next && next.Tick > d.UntilTick);

        DecisionExplanation explanation = DecisionExplainer.Explain(
            fixture.Closed, fixture.Closed.Names.Of(resting.Npc), DecisionExplainer.IdOf(resting.Id));

        Assert.Equal("ClosePlace", explanation.Cause.Kind);
        Assert.Equal(Certainty.Confirmed, explanation.Certainty);
        Assert.True(explanation.Wait!.Failures > 1);
        Assert.Equal(resting.UntilTick, explanation.Wait.UntilTick);
        Assert.Equal(
            explanation.Wait.UntilTick,
            fixture.Closed.Link.Rows.First(r => r.IsCommand && r.Npc == resting.Npc && r.Tick > resting.Tick).Tick);
    }

    /// <summary>부모 결정을 잃은 기록은 원인을 모른다고 한다. 중간에서 멈춘 것을 뿌리라고 하지 않는다.</summary>
    [Fact]
    public void Explain_LostParentIsUnknown()
    {
        DecisionRow decision = FailPolicyAfterClosure();
        string copy = fixture.CopyOf(fixture.Closed, "lost-parent");
        string path = Path.Combine(copy, RunFiles.Decisions);
        string[] kept = [.. File.ReadAllLines(path)
            .Where(l => !l.StartsWith($"{{\"id\":{decision.Parent},", StringComparison.Ordinal))];
        File.WriteAllLines(path, kept);

        DecisionExplanation explanation = DecisionExplainer.Explain(
            RunRecord.Open(copy), fixture.Closed.Names.Of(decision.Npc), DecisionExplainer.IdOf(decision.Id));

        Assert.Equal(Certainty.Unknown, explanation.Certainty);
        Assert.Contains("설명 불가", explanation.Cause.Detail, StringComparison.Ordinal);
    }

    /// <summary>
    /// 이탈 판정은 플랜이 나중에 찾아갈 곳까지 한꺼번에 따져 하루의 첫 틱부터 걸린다. 그것을 NPC 가 한 일의
    /// 이유로 대지 않고, 스캔마다 되풀이해 적지도 않는다.
    /// </summary>
    [Fact]
    public void ReplanRequest_IsNotTheReasonForWhatTheNpcDid()
    {
        string copy = fixture.CopyOf(fixture.Normal, "first-ticks");
        string path = Path.Combine(copy, RunFiles.Decisions);
        ImmutableArray<DecisionRow> rows = fixture.Normal.Decisions!.Rows;
        DecisionRow request = rows.First(d => d.Cause == DecisionCause.Deviation);

        // 청한 것이 마지막 결정인 회차를 만든다.
        File.WriteAllLines(path, [.. File.ReadLines(path).Take(1 + (int)request.Id)]);
        RunRecord run = RunRecord.Open(copy);
        string npc = run.Names.Of(request.Npc);

        Assert.Equal(nameof(DecisionKind.PlanSwap), DecisionExplainer.Explain(run, npc, decisionId: null).Kind);
        Assert.Contains(
            "행동은", DecisionExplainer.Explain(run, npc, DecisionExplainer.IdOf(request.Id)).Cause.Detail, StringComparison.Ordinal);

        Assert.All(
            rows.Where(d => d.Kind is DecisionKind.PlanSwap || d.Cause == DecisionCause.Deviation).GroupBy(d => d.Npc),
            own => Assert.True(
                own.Count(d => d.Cause == DecisionCause.Deviation) <= own.Count(d => d.Kind == DecisionKind.PlanSwap)));
    }

    /// <summary>남의 결정 번호를 이 NPC 의 이유로 설명하지 않는다.</summary>
    [Fact]
    public void Explain_RefusesAnotherNpcsDecision()
    {
        DecisionRow decision = FailPolicyAfterClosure();
        int other = fixture.Closed.Decisions!.Rows.First(d => d.Npc != decision.Npc).Npc;

        WorldSpecException error = Assert.Throws<WorldSpecException>(() => DecisionExplainer.Explain(
            fixture.Closed, fixture.Closed.Names.Of(other), DecisionExplainer.IdOf(decision.Id)));

        Assert.Equal("W658", Assert.Single(error.Diagnostics).Code);
    }

    /// <summary>
    /// <c>--json</c> 의 필드가 골든과 같다. Studio 와 MCP 도 같은 모양을 읽으므로 이름이 바뀌면 여기서 멈춘다.
    /// 골든의 값은 예시다. 이름과 자리만 본다.
    /// </summary>
    [Fact]
    public void Json_KeepsTheContractFields()
    {
        DecisionRow decision = FailPolicyAfterClosure();

        AssertShape("explain.json",
            "world", "explain", fixture.Closed.Folder,
            "--npc", fixture.Closed.Names.Of(decision.Npc),
            "--decision", DecisionExplainer.IdOf(decision.Id),
            "--against", fixture.Normal.Folder,
            "--json");
        AssertShape("compare.json", "world", "compare", fixture.Normal.Folder, fixture.Closed.Folder, "--json");
    }

    /// <summary>
    /// Studio 의 화면이 <c>npc world explain</c> 과 같은 까닭을 말한다. 실제로 띄워 HTTP 로 읽는다 —
    /// 화면이 이유를 다시 쓰거나 대역의 답을 사실처럼 보이면 여기서 갈린다.
    /// </summary>
    [Fact]
    public async Task Studio_SaysWhatExplainSays()
    {
        DecisionRow decision = FailPolicyAfterClosure();
        string npc = fixture.Closed.Names.Of(decision.Npc);
        string id = DecisionExplainer.IdOf(decision.Id);

        (int code, string output, string error) = DiagnosticCatalogTests.Run(
            ["world", "explain", fixture.Closed.Folder, "--npc", npc, "--decision", id, "--json"]);
        Assert.True(code == 0, error);
        JsonNode cli = JsonNode.Parse(output)!;

        await using WebApplication studio = Npc.Studio.Program.Build(
            new StudioOptions(fixture.Target.Masterdata, "127.0.0.1", 0, ReadOnly: true), []);
        await studio.StartAsync();
        using var http = new HttpClient { BaseAddress = new Uri(studio.Urls.First()) };

        string page = WebUtility.HtmlDecode(await http.GetStringAsync(RunView.UrlOf(fixture.Closed.Folder, npc, id)));

        Assert.Contains((string)cli["cause"]!["detail"]!, page, StringComparison.Ordinal);
        Assert.Contains((string)cli["cause"]!["scenario"]!, page, StringComparison.Ordinal);
        Assert.Contains((string)cli["decisionId"]!, page, StringComparison.Ordinal);
        Assert.All(cli["facts"]!.AsArray(), f => Assert.Contains((string)f!["fact"]!, page, StringComparison.Ordinal));
        Assert.Equal("assumed", (string?)cli["result"]!["certainty"]);
        Assert.Contains("대역이 정한 결과다", page, StringComparison.Ordinal);

        page = WebUtility.HtmlDecode(
            await http.GetStringAsync(CompareRuns.UrlOf(fixture.Normal.Folder, fixture.Closed.Folder)));

        Assert.Contains(
            RunComparison.Of(fixture.Normal, fixture.Closed).FirstDivergence!.Cause.Detail, page, StringComparison.Ordinal);
    }

    /// <summary>
    /// 되살려 이어 돈 회차는 처음부터 돈 회차와 조건이 다르다. 같다고 하면 결정론이 깨진 것처럼 읽힌다.
    /// 이 칸이 없던 때의 기록은 처음부터 돈 것이다.
    /// </summary>
    [Fact]
    public void Compare_AResumedRunIsNotTheSameConditions()
    {
        RunComparison resumed = RunComparison.Of(fixture.Normal, With("resumed", m => m["startTick"] = 1440));
        Assert.False(resumed.Comparable);
        Assert.Equal(new ConditionDifference("startTick", "0", "1440"), Assert.Single(resumed.Conditions));

        Assert.Empty(RunComparison.Of(fixture.Normal, With("older", m => m.Remove("startTick"))).Conditions);
    }

    /// <summary>
    /// 구워 둔 플랜이 다르면 조건이 다르다. 조건이 같다고 하면 차이가 설명되지 않는 것으로 남는다.
    /// 올린 순서 · 들여쓰기 · 판 번호만 다른 같은 플랜은 같은 조건이고, 적혀 있지 않은 회차는 모른다고 한다.
    /// </summary>
    [Fact]
    public void Compare_DifferentPlansAreADifferentCondition()
    {
        MasterDataSet data = Town.Data;
        CompiledPlan first = data.Fallbacks!.Plans[0].Plan;
        CompiledPlan other = data.Fallbacks.Plans[1].Plan;

        Action<JsonObject> Baked(params (int Bucket, CompiledPlan Plan)[] loaded)
        {
            PlanStore store = PlanStore.CreateIdleOnly(data);

            foreach ((int bucket, CompiledPlan plan) in loaded)
            {
                store.SetBucket(BucketKey.FromIndex(bucket), plan);
            }

            return m => m["plans"] = JsonSerializer.SerializeToNode(
                PlanStoreIo.StampOf(store, data), JsonSerializerOptions.Web);
        }

        JsonNode document = JsonNode.Parse(PlanStoreIo.Serialize(BucketKey.FromIndex(0), first, data))!["plan"]!;
        CompiledPlan flat = first with { SourceJson = document.ToJsonString() };
        CompiledPlan indented = first with
        {
            SourceJson = document.ToJsonString(new JsonSerializerOptions { WriteIndented = true }),
            Version = 7,
        };

        RunRecord baked = With("baked", Baked((0, flat), (1, other)));
        RunRecord again = With("baked-again", Baked((1, other), (0, indented)));
        RunRecord edited = With("baked-edited", Baked((0, flat), (1, flat)));

        Assert.Empty(RunComparison.Of(baked, again).Conditions);

        RunComparison comparison = RunComparison.Of(baked, edited);
        Assert.False(comparison.Comparable);
        Assert.Equal("plans", Assert.Single(comparison.Conditions).Name);

        // 실제로 돌린 회차에는 서버가 적은 값이 있다.
        Assert.Equal("plans", Assert.Single(RunComparison.Of(fixture.Normal, baked).Conditions).Name);
        Assert.Null(RunComparison.UnknownConditionOf(fixture.Normal.Manifest, fixture.NormalAgain.Manifest));

        RunRecord older = With("no-plans", m => m.Remove("plans"));
        Assert.Empty(RunComparison.Of(older, baked).Conditions);
        Assert.NotNull(RunComparison.UnknownConditionOf(older.Manifest, baked.Manifest));
    }

    /// <summary>조건만 고친 평소 회차의 사본.</summary>
    private RunRecord With(string name, Action<JsonObject> edit)
    {
        string copy = fixture.CopyOf(fixture.Normal, name);
        string path = Path.Combine(copy, RunFiles.Manifest);
        JsonObject manifest = JsonNode.Parse(File.ReadAllText(path))!.AsObject();
        edit(manifest);
        File.WriteAllText(path, manifest.ToJsonString());
        return RunRecord.Open(copy);
    }

    /// <summary>
    /// 게임서버에 붙여 돌린 기록은 들여서 읽고, 그 결과는 가정이 아니다. 다른 세계의 기록은 들이지 않는다 —
    /// 번호에 틀린 이름이 붙는다.
    /// </summary>
    [Fact]
    public void Adopt_ReadsAGameServerRecordAsFact()
    {
        string copy = fixture.CopyOf(fixture.Normal, "from-game");
        File.Delete(Path.Combine(copy, RunFiles.Manifest));
        Directory.Delete(Path.Combine(copy, RunFiles.Definitions), recursive: true);
        string path = Path.Combine(copy, RunFiles.Summary);
        JsonNode summary = JsonNode.Parse(File.ReadAllText(path))!;
        summary["conditions"]!["gameServer"] = true;
        File.WriteAllText(path, summary.ToJsonString());

        RunRecord run = WorldRunner.Adopt(copy, fixture.Target);
        DecisionRow moved = run.Decisions!.Rows.First(
            d => d.Kind == DecisionKind.PlanSwap && DecisionExplainer.Explain(run, run.Names.Of(d.Npc), DecisionExplainer.IdOf(d.Id)).Result is not null);

        Assert.Equal(
            Certainty.Confirmed,
            DecisionExplainer.Explain(run, run.Names.Of(moved.Npc), DecisionExplainer.IdOf(moved.Id)).Result!.Certainty);
        Assert.Equal("gameServer", Assert.Single(RunComparison.Of(fixture.Normal, run).Conditions, c => c.Name != "scenario").Name);

        File.Delete(Path.Combine(copy, RunFiles.Manifest));
        Directory.Delete(Path.Combine(copy, RunFiles.Definitions), recursive: true);
        summary["conditions"]!["contentHash"] = new string('0', 64);
        File.WriteAllText(path, summary.ToJsonString());

        Assert.Equal(
            "W651",
            Assert.Single(Assert.Throws<WorldSpecException>(() => WorldRunner.Adopt(copy, fixture.Target)).Diagnostics).Code);
        Assert.False(File.Exists(Path.Combine(copy, RunFiles.Manifest)));
    }

    /// <summary>명령의 <c>--json</c> 이 골든과 같은 모양인가.</summary>
    internal static void AssertShape(string golden, params string[] args)
    {
        (int code, string output, string error) = DiagnosticCatalogTests.Run(args);

        Assert.True(code == 0, error);
        AssertShape(
            JsonNode.Parse(File.ReadAllText(TestPaths.At("tests", "golden", "world", golden))),
            JsonNode.Parse(output),
            golden);
    }

    /// <summary>객체는 이름이 전부 같아야 하고, 배열은 칸마다 골든의 첫 칸과 견준다. null 은 이름만 본다.</summary>
    private static void AssertShape(JsonNode? expected, JsonNode? actual, string path)
    {
        if (expected is null || actual is null)
        {
            return;
        }

        Assert.True(expected.GetValueKind() == actual.GetValueKind()
            || (expected.GetValueKind() is JsonValueKind.True or JsonValueKind.False
                && actual.GetValueKind() is JsonValueKind.True or JsonValueKind.False),
            $"{path}: {expected.GetValueKind()} → {actual.GetValueKind()}");

        if (expected is JsonObject fields)
        {
            Assert.Equal(
                $"{path}: {string.Join(' ', fields.Select(f => f.Key))}",
                $"{path}: {string.Join(' ', actual.AsObject().Select(f => f.Key))}");

            foreach ((string name, JsonNode? value) in fields)
            {
                AssertShape(value, actual[name], $"{path}/{name}");
            }
        }
        else if (expected is JsonArray examples)
        {
            foreach (JsonNode? item in actual.AsArray())
            {
                Assert.True(examples.Count > 0, $"{path}: 골든에 예시가 없다");
                AssertShape(examples[0], item, path + "[]");
            }
        }
    }

    private DecisionRow FailPolicyAfterClosure() => fixture.Closed.Decisions!.Rows.First(d =>
        d.Kind == DecisionKind.FailPolicy
        && d.Action is not null
        && fixture.Closed.Decisions.Find(d.Parent)?.Reason == nameof(ActionFailReason.Unreachable));
}
