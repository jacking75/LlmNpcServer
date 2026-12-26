using System.Collections.Immutable;
using System.Diagnostics;
using System.Globalization;
using System.Text;

namespace Npc.WorldSpec.Runs;

/// <summary><c>npc-server</c> 한 번 실행에 필요한 것.</summary>
public sealed record ServerRun
{
    /// <summary>무엇을 띄우는가.</summary>
    public required ServerLocation Server { get; init; }

    /// <summary>인자. 셸을 거치지 않으므로 따옴표를 붙이지 않는다.</summary>
    public required ImmutableArray<string> Arguments { get; init; }

    /// <summary>작업 폴더. 기본은 지금 폴더다.</summary>
    public string? WorkingDirectory { get; init; }

    /// <summary>표준출력·표준오류를 도착한 순서로 남길 파일. 없으면 남기지 않는다.</summary>
    public string? LogPath { get; init; }

    /// <summary>한 줄이 나올 때마다 부른다. 여러 스레드에서 오지만 겹쳐 부르지 않는다.</summary>
    public Action<string>? OnLine { get; init; }

    /// <summary>
    /// 사용자의 <c>NPC_*</c> 환경변수를 물려주지 않는가. 격리 회차는 명령줄에 적힌 조건만 듣는다.
    /// </summary>
    public bool IsolateEnvironment { get; init; }

    /// <summary>
    /// 취소한 뒤 스스로 끝나기를 기다리는 시간. 터미널의 Ctrl+C 는 자식에게도 가므로
    /// 서버가 드레인할 틈을 준다. 신호가 가지 않는 곳에서 취소하면 이 시간 뒤에 종료시킨다.
    /// </summary>
    public TimeSpan Grace { get; init; } = TimeSpan.FromSeconds(10);

    /// <summary>
    /// 처리한 틱 수가 이만큼 늘지 않으면 멎은 것으로 보고 끝낸다. 없으면 보지 않는다.
    /// 전체 시간이 아니라 나아가지 않은 시간이라 긴 회차는 끝까지 돈다.
    /// </summary>
    public TimeSpan? StallAfter { get; init; }
}

/// <summary>끝난 실행의 결과.</summary>
/// <param name="ExitCode">서버의 종료 코드.</param>
/// <param name="Cancelled">취소로 끝났는가.</param>
/// <param name="Tail">마지막 출력 몇 줄. 실패를 설명할 때 쓴다.</param>
public sealed record ServerResult(int ExitCode, bool Cancelled, ImmutableArray<string> Tail)
{
    /// <summary>나아가지 않아 끝냈는가.</summary>
    public bool Stalled { get; init; }

    /// <summary>서버가 마지막으로 알린 처리한 틱 수. 알린 적이 없으면 null 이다.</summary>
    public long? Ticks { get; init; }
}

/// <summary>
/// <c>npc-server</c> 프로세스를 띄우고 끝날 때까지 기다린다 (결정 D4).
/// 종료시키는 것은 자기가 띄운 프로세스뿐이다.
/// </summary>
public static class ServerProcess
{
    private const int TailLines = 20;

    /// <summary>서버가 처리한 틱 수를 알리는 줄의 앞부분. 사람이 볼 것이 아니라 기록에 남기지 않는다.</summary>
    private const string ProgressLine = "@progress ";

