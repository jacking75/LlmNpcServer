using System.Runtime.ExceptionServices;
using System.Threading.Channels;
using Npc.Contracts;
using Npc.Core;
using Npc.Gateway;
using Npc.Runtime;

namespace Npc.Hosting;

/// <summary>
/// 같은 프로세스 안의 게임에 물린 런타임 한 벌. 링크 계약은 서비스와 같다 —
/// 이벤트 배수, 틱, 플러시, 커밋이 전부 <see cref="NpcServerLoop"/> 를 지난다.
///
/// <para>
/// <b>쓰는 쪽은 스레드 하나다.</b> <see cref="Submit"/> · <see cref="Publish"/> · <see cref="TryRead"/> 를
/// 게임의 한 스레드에서만 부른다. 틱 루프는 따로 돈다.
/// </para>
///
/// <para>
/// <b>이벤트는 틱 단위로 한꺼번에 보인다.</b> 하나씩 보이면 루프가 틱 중간에 깨어나 몇 건을 먼저
/// 배수하는지가 스레드 스케줄에 달리고, 같은 입력이 다른 명령 순서를 낸다.
/// </para>
/// </summary>
public sealed class InProcessSession : IAsyncDisposable
{
    private readonly NpcRuntimeCore _core;
    private readonly Channel<GameEvent> _events = Channel.CreateUnbounded<GameEvent>(
        new UnboundedChannelOptions { SingleReader = true, SingleWriter = true });
    private readonly Channel<int> _batches = Channel.CreateUnbounded<int>(
        new UnboundedChannelOptions { SingleReader = true, SingleWriter = true });
    private readonly CommandRing _commands = new();
    private readonly LoopbackGameServerLink _link;
    private readonly NpcServerLoop _loop;
    private readonly CancellationTokenSource _abort = new();
    private readonly Task _running;

    private GameEvent[] _staged = new GameEvent[256];
    private int _stagedCount;
    private long _sequence;
    private TimeOfDay _timeOfDay;
    private bool _closed;

    /// <summary>런타임을 링크에 물리고 루프를 띄운다.</summary>
    /// <param name="core">조립된 런타임. 복원이 필요하면 끝낸 뒤에 넘긴다.</param>
    public InProcessSession(NpcRuntimeCore core)
    {
        ArgumentNullException.ThrowIfNull(core);

        _core = core;

        // 링크 큐는 한 틱치 명령을 담아야 한다. 첫 틱에 전원이 첫 스텝을 낸다.
        _link = new LoopbackGameServerLink(
            _commands.Enqueue,
            new TickBatchReader(_events.Reader, _batches.Reader),
            Math.Max(LoopbackGameServerLink.DefaultCapacity, core.Roster.Capacity * CommandEmitter.MaxCommandsPerStep));

        _loop = core.Connect(_link);
        _timeOfDay = core.Clock.TimeOfDay;
        LastPublished = core.Clock.Current;
        _running = Task.Run(() => _loop.RunAsync(_abort.Token));
    }

    /// <summary>조립된 런타임.</summary>
    public NpcRuntimeCore Core => _core;

    /// <summary>틱 루프 통계.</summary>
    public NpcServerLoop Loop => _loop;

    /// <summary>링크 통계.</summary>
    public LinkStats LinkStats => _link.Stats;

    /// <summary>게임이 읽지 않아 링에서 넘친 명령 수.</summary>
    public long CommandsOverflowed => _commands.Dropped;

    /// <summary>마지막으로 알린 틱.</summary>
    public Tick LastPublished { get; private set; }

    /// <summary>틱 루프가 돌고 있는가.</summary>
    public bool IsRunning => !_running.IsCompleted;

    /// <summary>루프를 죽인 예외. 없으면 null.</summary>
    public Exception? Fault => _running.Exception?.InnerException;

    /// <summary>
    /// 이벤트를 다음 <see cref="Publish"/> 의 틱에 싣는다. 시퀀스와 발생 틱은 거기서 채운다.
    /// </summary>
    /// <param name="ev">통보. <c>Sequence</c> 와 <c>OccurredAt</c> 은 무시한다.</param>
    /// <exception cref="ArgumentException"><c>TickSync</c> 를 넣었다. 틱은 <see cref="Publish"/> 로만 간다.</exception>
    public void Submit(in GameEvent ev)
    {
        if (ev.Kind == GameEventKind.TickSync)
        {
            throw new ArgumentException("TickSync 는 넣을 수 없다. 틱은 PublishTick 으로 알린다.", nameof(ev));
        }

        if (_stagedCount == _staged.Length)
        {
            Array.Resize(ref _staged, _staged.Length * 2);
        }

        _staged[_stagedCount++] = ev;
    }

