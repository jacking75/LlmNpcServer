using System.Collections.Immutable;
using System.Text.Json.Nodes;
using Npc.Contracts;
using Npc.Core.Plan;
using Npc.MasterData;
using Npc.MasterData.Authoring;
using Npc.WorldSpec;
using Npc.WorldSpec.Compile;
using Npc.WorldSpec.Diagnostics;
using Npc.WorldSpec.Locking;

namespace Npc.Tests.WorldSpec;

/// <summary>V2-103 — 선언을 v1 마스터데이터로 옮기고 폴더에 반영한다.</summary>
public sealed class WorldCompilerTests
{
    /// <summary>같은 원천이면 어디서 몇 번을 만들어도 같은 바이트다. 두 번째 빌드는 아무것도 바꾸지 않는다.</summary>
    [Fact]
    [Trait("Category", "Determinism")]
    public void Build_IsReproducible()
    {
        using var here = new WorldFixture();
        using var there = new WorldFixture();

        here.Build();
        Dictionary<string, string> first = here.Snapshot();
        WorldBuild again = here.Build();
        there.Build();

        Assert.Empty(again.Changed);
        Assert.Equal(first, here.Snapshot());
        Assert.Equal(first, there.Snapshot());
        Assert.DoesNotContain(here.Compile().Files, f => f.Key != "poi_distances.bin" && f.Value.Contains((byte)'\r'));
    }

    /// <summary>선언한 인원이 그대로 명단이 된다. v1 은 비중만 받아서, 되짚은 비중이 어긋나면 한 명씩 옮겨 간다.</summary>
    [Theory]
    [InlineData(1, 1, 1, 1, 1)]
    [InlineData(23, 6, 7, 10, 11)]
    [InlineData(24, 1, 8, 3, 12)]
    [InlineData(19, 5, 3, 9, 7)]
    public void Counts_SurviveTheTripThroughWeights(params int[] counts)
    {
        using var world = new WorldFixture();
        world.Edit(root =>
        {
            for (int i = 0; i < counts.Length; i++)
            {
                root.Set($"professions/{i}/count", counts[i].ToString(System.Globalization.CultureInfo.InvariantCulture));
            }
        });

        MasterDataSet data = world.Compile().Data;

        Assert.Equal(counts, Instances(world).GroupBy(n => (string)n["archetype"]!)
            .OrderBy(g => data.Archetypes.Archetypes.First(a => a.Id == g.Key).Code.Value).Select(g => g.Count()));
    }

    /// <summary>
    /// 한 곳을 못 박은 직업은 자리가 딱 맞을 때까지 들어간다. 아무 데나 가는 직업이 먼저 채워서, 자리가 남는데도
    /// 컴파일러 결함(W902)으로 떨어진 적이 있다. 한 명이 넘치면 그 직업의 자리로 말한다.
    /// </summary>
    [Theory]
    [InlineData("workplace", "south_field", "W402")]
    [InlineData("home", "house_01", "W403")]
    public void PinnedPlace_FitsToTheLastSeat(string field, string place, string code)
    {
        const int Seats = 4;   // 밭 28 - 농부 24, 집 40 - 마을 사람 36
        using var world = new WorldFixture();
        world.Edit(root =>
        {
            JsonNode newcomer = root.At("professions/0").DeepClone();
            newcomer.Set("id", "\"herbalist\"");
            newcomer.Set("home", "\"house\"");

            if (field == "home")
            {
                newcomer.AsObject().Remove("workplace");
                newcomer.Set("fallback", """["go_market", "go_tavern", { "action": "gossip", "args": { "npc": "nearest:merchant" } }, "go_home", "sleep"]""");
            }

            newcomer.Set(field, $"\"{place}\"");
            root.At("professions").AsArray().Add(newcomer);
            SetCount(root, Seats);
        });

        Assert.All(
            Instances(world).Where(n => (string)n["archetype"]! == "herbalist"),
            n => Assert.Equal(place, (string)n[$"{field}_poi"]!));

        IReadOnlyList<WorldDiagnostic> over = world.Edit(root => SetCount(root, Seats + 1)).Fail();
        Assert.Contains(over, d => d.Code == code && d.Pointer.EndsWith($"/{field}", StringComparison.Ordinal) && d.Line > 0);
        Assert.DoesNotContain(over, d => d.Code.StartsWith("W9", StringComparison.Ordinal));

        static void SetCount(JsonNode root, int count) =>
            root.Set("professions/5/count", count.ToString(System.Globalization.CultureInfo.InvariantCulture));
    }

