using System.Threading.Channels;
using Npc.Contracts;

namespace Npc.Hosting;

/// <summary>
/// 한 틱치가 다 들어온 뒤에야 보이는 이벤트 스트림. 세계를 미는 쪽과 틱 루프가 한 프로세스에 있을 때 쓴다.
///
/// <para>
/// <b>하나씩 보이면 회차가 갈라진다.</b> 루프가 틱 중간에 깨어나 앞의 몇 건만 배수하면, 거기서 나온
/// 인터럽트 명령이 그 틱의 나머지 명령보다 먼저 따로 나간다. 같이 나갔다면 우선순위로 정렬됐을 명령이라
/// 게임서버가 처리하는 순서가 달라진다. 몇 건을 먼저 보는지는 스레드 스케줄이 정한다 —
/// 기계가 붐빌 때 드물게 리플레이가 어긋나던 원인이다.
/// </para>
/// </summary>
/// <param name="events">안쪽 스트림. 쓰는 스레드도 읽는 스레드도 하나다.</param>
public sealed class TickBatchReader(ChannelReader<GameEvent> events) : ChannelReader<GameEvent>
{
    private readonly Channel<int> _batches = Channel.CreateUnbounded<int>(
        new UnboundedChannelOptions { SingleReader = true, SingleWriter = true });

    private int _left;

    /// <summary>안쪽에 다 쓴 한 묶음을 보이게 한다.</summary>
    /// <param name="count">그 묶음의 건수. 마지막이 <c>TickSync</c> 다.</param>
    public void Release(int count)
    {
        if (count > 0)
        {
            _batches.Writer.TryWrite(count);
        }
    }

    /// <summary>더 낼 묶음이 없다. 이미 보인 것을 다 읽으면 루프가 풀려 나온다.</summary>
    public void Complete() => _batches.Writer.TryComplete();

    /// <inheritdoc />
    public override bool TryRead(out GameEvent item)
    {
        if (_left == 0 && !_batches.Reader.TryRead(out _left))
        {
            item = default;
            return false;
        }

        _left--;
        return events.TryRead(out item);
    }

    /// <inheritdoc />
    public override ValueTask<bool> WaitToReadAsync(CancellationToken cancellationToken = default) =>
        _left > 0 ? new ValueTask<bool>(true) : _batches.Reader.WaitToReadAsync(cancellationToken);
}
