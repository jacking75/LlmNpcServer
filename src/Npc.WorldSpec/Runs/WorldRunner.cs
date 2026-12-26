using System.Collections.Immutable;
using System.Globalization;
using System.Text;
using System.Text.Json;
using Npc.Contracts;
using Npc.MasterData;
using Npc.WorldSpec.Diagnostics;
using Npc.WorldSpec.Scenarios;

namespace Npc.WorldSpec.Runs;

/// <summary>격리 회차 하나의 조건.</summary>
public sealed record RunRequest
{
    /// <summary>무엇을 돌리는가.</summary>
    public required RunTarget Target { get; init; }

    /// <summary>회차 폴더. 없으면 만든다.</summary>
    public required string Output { get; init; }

    /// <summary>무엇으로 돌리는가.</summary>
    public required ServerLocation Server { get; init; }

    /// <summary>시나리오. 없으면 사건 없는 하루다.</summary>
    public ScenarioFile? Scenario { get; init; }

    /// <summary>난수 시드. 없으면 세계의 것, 그것도 없으면 42.</summary>
    public int? Seed { get; init; }

    /// <summary>NPC 수. 없으면 세계의 것, 그것도 없으면 100.</summary>
    public int? Npcs { get; init; }

    /// <summary>배속. 없으면 시나리오가 기준으로 삼은 것, 세계의 것, 600 순이다.</summary>
    public int? TimeScale { get; init; }

    /// <summary>게임 일수. 없으면 시나리오의 마지막 기대까지, 기대에 끝이 없으면 하루다.</summary>
    public int? Days { get; init; }

    /// <summary>서버 출력 한 줄마다 부른다.</summary>
    public Action<string>? OnLine { get; init; }

    /// <summary>서버가 이만큼 한 틱도 나아가지 않으면 멎은 것으로 보고 끝낸다.</summary>
    public TimeSpan StallAfter { get; init; } = WorldRunner.DefaultStallAfter;
}

/// <summary>
/// 세계를 <b>격리해서</b> 한 번 돌리고 회차 폴더를 남긴다.
///
/// <para>
/// 원본에는 읽기만 한다. 플랜 스토어는 사본을 주고, 상태 스냅샷·설정 파일·작업 폴더는 임시 폴더로
/// 돌리고, 기록과 요약은 회차 폴더에만 쓴다. 사용자의 환경변수(<c>NPC_*</c>)와 설정 파일도 듣지 않는다 — 들으면 같은 명령이
/// 기계마다 다른 결과를 낸다. <b>LLM 은 부르지 않는다</b> — 미리 보기의 비용은 0 이다.
/// </para>
/// </summary>
public static class WorldRunner
{
    /// <summary>시나리오도 세계도 배속을 정하지 않았을 때 쓰는 것.</summary>
    public const int DefaultTimeScale = 600;

    /// <summary>
    /// 멎었다고 보기까지의 시간. 틱은 가장 느릴 때도 1초에 열 번 돌고, 틱이 없는 기동과 마무리는 몇 초면 끝난다.
    /// </summary>
    public static readonly TimeSpan DefaultStallAfter = TimeSpan.FromMinutes(2);

    /// <summary>돌리고 회차 폴더를 읽어 돌려준다.</summary>
    /// <exception cref="WorldSpecException">회차가 끝까지 돌지 않았거나 회차 폴더에 쓸 수 없다.</exception>
    public static async Task<RunRecord> RunAsync(RunRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        string output = Path.GetFullPath(request.Output);
        PrepareOutput(output);

        string sandbox = Directory.CreateTempSubdirectory("npc-run-").FullName;

        try
        {
            string? scenario = null;

            if (request.Scenario is { } file)
            {
                scenario = Path.Combine(output, RunFiles.Scenario);
                await File.WriteAllTextAsync(scenario, file.Text, new UTF8Encoding(false), cancellationToken)
                    .ConfigureAwait(false);
            }

            // 도는 동안 세계를 고쳐도 이 회차가 쓴 것과 남는 사본이 같도록 처음부터 사본으로 돌린다.
            string definitions = Path.Combine(sandbox, RunFiles.Definitions);
            CopyFolder(request.Target.Masterdata, definitions);

            int timeScale = request.TimeScale ?? request.Scenario?.Script.TimeScale ?? request.Target.TimeScale ?? DefaultTimeScale;
            string log = Path.Combine(output, RunFiles.Log);
            int days = request.Days ?? DaysFor(request.Scenario, timeScale);

            ServerResult result = await ServerProcess.RunAsync(
                new ServerRun
                {
                    Server = request.Server,
                    Arguments = ArgumentsFor(request, output, sandbox, definitions, scenario, timeScale, days),
                    WorkingDirectory = sandbox,
                    LogPath = log,
                    IsolateEnvironment = true,
                    StallAfter = request.StallAfter,
                    OnLine = request.OnLine,
                },
                cancellationToken).ConfigureAwait(false);

            string summary = Path.Combine(output, RunFiles.Summary);
            RefuseStalled(result, request.StallAfter, $"출력: {log}");

            // 취소된 서버도 드레인하고 0 으로 끝난다. 돌다 만 하루를 온전한 회차로 남기지 않는다.
            if (result.Cancelled || result.ExitCode != 0 || !File.Exists(summary))
            {
                throw Fail(
                    "W650",
                    $"서버가 종료 코드 {result.ExitCode} 로 끝났다{(result.Cancelled ? " (취소)" : string.Empty)}. "
                    + $"출력: {log}\n{string.Join('\n', result.Tail)}");
            }

            CopyFolder(definitions, Path.Combine(output, RunFiles.Definitions));
            ManifestOf(request.Target, output, request.Scenario, result.ExitCode)
                .Write(Path.Combine(output, RunFiles.Manifest));

            return RunRecord.Open(output);
        }
        finally
        {
            Directory.Delete(sandbox, recursive: true);
        }
    }

