using System.Text.Json.Nodes;
using Npc.WorldSpec.Runs;

namespace Npc.Cli.World;

/// <summary><c>npc world replay</c> — 기록을 다시 흘려 같은 명령이 나오는지 본다.</summary>
internal static class ReplayVerb
{
    public static int Run(WorldContext context)
    {
        string given = Path.GetFullPath(context.Positional[0]);

        // 기록 파일을 직접 가리켜도 된다. 조건은 옆의 run.json 에 있다.
        RunRecord run = RunRecord.Open(File.Exists(given) ? Path.GetDirectoryName(given)! : given);
        ServerLocation server = ServerLocator.Find(context.Option("--server"));
        bool intact = run.IsIntact();

        if (!intact)
        {
            context.Diagnostics.Warn(
                "W656", string.Empty, $"{RunFiles.Link} 이 {RunFiles.Manifest} 의 결과 해시와 다르다: {run.Folder}");
        }

        context.Say("기록을 재생한다…");

        ReplayResult result = WorldRunner.ReplayAsync(run, server, CancellationToken.None).GetAwaiter().GetResult();

        if (!result.Match)
        {
            context.Diagnostics.Error(
                "W655", string.Empty,
                $"{result.FirstMismatch + 1}번째 명령에서 갈라졌다. "
                + $"기록: {Text(run, result.Expected)} · 재생: {Text(run, result.Actual)}");
        }

        return context.Complete(
            new JsonObject
            {
                ["run"] = RunOptions.Describe(run),
                ["intact"] = intact,
                ["match"] = result.Match,
                ["recorded"] = result.Recorded,
                ["emitted"] = result.Emitted,
                ["firstMismatch"] = result.Match
                    ? null
                    : new JsonObject
                    {
                        ["index"] = result.FirstMismatch,
                        ["recorded"] = Describe(run, result.Expected),
                        ["emitted"] = Describe(run, result.Actual),
                    },
            },
            result.Match
                ? $"일치. 명령 {result.Emitted}건이 기록과 같다. 결과 해시 {run.Manifest.ResultHash}"
                : $"불일치. 기록 {result.Recorded}건 · 재생 {result.Emitted}건");
    }

    private static string Text(RunRecord run, ReplayCommand? command) =>
        command is null
            ? "없음"
            : $"{command.Tick}틱 {run.Names.Of(command.Npc)} {command.Command} {run.PlaceOf(command.Poi)}".TrimEnd();

    private static JsonObject? Describe(RunRecord run, ReplayCommand? command) =>
        command is null
            ? null
            : new JsonObject
            {
                ["tick"] = command.Tick,
                ["npc"] = run.Names.Of(command.Npc),
                ["command"] = command.Command,
                ["place"] = run.PlaceOf(command.Poi),
                ["correlation"] = command.Correlation,
            };
}
