using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using Npc.Tests.WorldSpec;
using Npc.WorldSpec;
using Npc.WorldSpec.Compile;
using Npc.WorldSpec.Runs;

namespace Npc.Tests.World;

/// <summary>
/// V2-601 — 프로세스 하나에서 주민 1만과 5만. <c>docs/measurements/v2/world_scale/</c> 의 자기 파일을 덮어쓴다.
///
/// 진짜 서버를 10Hz 로 돌린다. 판정은 뜻(원장 규칙·인구·유실)만 하고 시간은 적기만 한다 —
/// 기계마다 다른 수라, 목표에 못 미치면 원자료와 함께 레퍼런스에 적는다.
///
/// <b>NPC 틱과 세계 갱신을 한 수로 합치지 않는다.</b> 앞은 스폰된 사람의 인지이고 뒤는 원장이다.
/// </summary>
[Trait("Category", "Load")]
public sealed class WorldScaleLoadTests
{
    /// <summary>엔진이 받는 가장 빠른 배속.</summary>
    private const int TimeScale = 1_200;

    /// <summary>마을 하나 = 구역 하나 = 주민 1,000. 직업마다의 수와 집·일터의 갈래.</summary>
    private static readonly (string Id, int Count, string Home, string Work)[] s_people =
    [
        ("farmer", 400, "farmhouse", "wheat_field"),
        ("baker", 100, "house", "bakery"),
        ("laborer", 400, "house", "garden"),
        ("guard", 100, "house", "guardhouse"),
    ];

    /// <summary>1200배속으로 게임 하루(72초). 엔진이 받는 가장 빠른 배속이라 한 틱에 몰리는 일도 가장 많다.</summary>
    /// <param name="towns">마을의 수.</param>
    /// <param name="remote">관심 마을에서 두 칸 떨어진 마을의 수. 한 칸은 언제나 하나고 나머지는 세 칸이다.</param>
    /// <param name="tiered">등급을 두는가. 두지 않으면 같은 지형에서 전원이 스폰된다.</param>
    [Theory]
    [InlineData("10k_all", 10, 3, false)]
    [InlineData("10k_tiered", 10, 3, true)]
    [InlineData("50k_tiered", 50, 8, true)]
    [InlineData("50k_all", 50, 8, false)]
    public async Task Day_AtTheFastestSpeed(string name, int towns, int remote, bool tiered)
    {
        using var world = new WorldFixture(WorldPresets.Economy);
        world.Edit(root => Grow(root, towns, remote, tiered));
        var building = Stopwatch.StartNew();
        WorldBuild build = world.Build();
        building.Stop();

        string state = Path.Combine(world.Directory, "ledger");
        string summaryPath = Path.Combine(world.Directory, "summary.json"), reportPath = Path.Combine(world.Directory, "world.json");
        string[] arguments =
        [
            "--loopback", "--no-llm", "--no-dashboard", "--seed", "42", "--time-scale", Text(TimeScale), "--days", "1",
            "--npcs", Text(towns * 1_000), "--snapshot-interval-s", "30",
        ];
        ServerResult result = await ServerProcess.RunAsync(
            new ServerRun
            {
                Server = ServerLocator.Find(null, null, AppContext.BaseDirectory),
                Arguments =
                [
                    .. arguments,
                    "--masterdata", Path.Combine(world.Generated, "masterdata"),
                    "--planstore", Path.Combine(world.Directory, "planstore"),
                    "--world-state", state,
                    "--world", Path.Combine(world.Generated, WorldFolder.SimulationFile),
                    "--world-report", reportPath, "--report", summaryPath,
                ],
                IsolateEnvironment = true,
                LogPath = Path.Combine(world.Directory, "server.log"),
                StallAfter = TimeSpan.FromMinutes(2),
                Grace = TimeSpan.FromMinutes(1),
            },
            CancellationToken.None);

        Assert.True(result.ExitCode == 0 && !result.Stalled, string.Join('\n', result.Tail));

        JsonNode summary = JsonNode.Parse(await File.ReadAllTextAsync(summaryPath))!;
        JsonNode report = JsonNode.Parse(await File.ReadAllTextAsync(reportPath))!;
        JsonNode counts = summary["counts"]!, timing = summary["timing"]!, process = summary["process"]!;

        Assert.Empty(report["broken"]!.AsArray());
        Assert.Null(report["fault"]);
        Assert.Equal(towns * 1_000, report["tiers"]!.AsObject().Sum(t => (int)t.Value!));
        Assert.Equal((0, 0, 0), ((int)counts["eventGaps"]!, (int)counts["linkCommandsDropped"]!, (int)counts["llmCalls"]!));

        double ran = (long)counts["ticks"]! / 10.0;
        var file = new JsonObject
        {
            ["schema"] = "npc.v2.world-scale/1",
            ["name"] = name,
            ["conditions"] = new JsonObject
            {
                ["commit"] = Git("rev-parse", "--short", "HEAD") + (Git("status", "--porcelain", "--", "src").Length > 0 ? "+" : string.Empty),
                ["hardware"] = Hardware(),
                ["world"] = "WorldScaleLoadTests 가 만든 것. 마을 하나에 주민 1,000 · 구역 하나 · 시장 하나",
                ["worldSourceSha256"] = build.Manifest.SourceSha256,
                ["contentHash"] = build.Manifest.ContentHash,
                ["seed"] = 42,
                ["arguments"] = string.Join(' ', arguments),
                ["buildSeconds"] = Math.Round(building.Elapsed.TotalSeconds, 1),
            },
            ["residents"] = report["tiers"]!.DeepClone(),
            ["density"] = new JsonObject
            {
                ["seconds"] = ran,
                ["gameHours"] = Math.Round(ran * TimeScale / 3_600, 1),
                ["commandsPerSecond"] = Math.Round((long)counts["commands"]! / ran),
                ["eventsPerSecond"] = Math.Round((long)counts["events"]! / ran),
                ["ledgerRecordsPerSecond"] = Math.Round((long)report["seq"]! / ran),
            },
            ["counts"] = counts.DeepClone(),
            ["npcTickAndPace"] = timing.DeepClone(),
            ["worldStep"] = report["timing"]!.DeepClone(),
            ["process"] = process.DeepClone(),
            ["storage"] = new JsonObject
            {
                ["journalBytes"] = SizesOf(state, "journal-*").Sum(),
                ["worldSnapshotBytes"] = SizesOf(state, "world-*").DefaultIfEmpty().Max(),
                ["runtimeSnapshotBytes"] = SizesOf(Path.Combine(state, "runtime"), "*").DefaultIfEmpty().Max(),
            },
        };

        string folder = Directory.CreateDirectory(TestPaths.At("docs", "measurements", "v2", "world_scale")).FullName;
        await File.WriteAllTextAsync(Path.Combine(folder, name + ".json"), file.ToJsonString(s_json) + "\n");
    }

