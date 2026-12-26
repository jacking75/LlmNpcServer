using System.Diagnostics;
using Npc.Contracts;

namespace Npc.Sdk.Sidecar;

/// <summary>
/// 게임 프레임을 0.1초 틱으로 바꾼다. 프레임 수와 상관없이 초당 열 번만 참이 된다.
///
/// <code>while (pacer.TryNext(out Tick tick)) { /* 사건을 넣고 */ npc.PublishTick(tick); }</code>
///
/// <para>
/// 프레임이 밀려도 늦은 만큼 이어서 준다. 1초 넘게 멈췄으면(디버거·절전) 밀린 것을 몰아 주지 않고
/// 지금부터 다시 센다 — 틱 번호는 비지 않는다.
/// </para>
/// </summary>
public sealed class TickPacer
{
    private static readonly long s_period = Stopwatch.Frequency / Tick.PerSecond;

    private long _tick;
    private long _due;

    /// <summary>만든다.</summary>
    /// <param name="start">마지막으로 알린 틱. 처음이면 비운다.</param>
    public TickPacer(Tick start = default)
    {
        _tick = start.Value;
        _due = Stopwatch.GetTimestamp() + s_period;
    }

    /// <summary>다음 틱까지 남은 시간. 쉴 곳이 있는 루프가 쓴다.</summary>
    public TimeSpan UntilNext
    {
        get
        {
            long left = _due - Stopwatch.GetTimestamp();

            return left <= 0 ? TimeSpan.Zero : TimeSpan.FromSeconds((double)left / Stopwatch.Frequency);
        }
    }

    /// <summary>틱이 됐으면 그 번호를 준다.</summary>
    public bool TryNext(out Tick tick)
    {
        long now = Stopwatch.GetTimestamp();

        tick = new Tick(_tick);

        if (now < _due)
        {
            return false;
        }

        _due = now - _due > Stopwatch.Frequency ? now + s_period : _due + s_period;
        tick = new Tick(++_tick);

        return true;
    }
}
