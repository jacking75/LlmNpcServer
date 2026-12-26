using Npc.Llm;
using Npc.MasterData;
using Npc.WorldSpec.Compile;
using Npc.WorldSpec.Diagnostics;

namespace Npc.Tests.WorldSpec;

/// <summary>V2-105 — v1 세계 가져오기.</summary>
public sealed class ImportedWorldTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("npc-import-").FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    /// <summary>
    /// 예제 마을을 가져와 다시 빌드해도 해시가 셋 다 원본과 같다. 하나라도 다르면 구워 둔 플랜이 전부 무효가 되거나
    /// 붙어 있던 게임서버가 떨어져 나간다. 원본은 읽기만 한다.
    /// </summary>
    [Fact]
    public void Import_KeepsHashesAndPlans()
    {
        string world = Path.Combine(_root, "Village");
        string original = Fingerprint(TestPaths.MasterData) + Fingerprint(TestPaths.At("planstore", "pinned"));
        MasterDataSet data = MasterDataLoader.Load(TestPaths.MasterData);

        var bag = new DiagnosticBag();
        WorldImport? import = ImportedWorld.Create(TestPaths.MasterData, null, world, null, reference: false, bag);
        WorldBuild? first = WorldBuilder.Build(world, bag);
        WorldBuild? second = WorldBuilder.Build(world, bag);

        Assert.False(bag.HasErrors);
        Assert.True(import!.Identical);
        Assert.Equal(data.ContentHash, first!.Manifest.ContentHash);
        Assert.Equal(data.StructuralHash, first.Manifest.StructuralHash);
        Assert.Equal(first.Manifest.Render(), second!.Manifest.Render());

        string copy = Path.Combine(world, "masterdata");
        Assert.Equal(
            PromptPrefix.Build(data, TestPaths.MasterData).Sha256,
            PromptPrefix.Build(MasterDataLoader.Load(copy), copy).Sha256);

        Assert.Equal(Fingerprint(TestPaths.At("planstore", "pinned")), Fingerprint(Path.Combine(world, "planstore", "pinned")));
        Assert.Equal(original, Fingerprint(TestPaths.MasterData) + Fingerprint(TestPaths.At("planstore", "pinned")));
    }

    /// <summary>복사했으면 원본과 따로이고, 가리켰으면 원본을 고친 것이 보인다.</summary>
    [Fact]
    public void Reference_FollowsTheOriginal_CopyDoesNot()
    {
        string source = Minimal();
        string copy = Path.Combine(_root, "copy");
        string reference = Path.Combine(_root, "reference");
        var bag = new DiagnosticBag();

        Assert.True(ImportedWorld.Create(source, null, copy, null, reference: false, bag)!.Identical);
        Assert.True(ImportedWorld.Create(source, null, reference, null, reference: true, bag)!.Identical);

        string before = ImportedWorld.Check(copy, bag)!.ContentHash;
        string items = Path.Combine(source, "items.json");
        File.WriteAllText(items, File.ReadAllText(items) + "\n");

        Assert.Equal(before, ImportedWorld.Check(copy, bag)!.ContentHash);
        Assert.NotEqual(before, ImportedWorld.Check(reference, bag)!.ContentHash);
        Assert.False(Directory.Exists(Path.Combine(reference, "masterdata")));
    }

    /// <summary>원본이 JSON 이 아니거나, v1 검증에 걸리거나, 파생물이 낡았으면 아무것도 만들지 않는다.</summary>
    [Theory]
    [InlineData("actions.json", "[", "[,")]
    [InlineData("actions.json", "\"requires\": []", "\"requires\": [\"NoSuchFlag\"]")]
    [InlineData("pois.json", "\"capacity\": ", "\"capacity\": 1")]
    public void BrokenOriginal_IsRefusedBeforeAnythingIsWritten(string file, string from, string to)
    {
        string source = Minimal();
        string path = Path.Combine(source, file);
        string text = File.ReadAllText(path);
        int at = text.IndexOf(from, StringComparison.Ordinal);
        Assert.True(at >= 0);
        File.WriteAllText(path, text[..at] + to + text[(at + from.Length)..]);

        string world = Path.Combine(_root, "world");
        (int code, _, string error) = DiagnosticCatalogTests.Run("world", "import-v1", source, world);

        Assert.Equal(1, code);
        Assert.Contains("W606", error, StringComparison.Ordinal);
        Assert.False(Directory.Exists(world));
    }

    /// <summary>선언을 고치는 명령은 들여온 세계에서 원천을 잘못 짚는다. 이유를 말하고 멈춘다.</summary>
    [Fact]
    public void DeclarationCommands_SayWhyTheyDoNotApply()
    {
        string world = Path.Combine(_root, "world");
        Assert.Equal(0, DiagnosticCatalogTests.Run("world", "import-v1", Minimal(), world).Code);
        Assert.Equal(0, DiagnosticCatalogTests.Run("world", "validate", world).Code);
        Assert.Equal(0, DiagnosticCatalogTests.Run("world", "inspect", world).Code);

        foreach (string[] args in new[] { new[] { "world", "diff", world }, ["world", "rename", world, "places", "a", "b"] })
        {
            (int code, _, string error) = DiagnosticCatalogTests.Run(args);
            Assert.Equal(1, code);
            Assert.Contains("W607", error, StringComparison.Ordinal);
        }
    }

    private string Minimal()
    {
        string target = Path.Combine(_root, "source");

        foreach (string path in Directory.EnumerateFiles(TestPaths.At("samples", "worlds", "minimal"), "*", SearchOption.AllDirectories))
        {
            string copy = Path.Combine(target, Path.GetRelativePath(TestPaths.At("samples", "worlds", "minimal"), path));
            Directory.CreateDirectory(Path.GetDirectoryName(copy)!);
            File.Copy(path, copy);
        }

        return target;
    }

    private static string Fingerprint(string directory) => string.Join('\n', Directory
        .EnumerateFiles(directory, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal)
        .Select(p => $"{Path.GetRelativePath(directory, p)} {WorldManifest.Sha256(File.ReadAllBytes(p))}"));
}
