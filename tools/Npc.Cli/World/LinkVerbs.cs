using System.Collections.Immutable;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Npc.MasterData;
using Npc.WorldSpec;
using Npc.WorldSpec.Compile;
using Npc.WorldSpec.Diagnostics;
using Npc.WorldSpec.Runs;

namespace Npc.Cli.World;

/// <summary>
/// <c>npc world export-link</c> · <c>npc world conformance</c> — 따로 있는 게임서버를 붙이는 두 걸음.
///
/// 번들은 <c>npc export link-bundle</c> 과 같은 함수가 만들고, 판정은 <c>Npc.Conformance</c> 가 한다.
/// </summary>
internal static class LinkVerbs
{
    private const string BundleFile = "bundle.json";

    /// <summary>NPC 서버가 읽는 설정 파일의 기본 이름이다. 이 폴더에서 띄우면 <c>--config</c> 없이도 읽는다.</summary>
    private const string SettingsFile = "npc.settings.json";

    private const int DefaultPort = 7010;

    /// <summary>세계가 정하지 않았을 때(v1 폴더). 서버의 기본값과 같다.</summary>
    private const int DefaultNpcs = 500;

    private const int DefaultTimeScale = 60;

    public static ImmutableArray<string> ExportOptions { get; } =
        ["--host", "--port", "--npcs", "--time-scale", "--zone", "--shard", "--out"];

    public static ImmutableArray<string> ConformanceOptions { get; } =
        ["--config", "--host", "--port", "--npcs", "--time-scale", "--zone", "--shard", "--seconds", "--out",
         "--link-tls", "--link-tls-host", "--link-cert"];

    /// <summary>
    /// 게임서버가 읽을 <c>bundle.json</c> 과 NPC 서버가 읽을 <c>npc.settings.json</c> 을 만든다.
    /// 둘을 한 번에 내는 이유는 NPC 수·배속·존이 어긋나면 붙지 못하기 때문이다.
    /// </summary>
    public static int Export(WorldContext context)
    {
        if (context.Option("--zone") is not null && context.Option("--shard") is not null)
        {
            return context.BadUsage("--zone 과 --shard 는 하나만 준다. 샤드가 이미 존을 정한다.");
        }

        if (Numbers(context, "--port", "--npcs", "--time-scale") is { } problem)
        {
            return context.BadUsage(problem);
        }

        // 낡은 번들은 붙고 나서야 거절된다. 뽑기 전에 만든다.
        if (IsDeclared(context.Positional[0]) && WorldBuilder.Build(Path.GetFullPath(context.Positional[0]), context.Diagnostics) is null)
        {
            return context.Complete(ok: false);
        }

        RunTarget world = RunTarget.Open(context.Positional[0]);

        if (context.Option("--out") is null && LinkFolderOf(world) is null)
        {
            return context.BadUsage("v1 마스터데이터 폴더에는 쓰지 않는다. --out 으로 놓을 곳을 준다.");
        }

        string folder = Path.GetFullPath(context.Option("--out") ?? LinkFolderOf(world)!);
        int npcs = Number(context.Option("--npcs")) ?? world.Npcs ?? DefaultNpcs;
        int timeScale = Number(context.Option("--time-scale")) ?? world.TimeScale ?? DefaultTimeScale;
        string bundle;

        try
        {
            bundle = ExportCommand.Create(
                MasterDataLoader.Load(world.Masterdata), world.Masterdata, npcs,
                context.Option("--zone"), context.Option("--shard"), context.Has("--dynamic-roster"), world.StartHour);
        }
        catch (ArgumentException e)
        {
            context.Diagnostics.Error("W660", string.Empty, e.Message);
            return context.Complete(ok: false);
        }

        // 존을 좁히면 준 수보다 적게 뽑힌다. NPC 서버에는 실제로 뽑힌 수가 아니라 같은 요청을 준다 — 고르는 규칙이 같다.
        int selected = JsonNode.Parse(bundle)!["roster"]!["npc_count"]!.GetValue<int>();
        string bundlePath = Path.Combine(folder, BundleFile);
        string settingsPath = Path.Combine(folder, SettingsFile);
        var utf8 = new UTF8Encoding(false);

        // 스토어가 없으면 서버가 위로 올라가며 남의 플랜 스토어를 찾아 쓴다. 빈 폴더를 짚어 준다.
        string planstore = world.Planstore ?? Path.Combine(folder, "planstore");

        Directory.CreateDirectory(folder);
        Directory.CreateDirectory(planstore);
        File.WriteAllText(bundlePath, bundle, utf8);
        File.WriteAllText(settingsPath, Settings(context, world.Masterdata, planstore, npcs, timeScale).ToJsonString(WorldEnvelope.Json) + "\n", utf8);

        return context.Complete(
            new JsonObject
            {
                ["bundle"] = bundlePath,
                ["settings"] = settingsPath,
                ["npcs"] = selected,
                ["timeScale"] = timeScale,
            },
            $"""
            만들었다 — {folder}
              게임서버가 읽는다   {BundleFile} (NPC {selected})
              NPC 서버가 읽는다   {SettingsFile}

            1. 게임서버를 띄운다. 배속은 {timeScale} 이다. 시작은 docs/index.html#manual-developer
            2. npc-server --config "{settingsPath}"
               다른 기계에 두면 --profile service 를 더하고 양쪽에 NPC_LINK_SECRET 을 넣는다
            3. 규약을 지키는지 보려면 2 대신 npc world conformance "{context.Positional[0]}"{(
                context.Option("--out") is null ? string.Empty : $" --config \"{settingsPath}\"")}
            """);
    }