    /// <summary>
    /// 모아 둔 이벤트와 틱을 함께 넘긴다.
    /// </summary>
    /// <param name="tick">게임의 지금 틱. 직전 값과 같으면 아무 일도 하지 않는다.</param>
    /// <param name="waitForCommit">이 틱의 명령이 나올 때까지 기다린다 (잠금 보조).</param>
    /// <param name="ct">기다리기를 그만둔다. 넘긴 틱은 취소되지 않는다.</param>
    /// <returns>넘겼으면 true. 같은 틱을 다시 알린 것이면 false.</returns>
    /// <exception cref="ArgumentOutOfRangeException">틱이 되감겼다.</exception>
    /// <exception cref="ObjectDisposedException">이미 닫았다.</exception>
    public bool Publish(Tick tick, bool waitForCommit, CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(_closed, this);

        if (tick.Value < LastPublished.Value)
        {
            throw new ArgumentOutOfRangeException(
                nameof(tick), tick.Value, $"틱이 되감겼다. 마지막으로 알린 틱은 {LastPublished.Value} 다.");
        }

        ThrowIfFaulted();

        if (tick.Value == LastPublished.Value)
        {
            return false;
        }

        int batch = _stagedCount + 1;
        TimeOfDay time = _core.Clock.TimeOfDayAt(tick);

        // 시간대 경계 통보는 게임서버의 의무인데, 배속과 시작 시각을 이미 우리가 알고 있어 대신 낸다.
        // 빠뜨리면 근무·낮밤 플래그가 첫 시간대에 멈춘 채로 아무 오류가 없다.
        if (time != _timeOfDay)
        {
            _timeOfDay = time;
            batch++;
            Write(new GameEvent
            {
                Kind = GameEventKind.GameTimeChanged,
                Sequence = 0,
                OccurredAt = tick,
                Code = (byte)time,
            }, tick);
        }

        for (int i = 0; i < _stagedCount; i++)
        {
            Write(in _staged[i], tick);
        }

        Write(new GameEvent { Kind = GameEventKind.TickSync, Sequence = 0, OccurredAt = tick }, tick);

        _stagedCount = 0;
        LastPublished = tick;
        _batches.Writer.TryWrite(batch);

        if (waitForCommit && !TickGate.WaitForCommit(_loop, tick.Value, _running, ct))
        {
            ThrowIfFaulted();
            ct.ThrowIfCancellationRequested();
        }

        return true;
    }

    /// <summary>나온 명령 하나를 꺼낸다. 할당 0.</summary>
    public bool TryRead(out NpcCommand command) => _commands.TryDequeue(out command);

    /// <summary>
    /// 이벤트 스트림을 닫고 루프가 끝나기를 기다린다. 이미 넘긴 틱은 마저 돈다.
    /// </summary>
    /// <param name="timeout">이만큼 기다려도 안 끝나면 중단시킨다.</param>
    /// <exception cref="Exception">루프가 예외로 끝났으면 그 예외.</exception>
    public async Task StopAsync(TimeSpan timeout)
    {
        if (!_closed)
        {
            _closed = true;
            _batches.Writer.Complete();
        }

        try
        {
            await _running.WaitAsync(timeout).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            await _abort.CancelAsync().ConfigureAwait(false);

            try
            {
                await _running.ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // 우리가 끊었다.
            }
        }
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        try
        {
            await StopAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
        }
        catch (Exception) when (Fault is not null)
        {
            // 루프의 예외는 Publish 가 이미 알렸거나 Fault 에 남아 있다. 정리는 끝까지 한다.
        }

        await _link.DisposeAsync().ConfigureAwait(false);
        _abort.Dispose();
    }

    private void Write(in GameEvent ev, Tick tick) =>
        _events.Writer.TryWrite(ev with { Sequence = ++_sequence, OccurredAt = tick });

    private void ThrowIfFaulted()
    {
        if (Fault is { } fault)
        {
            ExceptionDispatchInfo.Throw(fault);
        }
    }

    /// <summary>한 틱치가 다 들어온 뒤에야 보이는 이벤트 스트림.</summary>
    private sealed class TickBatchReader(ChannelReader<GameEvent> events, ChannelReader<int> batches)
        : ChannelReader<GameEvent>
    {
        private int _left;

        public override bool TryRead(out GameEvent item)
        {
            if (_left == 0 && !batches.TryRead(out _left))
            {
                item = default;
                return false;
            }

            _left--;
            return events.TryRead(out item);
        }

        public override ValueTask<bool> WaitToReadAsync(CancellationToken cancellationToken = default) =>
            _left > 0 ? new ValueTask<bool>(true) : batches.WaitToReadAsync(cancellationToken);
    }
}
