using Npc.Contracts;
using Npc.Core.Plan;
using Npc.Runtime;

namespace Npc.Tests.Runtime;

/// <summary>
/// 막힌 곳으로 가는 플랜이 매 틱 같은 실패를 돌던 회차의 회귀 (V2-912). 500명 세계에서 시장을 하루 닫으면
/// 실패가 76,830건이었고 게임서버가 그 명령을 다 받았다.
/// </summary>
public sealed class RetryPaceTests
{
    // 하네스는 600배속이다. 상한이 게임 30분 = 30틱이다.
    private static readonly int s_cap = new RetryPace(600).CapTicks;

    /// <summary>
    /// 첫 실패는 바로 다시 하고, 이어지면 느려지다가 상한에서 멈춘다. 아주 그만두지도 않는다.
    /// 막힌 스텝 앞에 "이미 있는 곳으로 가기" 나 "소지품 꺼내기" 가 있어도 마찬가지다 — 되돌아올 때마다 성공해서
    /// 끊긴 것으로 읽히기 쉽다. 실제 회차에서 주민 셋이 그렇게 하루에 678번 실패했다.
    /// </summary>
    [Theory]
    [InlineData("fallback", """{ "action": "MoveTo", "args": { "poi": "$workplace" } }""")]
    [InlineData("fallback", """{ "action": "MoveTo", "args": { "poi": "$home" } }, { "action": "MoveTo", "args": { "poi": "$workplace" } }""")]
    [InlineData("fallback", """{ "action": "Withdraw", "args": { "item": "bread", "count": 1 } }, { "action": "MoveTo", "args": { "poi": "$workplace" } }""")]
    [InlineData("retry_once", """{ "action": "MoveTo", "args": { "poi": "$workplace" } }""")]
    [InlineData("skip", """{ "action": "MoveTo", "args": { "poi": "$workplace" } }, { "action": "MoveTo", "args": { "poi": "$workplace" } }""")]
    public void Blocked_SlowsDownToTheCap(string policy, string steps)
    {
        Town town = NewTown(policy, steps);

        town.Run(1, 600);

        long[] late = [.. town.Failures.Where(t => t > 300)];
        int perRound = policy == "retry_once" ? 2 : 1;

        Assert.InRange(town.Failures[1] - town.Failures[0], 1, 2);
        Assert.InRange(late.Length, 300 / (s_cap + 3), ((300 / (s_cap / 2)) + 1) * perRound);
    }

    /// <summary>다시 열리면 상한 안에 간다.</summary>
    [Fact]
    public void Reopened_GoesWithinTheCap()
    {
        Town town = NewTown("fallback", """{ "action": "MoveTo", "args": { "poi": "$workplace" } }, { "action": "Rest", "args": { "duration_s": 36000 } }""");

        town.Run(1, 400);
        town.Blocked = false;
        int before = town.Failures.Count;
        town.Run(401, 401 + s_cap + 1);

        Assert.InRange(town.Failures.Count - before, 0, 1);
        Assert.Equal(1, town.H.Store.StepIndex[0]);
    }

    /// <summary>쉬는 중에도 인터럽트와 플랜 교체는 그 틱에 듣는다.</summary>
    [Fact]
    public void Waiting_StillHearsInterruptsAndSwaps()
    {
        Town town = NewTown("fallback", """{ "action": "MoveTo", "args": { "poi": "$workplace" } }""");
        PlanExecutorTests.Harness h = town.H;
        long now = town.RunUntilWaiting(1);
        int sent = h.Link.Commands.Count;

        h.Executor.ForceAction(0, h.Plans[h.Store.PlanId[0]].Steps[0], new Tick(now), h.Link);
        Assert.Equal(sent + 1, h.Link.Commands.Count);
        Assert.Equal((byte)StepStatus.Waiting, h.Store.StepStatus[0]);

        now = town.RunUntilWaiting(now + 1);
        sent = h.Link.Commands.Count;

        var swapper = new PlanSwapper(h.Store);
        swapper.Request(0, h.Plans.Register(PlanExecutorTests.Compile(PlanOf(
            "fallback", """{ "action": "MoveTo", "args": { "poi": "$home" } }"""))));
        Assert.Equal(1, swapper.ApplyPendingSwaps(h.Executor));
        h.Executor.Step(new Tick(now + 1), h.Link);
        Assert.Equal(sent + 1, h.Link.Commands.Count);
    }

    /// <summary>
    /// 무언가를 해내고 나서 실패하는 고리는 늦추지 않는다. 기준 회차의 실패 4,451건이 전부 이것이다 —
    /// 먹을 것이 떨어진 채 일하고 돌아오는 주민이고, 여기를 늦추면 막힌 것이 없는 하루가 달라진다.
    /// </summary>
    [Fact]
    public void WorkedInBetween_IsLeftAlone()
    {
        Town town = NewTown("fallback", """{ "action": "Rest", "args": { "duration_s": 60 } }, { "action": "MoveTo", "args": { "poi": "$workplace" } }""");

        town.Run(1, 300);

        Assert.True(town.Failures.Count > 50, $"{town.Failures.Count}");
        Assert.Equal(0, town.H.Executor.RetriesDelayed);
    }

