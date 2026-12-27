using System.Collections.Concurrent;
using Npc.Contracts;
using Npc.Core;
using Npc.Core.Plan;
using Npc.Host.Replan;
using Npc.Hosting;
using Npc.Llm;
using Npc.MasterData;
using Npc.Planning;
using Npc.Runtime;
using Npc.World;

namespace Npc.Host.World;

/// <summary>
/// 세계가 청한 고중요도 결정을 재계획 워커에 잇는다 (V2-505).
///
/// 티어 선택 · 예산 · 킬스위치 · 브레이커 · 네 단의 검증은 전부 <see cref="ReplanWorker"/> 와 그 라우터가 하던 그대로다.
/// 여기서 우회하는 길은 없다. 다른 것은 하나다 — 만들어진 플랜을 바로 건네지 않고 세계의 판정을 거친다.
/// 기다리는 사이에 세계가 달라졌으면 멀쩡한 플랜도 버린다.
///
/// 드라이버 스레드가 청하고 답을 거두며, 워커 스레드가 꺼내고 답을 넣는다. 그 사이는 줄 둘뿐이다.
/// </summary>
internal sealed class DecisionReplanSource(NpcRuntimeCore core) : IReplanSource
{
    private readonly ConcurrentQueue<Ask> _asks = new();
    private readonly ConcurrentQueue<Answer> _answers = new();
    private readonly ConcurrentDictionary<int, DecisionWhy> _failures = new();

    /// <summary>청이 하나 들어올 때마다 드라이버 스레드에서 부른다. 워커를 틱에 맞춰 돌리는 시험이 쓴다.</summary>
    public Action? Asked { get; init; }

    /// <inheritdoc/>
    public string Name => "decision";

    /// <inheritdoc/>
    public int Depth => _asks.Count;

    private readonly record struct Ask(int Request, int Npc, int Urgency, long Tick, long Deadline, NpcSnapshot Situation);

    /// <summary>돌아온 답. 플랜이 없으면 <paramref name="Why"/> 가 까닭이다.</summary>
    internal readonly record struct Answer(int Request, int Npc, CompiledPlan? Plan, DecisionWhy Why);

    /// <summary>확정된 요청을 줄에 세운다.</summary>
    /// <param name="request">요청.</param>
    /// <param name="urgency">급한 정도. 0~100.</param>
    /// <param name="situation">청한 순간의 소지품. 원장에서 베낀 값이라 워커가 읽는 동안 바뀌지 않는다.</param>
    public void Offer(OpenDecision request, int urgency, in NpcSnapshot situation)
    {
        // 기한이 지난 것은 앞에 모인다. 워커가 붙들려 있어도 줄이 자라지 않는다.
        while (_asks.TryPeek(out Ask head) && head.Deadline < request.Tick && _asks.TryDequeue(out _))
        {
        }

        _asks.Enqueue(new Ask(request.RequestId, request.Resident, urgency, request.Tick, request.Deadline, situation));
        Asked?.Invoke();
    }

    /// <summary>답 하나를 거둔다.</summary>
    public bool TryAnswer(out Answer answer) => _answers.TryDequeue(out answer);

    /// <summary>채택이 확정된 플랜을 건넨다. 갈아타는 것은 틱 루프가 스텝 경계에서 한다.</summary>
    public void Adopt(in Answer answer, Tick now) =>
        core.Swapper.Request(answer.Npc, new PlanId(core.IndividualPlans.Assign(
            answer.Plan!, answer.Npc, now.Value, core.Store.ResidentGeneration[answer.Npc])));

    /// <summary>
    /// 워커가 결과를 알린다. 실패의 까닭은 여기서만 보인다.
    ///
    /// 컴파일러는 실패해도 이웃 버킷이나 폴백의 플랜을 대신 채워 준다. 그것은 제안이 아니다 —
    /// 받아들이면 부르지도 못한 모델의 답을 채택했다고 역사에 적게 된다.
    /// </summary>
    public void Note(in ReplanJob job, in PlanCompileResult result)
    {
        // 예산 거절은 검증 단계가 없어 IsValid 가 참이다. 플랜이 없는 것으로 알아본다.
        if (result.Plan is null || !result.Validation.IsValid)
        {
            _failures[job.Request] = result.Validation.Code switch
            {
                "V0.NO_TIER" => DecisionWhy.Blocked,
                "T4.BUDGET_EXHAUSTED" => DecisionWhy.OverBudget,
                "V0.CALL_FAILED" => DecisionWhy.Unreachable,
                _ => DecisionWhy.Invalid,
            };
        }
    }

    /// <inheritdoc/>
    public bool TryTake(Tick now, out ReplanJob job)
    {
        while (_asks.TryDequeue(out Ask ask))
        {
            // 세계가 이미 닫은 요청이다. 물어봐야 버릴 답에 토큰만 쓴다.
            if (now.Value > ask.Deadline)
            {
                continue;
            }

            WorldFlags flags = core.Store.Flags[ask.Npc];
            BucketKey bucket = IndividualReplanSource.BucketOf(
                core.Store, core.Data, core.ZoneStates, ask.Npc, flags, core.Clock.TimeOfDay);
            job = new ReplanJob(
                ask.Npc, bucket, flags, PlanQuality.Individual, ask.Urgency, ask.Tick, core.Store.GlobalOf(ask.Npc),
                Request: ask.Request, Situation: ask.Situation);
            return true;
        }

        job = default;
        return false;
    }

    /// <inheritdoc/>
    public void Apply(in ReplanJob job, CompiledPlan plan, Tick now) => _answers.Enqueue(
        _failures.TryRemove(job.Request, out DecisionWhy why)
            ? new Answer(job.Request, job.Npc, null, why)
            : new Answer(job.Request, job.Npc, plan, DecisionWhy.None));

    /// <inheritdoc/>
    public void Abandon(in ReplanJob job, Tick now) => _answers.Enqueue(new Answer(
        job.Request, job.Npc, null, _failures.TryRemove(job.Request, out DecisionWhy why) ? why : DecisionWhy.Invalid));
}
