using Npc.Contracts;
using Npc.Core;
using Npc.Host.Observability;
using Npc.Planning;
using Xunit;

namespace Npc.Tests.Host;

/// <summary>
/// 예산 경보의 콘솔 줄. 거절마다 한 줄을 적던 때 5,000명 회차가 초당 44 KB, 하루 3.9 GB 를 썼다.
/// 줄이되 캡에 닿고 풀리는 순간이 묻히면 안 되고, 건수가 빠지면 안 된다.
/// </summary>
public class BudgetAlarmLogTests
{
    private long _now;

    [Fact]
    public void RepeatedRefusals_BecomeOneTotalPerInterval()
    {
        var writer = new StringWriter();
        ReplanBudget budget = Budget(writer, tokenCap: 0);

        Assert.Equal(Tier.T1, budget.Acquire(Tier.T1, 10, new Tick(0)));   // 버스트 하나를 쓴다

        for (int i = 0; i < 500; i++)
        {
            budget.Acquire(Tier.T1, 10, new Tick(0));
        }

        Assert.Single(Lines(writer));
        Assert.DoesNotContain("건", Lines(writer)[0], StringComparison.Ordinal);

        _now += BudgetAlarmLog.IntervalMs;
        budget.Acquire(Tier.T1, 10, new Tick(0));

        // 첫 줄 1건 + 합계 500건 = 예산이 센 거절 전부.
        Assert.Equal(2, Lines(writer).Length);
        Assert.EndsWith("지난 60초 500건", Lines(writer)[1], StringComparison.Ordinal);
        Assert.Equal(501, budget.Rejections);
    }

    [Fact]
    public void ReachingAndLeavingTheCap_ShowsAtOnce()
    {
        var writer = new StringWriter();
        ReplanBudget budget = Budget(writer, tokenCap: 10_000);
        var today = new Tick(0);
        var tomorrow = new Tick(ReplanBudget.TicksPerDay);

        budget.Acquire(Tier.T1, 10, today);

        for (int i = 0; i < 100; i++)
        {
            budget.Acquire(Tier.T1, 10, today);   // 줄이고 있는 중이다
        }

        Assert.Equal(0, Count(writer, "TokenCapExceeded"));
        Assert.Equal(Tier.T2, budget.Acquire(Tier.T2, 10_000, today));

        for (int i = 0; i < 100; i++)
        {
            budget.Acquire(Tier.T2, 10_000, today);
        }

        Assert.Equal(1, Count(writer, "TokenCapExceeded"));

        // 정산으로 잔량이 조금 돌아와 한 건이 나가도 풀린 것이 아니다. 캡 언저리에서 줄이 번갈아 쏟아진다.
        budget.Settle(Tier.T2, -5_000, 0, today);
        Assert.Equal(Tier.T2, budget.Acquire(Tier.T2, 4_000, today));
        Assert.Equal(0, Count(writer, "CapReleased"));

        // 날이 바뀌면 첫 요청에서 바로 알린다. 그 뒤에 다시 닿는 것도 바로 보인다.
        Assert.Equal(Tier.T2, budget.Acquire(Tier.T2, 10_000, tomorrow));
        Assert.Equal(1, Count(writer, "CapReleased"));

        budget.Acquire(Tier.T2, 10_000, tomorrow);
        Assert.Equal(2, Count(writer, "TokenCapExceeded"));
        Assert.Equal(1, Count(writer, "CapReleased"));
    }

    private ReplanBudget Budget(StringWriter writer, long tokenCap)
    {
        var log = new BudgetAlarmLog(writer, () => _now);

        return new ReplanBudget(ReplanBudgetLimits.Measured with
        {
            T1RequestsPerSecond = 0.25,   // 버스트 1
            T2RequestsPerSecond = 1_000,
            DailyTokenCap = tokenCap,
            DailyCostCapUsd = 0,
        })
        {
            Alarm = log.OnBudgetAlarm,
        };
    }

    private static string[] Lines(StringWriter writer) =>
        writer.ToString().Split(writer.NewLine, StringSplitOptions.RemoveEmptyEntries);

    private static int Count(StringWriter writer, string kind) =>
        Lines(writer).Count(x => x.StartsWith($"budget: {kind} ", StringComparison.Ordinal)
            && !x.EndsWith("건", StringComparison.Ordinal));
}
