using System.Text.Json.Nodes;
using Microsoft.Extensions.AI;
using Npc.Contracts;
using Npc.Core;
using Npc.Host;
using Npc.Host.Replan;
using Npc.Host.World;
using Npc.Llm;
using Npc.Planning;
using Npc.Sim.Validation;
using Npc.Tests.Fakes;
using Npc.Tests.Llm;
using Npc.Tests.Runtime;
using Npc.World;

namespace Npc.Tests.World;

/// <summary>
/// V2-505 (P04) — 고중요도 결정의 제안. 모델이 막히든 늦든 예산이 떨어지든 세계는 제 갈 길을 간다.
/// 모델은 전부 가짜다. 돈이 드는 회차는 V2-907 이다.
/// </summary>
[Collection(AllocationCollection.Name)]
public sealed class WorldProposalTests : IDisposable
{
    private readonly string _scenario = Path.GetTempFileName();

    public void Dispose() => File.Delete(_scenario);

    // ── 판정 ─────────────────────────────────────────────────────

    /// <summary>
    /// 청하는 것만으로는 세계가 바뀌지 않는다. 급한 사람부터 상한까지만 청하고, 답이 없으면 기한에 스스로 닫는다.
    /// </summary>
    [Fact]
    public void Asking_ChangesNothingAndNeverPilesUp()
    {
        Town silent = HungryTown(), asking = HungryTown();
        asking.Engine.AsksForProposals = true;

        for (long end = 3 * silent.Def.DayTicks; silent.Tick < end;)
        {
            silent.Step();
            asking.Step();
            Assert.True(asking.State.Decisions.Count <= WorldEngine.MaxOpenDecisions);
            Assert.All(asking.State.Decisions, d => Assert.True(d.Deadline >= asking.Tick));
        }

        WorldRecord[] decisions = [.. asking.Journal.Where(IsDecision)];
        Assert.NotEmpty(decisions);
        Assert.All(decisions.Where(r => r.Kind == RecordKind.DecisionClosed), r => Assert.Equal((byte)DecisionWhy.Late, r.Reason));

        // 대조 — 끄면 하나도 없다. 나머지 기록은 순번 말고는 같다.
        Assert.DoesNotContain(silent.Journal, IsDecision);
        Assert.Equal(
            silent.Journal.Select(Deed),
            asking.Journal.Where(r => !IsDecision(r)).Select(Deed));
    }

    /// <summary>답은 지금의 세계에 비추어 판정한다. 멀쩡한 답도 기다리는 사이에 사정이 바뀌었으면 버린다.</summary>
    [Theory]
    [InlineData("", DecisionWhy.None)]
    [InlineData("failed", DecisionWhy.Invalid)]
    [InlineData("late", DecisionWhy.Late)]
    [InlineData("fed", DecisionWhy.Stale)]
    [InlineData("left", DecisionWhy.Gone)]
    public void Answer_IsJudgedAgainstTheWorldNow(string meanwhile, DecisionWhy expected)
    {
        Town town = AskingTown(out OpenDecision asked);
        long tick = town.Tick;

        switch (meanwhile)
        {
            case "late":
                tick = asked.Deadline + 1;
                break;

            case "fed":
                Give(town, asked.Resident, town.Good("bread"), 1);
                town.StepTo(town.Tick + town.Def.PeriodTicks);
                tick = town.Tick;
                break;

            case "left":
                town.Engine.Shock(ShockKind.Focus, town.State.Residents[asked.Resident].Zone.Value, on: false, town.Tick);
                town.StepTo(town.Tick + town.Def.PeriodTicks);
                tick = town.Tick;
                break;

            default:
                break;
        }

        DecisionWhy failure = meanwhile == "failed" ? DecisionWhy.Invalid : DecisionWhy.None;
        Assert.Equal(expected, town.Engine.Propose(asked.RequestId, failure, tick));

        HistoryEntry written = town.State.History.Last();
        Assert.Equal(expected == DecisionWhy.None ? HistoryKind.DecisionAdopted : HistoryKind.DecisionRejected, written.Kind);
        Assert.Equal((asked.RequestId, (int)expected), (written.Target, written.After));

        // 같은 답이 다시 와도 한 번이다.
        string hash = town.State.Hash();
        Assert.Null(town.Engine.Propose(asked.RequestId, DecisionWhy.None, tick));
        Assert.Equal(hash, town.State.Hash());

        // 판정까지 저널에 있다. 모델 없이 재생해도 같은 세계다.
        var replayed = new WorldState(town.Def, town.State.Residents);
        town.Collect();
        Assert.All(town.Journal, r => replayed.Apply(r));
        Assert.Equal(hash, replayed.Hash());
    }

