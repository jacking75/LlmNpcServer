namespace Npc.Host;

/// <summary>
/// 대역이 10Hz 를 지켰는가. 틱 하나의 처리 시간과 다른 값이다 — 틱 루프가 빨라도 세계 갱신이 밀리면 여기서 드러난다.
/// </summary>
internal sealed class RunPace(bool maxSpeed)
{
    /// <summary>이보다 늦으면 센다. 한 틱의 길이다.</summary>
    public const int LateMs = 1_000 / Npc.Runtime.NpcServerLoop.TickHz;

    private long _lateTicks;
    private long _worstMs;
    private long _worstTick;

    /// <summary>제시각을 두지 않고 민 회차인가. 그러면 늦었다는 말이 성립하지 않는다.</summary>
    public bool MaxSpeed { get; } = maxSpeed;

    /// <summary>한 틱 넘게 늦게 끝난 틱의 수.</summary>
    public long LateTicks => Interlocked.Read(ref _lateTicks);

    /// <summary>가장 늦은 정도.</summary>
    public long WorstMs => Interlocked.Read(ref _worstMs);

    /// <summary>가장 늦은 틱.</summary>
    public long WorstTick => Interlocked.Read(ref _worstTick);

    /// <summary>한 틱을 민 뒤에 부른다. 부르는 스레드는 하나다.</summary>
    public void Record(long tick, long lateMs)
    {
        if (lateMs > LateMs)
        {
            Interlocked.Increment(ref _lateTicks);
        }

        if (lateMs > _worstMs)
        {
            Interlocked.Exchange(ref _worstMs, lateMs);
            Interlocked.Exchange(ref _worstTick, tick);
        }
    }
}