    /// <summary>
    /// 따로 돌린 서버의 기록을 회차로 들인다. 게임서버에 붙여 돌린 것도 격리 회차와 똑같이 견주고 설명하게 된다.
    /// 기록은 그대로 두고 <c>run.json</c> 과 세계 정의의 사본만 더한다.
    /// </summary>
    /// <param name="folder"><c>link.jsonl</c> · <c>decisions.jsonl</c> · <c>summary.json</c> 이 있는 폴더.</param>
    /// <param name="target">그 서버가 읽은 세계.</param>
    /// <exception cref="WorldSpecException">기록이 모자라거나 다른 세계의 것이다.</exception>
    public static RunRecord Adopt(string folder, RunTarget target)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(folder);
        ArgumentNullException.ThrowIfNull(target);

        string output = Path.GetFullPath(folder);
        string[] missing = [.. new[] { RunFiles.Link, RunFiles.Decisions, RunFiles.Summary }
            .Where(name => !File.Exists(Path.Combine(output, name)))];

        if (missing.Length > 0)
        {
            throw Fail(
                "W651",
                $"{output} 에 {string.Join(" · ", missing)} 이 없다. 서버를 `--link record --trace <폴더>/{RunFiles.Link} "
                + $"--decisions <폴더>/{RunFiles.Decisions} --report <폴더>/{RunFiles.Summary}` 로 돌린다.");
        }

        string path = Path.Combine(output, RunFiles.Manifest);

        if (!File.Exists(path))
        {
            // 시나리오는 대역만 겪는다. 게임서버의 기록에는 없다.
            RunManifest manifest = ManifestOf(target, output, scenario: null, exitCode: 0);

            if (manifest.ContentHash != MasterDataLoader.Load(target.Masterdata).ContentHash)
            {
                throw Fail(
                    "W651",
                    $"이 기록은 다른 콘텐츠({manifest.ContentHash[..8]})로 돌린 것이다. 돌릴 때의 세계를 준다: {target.Folder}");
            }

            // 먼저 남아 있는 사본은 이 기록의 것이라는 보장이 없다.
            RefuseStrayDefinitions(output);
            CopyFolder(target.Masterdata, Path.Combine(output, RunFiles.Definitions));
            manifest.Write(path);
        }

