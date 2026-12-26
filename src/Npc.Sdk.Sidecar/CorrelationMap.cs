using Npc.Contracts;

namespace Npc.Sdk.Sidecar;

/// <summary>답을 어디로 돌려줄지.</summary>
internal enum ReplyRoute
{
    /// <summary>지금 세션의 명령이다. 원래 번호로 보낸다.</summary>
    Current,

    /// <summary>지난 세션의 명령이거나 이미 끝난 명령이다.</summary>
    None,
}

/// <summary>
/// 게임이 들고 있는 명령과 그 상관 번호. 게임 스레드에서만 쓴다.
///
/// <para>
/// <b>NPC 서버가 다시 뜨면 상관 번호가 처음부터 다시 나온다.</b> 지난 세션의 55번에 늦게 답하면
/// 새 세션의 55번이 끝난 것으로 읽힌다. 그래서 번호가 겹칠 때만 게임에 다른 번호를 주고,
/// 답이 올 때 원래 번호로 되돌린다. 겹치지 않으면 NPC 서버 로그와 같은 번호가 보인다.
/// </para>
/// </summary>
internal sealed class CorrelationMap(int capacity)
{
    /// <summary>바꿔 준 번호는 이 비트가 서 있다. NPC 서버는 1부터 세므로 닿지 않는다.</summary>
    private const uint AliasBit = 0x8000_0000;

    private readonly Dictionary<uint, Pending> _pending = [];
    private readonly Queue<uint> _order = new();
    private uint _nextAlias = AliasBit;

    /// <summary>아직 답하지 않은 수.</summary>
    public int Count => _pending.Count;

    /// <summary>명령을 게임에 넘기기 전에 등록하고, 게임이 볼 번호를 준다.</summary>
    public CorrelationId Track(in NpcCommand command, int session)
    {
        uint wire = command.Correlation.Value;

        if (wire == 0)
        {
            return default;
        }

        uint token = wire;

        while (_pending.TryGetValue(token, out Pending old) && old.Session != session)
        {
            token = _nextAlias++ | AliasBit;
        }

        _pending[token] = new Pending(wire, session, command.Kind, command.TargetPoi.Value != 0);
        _order.Enqueue(token);

        // 끝내 답하지 않은 명령이 쌓이는 것을 막는다. NPC 서버는 이미 시간 초과로 넘어갔다.
        while (_order.Count > capacity)
        {
            _pending.Remove(_order.Dequeue());
        }

        return new CorrelationId(token);
    }

    /// <summary>답의 번호를 되돌린다. 끝내는 답이면 등록을 지운다.</summary>
    /// <param name="reply">게임이 낸 이벤트.</param>
    /// <param name="session">지금 세션.</param>
    /// <param name="wire">와이어에 실을 번호.</param>
    /// <param name="mismatch">답의 종류가 규약과 다르면 그 명령 종류.</param>
    public ReplyRoute Resolve(in GameEvent reply, int session, out CorrelationId wire, out NpcCommandKind? mismatch)
    {
        wire = default;
        mismatch = null;

        if (!_pending.TryGetValue(reply.Correlation.Value, out Pending pending))
        {
            return ReplyRoute.None;
        }

        // 이동 중 위치처럼 끝나지 않는 답은 등록을 남긴다.
        // 이 SDK 보다 새 계약의 명령은 규약표에 없다. 답은 그대로 전한다.
        bool known = Enum.IsDefined(pending.Kind);
        bool progress = known && reply.Kind == CommandResponses.For(pending.Kind).Progress;

        if (!progress)
        {
            _pending.Remove(reply.Correlation.Value);

            if (known && reply.Kind != GameEventKind.NpcActionFailed
                && !CommandResponses.IsSuccess(pending.Kind, pending.ToPoi, reply.Kind))
            {
                mismatch = pending.Kind;
            }
        }

        if (pending.Session != session)
        {
            return ReplyRoute.None;
        }

        wire = new CorrelationId(pending.Wire);

        return ReplyRoute.Current;
    }

    private readonly record struct Pending(uint Wire, int Session, NpcCommandKind Kind, bool ToPoi);
}
