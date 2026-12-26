using System.Text.Json;
using System.Text.Json.Nodes;
using Npc.Contracts;
using Npc.Core;
using Npc.Core.Plan;
using Npc.Llm;
using Npc.MasterData;
using Npc.MasterData.Validation;
using Npc.Runtime;
using CliProgram = Npc.Cli.Program;

namespace Npc.Tests.MasterData;

/// <summary>
/// 플래그를 바꾼 세계가 엔진을 다시 빌드하지 않고 돈다 (V2-114 · 결정 D2).
///
/// 최소 월드를 복사해 세 가지를 바꾼다: 마을이 쓰던 <c>HasFood</c> 의 이름을 <c>HasRation</c> 으로,
/// 시장 전부가 세우는 <c>NearStall</c> 과 집 한 곳만 세우는 <c>NearHearth</c> 를 새로, 그리고
/// <c>Trade</c> 가 <c>NearStall</c> 을 요구하게. 마지막 것이 없으면 "이름만 보이고 아무도 안 쓰는
/// 플래그" 가 통과해 버린다.
/// </summary>
public sealed class WorldDefinedFlagTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), $"npc-world-flags-{Guid.NewGuid():N}");

    public WorldDefinedFlagTests()
    {
        string source = TestPaths.At("samples", "worlds", "minimal");

        foreach (string file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
        {
            string target = Path.Combine(_directory, Path.GetRelativePath(source, file));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target);
        }

        Edit("world_flags.json", root =>
        {
            JsonArray flags = root["flags"]!.AsArray();
            Find(flags, "HasFood")["id"] = "HasRation";
            flags.Add(new JsonObject { ["bit"] = 45, ["id"] = "NearStall", ["desc"] = "장터 앞에 있다" });
            flags.Add(new JsonObject { ["bit"] = 63, ["id"] = "NearHearth", ["desc"] = "화덕 앞에 있다" });
        });
        Edit("items.json", root => Find(root["items"]!.AsArray(), "bread")["grants"] = new JsonArray("HasRation"));
        Edit("actions.json", root => Find(root["actions"]!.AsArray(), "Trade")["requires"] = new JsonArray("NearStall"));
        Edit("pois.json", root =>
        {
            Find(root["pois"]!.AsArray(), "market_stall_001_01")["grants"] = new JsonArray("AtMarket", "NearStall");
            Find(root["pois"]!.AsArray(), "house_001_01")["grants"] = new JsonArray("AtHome", "NearHearth");
        });
    }

    /// <summary>
    /// 로더 · 검증기 · 카드 · 프롬프트가 전부 이 세계의 이름을 쓴다.
    /// 농부의 폴백은 <c>MoveTo $market → Trade</c> 라서, 3단이 장소가 세우는 상태를 모르면 로드부터 실패한다.
    /// </summary>
    [Fact]
    public void ChangedFlags_LoadAndShowTheirOwnNames()
    {
        MasterDataValidationReport report = MasterDataValidator.Validate(_directory);
        Assert.True(report.IsValid, string.Join("\n", report.Violations.Select(v => v.Detail)));

        MasterDataSet data = MasterDataLoader.Load(_directory);

        Assert.False(data.Flags.TryParse("HasFood", out _));
        Assert.True(data.Flags.TryParse("HasRation", out WorldFlags ration));
        Assert.True(data.Flags.TryParse("NearStall", out WorldFlags stall));
        Assert.Equal("AtMarket|HasRation|NearStall", data.Flags.Format(WorldFlags.AtMarket | ration | stall));

        Assert.Contains("NearStall", Cli("explain", "flag", "NearStall"), StringComparison.Ordinal);
        Assert.Contains("HasRation", Cli("card", "archetype", "farmer"), StringComparison.Ordinal);
        Assert.Contains("- `NearStall`: market_stall\n", CatalogRenderer.Render(data), StringComparison.Ordinal);
    }

    /// <summary>후보 중 한 곳만 세우는 상태를 "거기 가면 선다" 로 읽으면 실행에서 멈추는 플랜이 통과한다.</summary>
    [Fact]
    public void PlaceFlag_IsPromisedOnlyWhenEveryCandidateGrantsIt()
    {
        MasterDataSet data = MasterDataLoader.Load(_directory);
        Assert.True(data.Archetypes.TryGet("farmer", out ArchetypeDef farmer));
        Assert.True(data.Flags.TryParse("NearStall", out WorldFlags stall));

        Assert.Equal(stall, data.PlaceGrants(farmer.Code, PoiSymbol.Market));
        Assert.Equal(WorldFlags.None, data.PlaceGrants(farmer.Code, PoiSymbol.Home));
    }

    /// <summary>
    /// 장소가 세운 세계 정의 상태는 떠나면 내려간다. 코어 위치 플래그만 내리면 장터를 한 번 다녀온
    /// NPC 는 하루 종일 장터 앞에 있는 것으로 판정된다.
    /// </summary>
    [Fact]
    public void PlaceFlag_IsClearedOnTheNextArrival()
    {
        MasterDataSet data = MasterDataLoader.Load(_directory);
        Assert.True(data.Archetypes.TryGet("farmer", out ArchetypeDef farmer));
        Assert.True(data.Pois.TryGet("market_stall_001_01", out PoiDef market));
        Assert.True(data.Pois.TryGet("house_002_01", out PoiDef house));
        Assert.True(data.Flags.TryParse("NearStall", out WorldFlags stall));

        var store = new NpcStore();
        store.Allocate(1, data.Items.MaxCode + 1);
        var applier = new EventApplier(
            data, store, new GameClock(data.Buckets, timeScale: 60), new CorrelationTable(1));
        applier.Seed(0, house.Code, house.Zone, farmer.Code, house.Code, default);
        store.Bind(0, 1);

        applier.Apply(Arrived(1, market.Code));
        Assert.Equal(WorldFlags.AtMarket | stall, store.Flags[0] & data.Pois.LocationFlags);

        applier.Apply(Arrived(2, house.Code));
        Assert.Equal(WorldFlags.AtHome, store.Flags[0] & data.Pois.LocationFlags);
    }

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    private static GameEvent Arrived(long sequence, PoiId poi) => new()
    {
        Kind = GameEventKind.NpcArrived,
        Sequence = sequence,
        OccurredAt = new Tick(sequence),
        Npc = new NpcId(1),
        Poi = poi,
    };

    private string Cli(params string[] args)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        int code = CliProgram.Run([.. args, "--masterdata", _directory], output, error);

        Assert.True(code == CliProgram.Ok, error.ToString());

        return output.ToString();
    }

    private void Edit(string file, Action<JsonNode> change)
    {
        string path = Path.Combine(_directory, file);
        JsonNode root = JsonNode.Parse(File.ReadAllText(path))!;
        change(root);
        File.WriteAllText(path, root.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
    }

    private static JsonNode Find(JsonArray array, string id) => array.Single(item => (string?)item!["id"] == id)!;
}