    /// <summary>답이 없어 실패로 친 것은 미루지 않는다. 이미 마감까지 기다렸고, 연결이 돌아오면 바로 움직여야 한다.</summary>
    [Fact]
    public void NoAnswer_IsNotDelayedFurther()
    {
        PlanExecutorTests.Harness h = NewTown("fallback", """{ "action": "MoveTo", "args": { "poi": "$workplace" } }""").H;

        for (long tick = 1; tick <= 1_000; tick++)
        {
            h.Executor.Step(new Tick(tick), h.Link);
        }

        Assert.True(h.Executor.TimeoutsSynthesized > 5, $"{h.Executor.TimeoutsSynthesized}");
        Assert.Equal(0, h.Executor.RetriesDelayed);
    }

    /// <summary>같은 틱에 막힌 NPC 들이 같은 틱에 다시 몰려 나오지 않고, 두 번 돌려도 같다.</summary>
    [Fact]
    public void Crowd_SpreadsOutTheSameWayEveryTime()
    {
        const int Npcs = 200;
        Town first = NewTown("fallback", """{ "action": "MoveTo", "args": { "poi": "$workplace" } }""", Npcs);
        Town second = NewTown("fallback", """{ "action": "MoveTo", "args": { "poi": "$workplace" } }""", Npcs);

        first.Run(1, 300);
        second.Run(1, 300);

        int busiest = first.H.Link.Commands.Where(c => c.IssuedAt.Value > 100).CountBy(c => c.IssuedAt.Value).Max(p => p.Value);

        Assert.InRange(busiest, 1, Npcs / 4);
        Assert.Equal(first.H.Link.Commands, second.H.Link.Commands);
        Assert.Equal(first.H.Store.StateHash(), second.H.Store.StateHash());
    }

    /// <summary>
    /// 앞 상태의 마감이 남은 채 다시 나타난 NPC 가 그것을 쉬는 시간으로 읽지 않는다.
    /// </summary>
    [Fact]
    public void Respawned_DoesNotInheritTheOldDeadline()
    {
        PlanExecutorTests.Harness h = NewTown("fallback", """{ "action": "MoveTo", "args": { "poi": "$workplace" } }""").H;

        h.Executor.Step(new Tick(1), h.Link);
        Assert.True(h.Store.StepDeadlineTick[0] > 3);
        h.Applier.Apply(new GameEvent { Kind = GameEventKind.NpcDespawned, Sequence = 1, OccurredAt = new Tick(2), Npc = new NpcId(1) });
        h.Applier.Apply(new GameEvent { Kind = GameEventKind.NpcSpawned, Sequence = 2, OccurredAt = new Tick(2), Npc = new NpcId(1) });
        h.Executor.Step(new Tick(3), h.Link);

        Assert.Equal(2, h.Link.Commands.Count);
    }

    private static string PlanOf(string policy, string steps) =>
        $$"""{ "schema": 1, "goal": "blocked", "loop": true, "on_step_fail": "{{policy}}", "steps": [{{steps}}] }""";

    /// <summary>되돌아갈 플랜도 같은 플랜인 마을. 구운 플랜이 실제로 그렇게 돈다.</summary>
    private static Town NewTown(string policy, string steps, int npcs = 1)
    {
        PlanExecutorTests.Harness h = PlanExecutorTests.NewHarness(npcs);
        CompiledPlan plan = PlanExecutorTests.Compile(PlanOf(policy, steps));
        PlanId id = h.Plans.SetBucket(plan.Bucket, plan);

        for (int i = 0; i < npcs; i++)
        {
            h.Executor.AssignPlan(i, id);
        }

        return new Town(h);
    }

    /// <summary>일터로 가는 길이 막힌 게임서버. 나머지는 다음 틱에 해냈다고 답한다.</summary>
    private sealed class Town(PlanExecutorTests.Harness h)
    {
        private int _answered;
        private long _sequence;

        public PlanExecutorTests.Harness H { get; } = h;

        public bool Blocked { get; set; } = true;

        public List<long> Failures { get; } = [];

        public void Run(long from, long to)
        {
            for (long tick = from; tick <= to; tick++)
            {
                for (int sent = H.Link.Commands.Count; _answered < sent; _answered++)
                {
                    Answer(H.Link.Commands[_answered], tick);
                }

                H.Executor.Step(new Tick(tick), H.Link);
            }
        }

        public long RunUntilWaiting(long from)
        {
            for (long tick = from; tick < from + 200; tick++)
            {
                Run(tick, tick);

                if (H.Store.RetryTickOf(0, tick + 1) > 0)
                {
                    return tick;
                }
            }

            throw new InvalidOperationException("쉬지 않는다.");
        }

        private void Answer(in NpcCommand command, long tick)
        {
            bool failed = Blocked && command.TargetPoi.Value == H.Store.WorkPoi[H.Store.SlotOf(command.Npc.Value)];

            if (failed && command.Npc.Value == 1)
            {
                Failures.Add(tick);
            }

            H.Applier.Apply(new GameEvent
            {
                Kind = failed ? GameEventKind.NpcActionFailed : GameEventKind.NpcActionCompleted,
                Sequence = ++_sequence,
                OccurredAt = new Tick(tick),
                Npc = command.Npc,
                Correlation = command.Correlation,
                Code = failed ? (byte)ActionFailReason.Unreachable : (byte)0,
            });
        }
    }
}
