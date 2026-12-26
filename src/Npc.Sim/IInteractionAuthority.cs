using Npc.Contracts;

namespace Npc.Sim;

/// <summary>
/// 행동의 성패와 재고를 대신 정하는 자리. 독립 세계(<c>Npc.World</c>)가 여기 선다.
///
/// 끼우지 않으면(<see cref="SimWorld.Authority"/> 가 null) 대역의 규칙 그대로다.
/// 끼워도 맡지 않은 물건은 false 를 돌려주면 대역의 규칙으로 간다.
/// 결과 이벤트는 맡은 쪽이 <see cref="SimWorld.Emit"/> 으로 낸다 — 대역은 아무것도 내지 않는다.
/// </summary>
public interface IInteractionAuthority
{
    /// <summary>
    /// 작업 시작. 맡았으면 true 이고 <paramref name="amount"/> 가 실제로 할 횟수다. 0 이면 시작하지 않았다.
    /// </summary>
    bool TryBegin(in NpcCommand command, Tick now, out int amount);

    /// <summary>작업 시간이 다 됐다. 맡은 작업이면 true.</summary>
    bool TryFinish(int npc, CorrelationId correlation, ItemId item, Tick now);

    /// <summary>재고 변경 명령. 맡았으면 true.</summary>
    bool TryChange(in NpcCommand command, Tick now);

    /// <summary>모든 명령을 대역이 처리하기 전에 본다. 자리를 떠나거나 말을 거는 것을 여기서 안다.</summary>
    void Observe(in NpcCommand command, Tick now);

    /// <summary>시나리오의 세계 지시. 모르는 이름이면 던진다.</summary>
    void Direct(string directive, string target, bool on, Tick now);

    /// <summary>한 틱의 끝. <c>TickSync</c> 를 내기 직전이다. 지난 틱의 결과를 여기서 알린다.</summary>
    void EndTick(Tick now);
}
