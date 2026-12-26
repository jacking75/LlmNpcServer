using System.Text.Json.Nodes;
using Npc.WorldSpec.Runs;

namespace Npc.Cli.World;

/// <summary>
/// <c>npc world import-run</c> — 게임서버에 붙여 돌린 기록을 회차로 들인다.
/// 그러면 <c>explain</c> · <c>compare</c> · Studio 가 격리 회차와 똑같이 읽는다.
/// </summary>
internal static class ImportRunVerb
{
    public static int Run(WorldContext context)
    {
        RunRecord run = WorldRunner.Adopt(context.Positional[0], RunTarget.Open(context.Positional[1]));

        return context.Complete(
            new JsonObject { ["run"] = RunOptions.Describe(run) },
            $"회차로 들였다: {run.Folder}\n"
            + $"  {(run.Manifest.GameServer ? "게임서버가" : "대역이")} 결과를 정한 {run.Manifest.Ticks}틱 · 결정 {run.Decisions?.Rows.Length ?? 0}건\n"
            + $"다음: npc world explain \"{run.Folder}\" --npc <이름>");
    }
}
