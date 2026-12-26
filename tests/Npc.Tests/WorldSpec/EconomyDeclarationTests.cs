using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Npc.World;
using Npc.WorldSpec;
using Npc.WorldSpec.Compile;
using Npc.WorldSpec.Diagnostics;
using Npc.WorldSpec.Runs;
using Npc.WorldSpec.Scenarios;
using Npc.WorldSpec.Spec;

namespace Npc.Tests.WorldSpec;

/// <summary>
/// <c>world.json</c> 의 경제 → <c>world.sim.json</c>. 선언을 옮기는 쪽(<c>Npc.WorldSpec</c>)과 읽는 쪽(<c>Npc.World</c>)은
/// 서로를 참조하지 않는다. 둘이 어긋나는 것은 여기서만 잡힌다.
/// </summary>
[Collection(WorldRunCollection.Name)]
public sealed partial class EconomyDeclarationTests
{
    private const int TimeScale = 120;

    /// <summary>preset 의 규칙을 엔진이 받고, 장소의 묶음과 레시피의 이름이 v1 의 것으로 풀려 있다.</summary>
    [Fact]
    public void Preset_IsWhatTheEngineReads()
    {
        using var world = new WorldFixture(WorldPresets.Economy);
        world.Edit(root =>
        {
            root.Set("regions/0/places/6/type", "\"oven_house\"");
            root.Set("economy/accounts/1/places", "[\"oven_house\"]");
        });
        CompiledWorld compiled = world.Compile();
        WorldDefinition definition = Read(compiled);

        Assert.True(compiled.Data.Items.TryGet("bread", out var bread));
        Assert.NotNull(definition.RecipeFor(definition.GoodOf(bread.Code)));
        Assert.True(compiled.Data.Pois.TryGet("bakery", out var bakery));
        Assert.Equal("oven", definition.Accounts[definition.AccountAt(bakery.Code)].Id);

        // 양은 선언한 인원에 맞춘 것이다. 두 배로 돌리면 재고도 두 배다.
        Assert.Equal(
            2 * definition.Accounts[0].Stock[WorldDefinition.Currency],
            Read(compiled, population: 2 * compiled.Source.Document.Population).Accounts[0].Stock[WorldDefinition.Currency]);
    }

    /// <summary>
    /// 스키마가 받는 항목을 전부 채워도 엔진이 받는다. 선언에만 더한 항목은 엔진이 "모르는 항목" 으로 거절하고,
    /// 여기 채우지 않은 새 항목은 스키마와 견주어 드러난다.
    /// </summary>
    [Fact]
    public void EveryDeclaredField_IsKnownToTheEngine()
    {
        using var world = new WorldFixture(WorldPresets.Economy);
        world.Edit(root =>
        {
            JsonNode economy = root.At("economy");
            economy.Set("periodMinutes", "30");
            economy.Set("markets/0/buyPercent", "70");
            economy.Set("markets/0/goods/0/minPrice", "2");
            economy.Set("markets/0/goods/0/maxPrice", "20");
            economy.Set("markets/0/goods/0/maxStepPercent", "20");
            economy.Set("traders/0/outputPerDay", "2");
            economy.Set("decisions", """{ "rationBelow": 1, "rationUrgency": 40, "panicPercent": 300, "relationWeight": 1 }""");
            economy.Set("traders/1/outputPerDay", "0");
            economy.Set("traders/2/outputPerDay", "2");
            root.Set("simulation/social", "true");
            root.Set("simulation/history", "true");
            economy.Set(
                "social",
                """
                { "maxRelations": 3, "relationTtlDays": 5, "memoryCapacity": 2, "memoryTtlDays": 4, "tradeDelta": 6, "refusedDelta": -7,
                  "talkDelta": 1, "helpDelta": 9, "helpThreshold": 11, "talkCooldownHours": 8 }
                """);
            economy.Set(
                "fidelity",
                """{ "focusZones": ["village"], "localHops": 0, "remoteHops": 0, "remoteStepMinutes": 120, "aggregateStepMinutes": 30 }""");
        });

        JsonNode schema = JsonNode.Parse(WorldSpecReader.RenderSchema())!.At("properties/economy");
        var written = new HashSet<string>(StringComparer.Ordinal);
        Collect(JsonNode.Parse(File.ReadAllText(world.SpecPath))!["economy"]!, string.Empty, written);

        Assert.DoesNotContain(Fields(schema, string.Empty), f => !written.Contains(f));

        WorldDefinition definition = Read(world.Compile());
        Assert.Equal(48, definition.DayTicks / definition.PeriodTicks);
        Assert.Equal(new DecisionDef(1, 40, 300, 1), definition.Decisions);
        Assert.Equal((true, true), (definition.Social, definition.History));
        Assert.Equal(new SocialDef(3, 5, 2, 4, 6, -7, 1, 9, 11, 8), definition.SocialRules);
        Assert.Equal(
            (1, 0, 0, definition.PeriodTicks * 4, definition.PeriodTicks),
            (definition.Fidelity!.Focus.Length, definition.Fidelity.LocalHops, definition.Fidelity.RemoteHops,
                definition.Fidelity.RemoteStepTicks, definition.Fidelity.AggregateStepTicks));
        Assert.Contains(definition.Markets, m => (m.MinPrice, m.MaxPrice, m.MaxStepPercent, m.BuyPercent) == (2, 20, 20, 70));

        static void Collect(JsonNode node, string at, HashSet<string> into)
        {
            foreach ((string name, JsonNode? value) in node as JsonObject ?? [])
            {
                into.Add($"{at}/{name}");
                Collect(value!, $"{at}/{name}", into);
            }

            foreach (JsonNode? item in node as JsonArray ?? [])
            {
                Collect(item!, at, into);
            }
        }
    }

