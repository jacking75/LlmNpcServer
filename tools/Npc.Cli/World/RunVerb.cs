using System.Collections.Immutable;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using System.Text.Json.Nodes;
using Npc.WorldSpec;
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
    private const int DefaultPort = 5080;

    /// <summary>서버가 웹을 연 뒤 찍는 줄의 앞부분.</summary>
    private const string DashboardLine = "dashboard: ";

    public static ImmutableArray<string> Options { get; } =
        ["--profile", "--days", "--npcs", "--time-scale", "--port", "--seed", "--tier", "--server"];

    public static ImmutableArray<string> Flags { get; } = ["--no-llm", "--no-dashboard", "--max-speed"];

    public static int Run(WorldContext context)
    {
        string directory = Path.GetFullPath(context.Positional[0]);
        string tier = context.Option("--tier") ?? "none";

        if (context.Option("--profile") is { } profile && profile != "local")
        {
            return context.BadUsage($"--profile {profile} 을 모른다. 있는 것: local");
        }

        if (context.Has("--no-llm") && tier != "none")
        {
            return context.BadUsage("--no-llm 과 --tier 를 같이 줄 수 없다.");
        }

        if (WorldBuilder.Build(directory, context.Diagnostics) is not { } build)
        {
            context.Say("선언이 틀려서 띄우지 않았다.");
            return context.Complete(ok: false);
        }

        if (!build.Changed.IsEmpty)
        {
            context.Say($"선언이 바뀌어 다시 만들었다 — 파일 {build.Changed.Length}개");
        }

        ServerLocation server = ServerLocator.Find(context.Option("--server"));
        bool dashboard = !context.Has("--no-dashboard");
        string port = dashboard ? PortFor(context) : string.Empty;
        string log = Path.Combine(directory, WorldFolder.State, "server.log");
        string? url = null;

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
            result = ServerProcess.RunAsync(
                new ServerRun
                {
                    Server = server,
                    Arguments = ArgumentsOf(context, directory, build.Manifest, tier, dashboard, port),
                    WorkingDirectory = directory,
                    LogPath = log,
                    OnLine = line =>
                    {
                        context.Say(line);

                        if (url is null && line.StartsWith(DashboardLine, StringComparison.Ordinal))
                        {
                            url = new Uri(line[DashboardLine.Length..]).GetLeftPart(UriPartial.Authority);
                            Announce(new LiveServer(url, build.Manifest.ContentHash, Shard: 0), directory);
                            context.Say($"지도: {url}/dashboard  (멈추려면 Ctrl+C)");
                        }
                    },
                },
                stop.Token).GetAwaiter().GetResult();
        }
        finally
        {
            Console.CancelKeyPress -= onCancel;
            LiveServer.Remove(directory);
        }

        if (result.ExitCode != 0 && !result.Cancelled)
        {
            context.Diagnostics.Error("W604", string.Empty,
                $"서버가 종료 코드 {result.ExitCode} 로 끝났다. 마지막 출력:\n{string.Join('\n', result.Tail)}");
        }

        return context.Complete(
            new JsonObject
            {
                ["contentHash"] = build.Manifest.ContentHash,
                ["npcs"] = build.Manifest.Npcs,
                ["url"] = url,
                ["exitCode"] = result.ExitCode,
                ["cancelled"] = result.Cancelled,
                ["log"] = log,
            },
            $"끝났다 — 기록 {log}");
    }

    /// <summary>
    /// 주소를 적어 둔다. 못 적어도 서버는 계속 돈다 — <c>inspect</c> 가 못 찾을 뿐이다. 서버의 출력을 읽는
    /// 스레드에서 부르므로 여기서 던지면 <c>npc</c> 가 죽는다.
    /// </summary>
    private static void Announce(LiveServer live, string directory)
    {
        try
        {
            live.Write(directory);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // 위에 적은 대로다.
        }
    }

    private static ImmutableArray<string> ArgumentsOf(
        WorldContext context, string directory, WorldManifest manifest, string tier, bool dashboard, string port)
    {
        string generated = WorldBuilder.GeneratedOf(directory);
        string state = Path.Combine(directory, WorldFolder.State);
        string planstore = manifest.Planstore is { } plans ? Path.Combine(generated, plans) : Path.Combine(state, "planstore");
        var arguments = ImmutableArray.CreateBuilder<string>();

        // 폴더가 없으면 서버가 위로 올라가며 남의 플랜 스토어를 찾아 쓴다.
        Directory.CreateDirectory(planstore);

        arguments.AddRange(
            "--loopback",
            "--masterdata", Path.Combine(generated, manifest.Masterdata),

            "--planstore", planstore,
            "--snapshot-dir", state,

            // 대역은 늘 처음부터 시작한다. NPC 쪽만 되살리면 둘이 서로 다른 곳에 있다고 여긴다.
            "--restore", "none",
            "--snapshot-interval-s", "0",
            "--start-hour", Number(manifest.InitialHour),
            "--seed", context.Option("--seed") ?? Number(manifest.Seed),
            "--npcs", context.Option("--npcs") ?? Number(manifest.Npcs),
            "--time-scale", context.Option("--time-scale") ?? Number(manifest.TimeScale),
            "--tier", tier,

            // 지도를 보려고 띄웠으면 끌 때까지 돈다. 화면이 없으면 하루만 돌고 끝난다.
            "--days", context.Option("--days") ?? (dashboard ? "0" : "1"));

        arguments.AddRange(dashboard ? new[] { "--port", port } : new[] { "--no-dashboard" });

        if (context.Has("--max-speed"))
        {
            arguments.Add("--max-speed");
        }

        arguments.AddRange(context.PassThrough);

        return arguments.ToImmutable();
    }

    /// <summary>포트를 정한다. 정해 주지 않았고 기본 포트가 쓰이는 중이면 빈 것을 고른다.</summary>
    private static string PortFor(WorldContext context)
    {
        if (context.Option("--port") is { } port)
        {
            return port;
        }

        try
        {
            using var probe = new TcpListener(IPAddress.Loopback, DefaultPort);
            probe.Start();
            return Number(DefaultPort);
        }
        catch (SocketException)
        {
            using var any = new TcpListener(IPAddress.Loopback, 0);
            any.Start();
            string free = Number(((IPEndPoint)any.LocalEndpoint).Port);
            context.Say($"{DefaultPort} 포트가 쓰이는 중이라 {free} 를 쓴다");
            return free;
        }
    }

    private static string Number(int value) => value.ToString(CultureInfo.InvariantCulture);
}
