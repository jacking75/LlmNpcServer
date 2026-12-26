using Npc.Contracts;
using Npc.MasterData.Scenarios;

namespace Npc.Sim;

/// <summary>
/// 시나리오가 대역에게 건 조건 (<c>sim</c>). 닫힌 장소·막힌 길·실패하는 명령이다.
///
/// <b>NPC 서버는 이 상태를 모른다.</b> 명령을 받아 이미 있는 실패 사유로 답할 뿐이고, 어떻게 다시
/// 계획하는지가 보려는 것이다. 미리 알려 주면 실제 게임에서 일어나지 않는 반응을 시험하게 된다.
/// </summary>
public sealed class ScenarioConditions
{
    private readonly List<ScenarioSim> _imposed = [];

    /// <summary>조건을 건다. 구간은 조건이 스스로 잰다.</summary>
    public void Add(ScenarioSim sim)
    {
        ArgumentNullException.ThrowIfNull(sim);
        _imposed.Add(sim);
    }

    /// <summary>이 명령을 실패시켜야 하는가. 먼저 건 조건이 이긴다.</summary>
    /// <param name="command">명령.</param>
    /// <param name="at">NPC 가 지금 있는 장소.</param>
    /// <param name="reason">실패 사유.</param>
    public bool TryRefuse(in NpcCommand command, PoiId at, out ActionFailReason reason)
    {
        foreach (ScenarioSim sim in _imposed)
        {
            if (sim.Refuses(command.Kind, command.TargetPoi, at, command.IssuedAt.Value) is { } refused)
            {
                reason = refused;
                return true;
            }
        }

        reason = ActionFailReason.None;
        return false;
    }
}
