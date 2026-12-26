using System.Collections.Immutable;
using Npc.WorldSpec;
using Npc.WorldSpec.Compile;
using Npc.WorldSpec.Diagnostics;
using Npc.WorldSpec.Runs;
using Npc.WorldSpec.Scenarios;

namespace Npc.Studio.Services;

/// <summary>서버를 띄우는 조건. 비운 값은 세계가 정한 대로다.</summary>
public sealed record StudioPlayOptions
{
    /// <summary>게임 일수. 0 은 멈출 때까지다.</summary>
    public int Days { get; set; }

    /// <summary>배속.</summary>
    public int? TimeScale { get; set; }

    /// <summary>난수 시드.</summary>
    public int? Seed { get; set; }

    /// <summary>LLM 티어. <b>고르지 않으면 부르지 않는다.</b></summary>
    public string Tier { get; set; } = "none";

    /// <summary>겪게 할 시나리오. 비면 사건이 없다.</summary>
    public string Scenario { get; set; } = string.Empty;
}

/// <summary>서버 실행의 형편.</summary>
public enum PlayPhase
{
    /// <summary>띄운 적이 없거나 끝났다.</summary>
    Stopped,

    /// <summary>띄우는 중이다.</summary>
    Starting,

    /// <summary>돌고 있다.</summary>
    Running,

    /// <summary>멈추는 중이다.</summary>
    Stopping,
}

/// <summary>
/// Studio 가 띄운 <c>npc-server</c> 하나. <c>npc world run</c> 과 같은 <see cref="LiveRun"/> 을 부르고,
/// Studio 가 끝나면 같이 끝난다. <b>남이 띄운 서버는 멈추지 않는다.</b>
/// </summary>
public sealed class StudioServer(StudioWorld world, StudioRuns runs) : IAsyncDisposable
{
    private const int TailLines = 200;

    private readonly object _gate = new();
    private readonly Queue<string> _output = new();
    private CancellationTokenSource? _stop;
    private Task _run = Task.CompletedTask;

    /// <summary>형편이 바뀌면 부른다.</summary>
    public event Action? Changed;

    /// <summary>형편.</summary>
    public PlayPhase Phase { get; private set; }

    /// <summary>주소. 웹이 열리기 전에는 null.</summary>
    public string? Url { get; private set; }

    /// <summary>끝난 까닭. 스스로 끝났거나 멈췄으면 빈 문자열.</summary>
    public string Failure { get; private set; } = string.Empty;

    /// <summary>서버 출력의 마지막 줄들.</summary>
    public ImmutableArray<string> Output
    {
        get { lock (_gate) { return [.. _output]; } }
    }

    /// <summary>띄운다. 선언이 바뀌었으면 먼저 만든다.</summary>
    /// <param name="play">조건.</param>
    /// <returns>띄우지 못한 까닭. 띄웠으면 비어 있다.</returns>
    public ImmutableArray<WorldDiagnostic> Start(StudioPlayOptions play)
    {
        ArgumentNullException.ThrowIfNull(play);

        if (LiveServer.Read(world.Folder) is { } other && Phase == PlayPhase.Stopped && other.Status() is not null)
        {
            throw new InvalidOperationException($"이 세계를 돌리는 서버가 이미 있다: {other.Url} — 띄운 곳에서 멈춘다.");
        }

        if (world.State().Phase == WorldPhase.Stale)
        {
            world.Build();
        }

        if (world.State() is not { Manifest: { } manifest })
        {
            return world.State().Diagnostics;
        }

        ServerLocation server = ServerLocator.Find(null);
        ScenarioFile? scenario = runs.Load(play.Scenario);

        lock (_gate)
        {
            // 탭 둘이 같이 눌러도 하나만 띄운다.
            if (Phase != PlayPhase.Stopped)
            {
                return [];
            }

            Phase = PlayPhase.Starting;
            _output.Clear();
            _stop = new CancellationTokenSource();
        }

        Url = null;
        Failure = string.Empty;
        Changed?.Invoke();

        _run = RunAsync(
            new LiveRunRequest
            {
                Directory = world.Folder,
                Manifest = manifest,
                Server = server,
                Port = LiveRun.FreePort(out _),
                Days = Number(play.Days),

                // 시나리오의 틱은 그 배속으로 센 것이다. 다르면 엉뚱한 시각에 일어난다.
                TimeScale = Number(scenario?.Script.TimeScale ?? play.TimeScale),
                Seed = Number(play.Seed),
                Tier = play.Tier,
                PassThrough = [.. ScenarioArguments(scenario), "--dev-control"],
                OnLine = Take,
                OnUrl = url =>
                {
                    Url = url;
                    Move(PlayPhase.Running);
                },
            },
            _stop.Token);

        return [];
    }

    /// <summary>멈춘다. 서버가 하던 일을 마치고 끝날 때까지 기다린다.</summary>
    public async Task StopAsync()
    {
        if (Phase is PlayPhase.Starting or PlayPhase.Running)
        {
            Move(PlayPhase.Stopping);
            await _stop!.CancelAsync().ConfigureAwait(false);
        }

        await _run.ConfigureAwait(false);
    }

    /// <summary>같이 끝낸다.</summary>
    public async ValueTask DisposeAsync()
    {
        await StopAsync().ConfigureAwait(false);
        _stop?.Dispose();
    }

    private async Task RunAsync(LiveRunRequest request, CancellationToken cancellationToken)
    {
        // 프로세스를 띄우는 동안 화면을 붙잡지 않는다.
        await Task.Yield();

        try
        {
            ServerResult result = await LiveRun.RunAsync(request, cancellationToken).ConfigureAwait(false);

            if (result.ExitCode != 0 && !result.Cancelled)
            {
                Failure = $"서버가 종료 코드 {result.ExitCode} 로 끝났다. 아래 출력을 본다.";
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // 아무도 기다리지 않는 작업이다. 여기서 놓치면 화면은 "띄우는 중" 에 머문다.
            Failure = StudioErrors.Humanize(ex, "실행");
        }

        Url = null;
        Move(PlayPhase.Stopped);
    }

    /// <summary>시나리오를 적어 두고 넘긴다. 내장 시나리오는 파일이 아니라서 서버가 읽을 자리가 있어야 한다.</summary>
    private string[] ScenarioArguments(ScenarioFile? scenario)
    {
        if (scenario is null)
        {
            return [];
        }

        string path = Path.Combine(world.Folder, WorldFolder.State, "scenario.jsonl");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, scenario.Text);

        return ["--scenario", path];
    }

    private void Take(string line)
    {
        lock (_gate)
        {
            if (_output.Count == TailLines)
            {
                _output.Dequeue();
            }

            _output.Enqueue(line);
        }
    }

    private void Move(PlayPhase phase)
    {
        Phase = phase;
        Changed?.Invoke();
    }

    private static string? Number(int? value) => value?.ToString(System.Globalization.CultureInfo.InvariantCulture);
}
