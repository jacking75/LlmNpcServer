using System.IO.Compression;
using System.Text.Json.Nodes;
using Npc.Hosting;
using Npc.WorldSpec;
using Npc.WorldSpec.Diagnostics;
using Npc.WorldSpec.Packaging;

namespace Npc.Tests.WorldSpec;

public sealed class WorldPackageTests : IDisposable
{
    private readonly WorldFixture _world = new();
    private readonly string _root = Directory.CreateTempSubdirectory("npc-package-").FullName;

    private string Package => Path.Combine(_root, "village.npcworld");

    private string Target => Path.Combine(_root, "unpacked");

    public void Dispose()
    {
        _world.Dispose();
        Directory.Delete(_root, recursive: true);
    }

    [Fact]
    public void Unpacked_IsTheSameWorldAndCarriesNothingPrivate()
    {
        _world.Build();
        Put("extra/quests/first.json", "{}");
        Put("state/server.log", "운영 기록");
        Put("reports/one/run.json", "{}");
        Put(".npc/link/npc.settings.json", "{}");
        Put(".env", "KEY=1");

        PackageManifest packed = Pack();
        PackageManifest unpacked = Unpack()!;

        Assert.Equal(packed.ContentHash, unpacked.ContentHash);
        Assert.Equal(packed.Npcs, WorldSource.Locate(Target).Npcs);
        Assert.True(File.Exists(Path.Combine(Target, "extra", "quests", "first.json")));
        Assert.DoesNotContain(packed.Files.Keys, p => p.StartsWith("state/", StringComparison.Ordinal)
            || p.StartsWith("reports/", StringComparison.Ordinal) || p.StartsWith(".npc/link/", StringComparison.Ordinal) || p == ".env");
    }

    [Fact]
    public void SameWorld_IsTheSameBytes()
    {
        _world.Build();
        Pack();
        byte[] first = File.ReadAllBytes(Package);

        File.SetLastWriteTimeUtc(_world.SpecPath, new DateTime(2001, 2, 3, 0, 0, 0, DateTimeKind.Utc));
        Pack();

        Assert.Equal(first, File.ReadAllBytes(Package));
    }

    [Fact]
    public void StaleWorld_IsNotPacked()
    {
        _world.Build();
        _world.Edit(root => root["world"]!["seed"] = 7);

        var bag = new DiagnosticBag();

        Assert.Null(WorldPackage.Pack(_world.Directory, Package, bag));
        Assert.Contains(bag.Items, d => d.Code == "W603");
        Assert.False(File.Exists(Package));
    }

    [Theory]
    [InlineData("changed", "W671")]
    [InlineData("unlisted", "W671")]
    [InlineData("escape", "W671")]
    [InlineData("foreign", "W671")]
    [InlineData("newer", "W672")]
    public void Tampered_LeavesNoFolder(string how, string code)
    {
        _world.Build();
        Pack();

        using (ZipArchive archive = ZipFile.Open(Package, ZipArchiveMode.Update))
        {
            switch (how)
            {
                case "changed":
                    Replace(archive, "world.json", Read(archive, "world.json") + "\n");
                    break;
                case "unlisted":
                    Replace(archive, "extra/surprise.txt", "x");
                    break;
                case "escape":
                    Add(archive, "../escaped.txt");
                    break;
                case "foreign":
                    // 목록까지 맞춰 적었어도 세계에 속하지 않는 자리다.
                    Add(archive, "state/server.json");
                    break;
                default:
                    JsonNode manifest = JsonNode.Parse(Read(archive, "package.json"))!;
                    manifest["requires"]!.AsArray().Add("npc.world.weather/9");
                    Replace(archive, "package.json", manifest.ToJsonString());
                    break;
            }
        }

        var bag = new DiagnosticBag();

        Assert.Null(WorldPackage.Unpack(Package, Target, bag));
        Assert.Contains(bag.Items, d => d.Code == code);
        Assert.Equal([Package], Directory.EnumerateFileSystemEntries(_root));
    }

    [Fact]
    public void Unpack_DoesNotTouchAFolderInUse()
    {
        _world.Build();
        Pack();
        Directory.CreateDirectory(Target);
        File.WriteAllText(Path.Combine(Target, "mine.txt"), "x");

        var bag = new DiagnosticBag();

        Assert.Null(WorldPackage.Unpack(Package, Target, bag));
        Assert.Contains(bag.Items, d => d.Code == "W605");
        Assert.Equal("x", File.ReadAllText(Path.Combine(Target, "mine.txt")));
    }

    private void Put(string path, string text)
    {
        string full = Path.Combine(_world.Directory, path);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, text);
    }

    private PackageManifest Pack()
    {
        var bag = new DiagnosticBag();
        PackageManifest? manifest = WorldPackage.Pack(_world.Directory, Package, bag);

        Assert.True(manifest is not null, string.Join('\n', bag.Items.Select(d => d.Message)));
        return manifest;
    }

    private PackageManifest? Unpack()
    {
        var bag = new DiagnosticBag();
        PackageManifest? manifest = WorldPackage.Unpack(Package, Target, bag);

        Assert.True(manifest is not null, string.Join('\n', bag.Items.Select(d => d.Message)));
        return manifest;
    }

    private static string Read(ZipArchive archive, string name)
    {
        using var reader = new StreamReader(archive.GetEntry(name)!.Open());
        return reader.ReadToEnd();
    }

    private static void Replace(ZipArchive archive, string name, string text)
    {
        archive.GetEntry(name)?.Delete();
        using var writer = new StreamWriter(archive.CreateEntry(name).Open());
        writer.Write(text);
    }

    /// <summary>목록에도 올바른 해시로 적어 넣는다.</summary>
    private static void Add(ZipArchive archive, string name)
    {
        JsonNode manifest = JsonNode.Parse(Read(archive, "package.json"))!;
        manifest["files"]![name] = new JsonObject
        {
            ["bytes"] = 1,
            ["sha256"] = "2d711642b726b04401627ca9fbac32f5c8530fb1903cc4db02258717921a4881",
        };
        Replace(archive, "package.json", manifest.ToJsonString());
        Replace(archive, name, "x");
    }
}