    /// <summary>스키마의 설명이 말하는 기본값은 엔진의 것이다. 값은 엔진에만 있고 설명은 손으로 적었다.</summary>
    [Fact]
    public void DefaultsInTheSchema_AreTheEngines()
    {
        using var world = new WorldFixture(WorldPresets.Economy);
        world.Edit(root =>
        {
            root["economy"]!.AsObject().Remove("households");
            root.Set("economy/fidelity", """{ "focusZones": ["village"] }""");
        });
        WorldDefinition definition = Read(world.Compile());
        JsonNode schema = JsonNode.Parse(WorldSpecReader.RenderSchema())!.At("properties/economy");

        long minute = definition.DayTicks / (24 * 60);
        Says("/periodMinutes", definition.PeriodTicks / minute);
        Says("/households/mealHours", definition.Household.MealHours);
        Says("/households/carryLimit", definition.Household.CarryLimit);
        Says("/decisions/rationBelow", definition.Decisions.RationBelow);
        Says("/decisions/rationUrgency", definition.Decisions.RationUrgency);
        Says("/decisions/panicPercent", definition.Decisions.PanicPercent);
        Says("/decisions/relationWeight", definition.Decisions.RelationWeight);
        Says("/social/maxRelations", definition.SocialRules.MaxRelations);
        Says("/social/relationTtlDays", definition.SocialRules.RelationTtlDays);
        Says("/social/memoryCapacity", definition.SocialRules.MemoryCapacity);
        Says("/social/memoryTtlDays", definition.SocialRules.MemoryTtlDays);
        Says("/social/tradeDelta", definition.SocialRules.TradeDelta);
        Says("/social/refusedDelta", definition.SocialRules.RefusedDelta);
        Says("/social/talkDelta", definition.SocialRules.TalkDelta);
        Says("/social/helpDelta", definition.SocialRules.HelpDelta);
        Says("/social/helpThreshold", definition.SocialRules.HelpThreshold);
        Says("/social/talkCooldownHours", definition.SocialRules.TalkCooldownHours);
        Says("/fidelity/localHops", definition.Fidelity!.LocalHops);
        Says("/fidelity/remoteHops", definition.Fidelity.RemoteHops);
        Says("/fidelity/remoteStepMinutes", definition.Fidelity.RemoteStepTicks / minute);
        Says("/fidelity/aggregateStepMinutes", definition.Fidelity.AggregateStepTicks / minute);
        Says("/markets/buyPercent", definition.Markets[0].BuyPercent);
        Says("/markets/goods/maxStepPercent", definition.Markets[0].MaxStepPercent);

        void Says(string field, long actual)
        {
            string description = (string)Fields(schema, string.Empty, withNodes: true).First(f => f.Path == field).Node["description"]!;
            Assert.Equal(actual, long.Parse(DefaultValue().Match(description).Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture));
        }
    }

