using System.Diagnostics;
using Npc.Runtime;

namespace Npc.Host;

/// <summary>대역의 시계 한 장. <c>/admin/clock</c> 이 준다.</summary>
/// <param name="Running">가고 있는가.</param>
/// <param name="Speed">초당 10틱의 몇 배인가. 0 은 쉬지 않는다.</param>
/// <param name="Tick">마지막으로 민 틱.</param>
/// <param name="StopAt">여기까지 가면 선다. 정한 것이 없으면 null.</param>
/// <param name="TicksPerDay">게임 하루의 틱 수.</param>
/// <param name="TimeScale">세계의 배속. 세계를 정하는 조건이라 도는 중에는 바꾸지 못한다.</param>
/// <param name="StartHour">틱 0 의 게임 시각. 배속과 함께 있으면 어느 틱이든 시각으로 옮길 수 있다.</param>
public sealed record PlayClockView(
    bool Running, int Speed, long Tick, long? StopAt, long TicksPerDay, int TimeScale, int StartHour);

/// <summary>
/// 게임서버가 없는 회차에서 세계를 얼마나 빨리 미는가. 세우고, 빠르기를 바꾸고, 하루만 민다.
///
/// <para>
/// <b>언제 미는가만 정하고 무엇이 일어나는가는 건드리지 않는다.</b> 그래서 세웠다 가도, 빨리 돌려도 같은 틱의
/// 세계는 쉬지 않고 돌린 회차와 같다. 벽시계는 여기에만 있다 — 게임 로직은 틱만 본다 (AGENTS.md §2.3).
/// </para>
/// </summary>
internal sealed class PlayClock
{
    /// <summary>빠르기의 상한. 이보다 빠르게는 0(쉬지 않는다)을 쓴다.</summary>
    public const int MaxSpeed = 1_000;

    /// <summary>서 있거나 오래 쉴 때 이만큼마다 깨어나 새 지시를 본다.</summary>
    private const int WakeMs = 100;

    private readonly Lock _gate = new();
    private readonly Stopwatch _wall = Stopwatch.StartNew();
    private readonly long _ticksPerDay;
    private readonly int _timeScale;
    private readonly int _startHour;
    private bool _running = true;
    private int _speed;
    private long _tick;
    private long _stopAt;

    // 빠르기를 바꾸면 여기부터 다시 센다. 아니면 서 있던 시간만큼 몰아서 따라잡는다.
    private long _fromTick;
    private long _fromMs;

    /// <summary>시계를 만든다.</summary>
    /// <param name="start">시작 틱.</param>
    /// <param name="ticksPerDay">게임 하루의 틱 수.</param>
    /// <param name="timeScale">세계의 배속.</param>
    /// <param name="startHour">틱 0 의 게임 시각.</param>
    /// <param name="unpaced">쉬지 않고 미는가 (<c>--max-speed</c>).</param>
    public PlayClock(long start, long ticksPerDay, int timeScale, int startHour, bool unpaced)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(ticksPerDay);

        (_tick, _fromTick) = (start, start);
        (_ticksPerDay, _timeScale, _startHour) = (ticksPerDay, timeScale, startHour);
        _speed = unpaced ? 0 : 1;
        Pace = new RunPace(unpaced);
    }

    /// <summary>제시각을 지켰는가.</summary>
    public RunPace Pace { get; }

    /// <summary>사람이 세워 두었는가. 멈춘 것과 고장난 것을 가르는 데 쓴다.</summary>
    public bool Held
    {
        get { lock (_gate) { return !_running; } }
    }

    /// <summary>지금.</summary>
    public PlayClockView View()
    {
        lock (_gate)
        {
            return new PlayClockView(_running, _speed, _tick, _stopAt > 0 ? _stopAt : null, _ticksPerDay, _timeScale, _startHour);
        }
    }

    /// <summary>바꾼다. 비운 것은 그대로 둔다.</summary>
    /// <param name="run">가는가, 서는가.</param>
    /// <param name="speed">빠르기. 0~<see cref="MaxSpeed"/>.</param>
    /// <param name="days">
    /// 이만큼 날이 바뀔 때까지 가고 선다. 회차의 날은 시작 틱 0 부터 세므로 <c>--days</c> 로 끝낸 회차와 같은 틱에 선다.
    /// </param>
    /// <returns>바꾸지 못한 까닭. 바꿨으면 null.</returns>
    public string? Set(bool? run, int? speed, int? days)
    {
        if (speed is < 0 or > MaxSpeed)
        {
            return $"speed 는 0(쉬지 않는다)~{MaxSpeed} 이다: {speed}";
        }

        if (days is < 1 or > 1_000)
        {
            return $"days 는 1~1000 이다: {days}";
        }

        lock (_gate)
        {
            _running = run ?? (days is not null || _running);
            _speed = speed ?? _speed;

            // 그냥 가라고 하거나 세우면 앞서 정한 설 자리는 잊는다.
            _stopAt = days is { } more ? ((_tick / _ticksPerDay) + more) * _ticksPerDay : run is null ? _stopAt : 0;
            (_fromTick, _fromMs) = (_tick, _wall.ElapsedMilliseconds);
        }

        return null;
    }

    /// <summary>
    /// 첫 틱을 밀기 직전에 부른다. 시계를 만든 뒤 주민을 올리고 대시보드를 여는 시간은 세계의 시간이 아니다 —
    /// 여기서 맞추지 않으면 그만큼을 첫머리에 쉬지 않고 따라잡는다.
    /// </summary>
    public void Begin()
    {
        lock (_gate)
        {
            _fromMs = _wall.ElapsedMilliseconds;
        }
    }

    /// <summary>
    /// 이 틱을 민 뒤 다음 틱을 밀어도 될 때까지 기다린다. 틱을 미는 스레드에서만 부른다.
    /// 취소는 예외로 알리지 않는다 — 부른 쪽이 채널을 닫고 나가야 틱 루프가 끝난다.
    /// </summary>
    /// <param name="tick">방금 민 틱.</param>
    /// <param name="held">서 있는 동안 되풀이해 부른다.</param>
    /// <param name="cancellationToken">취소.</param>
    public async Task WaitAsync(long tick, Action held, CancellationToken cancellationToken)
    {
        for (bool first = true; !cancellationToken.IsCancellationRequested; first = false)
        {
            bool running;
            long wait;

            lock (_gate)
            {
                _tick = tick;

                if (_stopAt > 0 && tick >= _stopAt)
                {
                    (_running, _stopAt) = (false, 0);
                }

                running = _running;
                wait = _speed == 0
                    ? 0
                    : _fromMs + ((tick - _fromTick) * 1_000 / (NpcServerLoop.TickHz * _speed)) - _wall.ElapsedMilliseconds;

                // 처음 한 번만 잰다. 그 뒤는 기다린 시간이지 늦은 시간이 아니다.
                if (first && running && _speed > 0)
                {
                    Pace.Record(tick, -wait);
                }
            }

            if (running && wait <= 0)
            {
                return;
            }

            if (!running)
            {
                held();
            }

            await Task.Delay(running ? (int)Math.Min(wait, WakeMs) : WakeMs, cancellationToken)
                .ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }
    }
}