    // ── 진짜 컴파일러·예산·킬스위치와 함께 ──────────────────────────

    /// <summary>
    /// 모델이 어떻게 망가져도 회차는 끝까지 돌고, 원장은 모델을 아예 안 쓴 회차와 같다. 거절한 까닭은 역사에 남는다.
    /// </summary>
    [Theory]
    [InlineData("blocked", DecisionWhy.Blocked)]
    [InlineData("budget", DecisionWhy.OverBudget)]
    [InlineData("down", DecisionWhy.Unreachable)]
    [InlineData("garbage", DecisionWhy.Invalid)]
    public async Task BrokenModel_LeavesTheWorldAlone(string trouble, DecisionWhy expected)
    {
        FakeChatClient model = trouble switch
        {
            "down" => new FakeChatClient(new HttpRequestException("no route to host")),
            "garbage" => new FakeChatClient("I would rather write a poem."),
            _ => new FakeChatClient(Reply),
        };
        var switches = new KillSwitchState();

        if (trouble == "blocked")
        {
            switches.Fire(KillSwitchTarget.T1);
            switches.Fire(KillSwitchTarget.T2);
        }

        // 초당 몫이 사실상 0 이고 처음 들어 있던 한 건도 이미 썼다.
        var budget = new ReplanBudget(trouble == "budget" ? Plenty with { T1RequestsPerSecond = 1e-9 } : Plenty);

        if (trouble == "budget")
        {
            Assert.True(budget.TryAcquire(Tier.T1, 1, default));
        }

        await using NpcHost without = NewHost();
        await without.RunAsync(CancellationToken.None);
        await using NpcHost host = NewHost();
        StandaloneWorld world = host.World!;
        Connect(host, model, budget, switches, pumpNow: true);
        await host.RunAsync(CancellationToken.None);

        ProposalView proposals = world.Proposed();
        Assert.True(proposals.Asked > 0);
        Assert.Equal(0, proposals.Adopted);
        Assert.Equal([expected.ToString()], proposals.Rejected.Keys);
        Assert.Contains(world.History(0, StandaloneWorld.MaxPage, nameof(HistoryKind.DecisionRejected)).Entries,
            h => h.What.EndsWith("/" + expected, StringComparison.Ordinal));

        // 막힌 티어와 빈 예산은 부르지 않는다. 엉터리 답은 한 번만 다시 묻는다.
        long most = trouble is "blocked" or "budget" ? 0 : 2 * proposals.Asked;
        Assert.InRange(model.Calls, most == 0 ? 0 : 1, most);

        Assert.Equal(without.TicksProcessed, host.TicksProcessed);
        Assert.Equal(Balances(without.World!), Balances(world));
        Assert.Empty(world.State.CheckInvariants());
        Assert.Equal(0, host.Core.IndividualPlans.Assigned);
    }

    /// <summary>
    /// 모델이 기한을 넘겨 답한다. 틱은 기다리지 않고, 늦은 답은 버린다.
    ///
    /// 늦음은 틱으로 잰다. 스레드를 따로 두고 벽시계로 늦추면, 데워진 프로세스가 사흘을 70ms 에 끝내
    /// 워커가 깨기도 전에 회차가 닫힌 적이 있다.
    /// </summary>
    [Fact]
    public async Task SlowModel_DoesNotHoldTheTick()
    {
        await using NpcHost without = NewHost();
        await without.RunAsync(CancellationToken.None);
        await using NpcHost host = NewHost();
        using var model = new HeldClient();
        var waiting = new Queue<(long Due, Task Pump)>();
        ReplanWorker worker = null!;

        // 청할 때마다 부르기만 하고 돌아온다. 기한이 지난 옛 답은 그 자리에서 풀어 준다.
        worker = Connect(host, model, new ReplanBudget(Plenty), new KillSwitchState(), pumpNow: false, () =>
        {
            long now = host.World!.State.Tick;

            while (waiting.TryPeek(out (long Due, Task Pump) oldest) && oldest.Due <= now)
            {
                model.Release();
                waiting.Dequeue().Pump.GetAwaiter().GetResult();
            }

            waiting.Enqueue((now + WorldEngine.DecisionDeadlineTicks + 10, worker.PumpOnceAsync(CancellationToken.None).AsTask()));
        });

        await host.RunAsync(CancellationToken.None).WaitAsync(TimeSpan.FromMinutes(1));

        ProposalView proposals = host.World!.Proposed();
        Assert.NotEmpty(waiting);
        Assert.Equal(without.TicksProcessed, host.TicksProcessed);
        Assert.Equal(0, proposals.Adopted);
        Assert.Equal([nameof(DecisionWhy.Late)], proposals.Rejected.Keys);
        Assert.True(proposals.AfterClose > 0);
        Assert.Equal(Balances(without.World!), Balances(host.World));

        foreach ((_, Task pump) in waiting)
        {
            model.Release();
            await pump;
        }
    }

