using System.Collections.Immutable;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using Npc.WorldSpec.Compile;

namespace Npc.WorldSpec.Runs;

/// <summary>세계를 지켜보며 돌리는 실행의 조건. 비운 값은 세계가 정한 대로다.</summary>
public sealed record LiveRunRequest
{
    /// <summary>세계 폴더.</summary>
    public required string Directory { get; init; }

    /// <summary>지금 원천에서 나온 생성물.</summary>
    public required WorldManifest Manifest { get; init; }

    /// <summary>무엇으로 돌리는가.</summary>
    public required ServerLocation Server { get; init; }

    /// <summary>LLM 티어 (<c>none</c>·<c>t1</c>·<c>t2</c>·<c>all</c>). 고르지 않으면 부르지 않는다.</summary>
    public string Tier { get; init; } = "none";

    /// <summary>난수 시드.</summary>
    public string? Seed { get; init; }

    /// <summary>NPC 수.</summary>
    public string? Npcs { get; init; }

    /// <summary>배속.</summary>
    public string? TimeScale { get; init; }

    /// <summary>게임 일수. 0 은 끌 때까지다.</summary>
    public string? Days { get; init; }

    /// <summary>웹을 열 포트. null 이면 화면 없이 돈다.</summary>
    public string? Port { get; init; }

    /// <summary>벽시계를 기다리지 않는가.</summary>
    public bool MaxSpeed { get; init; }

    /// <summary>
    /// 기록을 남길 폴더. 끝난 뒤 <see cref="WorldRunner.Adopt"/> 로 들이면 격리 회차와 똑같이 견주고 설명한다.
    /// null 이면 남기지 않는다.
    /// </summary>
    public string? Record { get; init; }

    /// <summary>서버에 그대로 넘길 인자.</summary>
    public ImmutableArray<string> PassThrough { get; init; } = [];

    /// <summary>서버 출력 한 줄마다 부른다.</summary>
    public Action<string>? OnLine { get; init; }

    /// <summary>웹이 열리면 한 번 부른다. 인자는 주소다.</summary>
    public Action<string>? OnUrl { get; init; }
}

/// <summary>
/// 게임서버 없이 세계를 돌린다. 게임 쪽은 우리 대역이 맡는다.
/// <c>npc world run</c> 과 Studio 의 플레이가 이것을 부른다 — 인자를 두 곳에서 만들면 같은 세계가 다르게 돈다.
/// </summary>
public static class LiveRun
{
    private const int DefaultPort = 5080;

    /// <summary>서버가 웹을 연 뒤 찍는 줄의 앞부분.</summary>
    private const string DashboardLine = "dashboard: ";

    /// <summary>서버 출력을 남기는 파일. 기록을 남기면 그 폴더에 같이 둔다.</summary>
    public static string LogOf(string worldDirectory, string? record = null) => record is null
        ? Path.Combine(worldDirectory, WorldFolder.State, "server.log")
        : Path.Combine(record, RunFiles.Log);

