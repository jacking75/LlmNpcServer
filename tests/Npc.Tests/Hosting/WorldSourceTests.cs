using System.Security.Cryptography;
using Npc.Hosting;

namespace Npc.Tests.Hosting;

/// <summary>세계 폴더에서 무엇을 읽을지 고르는 규칙 (DESIGN.md §2 · §3).</summary>
public sealed class WorldSourceTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("npc-world-source").FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    [Fact]
    public void Locate_ReadsTheManifestOfTheCurrentSpec()
    {
        WriteWorld("""{ "schema": "npc.world/1" }""");

        WorldSource source = WorldSource.Locate(_root);

        Assert.Equal(Path.Combine(_root, ".npc", "generated", "masterdata"), source.MasterData);
        Assert.Null(source.PlanStore);
        Assert.Equal((60, 30, 7), (source.Npcs, source.TimeScale, source.InitialHour));
        Assert.Equal(source, WorldSource.Locate(Path.Combine(_root, "world.json")));

        // 배포물에는 선언이 없다. 생성물 폴더만으로 열린다.
        Assert.Equal(source.MasterData, WorldSource.Locate(Path.Combine(_root, ".npc", "generated")).MasterData);
    }

    /// <summary>선언을 고치고 다시 만들지 않으면 멈춘다. 옛 생성물로 조용히 도는 것이 가장 찾기 어렵다.</summary>
    [Fact]
    public void Locate_RefusesStaleOrMissingOutputAndNamesTheCommand()
    {
        WriteWorld("""{ "schema": "npc.world/1" }""");
        File.WriteAllText(Path.Combine(_root, "world.json"), """{ "schema": "npc.world/1", "name": "x" }""");

        Assert.Contains("npc world build", Assert.Throws<InvalidDataException>(() => WorldSource.Locate(_root)).Message);

        Directory.Delete(Path.Combine(_root, ".npc"), recursive: true);

        Assert.Contains("npc world build", Assert.Throws<InvalidDataException>(() => WorldSource.Locate(_root)).Message);
    }

    [Fact]
    public void Locate_ImportedV1WorldReadsTheOriginalFolder()
    {
        File.WriteAllText(
            Path.Combine(_root, "world.json"), """{ "import": { "kind": "v1", "masterdata": "md" } }""");

        Assert.Equal(Path.Combine(_root, "md"), WorldSource.Locate(_root).MasterData);
    }

    [Fact]
    public void Locate_FolderWithoutAWorldIsAnError() =>
        Assert.Throws<DirectoryNotFoundException>(() => WorldSource.Locate(_root));

    private void WriteWorld(string spec)
    {
        string generated = Path.Combine(_root, ".npc", "generated");

        Directory.CreateDirectory(generated);
        File.WriteAllText(Path.Combine(_root, "world.json"), spec);

        string sha = Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(Path.Combine(_root, "world.json"))));

        File.WriteAllText(Path.Combine(generated, "manifest.json"), $$"""
            {
              "schema": "npc.world.manifest/1", "worldId": "w", "sourceSha256": "{{sha}}",
              "seed": 42, "timeScale": 30, "initialHour": 7, "npcs": 60,
              "masterdata": "masterdata", "planstore": null
            }
            """);
    }
}
