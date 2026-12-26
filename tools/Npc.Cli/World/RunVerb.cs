using System.Collections.Immutable;
using System.Text.Json.Nodes;
using Npc.WorldSpec.Compile;
using Npc.WorldSpec.Runs;

namespace Npc.Cli.World;

/// <summary>
/// <c>npc world run</c> — 세계를 만들고 <c>npc-server</c> 를 띄워 끝날 때까지 지켜본다.
///
/// 게임서버가 없어도 도는 프로파일(<c>local</c>)이다. 게임 쪽은 우리 대역이 맡는다.
/// <b>LLM 은 <c>--tier</c> 를 줄 때만 부른다.</b>
/// </summary>
internal static class RunVerb
{
    public static ImmutableArray<string> Options { get; } =
        ["--profile", "--days", "--npcs", "--time-scale", "--port", "--seed", "--tier", "--server", "--report"];

    public static ImmutableArray<string> Flags { get; } = ["--no-llm", "--no-dashboard", "--max-speed"];

    public static int Run(WorldContext context) => Run(context, context.Positional[0]);

    /// <summary>그 폴더의 세계를 돌린다. <c>npc demo</c> 도 이것을 부른다.</summary>
    public static int Run(WorldContext context, string folder)
    {
        string directory = Path.GetFullPath(folder);
        string tier = context.Option("--tier") ?? "none";

        if (context.Option("--profile") is { } profile && profile != "local")
        {
            return context.BadUsage($"--profile {profile} 을 모른다. 있는 것: local");
        }

        if (context.Has("--no-llm") && tier != "none")
        {
            return context.BadUsage("--no-llm 과 --tier 를 같이 줄 수 없다.");
        }

        bool first = !Directory.Exists(WorldBuilder.GeneratedOf(directory));

        if (WorldBuilder.Build(directory, context.Diagnostics) is not { } build)
        {
            context.Say("선언이 틀려서 띄우지 않았다.");
            return context.Complete(ok: false);
        }

        if (!build.Changed.IsEmpty)
        {
            context.Say($"{(first ? "선언에서 서버가 읽을 파일을 만들었다" : "선언이 바뀌어 다시 만들었다")} — 파일 {build.Changed.Length}개");
        }

        ServerLocation server = ServerLocator.Find(context.Option("--server"));
        string? record = context.Option("--report") is { } report ? Path.GetFullPath(report) : null;
        string? port = null;
        string? url = null;

        if (!context.Has("--no-dashboard") && (port = context.Option("--port")) is null)
        {
            port = LiveRun.FreePort(out bool moved);

            if (moved)
            {
                context.Say($"기본 포트가 쓰이는 중이라 {port} 를 쓴다");
            }
        }

        using var stop = new CancellationTokenSource();
        ConsoleCancelEventHandler onCancel = (_, e) =>
        {
            e.Cancel = true;
            stop.Cancel();
        };

        Console.CancelKeyPress += onCancel;

        ServerResult result;

        try
        {
            result = LiveRun.RunAsync(
                new LiveRunRequest
                {
                    Directory = directory,
                    Manifest = build.Manifest,
                    Server = server,
                    Tier = tier,
                    Seed = context.Option("--seed"),
                    Npcs = context.Option("--npcs"),
                    TimeScale = context.Option("--time-scale"),
                    Days = context.Option("--days"),
                    Port = port,
                    MaxSpeed = context.Has("--max-speed"),
                    Record = record,
                    PassThrough = context.PassThrough,
                    OnLine = context.Say,
                    OnUrl = found =>
                    {
                        url = found;
                        context.Say($"지도: {url}/dashboard  (멈추려면 Ctrl+C)");
                    },
                },
                stop.Token).GetAwaiter().GetResult();
        }
        finally
        {
            Console.CancelKeyPress -= onCancel;
        }

        if (result.ExitCode != 0 && !result.Cancelled)
        {
            context.Diagnostics.Error("W604", string.Empty,
                $"서버가 종료 코드 {result.ExitCode} 로 끝났다. 마지막 출력:\n{string.Join('\n', result.Tail)}");
        }

        if (record is not null && result.ExitCode == 0)
        {
            WorldRunner.Adopt(record, RunTarget.Open(directory));
        }

        return context.Complete(
            new JsonObject
            {
                ["contentHash"] = build.Manifest.ContentHash,
                ["npcs"] = build.Manifest.Npcs,
                ["url"] = url,
                ["exitCode"] = result.ExitCode,
                ["cancelled"] = result.Cancelled,
                ["log"] = LiveRun.LogOf(directory, record),
                ["report"] = record,
            },
            record is null
                ? $"끝났다 — 기록 {LiveRun.LogOf(directory)}"
                : $"끝났다 — 회차 {record}\n다음: npc world explain \"{record}\" --npc <이름>");
    }
}