    /// <summary>빠진 규칙을 지어내지 않는다. 틀린 자리마다 코드와 위치가 나온다.</summary>
    [Theory]
    [MemberData(nameof(InvalidEconomies))]
    public void InvalidEconomy_SaysWhereAndWhatToDo(string code, string path, string json, string pointer)
    {
        using var world = new WorldFixture(WorldPresets.Economy);

        foreach ((string p, string j) in path.Split(" && ").Zip(json.Split(" && ")))
        {
            world.Edit(root =>
            {
                if (j.Length > 0)
                {
                    root.Set(p, j);
                }
                else
                {
                    root.Remove(p);
                }
            });
        }

        IReadOnlyList<WorldDiagnostic> diagnostics = world.Fail();
        WorldDiagnostic? found = diagnostics.FirstOrDefault(d => d.Code == code && d.Pointer == pointer);

        Assert.True(found is not null, $"{code} {pointer} 가 없다: {string.Join(" / ", diagnostics.Select(d => $"{d.Code} {d.Pointer} {d.Message}"))}");
        Assert.True(found.Line > 0, "줄 번호가 없다.");
        Assert.NotEmpty(found.Hint);
        Assert.DoesNotContain(diagnostics, d => d.Code.StartsWith("W9", StringComparison.Ordinal));
    }

    /// <summary>코드, 고칠 자리, 넣을 JSON(비었으면 지운다), 가리켜야 할 자리.</summary>
    public static TheoryData<string, string, string, string> InvalidEconomies() => new()
    {
        // 처음 재고와 돈, 들어오는 길, 값
        { "W412", "economy", "", "/simulation/economy" },
        { "W412", "simulation/mode", "\"sidecar\"", "/simulation/mode" },
        { "W412", "economy/accounts/0/coins", "", "/economy/accounts/0" },
        { "W412", "economy/accounts/1/stock", "", "/economy/accounts/1" },
        { "W412", "economy/accounts/1/places", "", "/economy/accounts/1" },
        { "W412", "economy/markets/0/account", "\"oven\"", "/economy/accounts/0" },
        { "W412", "economy/transfers/5/coins", "", "/economy/transfers/5" },
        { "W102", "economy/sources", "", "/economy" },
        { "W102", "economy/markets/0/goods/1/basePrice", "", "/economy/markets/0/goods/1" },

        // 닫히지 않는 세계
        {
            "W413", "items/+ && economy/markets/0/goods/+",
            """{ "id": "salt", "category": "raw" } && { "item": "salt", "basePrice": 1, "targetStock": 1 }""", "/economy/markets/0/goods/3/item"
        },
        {
            "W413", "items/+ && economy/currency && economy/accounts/0/coins && economy/accounts/2/coins",
            """{ "id": "silver", "category": "currency" } && "silver" && 0 && 0""", "/economy/currency"
        },
        { "W414", "economy/recipes", "", "/recipes/0/inputs/wheat" },
        { "W412", "simulation/economy && simulation/social", "false && true", "/simulation/social" },

        // 서로 어긋나는 규칙
        { "W414", "economy/accounts/1/places", "[\"market\"]", "/economy/accounts/1/places/0" },
        { "W414", "economy/accounts/0/capacity", "10", "/economy/accounts/0/capacity" },
        { "W414", "economy/accounts/0/stock/coin", "10", "/economy/accounts/0/stock/coin" },
        { "W414", "economy/sources/0/stock", "500", "/economy/sources/0/stock" },
        { "W414", "economy/sources/0/item", "\"bread\"", "/economy/sources/0/item" },
        { "W414", "economy/markets/0/goods/0/minPrice", "50", "/economy/markets/0/goods/0" },
        { "W414", "economy/routes/0/to", "\"square\"", "/economy/routes/0/to" },
        { "W414", "economy/routes/0/to", "\"ovn\"", "/economy/routes/0/to" },
        { "W414", "economy/traders/0/profession", "\"farmr\"", "/economy/traders/0/profession" },
        { "W414", "economy/transfers/0/to", "", "/economy/transfers/0" },
        { "W414", "recipes/+", """{ "id": "mash_bread", "inputs": { "bread": 1 }, "outputs": { "hoe": 1 }, "gameMinutes": 5 }""", "/recipes/1/inputs/bread" },

        { "W412", "economy/fidelity", """{ "focusZones": ["village"], "localHops": 3 }""", "/economy/fidelity" },
        { "W414", "economy/fidelity", """{ "focusZones": ["village"], "localHops": 2, "remoteHops": 1 }""", "/economy/fidelity/remoteHops" },

        // 이름
        { "W206", "economy/fidelity", """{ "focusZones": ["vilage"] }""", "/economy/fidelity/focusZones/0" },
        { "W201", "economy/sources/0/places/0", "\"wheat_feild\"", "/economy/sources/0/places/0" },
        { "W202", "economy/currency", "\"gold\"", "/economy/currency" },
        { "W203", "economy/recipes/0", "\"bake_bred\"", "/economy/recipes/0" },
        { "W109", "economy/routes/+", """{ "id": "wheat_cart", "from": "square", "to": "oven", "item": "greens", "batch": 1, "reorderBelow": 1, "travelMinutes": 1 }""", "/economy/routes/1/id" },
    };

