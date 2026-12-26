using System.Collections.Immutable;
using Npc.Contracts;
using Npc.Llm;
using Npc.MasterData;
using Npc.World;

namespace Npc.Host.World;

/// <summary>고중요도 결정의 제안이 어떻게 끝났는가.</summary>
/// <param name="Asked">청한 수.</param>
/// <param name="Adopted">채택해 플랜을 건넨 수.</param>
/// <param name="Rejected">까닭마다의 거절.</param>
/// <param name="AfterClose">이미 닫힌 요청에 뒤늦게 온 답. 세계에 아무 일도 하지 않았다.</param>
/// <param name="Open">아직 기다리는 수.</param>
public sealed record ProposalView(
    long Asked, long Adopted, IReadOnlyDictionary<string, long> Rejected, long AfterClose, int Open);

/// <summary>고중요도 결정의 제안을 청하고 거둔다. 드라이버 스레드에서만 부른다.</summary>
internal sealed partial class StandaloneWorld
{
    /// <summary>프롬프트에 싣는 소지품의 상한. 가변 서픽스는 300토큰을 넘지 못한다.</summary>
    private const int MaxHeldInPrompt = 12;

    private readonly Dictionary<int, DecisionReplanSource.Answer> _adopting = [];
    private readonly long[] _closings = new long[Enum.GetValues<DecisionWhy>().Length];
    private DecisionReplanSource? _proposals;
    private long _askedFor;
    private long _afterClose;

    /// <summary>제안을 만드는 쪽. 없으면(기본 · <c>--tier none</c>) 세계는 청하지 않는다.</summary>
    public DecisionReplanSource? Proposals
    {
        get => _proposals;
        set
        {
            _proposals = value;
            _engine.AsksForProposals = value is not null;
        }
    }

    /// <summary>제안의 집계.</summary>
    public ProposalView Proposed() => new(
        _askedFor, _closings[0],
        Enum.GetValues<DecisionWhy>().Where(w => w != DecisionWhy.None && _closings[(int)w] > 0)
            .ToDictionary(w => w.ToString(), w => _closings[(int)w]),
        _afterClose, State.Decisions.Count);

    /// <summary>워커가 넣어 둔 답을 거둬 판정한다. 채택은 기록이 확정된 뒤에 건넨다.</summary>
    private void TakeAnswers(Tick now)
    {
        while (_proposals is { } source && source.TryAnswer(out DecisionReplanSource.Answer answer))
        {
            switch (_engine.Propose(answer.Request, answer.Why, now.Value))
            {
                case null:
                    _afterClose++;
                    break;

                case DecisionWhy.None:
                    _adopting[answer.Request] = answer;
                    break;

                default:
                    break;
            }
        }
    }

    /// <summary>확정된 요청과 판정을 밖으로 보낸다.</summary>
    private void OnDecision(WorldRecord record, Tick now)
    {
        if (record.Kind == RecordKind.DecisionOpened)
        {
            _askedFor++;
            _proposals?.Offer(
                new OpenDecision(record.Args[0], record.Actor, record.Args[1], record.Seq, record.Tick, record.Tick + record.Args[2]),
                State.Urgency(record.Actor, record.Tick), SituationOf(record.Actor));
        }
        else if (record.Kind == RecordKind.DecisionClosed)
        {
            _closings[record.Reason]++;

            if (_adopting.Remove(record.Args[0], out DecisionReplanSource.Answer answer))
            {
                _proposals!.Adopt(answer, now);
            }
        }
    }

    /// <summary>프롬프트에 실을 형편. 아이템 번호와 수량뿐이다 — 이름도 문장도 싣지 않는다.</summary>
    private NpcSnapshot SituationOf(int resident)
    {
        ImmutableArray<InventorySlot> held =
        [
            .. Enumerable.Range(0, State.GoodCount)
                .Where(good => State.Balance(resident, good) > 0)
                .OrderByDescending(good => State.Balance(resident, good))
                .Take(MaxHeldInPrompt)
                .Select(good => new InventorySlot(_def.Goods[good], State.Balance(resident, good))),
        ];

        return new NpcSnapshot(held, []);
    }
}
