namespace Npc.World;

/// <summary>
/// 고중요도 결정의 제안을 받는 자리. 누가 제안하는지는 모른다 — 청하는 기록을 내고, 돌아온 답을 채택하거나 거절해 적는다.
///
/// 기다리는 동안 주민은 규칙대로 산다. 답이 늦거나 안 와도 세계는 멈추지 않는다.
/// </summary>
public sealed partial class WorldEngine
{
    /// <summary>한꺼번에 답을 기다리는 요청의 상한. 넘치면 그 마감에는 청하지 않는다.</summary>
    public const int MaxOpenDecisions = 8;

    /// <summary>답을 기다리는 틱. 10Hz 로 30초다. 로컬 모델의 실측 왕복(51틱)에 여유를 두었다.</summary>
    public const int DecisionDeadlineTicks = 300;

    private readonly List<(int Urgency, int Resident)> _wanting = [];

    /// <summary>제안을 청할 것인가. 답할 곳이 있을 때만 켠다. 꺼져 있으면 관련 기록이 하나도 생기지 않는다.</summary>
    public bool AsksForProposals { get; set; }

    /// <summary>
    /// 돌아온 답을 판정해 적는다.
    /// </summary>
    /// <param name="request">요청 번호.</param>
    /// <param name="failure">답을 못 만든 까닭. 만들었으면 <see cref="DecisionWhy.None"/>.</param>
    /// <param name="tick">지금 틱.</param>
    /// <returns>판정. 이미 닫힌 요청이면 null 이고 아무것도 적지 않는다 — 같은 답이 두 번 와도 한 번만 센다.</returns>
    public DecisionWhy? Propose(int request, DecisionWhy failure, long tick)
    {
        foreach (OpenDecision open in _state.Decisions)
        {
            if (open.RequestId != request)
            {
                continue;
            }

            DecisionWhy why = tick > open.Deadline ? DecisionWhy.Late
                : failure != DecisionWhy.None ? failure
                : _state.TierOf(open.Resident) > Fidelity.Local ? DecisionWhy.Gone
                : _state.GoalVersion(open.Resident) != open.GoalVersion ? DecisionWhy.Stale
                : DecisionWhy.None;

            Close(open, why, tick);
            return why;
        }

        return null;
    }

    /// <summary>이번 마감에서 목표가 바뀐 관심 존의 주민 가운데 급한 차례로 청한다.</summary>
    private void OpenDecisions(long tick)
    {
        _wanting.Sort((a, b) => a.Urgency != b.Urgency ? b.Urgency.CompareTo(a.Urgency) : a.Resident.CompareTo(b.Resident));

        foreach ((_, int resident) in _wanting)
        {
            if (_state.Decisions.Count >= MaxOpenDecisions)
            {
                break;
            }

            if (_state.Decisions.Any(d => d.Resident == resident))
            {
                continue;
            }

            Commit(new WorldRecord
            {
                Seq = _state.Seq + 1,
                Tick = tick,
                Kind = RecordKind.DecisionOpened,
                Actor = resident,
                Args = [_state.NextRequest, _state.GoalVersion(resident), DecisionDeadlineTicks],
            });
        }

        _wanting.Clear();
    }

    /// <summary>기한이 지난 요청을 닫는다. 연 차례가 곧 기한의 차례다.</summary>
    private void ExpireDecisions(long tick)
    {
        while (_state.Decisions.Count > 0 && _state.Decisions[0].Deadline < tick)
        {
            Close(_state.Decisions[0], DecisionWhy.Late, tick);
        }
    }

    private void Close(OpenDecision open, DecisionWhy why, long tick) => Commit(new WorldRecord
    {
        Seq = _state.Seq + 1,
        Tick = tick,
        Kind = RecordKind.DecisionClosed,
        Cause = open.Seq,
        Actor = open.Resident,
        Reason = (byte)why,
        Args = [open.RequestId],
    });
}