    /// <summary>적합성 키트를 띄워 판정을 받아 온다. 확인하지 못한 항목은 통과로 세지 않고 따로 말한다.</summary>
    public static int Conformance(WorldContext context)
    {
        if (Numbers(context, "--port", "--npcs", "--time-scale", "--seconds") is { } problem)
        {
            return context.BadUsage(problem);
        }

        // 여기서 다시 만들지 않는다. 게임서버가 든 번들과 다른 세계가 되어 붙지 못한다.
        RunTarget world = RunTarget.Open(context.Positional[0]);

        // 게임서버가 든 번들과 같은 수·배속·존으로 붙어야 한다. 뽑을 때 적어 둔 것을 읽고, 준 옵션이 이긴다.
        string? config = context.Option("--config")
            ?? (LinkFolderOf(world) is { } link ? Path.Combine(link, SettingsFile) : null);
        JsonObject? exported = File.Exists(config) ? JsonNode.Parse(File.ReadAllText(config)) as JsonObject : null;

        if (exported is null && context.Option("--config") is not null)
        {
            return context.BadUsage($"--config 의 설정을 읽지 못했다: {config}");
        }

        string? Given(string key) => context.Option("--" + key) ?? exported?[key]?.ToString();

        string host = context.Option("--host") ?? exported?["gs-host"]?.ToString() ?? "127.0.0.1";
        string port = context.Option("--port") ?? exported?["gs-port"]?.ToString() ?? Text(DefaultPort);
        string npcs = Given("npcs") ?? Text(world.Npcs ?? DefaultNpcs);
        string? zones;

        try
        {
            zones = Zones(world.Masterdata, Given("zone"), Given("shard"));
        }
        catch (ArgumentException e)
        {
            context.Diagnostics.Error("W660", string.Empty, e.Message);
            return context.Complete(ok: false);
        }

        string target = $"{host}:{port}";
        string reports = Path.Combine(LinkFolderOf(world) is null ? Environment.CurrentDirectory : world.Folder, WorldFolder.Reports);
        string folder = Path.GetFullPath(context.Option("--out") ?? Path.Combine(reports, "conformance"));
        string report = Path.Combine(folder, "conformance.json");

        // 지난 회차의 보고서를 이번 결과로 읽지 않는다.
        Directory.CreateDirectory(folder);
        File.Delete(report);

        var arguments = ImmutableArray.CreateBuilder<string>();
        arguments.AddRange(
            "--masterdata", world.Masterdata, "--host", host, "--port", port,
            "--npcs", npcs, "--time-scale", Given("time-scale") ?? Text(world.TimeScale ?? DefaultTimeScale),
            "--seconds", context.Option("--seconds") ?? "30", "--out", folder, "--name", "conformance");

        if (zones is not null)
        {
            arguments.AddRange("--zone", zones);
        }

        if (Given("shard") is { } shard)
        {
            arguments.AddRange("--shard", shard);
        }

        if (exported?["dynamic-roster"] is not null)
        {
            arguments.Add("--dynamic-roster");
        }

        foreach (string option in new[] { "--link-tls", "--link-tls-host", "--link-cert" })
        {
            if (context.Option(option) is { } value)
            {
                arguments.AddRange(option, value);
            }
        }

        if (!context.Has("--no-probe"))
        {
            arguments.Add("--probe");
        }

        context.Say($"{target} 를 {context.Option("--seconds") ?? "30"}초 동안 본다");

        ServerResult result = ServerProcess.RunAsync(
            new ServerRun { Server = ServerLocator.FindConformance(), Arguments = arguments.ToImmutable() },
            CancellationToken.None).GetAwaiter().GetResult();

        if (!File.Exists(report))
        {
            context.Diagnostics.Error("W661", string.Empty, $"{target} — {result.Tail.LastOrDefault()}");
            return context.Complete(ok: false);
        }

        JsonArray checks = JsonNode.Parse(File.ReadAllText(report))!["checks"]!.AsArray();
        var text = new StringBuilder();

        foreach (JsonNode? check in checks)
        {
            string verdict = check!["verdict"]!.GetValue<string>();
            text.Append("  ").Append(verdict switch { "pass" => "통과        ", "fail" => "어김        ", _ => "확인 못 함  " });
            text.Append(check["title"]).Append(" — ").Append(check["detail"]).Append('\n');

            if (verdict == "fail")
            {
                context.Diagnostics.Error(
                    "W662", string.Empty, $"{check["id"]}: {string.Join(" · ", check["violations"]!.AsArray().Take(3))}");
            }
        }

        int notChecked = checks.Count(c => c!["verdict"]!.GetValue<string>() == "notchecked");
        bool passed = result.ExitCode == 0;

        text.Insert(0, $"{(passed ? "합격" : "불합격")} — {target} · NPC {npcs}\n");

        if (notChecked > 0)
        {
            text.Append(CultureInfo.InvariantCulture, $"확인하지 못한 {notChecked}건은 통과가 아니다. 그 상황이 일어나게 하고 다시 본다.\n");
        }

        text.Append($"보고서: {Path.ChangeExtension(report, ".md")}");

        // 어긴 회차도 무엇이 통과했는지 보여 준다. 진단만 보면 전부 틀린 줄 안다.
        context.Say(text.ToString());

        return context.Complete(
            new JsonObject
            {
                ["target"] = target,
                ["npcs"] = int.Parse(npcs, CultureInfo.InvariantCulture),
                ["notChecked"] = notChecked,
                ["checks"] = checks.DeepClone(),
                ["report"] = report,
            },
            ok: passed);
    }

