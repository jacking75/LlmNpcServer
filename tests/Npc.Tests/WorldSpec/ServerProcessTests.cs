using Npc.WorldSpec.Diagnostics;
using Npc.WorldSpec.Runs;

namespace Npc.Tests.WorldSpec;

/// <summary><c>npc-server</c> 찾기와 띄우기 (<c>docs/index.html#manual-design</c> §5).</summary>
public sealed class ServerProcessTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("npc-server-process-").FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    /// <summary>
    /// 배포 zip 의 상대 위치가 계약이다 (<c>bin/cli</c> 옆의 <c>bin/host</c>). 콕 집은 경로가 없을 때
    /// 다른 실행 파일로 넘어가면 사용자는 자기가 고른 서버가 도는 줄 안다.
    /// </summary>
    [Fact]
    public void Locator_FollowsTheDocumentedOrder()
    {
        string exe = OperatingSystem.IsWindows() ? ".exe" : string.Empty;
        string cli = Directory.CreateDirectory(Path.Combine(_root, "bin", "cli")).FullName;
        string host = Directory.CreateDirectory(Path.Combine(_root, "bin", "host")).FullName;
        string neighbour = Path.Combine(host, "npc-server" + exe);
        string environment = Path.Combine(_root, "from-env" + exe);
        string pinned = Path.Combine(_root, "pinned" + exe);

        foreach (string file in new[] { neighbour, environment, pinned })
        {
            File.WriteAllText(file, string.Empty);
        }

        Assert.Equal(pinned, ServerLocator.Find(pinned, environment, cli).Path);
        Assert.Equal(environment, ServerLocator.Find(null, environment, cli).Path);
        Assert.Equal(neighbour, ServerLocator.Find(null, null, cli).Path);

        string missing = Path.Combine(_root, "missing" + exe);
        WorldSpecException refused = Assert.Throws<WorldSpecException>(() => ServerLocator.Find(missing, environment, cli));
        Assert.Contains(missing, Assert.Single(refused.Diagnostics).Message, StringComparison.Ordinal);

        File.Delete(neighbour);
        WorldSpecException notFound = Assert.Throws<WorldSpecException>(() => ServerLocator.Find(null, null, cli));
        WorldDiagnostic diagnostic = Assert.Single(notFound.Diagnostics);
        Assert.Equal("W601", diagnostic.Code);
        Assert.Contains(neighbour, diagnostic.Message, StringComparison.Ordinal);
    }

    /// <summary>저장소에서 돌리면 빌드 산출물을 찾고, 그것이 실제로 뜬다. 종료 코드와 출력이 그대로 온다.</summary>
    [Fact]
    public async Task Run_ReturnsTheExitCodeAndKeepsTheLog()
    {
        ServerLocation server = ServerLocator.Find(null, null, AppContext.BaseDirectory);
        string log = Path.Combine(_root, "logs", "server.log");

        ServerResult result = await ServerProcess.RunAsync(
            new ServerRun { Server = server, Arguments = ["--npcs", "abc"], LogPath = log }, CancellationToken.None);

        Assert.Equal(2, result.ExitCode);
        Assert.False(result.Cancelled);
        Assert.Contains("--npcs", File.ReadAllText(log), StringComparison.Ordinal);
    }

    /// <summary>
    /// 취소하면 띄운 서버가 드레인하고 끝난다. 콘솔이 없는 곳(Studio·에이전트)에서는 Ctrl+C 가 자식에게 가지 않아
    /// 강제 종료만 남고, 그러면 마지막 기록을 잃는다.
    /// </summary>
    [Fact]
    public async Task Cancel_DrainsTheServerItStarted()
    {
        using var cancel = new CancellationTokenSource();
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        Task<ServerResult> running = ServerProcess.RunAsync(
            new ServerRun
            {
                Server = ServerLocator.Find(null, null, AppContext.BaseDirectory),
                Arguments =
                [
                    "--masterdata", TestPaths.At("samples", "worlds", "minimal"), "--planstore", Path.Combine(_root, "planstore"),
                    "--snapshot-dir", Path.Combine(_root, "state"), "--npcs", "10", "--days", "0", "--no-llm", "--no-dashboard",
                ],
                Grace = TimeSpan.FromMinutes(1),
                OnLine = line =>
                {
                    if (line.StartsWith("npcs 10 ", StringComparison.Ordinal))
                    {
                        ready.TrySetResult();
                    }
                },
            },
            cancel.Token);

        await ready.Task;
        await cancel.CancelAsync();
        ServerResult result = await running;

        Assert.True(result.Cancelled);
        Assert.Equal(0, result.ExitCode);

        // 출력이 UTF-8 로 온다. 한국어 Windows 의 파이프는 cp949 라 그대로 두면 깨진다.
        Assert.Contains(result.Tail, line => line.StartsWith("판정: ", StringComparison.Ordinal));
    }

    /// <summary>진짜 서버가 처리한 틱을 끝까지 알린다. 알리지 않으면 멎어도 아무도 모른다. 그 줄은 기록에 섞이지 않는다.</summary>
    [Fact]
    public async Task Run_ReportsTheTicksItProcessed()
    {
        string log = Path.Combine(_root, "server.log");

        ServerResult result = await ServerProcess.RunAsync(
            new ServerRun
            {
                Server = ServerLocator.Find(null, null, AppContext.BaseDirectory),
                Arguments = [.. Quiet(), "--loopback", "--days", "1", "--time-scale", "600", "--max-speed"],
                LogPath = log,
                StallAfter = TimeSpan.FromMinutes(1),
            },
            CancellationToken.None);

        Assert.Equal((0, false), (result.ExitCode, result.Stalled));
        Assert.Equal(1_440, result.Ticks);
        Assert.DoesNotContain("@progress", File.ReadAllText(log), StringComparison.Ordinal);
    }

    /// <summary>
    /// 게임서버가 없는 곳에 붙으려는 진짜 서버는 살아 있지만 한 틱도 못 나간다. 끝까지 기다리지 않고 끝낸다.
    /// </summary>
    [Fact]
    public async Task ServerThatNeverTicks_IsStopped()
    {
        using var probe = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        probe.Start();
        int nobody = ((System.Net.IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();

        using var enough = new CancellationTokenSource(TimeSpan.FromMinutes(1));
        ServerResult result = await ServerProcess.RunAsync(
            new ServerRun
            {
                Server = ServerLocator.Find(null, null, AppContext.BaseDirectory),
                Arguments = [.. Quiet(), "--link", "tcp", "--gs-port", $"{nobody}", "--days", "0"],
                StallAfter = TimeSpan.FromSeconds(6),
            },
            enough.Token);

        Assert.Equal((true, false, 0L), (result.Stalled, result.Cancelled, result.Ticks));
    }

    /// <summary>
    /// 멈추라는 말도 듣지 않는 서버는 종료시킨다. 느려도 나아가는 서버와 신호를 모르는 서버는 두고 본다.
    /// </summary>
    [Theory]
    [InlineData("frozen", true, 3L)]
    [InlineData("slow", false, 5L)]
    [InlineData("mute", false, null)]
    public async Task OnlyAServerThatStoppedAdvancing_IsKilled(string kind, bool stalled, long? ticks)
    {
        using var enough = new CancellationTokenSource(TimeSpan.FromMinutes(1));
        ServerResult result = await ServerProcess.RunAsync(
            StandIn(kind) with { StallAfter = TimeSpan.FromSeconds(4), Grace = TimeSpan.FromSeconds(1) }, enough.Token);

        Assert.Equal((stalled, false, ticks), (result.Stalled, result.Cancelled, result.Ticks));
        Assert.Equal(stalled, result.ExitCode != 0);
    }

    /// <summary>
    /// 멎은 회차는 그 사실로 실패한다. 멈추라는 말에 순순히 끝난 서버라 종료 코드만 보면 다른 이야기가 된다.
    /// </summary>
    [Fact]
    public async Task StalledRun_FailsAndSaysHowFarItGot()
    {
        bool windows = OperatingSystem.IsWindows();
        string server = Path.Combine(_root, windows ? "stalled.cmd" : "stalled.sh");
        File.WriteAllText(
            server, windows ? "@echo @progress 7\r\n@set /p x=\r\n@exit /b 0\r\n" : "#!/bin/sh\necho '@progress 7'\nread x\nexit 0\n");

        if (!windows)
        {
            File.SetUnixFileMode(server, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        }

        using var enough = new CancellationTokenSource(TimeSpan.FromMinutes(1));
        var request = new RunRequest
        {
            Target = RunTarget.Open(TestPaths.At("samples", "worlds", "minimal")),
            Output = Path.Combine(_root, "run"),
            Server = new ServerLocation(server),
            StallAfter = TimeSpan.FromSeconds(2),
        };

        WorldSpecException stalled = await Assert.ThrowsAsync<WorldSpecException>(
            () => WorldRunner.RunAsync(request, enough.Token));

        WorldDiagnostic diagnostic = Assert.Single(stalled.Diagnostics);
        Assert.Equal("W659", diagnostic.Code);
        Assert.Contains("처리한 틱 7", diagnostic.Message, StringComparison.Ordinal);
    }

    private IEnumerable<string> Quiet() =>
    [
        "--masterdata", TestPaths.At("samples", "worlds", "minimal"), "--planstore", Path.Combine(_root, "planstore"),
        "--snapshot-dir", Path.Combine(_root, "state"), "--npcs", "10", "--no-llm", "--no-dashboard",
    ];

    /// <summary>표준입력을 읽지 않는 대역. 진짜 서버를 시켜서 얼릴 방법이 없다.</summary>
    private static ServerRun StandIn(string kind)
    {
        bool windows = OperatingSystem.IsWindows();
        string Wait(int seconds) => windows ? $"ping -n {seconds + 1} 127.0.0.1 >nul" : $"sleep {seconds}";
        string Say(int ticks) => windows ? $"echo @progress {ticks}" : $"echo '@progress {ticks}'";
        string script = string.Join(windows ? "&" : ";", kind switch
        {
            "frozen" => [Say(3), Wait(600)],
            "slow" => [Say(1), Wait(2), Say(2), Wait(2), Say(3), Wait(2), Say(4), Wait(2), Say(5)],
            _ => new[] { Wait(7) },
        });

        return new ServerRun
        {
            Server = new ServerLocation(windows ? Environment.GetEnvironmentVariable("ComSpec")! : "/bin/sh"),
            Arguments = [windows ? "/c" : "-c", script],
        };
    }
}