    /// <summary>
    /// 거리표에 딱 담기는 세계는 빌드되고, 1m 만 넘어도 어느 두 장소인지 말한다. 마을 50개를 한 줄로 이은 세계가
    /// 컴파일러 결함(W902)으로 떨어진 적이 있다.
    /// </summary>
    [Fact]
    public void FarthestPlaces_FitUpToTheTableLimit()
    {
        double half = PoiDistanceGenerator.Limit / 2;
        using var world = new WorldFixture();

        PoiTable places = Apart(half).Compile().Data.Pois;
        Assert.Equal(PoiDistanceGenerator.Limit, places.Distance(Code("temple"), Code("gate")));

        WorldDiagnostic found = Assert.Single(Apart(half + 1).Fail());
        Assert.Equal(("W309", "/regions/0/places/12"), (found.Code, found.Pointer));
        Assert.True(found.Line > 0, "줄 번호가 없다.");
        Assert.Contains("temple", found.Message, StringComparison.Ordinal);
        Assert.Contains("gate", found.Message, StringComparison.Ordinal);

        WorldFixture Apart(double gate) => world.Edit(root =>
        {
            Move(root.At("regions/0/places/11"), -half);
            Move(root.At("regions/0/places/12"), gate);
        });

        static void Move(JsonNode place, double x) => (place["x"], place["z"]) = (x, 0);

        PoiId Code(string id) => places.Pois.Single(p => p.Id == id).Code;
    }

    /// <summary>
    /// 지운 이름의 번호는 비어 있고 나머지는 그대로다. 거리도 그대로여야 한다 — 거리표의 첨자가 번호라서
    /// 장소 수로 표를 잡으면 뒤의 장소가 한 칸씩 어긋난 채 통과한다.
    /// </summary>
    [Fact]
    public void RemovedNames_LeaveEveryOtherNumberAlone()
    {
        using var world = new WorldFixture();
        world.Build();
        CompiledWorld before = world.Compile();

        world.Edit(root =>
        {
            root.At("professions").AsArray().RemoveAt(1);          // blacksmith
            root.At("regions/0/places").AsArray().RemoveAt(6);     // smithy
            root.Set("professions/2/fallback/7", """{ "action": "gossip", "args": { "npc": "nearest:baker" } }""");
        });
        world.Build();
        CompiledWorld after = world.Compile();

        Assert.False(after.Data.Pois.TryGet("smithy", out _));

        foreach (PoiDef a in after.Data.Pois.Pois)
        {
            Assert.True(before.Data.Pois.TryGet(a.Id, out PoiDef old));
            Assert.Equal(old.Code, a.Code);

            foreach (PoiDef b in after.Data.Pois.Pois.Where(b => b.Zone == a.Zone))
            {
                Assert.Equal(before.Data.Pois.Distance(a.Code, b.Code), after.Data.Pois.Distance(a.Code, b.Code));
            }
        }

        foreach (ArchetypeDef old in before.Data.Archetypes.Archetypes)
        {
            Assert.True(after.Data.Archetypes.TryGet(old.Id, out ArchetypeDef now));
            Assert.Equal(old.Code, now.Code);
        }

        Assert.DoesNotContain(Instances(world), n => (string)n["archetype"]! == "blacksmith");
    }

