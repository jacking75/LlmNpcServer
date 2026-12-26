using System.Threading.Channels;
using Npc.Contracts;
using Npc.Hosting;

namespace Npc.Tests.Hosting;

/// <summary>
/// 틱 중간의 이벤트가 루프에 보이지 않는가.
///
/// 회귀: 호스트 루프백이 이벤트를 하나씩 보여서, 기계가 붐비면 인터럽트 명령이 그 틱의 나머지보다
/// 먼저 나갔고 같은 입력의 기록 해시가 드물게 달라졌다.
/// </summary>
public sealed class TickBatchReaderTests
{
    [Fact]
    public async Task Events_AreInvisibleUntilTheWholeTickIsIn()
    {
        Channel<GameEvent> inner = Channel.CreateUnbounded<GameEvent>();
        var reader = new TickBatchReader(inner.Reader);

        inner.Writer.TryWrite(Event(1));
        inner.Writer.TryWrite(Event(2));

        ValueTask<bool> waiting = reader.WaitToReadAsync();
        Assert.False(waiting.IsCompleted);
        Assert.False(reader.TryRead(out _));

        reader.Release(2);
        inner.Writer.TryWrite(Event(3));

        Assert.True(await waiting);
        Assert.True(reader.TryRead(out GameEvent first));
        Assert.True(reader.TryRead(out GameEvent second));
        Assert.Equal((1L, 2L), (first.Sequence, second.Sequence));

        // 다음 틱의 첫 건은 안쪽에 이미 있지만 아직 보이지 않는다.
        Assert.False(reader.TryRead(out _));

        reader.Complete();
        Assert.False(await reader.WaitToReadAsync());
    }

    private static GameEvent Event(long sequence) =>
        new() { Kind = GameEventKind.NpcTransform, Sequence = sequence, OccurredAt = default };
}