    private static readonly JsonSerializerOptions s_json = new()
    {
        WriteIndented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    /// <summary>
    /// preset 의 마을 하나를 여러 개로 늘린다. 값과 규칙의 비율은 preset 의 것이고 양만 주민 수에 맞췄다.
    /// </summary>
    private static void Grow(JsonNode root, int towns, int remote, bool tiered)
    {
        JsonArray regions = [], accounts = [Account("town_hall", "treasury", null, 60_000 * towns, null)];
        JsonArray sources = [], markets = [], routes = [], transfers = [];

        for (int t = 0; t < towns; t++)
        {
            regions.Add(Town(t));
            string hall = Name("square", t), oven = Name("oven", t);
            accounts.Add(Account(hall, "market", [Name("market", t)], 30_000, """{ "bread": 600, "wheat": 800, "greens": 200 }"""));
            accounts.Add(Account(oven, "workshop", [Name("bakery0", t), Name("bakery1", t)], null, """{ "wheat": 700 }"""));
            sources.Add(Parse($$"""{ "id": "{{Name("wheat", t)}}", "item": "wheat", "places": [{{Fields("wheat_field", t)}}], "stock": 960, "max": 960, "perDay": 960 }"""));
            sources.Add(Parse($$"""{ "id": "{{Name("greens", t)}}", "item": "greens", "places": [{{Fields("garden", t)}}], "stock": 960, "max": 1200, "perDay": 960 }"""));
            markets.Add(Parse($$"""
                { "account": "{{hall}}", "goods": [
                  { "item": "wheat", "basePrice": 6, "targetStock": 800 },
                  { "item": "bread", "basePrice": 6, "targetStock": 600 },
                  { "item": "greens", "basePrice": 4, "targetStock": 400 } ] }
                """));
            routes.Add(Parse($$"""{ "id": "{{Name("cart", t)}}", "from": "{{hall}}", "to": "{{oven}}", "item": "wheat", "batch": 800, "reorderBelow": 800, "keep": 800, "travelMinutes": 30 }"""));
            transfers.Add(Parse($$"""{ "id": "{{Name("dues", t)}}", "from": "{{hall}}", "to": "town_hall", "keep": 30000, "everyHours": 24 }"""));
            transfers.Add(Parse($$"""{ "id": "{{Name("support", t)}}", "from": "town_hall", "to": "{{hall}}", "coins": 6000, "everyHours": 24 }"""));
        }

        // 관심 마을 0 에 1 이 붙고, 1 에 remote 개가 붙고, 나머지는 그 바깥에 나뉘어 붙는다.
        for (int t = 1; t < towns; t++)
        {
            int parent = t == 1 ? 0 : t <= 1 + remote ? 1 : 2 + ((t - 2 - remote) % remote);
            regions[parent]!["adjacent"]!.AsArray().Add(Name("town", t));
        }

        foreach ((string id, int count, string home, string work) in s_people)
        {
            JsonNode profession = root["professions"]!.AsArray().Single(p => (string)p!["id"]! == id)!;
            (profession["count"], profession["home"], profession["workplace"]) = (count * towns, home, work);

            if (id is "farmer" or "laborer")
            {
                root["economy"]!["traders"]!.AsArray().Single(x => (string)x!["profession"]! == id)!["outputPerDay"] = 2;
            }

            if (id != "guard")
            {
                transfers.Add(Parse($$"""{ "id": "{{id}}_dues", "fromProfession": "{{id}}", "to": "town_hall", "keep": 60, "everyHours": 24 }"""));
            }
        }

        transfers.Add(Parse("""{ "id": "laborer_wage", "from": "town_hall", "toProfession": "laborer", "coins": 8, "everyHours": 24 }"""));
        transfers.Add(Parse("""{ "id": "guard_wage", "from": "town_hall", "toProfession": "guard", "coins": 10, "everyHours": 24 }"""));

        root["world"]!["id"] = "scale";
        root["regions"] = regions;
        JsonNode economy = root["economy"]!;
        (economy["accounts"], economy["sources"], economy["markets"]) = (accounts, sources, markets);
        (economy["routes"], economy["transfers"]) = (routes, transfers);

        if (tiered)
        {
            economy["fidelity"] = Parse("""{ "focusZones": ["town_00"], "localHops": 1, "remoteHops": 2 }""");
        }
    }

    private static JsonNode Town(int t)
    {
        JsonArray places = [];
        int east = t % 8 * 1_500, north = t / 8 * 1_500;

        void Place(string id, string kind, string type, int x, int z, int capacity, string? resource = null)
        {
            JsonNode place = Parse($$"""
                { "id": "{{Name(id, t)}}", "kind": "{{kind}}", "type": "{{type}}", "x": {{east + x}}, "z": {{north + z}}, "capacity": {{capacity}} }
                """);

            if (resource is not null)
            {
                place["resources"] = new JsonArray(resource);
            }

            places.Add(place);
        }

        for (int n = 0; n < 6; n++)
        {
            Place($"house{n}", "home", "house", -120 + (n * 45), 140, 110);
        }

        for (int n = 0; n < 4; n++)
        {
            Place($"farmhouse{n}", "home", "farmhouse", -420, -90 + (n * 60), 110);
            Place($"wheat_field{n}", "field", "wheat_field", -520, -90 + (n * 60), 110, "wheat");
            Place($"garden{n}", "field", "garden", -260, -90 + (n * 60), 110, "greens");
        }

        for (int n = 0; n < 2; n++)
        {
            Place($"bakery{n}", "workplace", "bakery", -60 + (n * 120), 60, 60);
            Place($"tavern{n}", "tavern", "tavern", 60 + (n * 40), -60, 250);
        }

        Place("market", "market", "market", 0, 0, 600);
        Place("guardhouse", "workplace", "guardhouse", 160, 20, 110);
        Place("temple", "temple", "temple", -90, -30, 300);
        Place("gate", "gate", "gate", 190, 0, 150);

        return new JsonObject { ["id"] = Name("town", t), ["capacity"] = 1_100, ["adjacent"] = new JsonArray(), ["places"] = places };
    }

    private static JsonObject Account(string id, string role, string[]? places, int? coins, string? stock)
    {
        var account = new JsonObject { ["id"] = id, ["role"] = role };

        if (places is not null)
        {
            account["places"] = new JsonArray([.. places.Select(p => (JsonNode)p)]);
            account["capacity"] = 8_000;
            account["stock"] = Parse(stock!);
        }

        if (coins is { } amount)
        {
            account["coins"] = amount;
        }

        return account;
    }

    private static string Fields(string field, int town) =>
        string.Join(", ", Enumerable.Range(0, 4).Select(n => $"\"{Name(field + Text(n), town)}\""));

    private static string Name(string what, int town) => string.Create(CultureInfo.InvariantCulture, $"{what}_{town:00}");

    private static string Text(int value) => value.ToString(CultureInfo.InvariantCulture);

    private static JsonNode Parse(string json) => JsonNode.Parse(json)!;

    private static IEnumerable<long> SizesOf(string folder, string pattern) => Directory.Exists(folder)
        ? Directory.EnumerateFiles(folder, pattern, SearchOption.AllDirectories).Select(f => new FileInfo(f).Length) : [];

    private static JsonObject Hardware() => new()
    {
        ["cpu"] = Environment.GetEnvironmentVariable("PROCESSOR_IDENTIFIER") ?? RuntimeInformation.ProcessArchitecture.ToString(),
        ["logicalProcessors"] = Environment.ProcessorCount,
        ["memoryGb"] = GC.GetGCMemoryInfo().TotalAvailableMemoryBytes >> 30,
        ["os"] = RuntimeInformation.OSDescription,
        ["runtime"] = RuntimeInformation.FrameworkDescription,
    };

    private static string Git(params string[] arguments)
    {
        using var process = Process.Start(new ProcessStartInfo("git", arguments)
        {
            WorkingDirectory = TestPaths.At("."),
            RedirectStandardOutput = true,
        })!;
        string output = process.StandardOutput.ReadToEnd().Trim();
        process.WaitForExit();
        return output;
    }
}
