using System.Text.Json.Nodes;
using Npc.WorldSpec;

namespace Npc.Tests.WorldSpec;

/// <summary>V2-101 — <c>npc demo</c>. 서버를 띄우므로 시간을 재는 시험과 겹치지 않게 한다.</summary>
[Collection(Npc.Tests.Runtime.AllocationCollection.Name)]
public sealed class DemoVerbTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("npc-demo-").FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    /// <summary>
    /// 빈 폴더에서 한 명령으로 마을이 하루를 산다 (U01 의 자동 부분). 다시 부르면 그 사이 고친 마을을 덮지 않고 띄운다.
    /// </summary>
    [Fact]
    [Trait("Category", "TestBed")]
    public void Demo_RunsAVillageAndKeepsWhatWasEdited()
    {
        string village = Path.Combine(_root, "village");

        Assert.Equal(60, Npcs(village));

        string spec = Path.Combine(village, WorldFolder.SpecFile);
        JsonNode root = JsonNode.Parse(File.ReadAllText(spec))!;
        root.Set("professions/0/count", "20");
        File.WriteAllText(spec, root.ToJsonString());

        Assert.Equal(56, Npcs(village));
    }

    private static int Npcs(string village)
    {
        (int code, string output, string error) = DiagnosticCatalogTests.Run(
            "demo", village, "--preset", "village", "--no-llm", "--no-dashboard", "--max-speed", "--json");

        Assert.True(code == 0, error);
        return (int)JsonNode.Parse(output)!["npcs"]!;
    }
}
