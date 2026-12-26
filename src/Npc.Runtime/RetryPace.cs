using Npc.Contracts;
using Npc.Core.Plan;

namespace Npc.Runtime;

/// <summary>
/// 실패가 이어지는 NPC 가 다음 명령을 내기까지 쉬는 틱 수 (V2-912).
///
/// <para>
/// 막힌 장소로 가는 플랜은 실패하고 → 처음으로 되돌아가고 → 같은 이동을 다시 낸다. 쉬지 않으면 그것이 매 틱 돈다 —
/// 500명 세계에서 시장을 하루 닫으면 실패가 76,830건이었고, 실제 게임서버도 그만큼을 받는다.
/// </para>
///
/// <para>
/// 이어졌다는 것은 <b>그 사이에 한 일이 없다</b>는 뜻이다. 게임 시간이 들지 않는 것(이미 있는 곳으로 가는 이동,
/// 소지품 바꾸기)은 한 일로 치지 않는다. 걷거나 일한 뒤에 실패하는 고리는 저절로 느려서 건드리지 않는다.
/// </para>
///
/// <para>
/// 첫 실패는 쉬지 않는다. 두 번째부터 2 · 4 · 8 … 틱으로 늘리고 <see cref="CapTicks"/> 에서 멈춘다. 같은 때에 막힌
/// NPC 들이 같은 틱에 몰려 나오지 않게 뒤쪽 절반 안에서 흩는다. 난수도 시계도 쓰지 않는다.
/// </para>
/// </summary>
public sealed class RetryPace
{
    /// <summary>실제 시간으로 본 상한. 지켜보는 사람이 "다시 열렸는데 왜 안 가지" 라고 묻기 전에 움직인다.</summary>
    public const int MaxRealTicks = 30 * Tick.PerSecond;

    /// <summary>
    /// 게임 시간으로 본 상한. 배속이 높으면 실제 30초가 게임 몇 시간이라, 이것이 없으면 다시 연 가게에 그날 손님이 없다.
    /// </summary>
    public const int MaxGameSeconds = 30 * 60;

    /// <summary>만든다.</summary>
    /// <param name="timeScale">게임 시간 배속.</param>
    public RetryPace(int timeScale)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(timeScale);

        CapTicks = (int)Math.Clamp((long)MaxGameSeconds * Tick.PerSecond / timeScale, 1, MaxRealTicks);
    }

    /// <summary>한 번에 쉬는 틱의 상한. 두 상한 가운데 짧은 쪽이다.</summary>
    public int CapTicks { get; }

    /// <summary>쉴 틱 수. 같은 인자면 같은 값이다.</summary>
    /// <param name="npc">전역 NPC id.</param>
    /// <param name="tick">실패한 틱.</param>
    /// <param name="failures">이번까지 이어진 실패 수.</param>
    public int TicksFor(int npc, long tick, int failures)
    {
        if (failures < 2)
        {
            return 0;
        }

        int longest = Math.Min(CapTicks, 1 << Math.Min(failures - 1, 16));
        int shortest = (longest + 1) / 2;

        return shortest + (int)(PlanHash.Mix(npc, (int)tick) % (uint)(longest - shortest + 1));
    }
}
