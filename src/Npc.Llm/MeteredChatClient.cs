using Microsoft.Extensions.AI;
using Npc.Contracts;
using Npc.Core;

namespace Npc.Llm;

/// <summary>
/// 외부 엔진을 부르기 직전에 막았다. <b>부르지 않았으므로 장애가 아니다</b> —
/// 브레이커에 세지 않고, 대신 채운 플랜도 만들지 않는다.
/// </summary>
/// <param name="message">까닭.</param>
public sealed class ExternalCallRefusedException(string message) : Exception(message);

/// <summary>
/// T1 자리에 앉은 외부 엔진을 일일 캡에 물린다 (AGENTS.md §2.7).
///
/// 라우터는 T1 을 캡 밖으로 센다. 로컬이라 돈이 들지 않아서다. 그런데 T1 체인에는 외부 엔진도 적을 수 있고
/// 로컬이 죽으면 그쪽으로 넘어간다. 어느 엔진이 답할지는 부르는 순간에야 정해지므로 <b>호출 하나마다</b> 여기서 산다.
///
/// 캡 · 초당 상한 · T2 킬스위치 중 하나라도 막으면 부르지 않고 <see cref="ExternalCallRefusedException"/> 을 던진다.
/// </summary>
/// <param name="inner">진짜 클라이언트.</param>
/// <param name="engine">외부 엔진. 단가를 읽는다.</param>
/// <param name="budget">라우터와 같은 예산.</param>
/// <param name="switches">라우터와 같은 킬스위치.</param>
/// <param name="now">지금 틱.</param>
public sealed class MeteredChatClient(
    IChatClient inner, LlmEngineOptions engine, IReplanBudget budget, KillSwitchState switches, Func<Tick> now)
    : DelegatingChatClient(inner)
{
    private const int Estimated = TieredPlanCompiler.DefaultEstimatedTokens;

    /// <inheritdoc />
    public override async Task<ChatResponse> GetResponseAsync(
        IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
    {
        Tick asked = now();

        if (switches.IsDisabled(KillSwitchTarget.T2)
            || budget.Acquire(Tier.T2, Estimated, asked, lowest: Tier.T2) != Tier.T2)
        {
            throw new ExternalCallRefusedException(
                $"'{engine.Id}' 은 외부 엔진이라 T1 자리에 있어도 일일 캡과 T2 킬스위치를 따른다. 부르지 않았다.");
        }

        IList<ChatMessage> prompt = messages as IList<ChatMessage> ?? [.. messages];
        ChatResponse response;

        try
        {
            response = await base.GetResponseAsync(prompt, options, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            // 답을 못 받았다. 시간 초과는 되돌리지 않는다 — 저쪽에서는 이미 만들어 청구했을 수 있다.
            budget.Settle(Tier.T2, -Estimated, -budget.EstimateCost(Tier.T2, Estimated), asked);
            throw;
        }

        (long input, long cached, long output) = ChatClientFactory.ReadUsage(response, prompt);
        int actual = (int)(input + output);

        budget.Settle(
            Tier.T2, actual - Estimated,
            engine.CostUsd(input, cached, output) - budget.EstimateCost(Tier.T2, Estimated), asked);

        // 라우터가 이 답을 로컬 몫으로도 적는다. 로컬이 한 일이 아니므로 그만큼 미리 뺀다.
        budget.Settle(Tier.T1, -actual, 0, asked);
        return response;
    }

    /// <summary>조각으로 받는 길은 막아 둔다. 끝까지 받기 전에는 얼마가 들었는지 알 수 없어 캡이 샌다.</summary>
    public override IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
        IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException("세지 못하는 호출은 내지 않는다.");
}