    /// <summary>실행한다. 취소되면 <see cref="ServerRun.Grace"/> 만큼 기다린 뒤 종료시킨다.</summary>
    public static async Task<ServerResult> RunAsync(ServerRun run, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(run);

        var start = new ProcessStartInfo
        {
            FileName = run.Server.IsAssembly ? "dotnet" : run.Server.Path,
            WorkingDirectory = run.WorkingDirectory ?? Environment.CurrentDirectory,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
            RedirectStandardInput = true,
            Environment = { ["NPCSERVER_SUPERVISED"] = "1" },
        };

        if (run.Server.IsAssembly)
        {
            start.ArgumentList.Add(run.Server.Path);
        }

        foreach (string argument in run.Arguments)
        {
            start.ArgumentList.Add(argument);
        }

        if (run.IsolateEnvironment)
        {
            foreach (string name in start.Environment.Keys.Where(k => k.StartsWith("NPC_", StringComparison.OrdinalIgnoreCase)).ToArray())
            {
                start.Environment.Remove(name);
            }
        }

        if (run.LogPath is { } logPath && Path.GetDirectoryName(Path.GetFullPath(logPath)) is { } logFolder)
        {
            Directory.CreateDirectory(logFolder);
        }

        using StreamWriter? log = run.LogPath is null
            ? null
            : new StreamWriter(run.LogPath, append: false, new UTF8Encoding(false)) { NewLine = "\n" };

        long ticks = -1;
        var gate = new object();
        var tail = new Queue<string>(TailLines);

        void Take(string? line)
        {
            if (line is null)
            {
                return;
            }

            if (line.StartsWith(ProgressLine, StringComparison.Ordinal)
                && long.TryParse(line.AsSpan(ProgressLine.Length), NumberStyles.None, CultureInfo.InvariantCulture, out long reported))
            {
                Volatile.Write(ref ticks, reported);
                return;
            }

            lock (gate)
            {
                log?.WriteLine(line);

                if (tail.Count == TailLines)
                {
                    tail.Dequeue();
                }

                tail.Enqueue(line);
                run.OnLine?.Invoke(line);
            }
        }

        using var process = new Process { StartInfo = start };
        process.OutputDataReceived += (_, e) => Take(e.Data);
        process.ErrorDataReceived += (_, e) => Take(e.Data);

        process.Start();
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();

        bool cancelled = false, stalled = false;
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        Task watch = run.StallAfter is { } limit
            ? CancelWhenStalledAsync(limit, () => Volatile.Read(ref ticks), stop) : Task.CompletedTask;

        try
        {
            await process.WaitForExitAsync(stop.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            cancelled = cancellationToken.IsCancellationRequested;
            stalled = !cancelled;
            await StopAsync(process, run.Grace).ConfigureAwait(false);
        }
        finally
        {
            await stop.CancelAsync().ConfigureAwait(false);
            await watch.ConfigureAwait(false);
        }

        lock (gate)
        {
            return new ServerResult(process.ExitCode, cancelled, [.. tail])
            {
                Stalled = stalled,
                Ticks = Volatile.Read(ref ticks) is >= 0 and var last ? last : null,
            };
        }
    }

    /// <summary>
    /// 틱 수가 <paramref name="limit"/> 동안 그대로면 멈추라고 한다. 한 번도 알리지 않는 서버(이 신호가 없던 판)는 보지 않는다.
    /// </summary>
    private static async Task CancelWhenStalledAsync(TimeSpan limit, Func<long> ticks, CancellationTokenSource stop)
    {
        // 시계를 견주지 않고 깨어난 횟수로 센다. 기계가 잠들었다 깨면 시계로는 그동안 내내 멎어 있던 것이 된다.
        TimeSpan step = TimeSpan.FromMilliseconds(Math.Min(1_000, limit.TotalMilliseconds / 4));
        TimeSpan idle = TimeSpan.Zero;
        long last = -1;

        while (idle < limit)
        {
            try
            {
                await Task.Delay(step, stop.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }

            long now = ticks();
            idle = now < 0 || now != last ? TimeSpan.Zero : idle + step;
            last = now;
        }

        await stop.CancelAsync().ConfigureAwait(false);
    }

    private static async Task StopAsync(Process process, TimeSpan grace)
    {
        using var deadline = new CancellationTokenSource(grace);

        try
        {
            // 서버는 표준입력이 닫히면 드레인하고 끝난다. 콘솔이 없는 곳에서는 Ctrl+C 가 자식에게 가지 않는다.
            process.StandardInput.Close();
            await process.WaitForExitAsync(deadline.Token).ConfigureAwait(false);
            return;
        }
        catch (OperationCanceledException)
        {
            // 스스로 끝나지 않았다. 아래에서 종료시킨다.
        }

        try
        {
            process.Kill(entireProcessTree: true);
        }
        catch (InvalidOperationException)
        {
            // 기다리는 사이에 끝났다.
        }

        await process.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);
    }
}
