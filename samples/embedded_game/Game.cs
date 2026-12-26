using System.Text;
using Npc.Contracts;
using Npc.Sdk;

namespace EmbeddedGame;

/// <summary>한 회차의 결과.</summary>
/// <param name="Village">끝났을 때의 게임 상태.</param>
/// <param name="Bridge">주고받은 요청.</param>
/// <param name="Npcs">NPC 런타임의 통계.</param>
internal sealed record GameResult(Village Village, NpcBridge Bridge, WorldDiagnostics Npcs)
{
    /// <summary>물건과 돈이 맞고, 답하지 않은 요청도 잃은 명령도 없다.</summary>
    public bool Passed => Village.LedgerBalances && Npcs.Timeouts == 0 && Npcs.CommandsLost == 0 && Bridge.Done > 0;

    public override string ToString()
    {
        var text = new StringBuilder();

        text.AppendLine($"밭에서 거둔 밀 {Village.Harvested} · 시장이 산 밀 {Village.WheatSold} · 판 빵 {Village.BreadSold} · 남은 빵 {Village.MarketBread}");
        text.AppendLine($"들어준 요청 {Bridge.Done} · 거절 {string.Join(" · ", Bridge.Refused.Select(r => $"{r.Key} {r.Value}"))}");
        text.AppendLine($"명령 {Npcs.CommandsIssued} · 기본 행동으로 돌아감 {Npcs.Fallbacks} · 시간 초과 {Npcs.Timeouts} · 잃은 명령 {Npcs.CommandsLost}");
        text.Append($"장부 {(Village.LedgerBalances ? "맞음" : "어긋남")} · {(Passed ? "통과" : "실패")}");

        return text.ToString();
    }
}

/// <summary>게임 루프.</summary>
internal static class Game
{
    private const int TimeScale = 60;
    private const int StartHour = 6;

    /// <summary>다리가 끊기는 시각과 이어지는 시각.</summary>
    private const int FloodFrom = 12;
    private const int FloodTo = 15;

    /// <summary>게임을 돌린다. 창이 있는 게임이라면 이 루프가 프레임 루프다.</summary>
    /// <param name="worldPath">세계 폴더.</param>
    /// <param name="npcs">NPC 수.</param>
    /// <param name="days">게임 날수.</param>
    /// <param name="screen">지도와 소식을 쓸 곳.</param>
    public static async Task<GameResult> RunAsync(string worldPath, int npcs, int days, TextWriter screen)
    {
        await using NpcWorld world = await NpcWorld.OpenAsync(
            worldPath, new WorldOptions { Npcs = npcs, TimeScale = TimeScale, InitialHour = StartHour, Log = screen });

        const int TicksPerHour = 3600 * Tick.PerSecond / TimeScale;

        var village = new Village(world.Catalog);
        var bridge = new NpcBridge(world, village, (double)TimeScale / Tick.PerSecond);
        int hour = StartHour;
        int news = 0;

        bridge.OnRefused = (who, command, reason) =>
        {
            // 처음 몇 건만 적는다.
            if (news++ < 12)
            {
                screen.WriteLine($"  {hour:D2}시 {who.Npc.Name}: {command.Kind} 거절 ({reason})");
            }
        };

        for (long tick = 1; tick <= (long)days * 24 * TicksPerHour; tick++)
        {
            if (tick % TicksPerHour == 0)
            {
                hour = (int)((StartHour + (tick / TicksPerHour)) % 24);
                EveryHour(village, world, hour, screen);
            }

            bridge.Update(new Tick(tick));
        }

        return new GameResult(village, bridge, world.Diagnostics);
    }

    private static void EveryHour(Village village, NpcWorld world, int hour, TextWriter screen)
    {
        switch (hour)
        {
            case 5:
                village.Regrow();
                break;

            case FloodFrom:
                village.BridgeOpen = false;
                screen.WriteLine($"  {hour:D2}시 강물이 불어 다리가 끊겼다.");
                break;

            case FloodTo:
                village.BridgeOpen = true;
                screen.WriteLine($"  {hour:D2}시 다리가 이어졌다.");
                break;

            default:
                break;
        }

        if (hour % 4 == 0)
        {
            screen.WriteLine();
            screen.WriteLine($"── {hour:D2}시 · 밭 {village.FieldWheat} · 시장 빵 {village.MarketBread} ──");
            screen.WriteLine(MapView.Draw(village, world.Catalog));
        }
    }
}