    /// <summary>적합성 키트에 줄 존 목록. 키트는 샤드 표를 모르므로 존으로 풀어 준다.</summary>
    private static string? Zones(string masterdata, string? zone, string? shard)
    {
        if (zone is not null || shard is null)
        {
            return zone;
        }

        MasterDataSet data = MasterDataLoader.Load(masterdata);

        return string.Join(',', ExportCommand.ZonesOf(data, masterdata, null, shard, out _).Select(z => data.Zones[z].Id));
    }

    /// <summary>NPC 서버의 설정. 키는 명령줄 옵션에서 하이픈을 뗀 것이다.</summary>
    private static JsonObject Settings(WorldContext context, string masterdata, string planstore, int npcs, int timeScale)
    {
        var settings = new JsonObject
        {
            ["link"] = "tcp",
            ["gs-host"] = context.Option("--host") ?? "127.0.0.1",
            ["gs-port"] = int.Parse(context.Option("--port") ?? Text(DefaultPort), CultureInfo.InvariantCulture),
            ["masterdata"] = masterdata,
            ["planstore"] = planstore,
            ["npcs"] = npcs,
            ["time-scale"] = timeScale,
            ["days"] = 0,
        };

        foreach (string option in new[] { "--zone", "--shard" })
        {
            if (context.Option(option) is { } value)
            {
                settings[option.TrimStart('-')] = value;
            }
        }

        if (context.Has("--dynamic-roster"))
        {
            settings["dynamic-roster"] = true;
        }

        settings["profiles"] = new JsonObject
        {
            ["service"] = new JsonObject { ["require-link-auth"] = true, ["link-tls"] = "tls" },
        };

        return settings;
    }

    /// <summary>선언에서 만드는 세계인가. v1 마스터데이터 폴더와 그것을 들여온 세계는 만들 것이 없다.</summary>
    private static bool IsDeclared(string folder)
    {
        string spec = Path.Combine(folder, WorldFolder.SpecFile);

        if (!File.Exists(spec))
        {
            return false;
        }

        try
        {
            return JsonNode.Parse(File.ReadAllText(spec)) is not JsonObject root || !root.ContainsKey("import");
        }
        catch (JsonException)
        {
            return true;   // 어디가 틀렸는지는 컴파일러가 더 잘 말한다
        }
    }

    /// <summary>세계 폴더에서 연동 파일을 두는 곳. v1 마스터데이터 폴더를 직접 열었으면 null.</summary>
    private static string? LinkFolderOf(RunTarget world) =>
        world.Folder == world.Masterdata ? null : Path.Combine(world.Folder, ".npc", "link");

    private static string? Numbers(WorldContext context, params ReadOnlySpan<string> options)
    {
        foreach (string option in options)
        {
            if (context.Option(option) is { } text && Number(text) is null or < 1)
            {
                return $"{option} 에 1 이상의 수를 준다.";
            }
        }

        return null;
    }

    private static int? Number(string? text) =>
        int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out int value) ? value : null;

    private static string Text(int value) => value.ToString(CultureInfo.InvariantCulture);
}