    /// <summary>끝이 있는 물건은 말만 해 준다. 처음에 나눠 준 것이 전부인 물건도 있다.</summary>
    [Fact]
    public void FiniteGood_IsAWarning()
    {
        using var world = new WorldFixture(WorldPresets.Economy);
        world.Edit(root => root.Set("economy/markets/0/goods/+", """{ "item": "hoe", "basePrice": 30, "targetStock": 5 }"""));
        var bag = new DiagnosticBag();

        Assert.NotNull(WorldCompiler.Compile(world.Directory, bag));
        WorldDiagnostic warning = Assert.Single(bag.Items);
        Assert.Equal(("W413", DiagnosticSeverity.Warning), (warning.Code, warning.Severity));
    }

    /// <summary>
    /// 스위치를 내리면 규칙 파일도 사라진다. 남아 있으면 끈 경제로 회차가 돈다.
    /// 규칙은 마스터데이터 밖에 있어 켜고 꺼도 구워 둔 플랜이 산다.
    /// </summary>
    [Fact]
    public void Switch_AddsAndRemovesTheRules()
    {
        using var world = new WorldFixture(WorldPresets.Economy);
        WorldBuild on = world.Build();
        string rules = Path.Combine(world.Generated, WorldFolder.SimulationFile);

        Assert.Equal(rules, RunTarget.Open(world.Directory).Simulation);
        Assert.Empty(world.Build().Changed);

        world.Edit(root => root.Set("simulation/economy", "false"));
        var bag = new DiagnosticBag();
        CompiledWorld compiled = WorldCompiler.Compile(world.Directory, bag)!;
        Assert.Equal(("W412", DiagnosticSeverity.Warning), (Assert.Single(bag.Items).Code, bag.Items[0].Severity));
        Assert.Equal(WorldFolder.SimulationFile, Assert.Single(WorldDiff.Of(world.Directory, compiled).ChangedFiles));

        WorldBuild off = world.Build();
        Assert.Equal(on.Manifest.ContentHash, off.Manifest.ContentHash);
        Assert.False(File.Exists(rules));
        Assert.Null(RunTarget.Open(world.Directory).Simulation);
    }

    /// <summary>손댄 규칙으로 돌지 않는다. 고칠 곳은 <c>world.json</c> 이다.</summary>
    [Fact]
    public void EditedRules_AreNotTakenAsTheBuild()
    {
        using var world = new WorldFixture(WorldPresets.Economy);
        world.Build();
        File.AppendAllText(Path.Combine(world.Generated, WorldFolder.SimulationFile), " ");
        var bag = new DiagnosticBag();

        Assert.Null(WorldBuilder.LoadCurrent(world.Directory, bag));
        Assert.Equal("W603", Assert.Single(bag.Items).Code);
    }

    /// <summary>경제가 없는 세계의 생성물에는 흔적도 없다. 기본 마을의 manifest 가 바이트까지 그대로여야 한다.</summary>
    [Fact]
    public void WorldWithoutEconomy_IsUntouched()
    {
        using var world = new WorldFixture();
        world.Build();

        Assert.False(File.Exists(Path.Combine(world.Generated, WorldFolder.SimulationFile)));
        Assert.DoesNotContain("simulation", File.ReadAllText(Path.Combine(world.Generated, WorldManifest.FileName)), StringComparison.Ordinal);
    }

