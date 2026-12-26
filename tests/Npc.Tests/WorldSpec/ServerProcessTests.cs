using Npc.WorldSpec.Diagnostics;
using Npc.WorldSpec.Runs;

namespace Npc.Tests.WorldSpec;

/// <summary><c>npc-server</c> 찾기와 띄우기 (<c>docs/v2/DESIGN.md</c> §5).</summary>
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

    /// <summary>취소하면 띄운 서버가 남지 않는다. 남으면 다음 실행이 포트를 못 연다.</summary>
    [Fact]
    public async Task Cancel_StopsTheServerItStarted()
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
                Grace = TimeSpan.Zero,
                OnLine = _ => ready.TrySetResult(),
            },
            cancel.Token);

        await ready.Task;
        await cancel.CancelAsync();
        ServerResult result = await running;

        Assert.True(result.Cancelled);
    }
}