    /// <summary>대조 — 멀쩡한 모델이면 채택하고, 그 NPC 가 실제로 그 계획으로 갈아탄다.</summary>
    [Fact]
    public async Task GoodModel_IsAdopted()
    {
        var model = new FakeChatClient(Reply);
        await using NpcHost host = NewHost();
        bool followed = false;
        Connect(
            host, model, new ReplanBudget(Plenty), new KillSwitchState(), pumpNow: true,
            () => followed |= host.Store.PlanId.Any(IndividualPlanPool.IsIndividual));
        await host.RunAsync(CancellationToken.None);

        ProposalView proposals = host.World!.Proposed();
        Assert.True(proposals.Adopted > 0, $"{proposals.Asked} 건 가운데 채택이 없다: {string.Join(", ", proposals.Rejected)}");
        Assert.Equal(proposals.Adopted, host.Core.IndividualPlans.Assigned);
        Assert.True(followed, "채택했는데 아무도 그 계획으로 갈아타지 않았다");
        Assert.Empty(host.World.State.CheckInvariants());

        // 이름도 문장도 싣지 않는다. 플레이어가 쓴 글이 들어올 자리가 없다.
        Assert.All(model.UserPrompts, p => Assert.DoesNotContain("name", p, StringComparison.OrdinalIgnoreCase));
    }

    // ── 도우미 ───────────────────────────────────────────────────

    private static readonly ReplanBudgetLimits Plenty = new(1_000, 1_000, long.MaxValue / 4, 1_000_000, 0);

    /// <summary>표본 마을에서 네 단의 검증을 통과하는 답.</summary>
    private const string Reply = """
        {"schema": 1, "goal": "find_food", "reasoning": "test", "steps": [
          {"action": "MoveTo", "args": {"poi": "$market"}, "timeout_s": 1800},
          {"action": "Rest", "args": {"duration_s": 1800}, "timeout_s": 1800},
          {"action": "MoveTo", "args": {"poi": "$home"}, "timeout_s": 1800},
          {"action": "Rest", "args": {"duration_s": 3600}, "timeout_s": 3600}
        ], "on_step_fail": "fallback", "loop": false}
        """;

    private static bool IsDecision(WorldRecord r) => r.Kind is RecordKind.DecisionOpened or RecordKind.DecisionClosed;

    private static string Deed(WorldRecord r) =>
        $"{r.Tick}/{r.Kind}/{r.Actor}/{r.Subject}/{string.Join(',', r.Args)}/{string.Join(',', r.Postings)}";

    private static string Balances(StandaloneWorld world) => string.Join(
        '\n', Enumerable.Range(0, world.State.Residents.Length).Select(
            i => string.Join(',', Enumerable.Range(0, world.State.GoodCount).Select(g => world.State.Balance(i, g)))));

    /// <summary>한 사람의 목표가 막 바뀌어 요청이 열린 마을.</summary>
    private static Town AskingTown(out OpenDecision asked)
    {
        Town town = HungryTown();
        town.Engine.AsksForProposals = true;

        for (long end = town.Def.DayTicks; town.State.Decisions.Count == 0 && town.Tick < end;)
        {
            town.Step();
        }

        asked = town.State.Decisions[0];
        return town;
    }