    /// <summary>이름을 바꾸면 경제에 적힌 자리도 따라간다. 빠뜨린 자리는 없는 이름이 되어 컴파일이 실패한다.</summary>
    [Theory]
    [InlineData(Npc.WorldSpec.Locking.LockSection.Items, "bread", "loaf")]
    [InlineData(Npc.WorldSpec.Locking.LockSection.Items, "wheat", "rye")]
    [InlineData(Npc.WorldSpec.Locking.LockSection.Items, "coin", "silver")]
    [InlineData(Npc.WorldSpec.Locking.LockSection.Professions, "laborer", "porter")]
    [InlineData(Npc.WorldSpec.Locking.LockSection.Regions, "village", "hamlet")]
    [InlineData(Npc.WorldSpec.Locking.LockSection.Places, "market", "plaza")]
    [InlineData(Npc.WorldSpec.Locking.LockSection.Places, "wheat_field", "north_field")]
    public void Rename_FollowsIntoTheEconomy(Npc.WorldSpec.Locking.LockSection section, string from, string to)
    {
        using var world = new WorldFixture(WorldPresets.Economy);
        world.Edit(root => root.Set("economy/fidelity", """{ "focusZones": ["village"] }"""));
        CompiledWorld before = world.Compile();
        Npc.WorldSpec.Locking.RenameResult renamed =
            Npc.WorldSpec.Locking.WorldRename.Apply(File.ReadAllBytes(world.SpecPath), before.Lock, section, from, to);
        File.WriteAllBytes(world.SpecPath, renamed.Spec);

        Assert.Contains($"\"{to}\"", System.Text.Encoding.UTF8.GetString(world.Compile().Simulation!), StringComparison.Ordinal);
    }

    /// <summary>
    /// 밀밭을 끊으면 제빵사의 하루가 달라지고, 끊지 않은 대조군에서는 같은 기대가 깨진다. 새 폴더에 푼 preset 을
    /// 실제 서버로 돌린다. 회차는 폴더의 원천과 운영 상태를 건드리지 않는다.
    /// </summary>
    [Theory]
    [InlineData("wheat-stopped", false)]
    [InlineData("wheat-stopped-negative", true)]
    public async Task StoppedSupply_ChangesWhatPeopleDo(string name, bool control)
    {
        using var world = new WorldFixture(WorldPresets.Economy);
        world.Build();
        Directory.CreateDirectory(Path.Combine(world.Directory, WorldFolder.State));
        File.WriteAllText(Path.Combine(world.Directory, WorldFolder.State, "snapshot.bin"), "운영 상태");
        Dictionary<string, string> before = world.Snapshot();
        string output = Directory.CreateTempSubdirectory("npc-economy-").FullName;

        try
        {
            RunTarget target = RunTarget.Open(world.Directory);
            RunRecord run = await WorldRunner.RunAsync(
                new RunRequest
                {
                    Target = target,
                    Output = output,
                    Server = ServerLocator.Find(null, null, AppContext.BaseDirectory),
                    Scenario = ScenarioFile.Parse(
                        name, WorldPresets.ScenariosOf(WorldPresets.Economy).First(s => s.Name == $"{name}.jsonl").Text, world.Compile().Data),
                },
                CancellationToken.None);

            ScenarioScore score = ScenarioScorer.Score(run);
            Assert.Equal(control, score.NegativeControl);
            Assert.True(score.Passed, string.Join('\n', score.Verdicts.Select(v => $"{v.Outcome} {v.Expectation.Text}")));

            JsonNode report = JsonNode.Parse(File.ReadAllText(Path.Combine(output, RunFiles.Simulation)))!;
            Assert.Empty(report["broken"]!.AsArray());
            Assert.Equal(before, world.Snapshot());
        }
        finally
        {
            Directory.Delete(output, recursive: true);
        }
    }

    private static WorldDefinition Read(CompiledWorld world, int population = 60)
    {
        try
        {
            return WorldDefinitionParser.Parse(
                System.Text.Encoding.UTF8.GetString(world.Simulation!), world.Data, population, TimeScale);
        }
        catch (WorldDefinitionException e)
        {
            throw new Xunit.Sdk.XunitException(string.Join('\n', e.Problems.Select(p => $"{p.Pointer} {p.Message}")));
        }
    }

    private static IEnumerable<string> Fields(JsonNode schema, string at) => Fields(schema, at, withNodes: true).Select(f => f.Path);

    /// <summary>스키마가 받는 항목의 경로. 배열은 경로에 넣지 않는다.</summary>
    private static IEnumerable<(string Path, JsonNode Node)> Fields(JsonNode schema, string at, bool withNodes)
    {
        foreach ((string name, JsonNode? value) in schema["properties"] as JsonObject ?? [])
        {
            if (name == "_comment")
            {
                continue;
            }

            yield return ($"{at}/{name}", value!);

            foreach ((string Path, JsonNode Node) inner in Fields(value!["items"] ?? value, $"{at}/{name}", withNodes))
            {
                yield return inner;
            }
        }
    }

    [GeneratedRegex("기본 (-?\\d+)")]
    private static partial Regex DefaultValue();
}
