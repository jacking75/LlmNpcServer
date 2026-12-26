using Npc.Host.Metrics;

namespace Npc.Tests.Host;

public sealed class RunVerdictTests
{
    [Fact]
    public void P99_AtBudgetIsNormal_ButOverBudgetIsFlagged()
    {
        Assert.Null(RunVerdict.FirstIssue(100, 20.0, 0, 0, 0, 0, 0, 0, 100, true));
        Assert.NotNull(RunVerdict.FirstIssue(100, 20.1, 0, 0, 0, 0, 0, 0, 100, true));
    }

    [Fact]
    public void TickAllocationIsFlagged()
    {
        Assert.NotNull(RunVerdict.FirstIssue(100, 1, 1, 0, 0, 0, 0, 0, 100, true));
    }

    /// <summary>게임서버에 붙지 못해 한 틱도 안 돈 회차를 "정상" 이라고 적은 적이 있다. 잰 것이 없으면 정상도 아니다.</summary>
    [Fact]
    public void RunWithoutTicksIsNotNormal() =>
        Assert.NotNull(RunVerdict.FirstIssue(0, 0, 0, 0, 0, 0, 0, 0, 0, true));
}
