using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using System.Text.Json.Nodes;
using Npc.MasterData.Authoring;
using Npc.WorldSpec;
using Npc.WorldSpec.Compile;
using Npc.WorldSpec.Diagnostics;
using Npc.WorldSpec.Runs;
using Npc.WorldSpec.Spec;

namespace Npc.Tests.WorldSpec;

/// <summary>V2-104 — <c>npc world init · run · inspect · diff</c>.</summary>
public sealed class WorldVerbTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("npc-world-verb-").FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    /// <summary>폴더 이름이 무엇이든 만든 선언은 바로 빌드된다. 있는 것은 덮지 않는다.</summary>
    [Theory]
    [InlineData("MyVillage", "my-village")]
    [InlineData("2nd world", "world-2nd-world")]
    [InlineData("마을", "world")]
    public void Init_MakesAWorldThatBuilds(string folder, string id)
    {
        string directory = Path.Combine(_root, folder);

        Assert.Equal(0, DiagnosticCatalogTests.Run("world", "init", directory).Code);
        Assert.Equal(0, DiagnosticCatalogTests.Run("world", "validate", directory).Code);
        Assert.Equal(id, WorldSpecReader.Load(directory, new DiagnosticBag())!.Document.World.Id);

        string before = File.ReadAllText(Path.Combine(directory, WorldFolder.SpecFile));
        (int code, _, string error) = DiagnosticCatalogTests.Run("world", "init", directory, "--id", "other");

        Assert.Equal(1, code);
        Assert.Contains("W605", error, StringComparison.Ordinal);
        Assert.Equal(before, File.ReadAllText(Path.Combine(directory, WorldFolder.SpecFile)));
    }

    /// <summary>
    /// 선언 하나와 명령 셋으로 서버까지 간다 (U02 의 자동 부분). 돌고 있는 동안 <c>inspect</c> 가 상태를 읽고,
    /// 끝나면 돌고 있지 않다고 한다.
    /// </summary>
    [Fact]
    [Trait("Category", "TestBed")]
    public async Task InitBuildRun_ServesTheWorld()
    {
        string world = Path.Combine(_root, "Town");

        Assert.Equal(0, DiagnosticCatalogTests.Run("world", "init", world).Code);
        Assert.Equal(0, DiagnosticCatalogTests.Run("world", "build", world).Code);

        // 기본 포트를 쓰면 같이 도는 다른 서버와 겹친다. 확인하고 띄우는 사이에 빼앗긴 적이 있다.
        string port = FreePort();

        // 배속 7200 이면 게임 하루가 12초다.
        Task<(int Code, string Output, string Error)> run = Task.Run(
            () => DiagnosticCatalogTests.Run("world", "run", world, "--days", "1", "--time-scale", "7200", "--port", port, "--json"));

        JsonNode? server = null;

        while (!run.IsCompleted && server is null)
        {
            await Task.Delay(100);
            JsonNode inspected = JsonNode.Parse(DiagnosticCatalogTests.Run("world", "inspect", world, "--json").Output)!;
            server = (bool)inspected["server"]!["running"]! && (int)inspected["server"]!["status"]!["stepsAdvanced"]! > 0
                ? inspected["server"]
                : null;
        }

        (int code, string output, string error) = await run;

        Assert.True(code == 0, error);
        Assert.True(server is not null, error);
        Assert.Equal(60, (int)server["status"]!["npcs"]!);
        Assert.False((bool)server["externalLlm"]!);
        Assert.Equal(0, (int)server["status"]!["llmCalls"]!);
        Assert.StartsWith((string)server["url"]!, (string)JsonNode.Parse(output)!["url"]!, StringComparison.Ordinal);

        JsonNode after = JsonNode.Parse(DiagnosticCatalogTests.Run("world", "inspect", world, "--json").Output)!;
        Assert.False((bool)after["server"]!["running"]!);

        // 구운 플랜이 없다고 위로 올라가 남의 플랜 스토어를 쓰지 않는다. 다른 세계의 플랜이 섞인다.
        Assert.DoesNotContain(
            TestPaths.At("planstore"), File.ReadAllText(Path.Combine(world, "state", "server.log")), StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// 지켜보며 돌린 실행도 기록하면 격리 회차와 같은 폴더를 남긴다. 재생하면 같은 명령이 나온다.
    /// 기록은 틱 루프에서 적히므로, 적느라 틱이 할당하지도 않는다.
    /// </summary>
    [Fact]
    [Trait("Category", "TestBed")]
    public void RunWithReport_LeavesARunThatReplays()
    {
        string world = Path.Combine(_root, "Recorded");
        string report = Path.Combine(_root, "report");
        Assert.Equal(0, DiagnosticCatalogTests.Run("world", "init", world).Code);

        (int code, _, string error) = DiagnosticCatalogTests.Run(
            "world", "run", world, "--no-dashboard", "--max-speed", "--report", report);
        Assert.True(code == 0, error);

        JsonNode summary = JsonNode.Parse(File.ReadAllText(Path.Combine(report, "summary.json")))!;
        Assert.Equal(0, (long)summary["timing"]!["bytesPerTick"]!);

        (code, _, error) = DiagnosticCatalogTests.Run("world", "replay", report);
        Assert.True(code == 0, error);
    }

    /// <summary>강제로 죽은 서버의 흔적을 돌고 있는 서버로 읽지 않는다.</summary>
    [Fact]
    public void LeftoverServerFile_IsNotARunningServer()
    {
        using var world = new WorldFixture();
        WorldBuild build = world.Build();
        new LiveServer("http://127.0.0.1:1", build.Manifest.ContentHash, 0).Write(world.Directory);

        (int code, string output, _) = DiagnosticCatalogTests.Run("world", "inspect", world.Directory, "--json");

        Assert.Equal(0, code);
        Assert.False((bool)JsonNode.Parse(output)!["server"]!["running"]!);
    }

    /// <summary>
    /// <c>run</c> 이 주소를 적는 순간에 <c>inspect</c> 가 읽어도 실패하지 않는다. 공유 위반이 W602 로 새어 나가
    /// 출력에서 <c>server</c> 가 통째로 빠진 적이 있다.
    /// </summary>
    [Fact]
    public void ServerFileInUse_DoesNotFailInspect()
    {
        using var world = new WorldFixture();
        WorldBuild build = world.Build();
        new LiveServer("http://127.0.0.1:1", build.Manifest.ContentHash, 0).Write(world.Directory);

        using FileStream held = File.Open(LiveServer.PathOf(world.Directory), FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        (int code, string output, string error) = DiagnosticCatalogTests.Run("world", "inspect", world.Directory, "--json");

        Assert.True(code == 0, error);
        Assert.False((bool)JsonNode.Parse(output)!["server"]!["running"]!);
    }

    /// <summary>
    /// 직업의 인원을 늘리면 뒤 직업의 번호가 밀린다. 게임이 번호를 저장해 두었으면 깨지는 변경이라 말해 준다.
    /// 견주기만 하고 폴더는 그대로다.
    /// </summary>
    [Fact]
    public void Diff_TellsWhatBreaks()
    {
        using var world = new WorldFixture();
        world.Build();
        Dictionary<string, string> before = world.Snapshot();

        Assert.Empty(Diff(world).ChangedFiles);

        world.Edit(root => root.Set("professions/0/count", "20"));
        WorldDiff diff = Diff(world);
        JsonDocument roster = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(world.Generated, "masterdata", "npc_instances.json")));
        int firstBlacksmith = roster.RootElement.GetProperty("npcs").EnumerateArray()
            .First(n => n.GetProperty("archetype").GetString() == "blacksmith").GetProperty("id").GetInt32();

        Assert.Equal(new NpcRenumbering("blacksmith_01", firstBlacksmith, firstBlacksmith - 4), diff.Renumbered[0]);
        Assert.Equal((60, 56), (diff.FromNpcs, diff.ToNpcs));
        Assert.Equal(InvalidationScope.Full, diff.Plans);

        world.Edit(root => root.Set("professions/0/count", "24"));
        world.Edit(root => root.Set("regions/0/places/+", """{ "id": "well", "kind": "wilderness", "type": "well", "x": 5, "z": 5, "capacity": 5 }"""));
        NameChange places = Assert.Single(Diff(world).Names);
        Assert.Equal("places", places.Kind);
        Assert.Equal("well", Assert.Single(places.Added));
        Assert.Empty(Diff(world).Renumbered);

        Dictionary<string, string> after = world.Snapshot();
        before.Remove(WorldFolder.SpecFile);
        after.Remove(WorldFolder.SpecFile);
        Assert.Equal(before, after);
    }

    private static WorldDiff Diff(WorldFixture world) => WorldDiff.Of(world.Directory, world.Compile());

    private static string FreePort()
    {
        using var any = new TcpListener(IPAddress.Loopback, 0);
        any.Start();

        return ((IPEndPoint)any.LocalEndpoint).Port.ToString(CultureInfo.InvariantCulture);
    }
}
