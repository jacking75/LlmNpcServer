using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Npc.MasterData;
using Npc.WorldSpec;
using Npc.WorldSpec.Runs;
using Npc.WorldSpec.Scenarios;

namespace Npc.Cli.World;

/// <summary><c>test</c> 와 <c>preview</c> 가 같이 받는 옵션. 회차 하나를 돌리는 길이 하나다.</summary>
internal sealed record RunOptions(
    RunTarget Target, ServerLocation Server, int? Seed, int? Npcs, int? TimeScale, int Days, string Reports)
{
    /// <summary>값을 받는 옵션.</summary>
    public static readonly string[] Options =
        ["--scenario", "--seed", "--npcs", "--time-scale", "--days", "--out", "--server"];

    /// <summary>읽는다. 인자가 틀렸으면 null 이고 이유를 표준오류에 적는다.</summary>
    public static RunOptions? Read(WorldContext context)
    {
        int? days = null;
        int? seed = null;
        int? npcs = null;
        int? timeScale = null;

        if (!TryNumber(context, "--seed", 0, ref seed)
            || !TryNumber(context, "--npcs", 1, ref npcs)
            || !TryNumber(context, "--time-scale", 1, ref timeScale)
            || !TryNumber(context, "--days", 1, ref days))
        {
            return null;
        }

        RunTarget target = RunTarget.Open(context.Positional[0]);

        // v1 마스터데이터 폴더 안에 회차를 쌓지 않는다. 그 폴더는 통째로 원천이다.
        string home = target.SourceSha256 is null ? Environment.CurrentDirectory : target.Folder;

        return new RunOptions(
            target,
            ServerLocator.Find(context.Option("--server")),
            seed, npcs, timeScale, days ?? 1,
            Path.Combine(home, WorldFolder.Reports));
    }

    /// <summary>시나리오를 읽는다.</summary>
    public ScenarioFile Load(string idOrPath) =>
        ScenarioFile.Load(idOrPath, Target.Folder, MasterDataLoader.Load(Target.Masterdata));

    /// <summary>돌린다. Ctrl+C 는 서버까지 멈춘다.</summary>
    public RunRecord Run(ScenarioFile? scenario, string output)
    {
        using var stop = new CancellationTokenSource();

        void OnCancel(object? sender, ConsoleCancelEventArgs e)
        {
            e.Cancel = true;
            stop.Cancel();
        }

        Console.CancelKeyPress += OnCancel;

        try
        {
            return WorldRunner.RunAsync(
                new RunRequest
                {
                    Target = Target,
                    Output = output,
                    Server = Server,
                    Scenario = scenario,
                    Seed = Seed,
                    Npcs = Npcs,
                    TimeScale = TimeScale,
                    Days = Days,
                },
                stop.Token).GetAwaiter().GetResult();
        }
        finally
        {
            Console.CancelKeyPress -= OnCancel;
        }
    }

    /// <summary>봉투에 싣는 회차 조건. 같은 회차를 다시 만들 수 있는 것만 적는다.</summary>
    public static JsonObject Describe(RunRecord run)
    {
        RunManifest manifest = run.Manifest;

        return new JsonObject
        {
            ["folder"] = run.Folder,
            ["world"] = manifest.World,
            ["worldHash"] = manifest.WorldHash,
            ["contentHash"] = manifest.ContentHash,
            ["scenario"] = manifest.Scenario?.Id,
            ["scenarioSha256"] = manifest.Scenario?.Sha256,
            ["seed"] = manifest.Seed,
            ["npcs"] = manifest.Npcs,
            ["timeScale"] = manifest.TimeScale,
            ["ticks"] = manifest.Ticks,
            ["llmCalls"] = manifest.LlmCalls,
            ["resultHash"] = manifest.ResultHash,
            ["resultCertainty"] = JsonSerializer.SerializeToNode(manifest.ResultCertainty),
        };
    }

    private static bool TryNumber(WorldContext context, string name, int minimum, ref int? value)
    {
        if (context.Option(name) is not { } text)
        {
            return true;
        }

        if (int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out int number) && number >= minimum)
        {
            value = number;
            return true;
        }

        context.Error.WriteLine($"{name} 값이 잘못됐다: {text} ({minimum} 이상의 정수)");
        return false;
    }
}
