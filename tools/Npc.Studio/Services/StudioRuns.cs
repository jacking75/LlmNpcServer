using System.Collections.Immutable;
using System.Globalization;
using Npc.MasterData;
using Npc.WorldSpec;
using Npc.WorldSpec.Diagnostics;
using Npc.WorldSpec.Runs;
using Npc.WorldSpec.Scenarios;

namespace Npc.Studio.Services;

/// <summary>목록의 회차 하나.</summary>
/// <param name="Name"><c>reports/</c> 아래의 이름.</param>
/// <param name="Manifest">조건.</param>
/// <param name="Written">쓴 때.</param>
public sealed record StudioRun(string Name, RunManifest Manifest, DateTime Written);

/// <summary>
/// 회차 기록을 읽고, 격리 회차를 돌린다. <b>계산은 <c>npc world preview · compare · explain</c> 과 같은
/// <c>Npc.WorldSpec.Runs</c> 가 한다</b> — 여기는 폴더를 찾고 읽은 것을 잠깐 들고 있을 뿐이다.
/// </summary>
public sealed class StudioRuns(StudioOptions options, StudioWorkspace workspace)
{
    /// <summary>들고 있는 회차의 수. 견줄 둘과 방금 본 하나다. 기록은 NPC 100명의 하루가 10 MB 안팎이라 다 들고 있지 않는다.</summary>
    private const int Kept = 3;

    private readonly object _gate = new();
    private readonly List<(string Folder, DateTime Written, RunRecord Run)> _opened = [];

    /// <summary>회차가 쌓이는 곳. CLI 와 같은 자리다.</summary>
    public string Home => Path.Combine(
        options.World.Length > 0 ? options.World : Environment.CurrentDirectory, WorldFolder.Reports);

    private string Target => options.World.Length > 0 ? options.World : workspace.Source.MasterData;

    /// <summary>기록된 회차. 최근 것이 앞이다. 읽지 못하는 것은 뺀다.</summary>
    public ImmutableArray<StudioRun> List()
    {
        if (!Directory.Exists(Home))
        {
            return [];
        }

        var runs = ImmutableArray.CreateBuilder<StudioRun>();

        foreach (string folder in Directory.EnumerateDirectories(Home).Where(RunRecord.IsRunFolder))
        {
            string path = Path.Combine(folder, RunFiles.Manifest);

            try
            {
                runs.Add(new StudioRun(Path.GetFileName(folder), RunManifest.Read(path), File.GetLastWriteTime(path)));
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or System.Text.Json.JsonException)
            {
                // 쓰는 중이거나 깨진 회차다. 열 때 이유를 말한다.
            }
        }

        return [.. runs.OrderByDescending(r => r.Written).ThenBy(r => r.Name, StringComparer.Ordinal)];
    }

    /// <summary>쓸 수 있는 시나리오. 세계의 것이 앞이고 내장이 뒤다.</summary>
    public ImmutableArray<string> Scenarios()
    {
        string folder = Path.Combine(Target, WorldFolder.Scenarios);

        IEnumerable<string> own = Directory.Exists(folder)
            ? Directory.EnumerateFiles(folder, "*.jsonl").Select(f => Path.GetFileNameWithoutExtension(f)!)
            : [];

        return [.. own.Order(StringComparer.Ordinal).Union(ScenarioFile.Presets, StringComparer.Ordinal)];
    }

    /// <summary>회차를 연다.</summary>
    /// <param name="name"><c>reports/</c> 아래의 이름이나 회차 폴더의 전체 경로.</param>
    public RunRecord Open(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);

        string folder = Path.GetFullPath(Path.IsPathRooted(name) ? name : Path.Combine(Home, name));
        string manifest = Path.Combine(folder, RunFiles.Manifest);
        DateTime written = File.GetLastWriteTimeUtc(manifest);

