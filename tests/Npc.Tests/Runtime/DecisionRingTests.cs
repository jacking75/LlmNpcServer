using Npc.Contracts;
using Npc.Core.Plan;
using Npc.Runtime;

namespace Npc.Tests.Runtime;

/// <summary>결정 기록 링. 잃은 것을 센다 · 찢어진 칸을 넘기지 않는다 · 할당하지 않는다.</summary>
public sealed class DecisionRingTests
{
    private const string Plan = """
        { "schema": 1, "goal": "rest", "loop": true,
          "steps": [ { "action": "Wait", "args": { "seconds": 60 }, "timeout_s": 120 } ] }
        """;

    private static (PlanExecutor Executor, DecisionRing Ring, PlanId Plan) NewRig(int capacity)
    {
        PlanExecutorTests.Harness h = PlanExecutorTests.NewHarness();
        PlanId plan = h.Plans.Register(PlanExecutorTests.Compile(Plan));
        var ring = new DecisionRing(h.Store, h.Plans, h.Correlations, capacity);

        h.Executor.Decisions = ring;

        return (h.Executor, ring, plan);
    }

    [Fact]
    public void Overflow_KeepsNewestAndCountsLost()
    {
        (PlanExecutor executor, DecisionRing ring, PlanId plan) = NewRig(capacity: 8);

        for (int i = 0; i < 20; i++)
        {
            executor.AssignPlan(0, plan);
        }

        long[] ids = [.. DrainAll(ring).Select(r => r.Id)];

        Assert.Equal(20, ring.Written);
        Assert.Equal(20, ids[^1]);
        Assert.Equal(20, ids.Length + ring.Lost);   // 못 읽은 것은 전부 잃었다고 센다
        Assert.True(ring.Lost > 0);
    }

    /// <summary>
    /// 생산자가 소비자를 앞질러도 읽은 기록은 번호가 순증하고 내용이 온전하다.
    /// 칸을 덮는 도중에 읽은 기록은 두 결정이 섞인 것이라 버리고 잃은 것으로 세야 한다.
    /// </summary>
    [Fact]
    public async Task ConcurrentDrain_NeverYieldsTornRecord()
    {
        const int Total = 400_000;
        (PlanExecutor executor, DecisionRing ring, PlanId plan) = NewRig(capacity: 64);

        Task producer = Task.Run(() =>
        {
            for (int i = 0; i < Total; i++)
            {
                executor.AssignPlan(i & 1, plan);   // 홀짝으로 갈라야 찢어진 칸이 드러난다
            }
        });

        long previous = 0;
        long read = 0;

        while (!producer.IsCompleted || ring.HasUnread)
        {
            foreach (DecisionRecord record in DrainAll(ring))
            {
                Assert.True(record.Id > previous, $"{previous} 다음에 {record.Id}");
                Assert.Equal((record.Id - 1) & 1, record.Npc - 1);
                previous = record.Id;
                read++;
            }
        }

        await producer;

        Assert.Equal(Total, read + ring.Lost);
    }

    [Fact]
    public void Recording_DoesNotAllocate()
    {
        (PlanExecutor executor, DecisionRing ring, PlanId plan) = NewRig(capacity: 64);

        Assert.Equal(0, AllocationProbe.MinimumBytes(() =>
        {
            for (int i = 0; i < 500; i++)
            {
                executor.AssignPlan(0, plan);
            }
        }));

        Assert.True(ring.Written > 500);
    }

    private static List<DecisionRecord> DrainAll(DecisionRing ring)
    {
        var records = new List<DecisionRecord>();
        Span<DecisionRecord> batch = new DecisionRecord[32];

        while (ring.HasUnread)
        {
            int count = ring.Drain(batch);

            records.AddRange(batch[..count]);
        }

        return records;
    }
}