    /// <summary>집과 일터를 하나로 짚으면 그 직업만 거기 산다. 아무 데나 살 수 있는 직업이 먼저 채우지 않는다.</summary>
    [Fact]
    public void NamedHome_IsKeptForThoseWhoCanLiveNowhereElse()
    {
        using var world = new WorldFixture();
        world.Edit(root =>
        {
            root.Set("professions/4/home", "\"house_01\"");
            root.Set("regions/0/places/0/capacity", "12");
            root.Set("professions/0/workplace", "\"south_field\"");
            root.Set("regions/1/places/3/capacity", "24");
        });
        world.Build();

        Assert.All(Instances(world).Where(n => (string)n["archetype"]! == "guard"), n => Assert.Equal("house_01", (string)n["home_poi"]!));
        Assert.All(Instances(world).Where(n => (string)n["archetype"]! == "farmer"), n => Assert.Equal("south_field", (string)n["workplace_poi"]!));
    }

    /// <summary>실패한 빌드는 앞선 생성물과 잠금을 건드리지 않는다. 그 생성물은 낡았다고 말한다.</summary>
    [Fact]
    public void FailedBuild_LeavesThePreviousOneAlone()
    {
        using var world = new WorldFixture();
        world.Build();
        Dictionary<string, string> before = world.Snapshot();

        world.Edit(root => root.Set("professions/1/workplace", "\"forge\""));
        world.Fail();
        Assert.Null(WorldBuilder.Build(world.Directory, new DiagnosticBag()));

        Dictionary<string, string> after = world.Snapshot();
        before.Remove(WorldFolder.SpecFile);
        after.Remove(WorldFolder.SpecFile);
        Assert.Equal(before, after);

        var bag = new DiagnosticBag();
        Assert.Null(WorldBuilder.LoadCurrent(world.Directory, bag));
        Assert.Equal("W603", Assert.Single(bag.Items).Code);
    }