    /// <summary>
    /// 아무도 먹을 것을 들고 있지 않은 마을. 온 마을이 관심 존이라, 관심을 끊은 존만 먼 존이 된다.
    /// </summary>
    private static Town HungryTown()
    {
        Town town = Town.Open(100, json => json["fidelity"] = JsonNode.Parse(
            """{"focusZones": ["town_center", "farmlands", "highland", "riverside"], "localHops": 0, "remoteHops": 1}"""));

        foreach (string food in (string[])["bread", "vegetable"])
        {
            int good = town.Good(food);

            for (int i = 0; i < town.State.Residents.Length; i++)
            {
                if (town.State.Balance(i, good) is var held and > 0)
                {
                    Give(town, i, good, -held);
                }
            }
        }

        return town;
    }

    private static void Give(Town town, int resident, int good, int amount) => town.Journal.Add(Applied(town, new WorldRecord
    {
        Seq = town.State.Seq + 1,
        Tick = town.Tick,
        Kind = RecordKind.Moved,
        Args = [good, amount, 0],
        Postings = [new Posting(amount > 0 ? Boundary.Produced : Boundary.Discarded, good, -amount), new Posting(resident, good, amount)],
    }));

    private static WorldRecord Applied(Town town, WorldRecord record)
    {
        town.Collect();
        Assert.True(town.State.Apply(record));
        return record;
    }

    /// <summary>장이 처음부터 닫혀 들고 있던 것을 다 먹으면 굶는다. 급한 결정이 생기는 조건이다.</summary>
    private const string ShutMarket = """{"at_tick": 1, "world": "CloseAccount", "target": "market"}""";

    private NpcHost NewHost()
    {
        string[] args =
        [
            "--loopback", "--no-llm", "--max-speed", "--no-dashboard", "--time-scale", "1200", "--npcs", "100", "--days", "3",
            "--masterdata", Town.MasterDataPath, "--planstore", Path.Combine(Town.Root, "planstore"),
            "--world", Town.SimPath, "--snapshot-interval-s", "0", "--scenario", _scenario,
        ];
        File.WriteAllText(_scenario, ShutMarket);
        Assert.True(HostOptions.TryParse(args, out HostOptions options, out string? error), error);
        Assert.True(options.TryResolvePaths(out options, out error), error);
        return NpcHost.Create(options, TextWriter.Null);
    }

    /// <summary>
    /// 조립 루트가 하는 것과 같은 컴파일러·라우터·예산을 가짜 모델에 물린다.
    /// </summary>
    /// <param name="pumpNow">청이 들어온 그 자리에서 워커를 한 번 돌린다. 스레드가 끼지 않아 결과가 늘 같다.</param>
    private static ReplanWorker Connect(
        NpcHost host, IChatClient model, ReplanBudget budget, KillSwitchState switches, bool pumpNow,
        Action? onAsk = null)
    {
        var compiler = new LlmPlanCompiler(
            host.Data, PromptPrefix.Build(host.Data, Town.MasterDataPath),
            LlmPlanCompilerTests.Options.Engine("gemini-3.1-flash-lite"), model, new CompileStatsCollector(),
            new DryRunValidator(host.Data), new Npc.Host.Replan.NeighborReuseSource(host.Plans, host.Data));
        var router = new TieredPlanCompiler(
            compiler, compiler, budget, () => host.Clock.Current)
        {
            Switches = switches,
        };

        ReplanWorker worker = null!;
        var source = new DecisionReplanSource(host.Core)
        {
            Asked = () =>
            {
                onAsk?.Invoke();

                if (pumpNow)
                {
                    Assert.True(worker.PumpOnceAsync(CancellationToken.None).AsTask().GetAwaiter().GetResult());
                }
            },
        };
        worker = new ReplanWorker(source, router, () => host.Clock.Current, 1) { OnResult = (job, result, _) => source.Note(job, result) };
        host.World!.Proposals = source;
        return worker;
    }

    /// <summary>놓아줄 때까지 답을 붙들고 있는 모델. 먼저 온 것부터 놓는다.</summary>
    private sealed class HeldClient : IChatClient
    {
        private readonly Queue<TaskCompletionSource<ChatResponse>> _held = new();

        public void Release() => _held.Dequeue().SetResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, Reply)));

        public Task<ChatResponse> GetResponseAsync(
            IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
        {
            var held = new TaskCompletionSource<ChatResponse>();
            _held.Enqueue(held);
            return held.Task;
        }

        public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
            IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public object? GetService(Type serviceType, object? serviceKey = null) => null;

        public void Dispose()
        {
        }
    }
}
