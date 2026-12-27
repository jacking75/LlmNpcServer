namespace Npc.WorldSpec.Compile;

/// <summary>플랜을 전부 구울 때의 비용 어림. 무엇에 근거했는지를 값과 같이 낸다.</summary>
/// <param name="PlanBuckets">구울 건수.</param>
/// <param name="EstimatedUsd">어림한 비용.</param>
/// <param name="Basis">근거.</param>
public sealed record PlanCost(int PlanBuckets, double EstimatedUsd, string Basis)
{
    /// <summary>
    /// 2,880건을 $5.12 에 구운 실측을 나눈 값이다. 세계마다 다르므로 어림으로만 낸다 (<c>docs/index.html#manual-adoption</c>).
    /// </summary>
    private const double MeasuredCostPerBucket = 5.12 / 2_880;

    /// <summary>어림한다.</summary>
    /// <param name="buckets">구울 건수.</param>
    public static PlanCost Of(int buckets) => new(
        buckets, Math.Round(buckets * MeasuredCostPerBucket, 2), "예제 마을 2,880건 $5.12 의 실측 단가. 세계마다 다르다");
}