    /// <summary>반영하다 멈추면 되돌린다. 반쯤 바뀐 폴더가 완성품으로 읽히면 서버가 섞인 세계로 돈다.</summary>
    [Fact]
    public void InterruptedCommit_RollsBack()
    {
        using var world = new WorldFixture();
        world.Build();
        string expected = File.ReadAllText(world.SpecPath);
        Dictionary<string, string> before = world.Snapshot();

        world.Edit(root => root.Set("regions/0/places/5/x", "10"));

        // zones.json 은 바뀌는 파일들보다 뒤에 온다. 그것이 잡혀 있으면 앞의 것들을 바꾼 뒤에 걸린다.
        world.Edit(root => root.Set("regions/0/capacity", "70"));

        using (File.Open(Path.Combine(world.Generated, "masterdata", "zones.json"), FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            Assert.ThrowsAny<Exception>(() => WorldBuilder.Build(world.Directory, new DiagnosticBag()));
        }

        File.WriteAllText(world.SpecPath, expected);
        Assert.Equal(before, world.Snapshot());
        Assert.NotNull(WorldBuilder.LoadCurrent(world.Directory, new DiagnosticBag()));
    }

    [Fact]
    public void EditedArtifact_IsNotTakenAsTheBuild()
    {
        using var world = new WorldFixture();
        world.Build();
        File.AppendAllText(Path.Combine(world.Generated, "masterdata", "pois.json"), " ");

        var bag = new DiagnosticBag();
        Assert.Null(WorldBuilder.LoadCurrent(world.Directory, bag));
        Assert.Equal("W603", Assert.Single(bag.Items).Code);
    }

    /// <summary>
    /// 틀린 선언마다 코드와 위치가 나온다. 뒤쪽 시험이 이 표가 W2xx~W4xx 를 다 덮는지 본다.
    /// </summary>
    [Theory]
    [MemberData(nameof(InvalidWorlds))]
    public void InvalidWorld_SaysWhereAndWhatToDo(string code, string path, string json, string pointer)
    {
        using var world = new WorldFixture();

        foreach ((string p, string j) in path.Split(" && ").Zip(json.Split(" && ")))
        {
            world.Edit(root => root.Set(p, j));
        }

        IReadOnlyList<WorldDiagnostic> diagnostics = world.Fail();
        WorldDiagnostic? found = diagnostics.FirstOrDefault(d => d.Code == code);

        Assert.True(found is not null, $"{code} 가 없다: {string.Join(" / ", diagnostics.Select(d => $"{d.Code} {d.Pointer} {d.Message}"))}");
        Assert.Equal(pointer, found.Pointer);
        Assert.True(found.Line > 0, "줄 번호가 없다.");
        Assert.NotEmpty(found.Hint);
        Assert.DoesNotContain(diagnostics, d => d.Code.StartsWith("W9", StringComparison.Ordinal));
    }

    public static TheoryData<string, string, string, string> InvalidWorlds() => new()
    {
        { "W109", "regions/0/places/6/type && regions/0/places/10/type", "\"forge\" && \"smithy\"", "/regions/0/places/6/id" },
        { "W201", "professions/1/workplace", "\"forge\"", "/professions/1/workplace" },
        { "W202", "professions/1/inventory/sword", "1", "/professions/1/inventory/sword" },
        { "W202", "professions/0/allowedActions/+", "\"fish\"", "/professions/0/allowedActions/15" },
        { "W203", "professions/1/recipes/0", "\"forge_sword\"", "/professions/1/recipes/0" },
        { "W204", "professions/1/allowedActions/1", "\"wrok\"", "/professions/1/allowedActions/1" },
        { "W204", "professions/1/fallback/0", "\"go_wrok\"", "/professions/1/fallback/0" },
        { "W205", "items/0/grants", "[\"HasSeed\"]", "/items/0/grants/0" },
        { "W206", "regions/0/adjacent/0", "\"farmlnd\"", "/regions/0/adjacent/0" },
        { "W206", "regions/0/adjacent", "[]", "/regions/1" },
        { "W207", "professions/1/fallback/1/args/amount", "3", "/professions/1/fallback/1/args/amount" },
        { "W207", "professions/1/fallback/1/args/count", "500", "/professions/1/fallback/1" },
        { "W207", "professions/4/fallback/1/args/poi", "\"gate\"", "/professions/4/fallback/1/args/poi" },
        { "W207", "professions/0/fallback/7/args/npc", "\"nearest:king\"", "/professions/0/fallback/7/args/npc" },
        { "W207", "professions/0/fallback/1", "\"farm\"", "/professions/0/fallback/1" },
        { "W302", "actions", $"[{string.Join(',', Enumerable.Range(0, 30).Select(i => $$"""{"id":"idle_{{i}}","desc":"쉰다","command":"SetVisualState","gameMinutes":5}"""))}]", "/actions" },
        { "W302", "actions", $"[{string.Join(',', Enumerable.Range(0, 20).Select(i => $$"""{"id":"idle_{{i}}","desc":"쉰다","command":"SetVisualState","gameMinutes":5}"""))}]", "/actions" },
        { "W304", "professions/1/fallback", "[\"go_work\",\"work\"]", "/professions/1/fallback" },
        { "W305", "states", "[{\"id\":\"HasFood\",\"desc\":\"x\"}]", "/states/0/id" },
        { "W305", "actions", "[{\"id\":\"work\",\"desc\":\"x\",\"command\":\"SetVisualState\",\"gameMinutes\":5}]", "/actions/0/id" },
        { "W306", "recipes/0/outputs/bread", "1", "/recipes/0/outputs" },
        { "W306", "recipes/0/outputs", "{\"bread\":1}", "/recipes/1/outputs/bread" },
        { "W307", "professions/4/dutyHours", "[]", "/professions/4/allowedActions/1" },
        { "W401", "professions/1/home", "\"smithy\"", "/professions/1/home" },
        { "W401", "regions/0/places/11/kind", "\"wilderness\"", "/professions/2/fallback/6" },
        { "W402", "professions/1/count", "7", "/professions/1/workplace" },
        { "W403", "regions/0/places/0/capacity", "3", "/professions/1/home" },
        { "W404", "regions/1/capacity", "10", "/regions/1/capacity" },
        { "W405", "professions/1/fallback/0", "\"go_market\"", "/professions/1/fallback/1" },
        { "W406", "states", "[{\"id\":\"HasOrder\",\"desc\":\"주문을 받았다\"}]", "/states/0" },
        { "W407", "items/0/grants && regions/0/places/5/grants", "[\"ShopOpen\"] && [\"ShopOpen\"]", "/items/0/grants/0" },
        { "W409", "professions/1/fallback/8", "\"pray\"", "/professions/1/fallback/8" },
        { "W410", "items/0/grants", "[\"IsNight\"]", "/items/0/grants/0" },
        { "W412", "simulation/economy", "true", "/simulation/economy" },
        { "W412", "simulation/social", "true", "/simulation/social" },
        { "W412", "simulation/history", "true", "/simulation/history" },
    };

    /// <summary>새 코드를 더하면서 대조군을 빼먹지 않는다. W303 · W308 · W408 은 잠금의 시험이, 거리표의 W309 는 위의 경계 시험이, 경고인 W411 은 <c>CustomActionTests</c> 가, 경제는 그쪽의 표가 본다.</summary>
    [Fact]
    public void InvalidWorlds_CoverEverySemanticCode()
    {
        var covered = InvalidWorlds().Concat(EconomyDeclarationTests.InvalidEconomies())
            .Select(row => (string)row[0]).ToHashSet(StringComparer.Ordinal);

        Assert.All(
            DiagnosticCatalog.Entries.Select(e => e.Code)
                .Where(c => c[1] is >= '2' and <= '4' && c is not ("W303" or "W308" or "W309" or "W408" or "W411")),
            c => Assert.Contains(c, covered));
    }

    /// <summary>내장 행동마다 별칭이 하나씩 있고, 별칭은 실제로 있는 것만 가리킨다.</summary>
    [Fact]
    public void Aliases_MatchTheBuiltInCatalog()
    {
        using var world = new WorldFixture();
        MasterDataSet village = MasterDataLoader.Load(TestPaths.MasterData);

        Assert.Equal(
            village.Actions.Actions.Select(a => a.Id).Order(StringComparer.Ordinal),
            AliasRegistry.Actions.Select(a => a.Action).Order(StringComparer.Ordinal));
        Assert.All(AliasRegistry.Steps, s => Assert.All(s.Args, a => Assert.Contains(a.Value, PoiSymbols.Names)));

        JsonNode kinds = JsonNode.Parse(Npc.WorldSpec.Spec.WorldSpecReader.RenderSchema())!
            .At("properties/regions/items/properties/places/items/properties/kind/enum");
        Assert.Equal(kinds.AsArray().Select(k => (string)k!), AliasRegistry.Places.Select(p => p.Kind));

        // 예제 마을의 장소가 같은 종류에서 같은 상태를 세운다. 어긋나면 별칭이 엔진과 다른 말을 한다.
        foreach (PoiDef poi in village.Pois.Pois)
        {
            PlaceKind kind = AliasRegistry.Places.First(p => p.Type == poi.Type);
            Assert.Equal(kind.Grants, village.Flags.Format(poi.Grants));
        }
    }

    private static ImmutableArray<JsonNode> Instances(WorldFixture world)
    {
        world.Build();
        return [.. JsonNode.Parse(File.ReadAllText(Path.Combine(world.Generated, "masterdata", "npc_instances.json")))!["npcs"]!.AsArray().Select(n => n!)];
    }
}
