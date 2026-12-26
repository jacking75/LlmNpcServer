using System.Globalization;
using EmbeddedGame;
using Npc.Contracts;
using Npc.Sdk;

// 게임 프로세스 안에서 도는 NPC. 사용: EmbeddedGame [--npcs 40] [--days 1] [--headless]
int npcs = Number("--npcs", 40);
int days = Number("--days", 1);
bool headless = args.Contains("--headless");

GameResult result = await Game.RunAsync(
    Path.Combine(AppContext.BaseDirectory, "world"), npcs, days, headless ? TextWriter.Null : Console.Out);

Console.WriteLine(result);

return result.Passed ? 0 : 1;

int Number(string name, int fallback)
{
    int at = Array.IndexOf(args, name);

    return at < 0 ? fallback : int.Parse(args[at + 1], CultureInfo.InvariantCulture);
}