    /// <summary>띄우고 끝날 때까지 기다린다. 취소하면 서버가 드레인하고 끝난다.</summary>
    public static async Task<ServerResult> RunAsync(LiveRunRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        string directory = Path.GetFullPath(request.Directory);
        string? url = null;

        if (request.Record is { } record)
        {
            WorldRunner.PrepareOutput(record);
        }

        try
        {
            return await ServerProcess.RunAsync(
                new ServerRun
                {
                    Server = request.Server,
                    Arguments = ArgumentsOf(request, directory),
                    WorkingDirectory = directory,
                    LogPath = LogOf(directory, request.Record),
                    OnLine = line =>
                    {
                        request.OnLine?.Invoke(line);

                        if (url is null && line.StartsWith(DashboardLine, StringComparison.Ordinal))
                        {
                            url = new Uri(line[DashboardLine.Length..]).GetLeftPart(UriPartial.Authority);
                            Announce(new LiveServer(url, request.Manifest.ContentHash, Shard: 0), directory);
                            request.OnUrl?.Invoke(url);
                        }
                    },
                },
                cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            LiveServer.Remove(directory);
        }
    }

    /// <summary>기본 포트를 준다. 쓰이는 중이면 빈 것을 고른다.</summary>
    /// <param name="moved">기본 포트가 쓰이는 중이었는가.</param>
    public static string FreePort(out bool moved)
    {
        try
        {
            using var probe = new TcpListener(IPAddress.Loopback, DefaultPort);
            probe.Start();
            moved = false;

            return Number(DefaultPort);
        }
        catch (SocketException)
        {
            using var any = new TcpListener(IPAddress.Loopback, 0);
            any.Start();
            moved = true;

            return Number(((IPEndPoint)any.LocalEndpoint).Port);
        }
    }

    /// <summary>
    /// 주소를 적어 둔다. 못 적어도 서버는 계속 돈다 — <c>inspect</c> 가 못 찾을 뿐이다. 서버의 출력을 읽는
    /// 스레드에서 부르므로 여기서 던지면 부른 프로세스가 죽는다.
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

    private static ImmutableArray<string> ArgumentsOf(LiveRunRequest request, string directory)
    {
        WorldManifest manifest = request.Manifest;
        string generated = WorldBuilder.GeneratedOf(directory);
        string state = Path.Combine(directory, WorldFolder.State);
        string planstore = manifest.Planstore is { } plans ? Path.Combine(generated, plans) : Path.Combine(state, "planstore");
        var arguments = ImmutableArray.CreateBuilder<string>();

        // 폴더가 없으면 서버가 위로 올라가며 남의 플랜 스토어를 찾아 쓴다.
        Directory.CreateDirectory(planstore);

        // 둘 다 같은 대역을 붙인다. record 는 오간 것을 적을 뿐이다.
        arguments.AddRange(request.Record is { } record
            ? new[]
            {
                "--link", "record", "--trace", Path.Combine(record, RunFiles.Link),
                "--decisions", Path.Combine(record, RunFiles.Decisions), "--report", Path.Combine(record, RunFiles.Summary),
            }
            : ["--loopback"]);

        arguments.AddRange(
            "--masterdata", Path.Combine(generated, manifest.Masterdata),
            "--planstore", planstore,
            "--snapshot-dir", state,
            "--snapshot-interval-s", "0",
            "--start-hour", Number(manifest.InitialHour),
            "--seed", request.Seed ?? Number(manifest.Seed),
            "--npcs", request.Npcs ?? Number(manifest.Npcs),
            "--time-scale", request.TimeScale ?? Number(manifest.TimeScale),
            "--tier", request.Tier,

            // 지도를 보려고 띄웠으면 끌 때까지 돈다. 화면이 없으면 하루만 돌고 끝난다.
            "--days", request.Days ?? (request.Port is null ? "1" : "0"));

        arguments.AddRange(request.Port is { } port ? new[] { "--port", port } : new[] { "--no-dashboard" });

        if (request.MaxSpeed)
        {
            arguments.Add("--max-speed");
        }

        // 저널은 남기지 않는다(`--world-state`). 대역이 처음부터 시작하므로 이어 갈 세계도 없다.
        if (manifest.Simulation is { } simulation)
        {
            arguments.AddRange("--world", Path.Combine(generated, simulation.File));
        }
        else if (!request.PassThrough.Contains("--world-state"))
        {
            // 지켜보는 회차는 늘 처음부터 시작한다. 독립 세계는 저널이 없으면 스스로 그렇게 하고,
            // 저널을 준 사람은 이어서 돌리려는 것이라 서버가 이 옵션을 받지 않는다.
            arguments.AddRange("--restore", "none");
        }

        arguments.AddRange(request.PassThrough);

        return arguments.ToImmutable();
    }

    private static string Number(int value) => value.ToString(CultureInfo.InvariantCulture);
}