        lock (_gate)
        {
            int index = _opened.FindIndex(o => string.Equals(o.Folder, folder, StringComparison.OrdinalIgnoreCase));

            if (index >= 0 && _opened[index].Written == written)
            {
                RunRecord hit = _opened[index].Run;
                _opened.Add(_opened[index]);
                _opened.RemoveAt(index);

                return hit;
            }

            if (index >= 0)
            {
                _opened.RemoveAt(index);
            }

            RunRecord run = RunRecord.Open(folder);
            _opened.Add((folder, written, run));

            if (_opened.Count > Kept)
            {
                _opened.RemoveAt(0);
            }

            return run;
        }
    }

    /// <summary>격리 회차 하나를 돌린다. 원본 세계는 읽기만 하고 LLM 을 부르지 않는다.</summary>
    /// <param name="scenario">시나리오. 비면 사건 없는 하루다.</param>
    /// <param name="seed">시드. 없으면 세계의 것이다.</param>
    /// <param name="timeScale">시나리오가 배속을 적지 않았을 때 쓸 배속. 없으면 세계의 것이다.</param>
    /// <param name="onLine">서버 출력 한 줄마다 부른다.</param>
    /// <param name="cancellationToken">그만두기.</param>
    /// <returns>회차의 이름.</returns>
    public async Task<string> RunAsync(
        string? scenario, int? seed, int? timeScale, Action<string>? onLine, CancellationToken cancellationToken)
    {
        RunTarget target = RunTarget.Open(Target);
        ScenarioFile? file = Load(target, scenario);

        // 시드를 준 회차는 이름을 가른다. 같은 이름이면 앞 회차를 덮어 견줄 것이 없어진다.
        string name = (file?.Id ?? "preview")
            + (seed is { } value ? string.Create(CultureInfo.InvariantCulture, $"-seed{value}") : string.Empty);

        await WorldRunner.RunAsync(
            new RunRequest
            {
                Target = target,
                Output = Path.Combine(Home, name),
                Server = ServerLocator.Find(null),
                Scenario = file,
                Seed = seed,
                TimeScale = file?.Script.TimeScale ?? timeScale,
                OnLine = onLine,
            },
            cancellationToken).ConfigureAwait(false);

        return name;
    }

    /// <summary>
    /// 견줄 회차들이 같이 쓸 배속. 내장 시나리오는 자기 배속을 적어 두므로, 배속을 안 적은 쪽을 거기에 맞춰야
    /// <b>시나리오 하나만 다른</b> 두 회차가 된다.
    /// </summary>
    /// <param name="scenarios">돌릴 시나리오들.</param>
    /// <returns>적은 것이 없으면 null.</returns>
    public int? TimeScaleOf(IEnumerable<string> scenarios)
    {
        RunTarget target = RunTarget.Open(Target);

        return scenarios.Select(s => Load(target, s)?.Script.TimeScale).FirstOrDefault(scale => scale is not null);
    }

    /// <summary>지금 세계로 돌린 회차 중 가장 최근 것의 이름. 세계를 고친 뒤의 옛 회차는 열리지 않으므로 세지 않는다.</summary>
    public string? Latest()
    {
        try
        {
            string? world = RunTarget.Open(Target).SourceSha256;

            return List().FirstOrDefault(run => world is null || run.Manifest.WorldHash == world)?.Name;
        }
        catch (WorldSpecException)
        {
            // 아직 만들지 않았거나 낡았다.
            return null;
        }
    }

    private static ScenarioFile? Load(RunTarget target, string? scenario) => string.IsNullOrEmpty(scenario)
        ? null
        : ScenarioFile.Load(scenario, target.Folder, MasterDataLoader.Load(target.Masterdata));

    /// <summary>게임서버에 붙여 돌린 기록을 회차로 들인다. <c>npc world import-run</c> 과 같다.</summary>
    /// <param name="folder">기록 폴더.</param>
    public RunRecord Import(string folder)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(folder);

        return WorldRunner.Adopt(folder.Trim().Trim('"'), RunTarget.Open(Target));
    }
}