        return RunRecord.Open(output);
    }

    /// <summary>기록을 다시 흘려 같은 명령이 나오는지 본다. 회차 폴더는 고치지 않는다.</summary>
    /// <returns>서버가 쓴 요약의 <c>replay</c> 절.</returns>
    public static async Task<ReplayResult> ReplayAsync(
        RunRecord run, ServerLocation server, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(run);

        string sandbox = Directory.CreateTempSubdirectory("npc-replay-").FullName;

        try
        {
            RunManifest manifest = run.Manifest;
            string scenario = Path.Combine(run.Folder, RunFiles.Scenario);
            string summary = Path.Combine(sandbox, RunFiles.Summary);

            var arguments = ImmutableArray.CreateBuilder<string>();
            arguments.AddRange("--link", "replay", "--trace", Path.Combine(run.Folder, RunFiles.Link));
            AddCommon(
                arguments, sandbox, summary,
                Path.GetFullPath(Path.Combine(run.Folder, manifest.Masterdata)),
                manifest.Planstore is null ? null : Path.GetFullPath(Path.Combine(run.Folder, manifest.Planstore)),
                manifest.Seed, manifest.Npcs, manifest.TimeScale, manifest.StartHour, manifest.Days);

            if (File.Exists(scenario))
            {
                arguments.AddRange("--scenario", scenario);
            }

            ServerResult result = await ServerProcess.RunAsync(
                new ServerRun
                {
                    Server = server,
                    Arguments = arguments.ToImmutable(),
                    WorkingDirectory = sandbox,
                    IsolateEnvironment = true,
                    StallAfter = DefaultStallAfter,
                },
                cancellationToken).ConfigureAwait(false);

            RefuseStalled(result, DefaultStallAfter, "재생하던 중이다.");

            if (result.ExitCode != 0 || !File.Exists(summary))
            {
                throw Fail(
                    "W650",
                    $"재생이 종료 코드 {result.ExitCode} 로 끝났다.\n{string.Join('\n', result.Tail)}");
            }

            using JsonDocument document = JsonDocument.Parse(
                await File.ReadAllBytesAsync(summary, cancellationToken).ConfigureAwait(false));

            return ReplayResult.From(document.RootElement.GetProperty("replay"));
        }
        finally
        {
            Directory.Delete(sandbox, recursive: true);
        }
    }

    /// <summary>멎어서 끝낸 회차다. 종료 코드가 0 이어도 하루를 다 돈 것이 아니다.</summary>
    private static void RefuseStalled(ServerResult result, TimeSpan waited, string where)
    {
        if (result.Stalled)
        {
            throw Fail(
                "W659",
                $"서버가 {waited.TotalSeconds:0}초 동안 한 틱도 나아가지 않아 끝냈다 (처리한 틱 {result.Ticks}). {where}\n"
                + string.Join('\n', result.Tail));
        }
    }

    /// <summary>기대를 전부 판정할 수 있는 날수. 모자라면 뒤쪽 기대가 판정되지 못해 이유 없이 실패한다.</summary>
    /// <param name="scenario">시나리오. 없으면 하루다.</param>
    /// <param name="timeScale">배속.</param>
    public static int DaysFor(ScenarioFile? scenario, int timeScale)
    {
        long last = scenario?.Script.Expectations.Select(e => e.ToTick ?? e.FromTick).DefaultIfEmpty().Max() ?? 0;
        long ticksPerDay = 24L * 3600 * Tick.PerSecond / timeScale;

        return (int)Math.Max(1, (last + ticksPerDay - 1) / Math.Max(1, ticksPerDay));
    }

    private static ImmutableArray<string> ArgumentsFor(
        RunRequest request, string output, string sandbox, string definitions, string? scenario, int timeScale, int days)
    {
        RunTarget target = request.Target;
        var arguments = ImmutableArray.CreateBuilder<string>();

        arguments.AddRange(
            "--link", "record", "--trace", Path.Combine(output, RunFiles.Link),
            "--decisions", Path.Combine(output, RunFiles.Decisions));

        AddCommon(
            arguments, sandbox, Path.Combine(output, RunFiles.Summary), definitions, target.Planstore,
            request.Seed ?? target.Seed ?? 42, request.Npcs ?? target.Npcs ?? 100, timeScale,
            target.StartHour ?? RunTarget.DefaultStartHour, days);

        if (scenario is not null)
        {
            arguments.AddRange("--scenario", scenario);
        }

        // 재생에는 주지 않는다. 세계가 낸 결과는 이미 기록의 이벤트로 들어 있다.
        if (target.Simulation is { } simulation)
        {
            arguments.AddRange("--world", simulation, "--world-report", Path.Combine(output, RunFiles.Simulation));
        }

        return arguments.ToImmutable();
    }

    private static void AddCommon(
        ImmutableArray<string>.Builder arguments, string sandbox, string summary, string masterdata, string? planstore,
        int seed, int npcs, int timeScale, int startHour, int days)
    {
        // 설정 파일을 명시하지 않으면 실행 파일 옆의 것을 읽는다. 빈 설정을 준다.
        string config = Path.Combine(sandbox, "settings.json");
        File.WriteAllText(config, "{}");

        // 서버는 기동할 때 프리픽스 전문을 플랜 스토어에 남긴다. 원본 대신 사본을 준다.
        // 스토어가 없다고 옵션을 빼면 작업 폴더 위로 올라가며 남의 스토어를 찾으므로 빈 것이라도 준다.
        string plans = Path.Combine(sandbox, "planstore");
        Directory.CreateDirectory(Path.Combine(plans, "plans"));

        if (planstore is not null)
        {
            CopyFolder(planstore, plans);
        }

        arguments.AddRange(
            "--config", config,
            "--report", summary,
            "--masterdata", masterdata,
            "--planstore", plans,
            "--snapshot-dir", Path.Combine(sandbox, "state"),
            "--snapshot-interval-s", "0",
            "--restore", "none",
            "--no-dashboard",
            "--max-speed",
            "--tier", "none",
            "--seed", Number(seed),
            "--npcs", Number(npcs),
            "--time-scale", Number(timeScale),
            "--start-hour", Number(startHour),
            "--days", Number(days));
    }

    private static void CopyFolder(string from, string to)
    {
        foreach (string file in Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories))
        {
            string target = Path.Combine(to, Path.GetRelativePath(from, file));

            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target);
        }
    }

    private static RunManifest ManifestOf(RunTarget target, string output, ScenarioFile? scenario, int exitCode)
    {
        using JsonDocument summary = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(output, RunFiles.Summary)));
        JsonElement conditions = summary.RootElement.GetProperty("conditions");
        JsonElement counts = summary.RootElement.GetProperty("counts");
        string contentHash = conditions.GetProperty("contentHash").GetString()!;

        return new RunManifest
        {
            World = target.Name,
            WorldHash = target.SourceSha256 ?? contentHash,
            ContentHash = contentHash,
            StructuralHash = conditions.GetProperty("structuralHash").GetString()!,
            PrefixSha256 = conditions.GetProperty("prefixSha256").GetString()!,
            RosterHash = conditions.GetProperty("rosterHash").GetString()!,
            Masterdata = RunFiles.Definitions,
            Planstore = target.Planstore is { } planstore ? Relative(output, planstore) : null,
            Plans = conditions.TryGetProperty("plans", out JsonElement plans)
                ? plans.Deserialize<RunPlans>(WorldEnvelope.Json)
                : null,
            SimulationSha256 = target.Simulation is { } simulation ? RunRecord.HashOf(simulation) : null,
            ServerVersion = summary.RootElement.GetProperty("version").GetString()!,
            Seed = conditions.GetProperty("seed").GetInt32(),
            Npcs = conditions.GetProperty("npcs").GetInt32(),
            TimeScale = conditions.GetProperty("timeScale").GetInt32(),
            StartHour = conditions.GetProperty("startHour").GetInt32(),
            StartTick = conditions.TryGetProperty("startTick", out JsonElement from) ? from.GetInt64() : 0,
            Days = conditions.GetProperty("days").GetInt32(),
            Ticks = counts.GetProperty("ticks").GetInt64(),
            Tier = conditions.GetProperty("tier").GetString()!,
            LlmCalls = counts.GetProperty("llmCalls").GetInt64(),
            Scenario = scenario is null ? null : new RunScenario(scenario.Id, scenario.Sha256),
            GameServer = conditions.TryGetProperty("gameServer", out JsonElement game) && game.GetBoolean(),
            ExitCode = exitCode,
            ResultHash = RunRecord.HashOf(Path.Combine(output, RunFiles.Link)),
        };
    }

    internal static void PrepareOutput(string output)
    {
        if (Directory.Exists(output)
            && Directory.EnumerateFileSystemEntries(output)
                .FirstOrDefault(e => Path.GetFileName(e) != RunFiles.Definitions
                    && !RunFiles.All.Contains(Path.GetFileName(e), StringComparer.Ordinal)) is { } other)
        {
            throw Fail("W653", $"회차 폴더가 아닌 곳에 쓰지 않는다: {output} 에 {Path.GetFileName(other)} 이 있다.");
        }

        string definitions = Path.Combine(output, RunFiles.Definitions);

        if (File.Exists(Path.Combine(output, RunFiles.Manifest)))
        {
            if (Directory.Exists(definitions))
            {
                Directory.Delete(definitions, recursive: true);
            }
        }
        else
        {
            RefuseStrayDefinitions(output);
        }

        Directory.CreateDirectory(output);

        // 지난 회차의 파일이 남아 있으면 이번에 못 쓴 것을 쓴 것으로 읽는다.
        foreach (string name in RunFiles.All)
        {
            File.Delete(Path.Combine(output, name));
        }
    }

    /// <summary>회차가 남긴 것인지 알 수 없는 폴더는 지우지도 덮지도 않는다. 회차는 사본 다음에 <c>run.json</c> 을 쓴다.</summary>
    private static void RefuseStrayDefinitions(string output)
    {
        if (Directory.Exists(Path.Combine(output, RunFiles.Definitions)))
        {
            throw Fail(
                "W653",
                $"{output} 에 {RunFiles.Manifest} 없이 {RunFiles.Definitions} 폴더만 있다. 쓰다 만 회차면 그 폴더를 지우고 다시 돌린다.");
        }
    }

    private static string Relative(string from, string to) => Path.GetRelativePath(from, to).Replace('\\', '/');

    private static string Number(int value) => value.ToString(CultureInfo.InvariantCulture);

    private static WorldSpecException Fail(string code, string message)
    {
        var bag = new DiagnosticBag();
        bag.Error(code, string.Empty, message);

        return new WorldSpecException(bag.Items);
    }
}
