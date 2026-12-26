using System.Net;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Npc.Mcp;
using Npc.Mcp.Tools;
using Npc.Studio;
using Npc.Studio.Services;
using Npc.WorldSpec.Diagnostics;
using Npc.WorldSpec.Spec;

namespace Npc.Tests.WorldSpec;

/// <summary>V2-304 — 같은 세계를 CLI · Studio · MCP 로 볼 때의 답과, Studio 가 선언을 저장하는 규칙.</summary>
public sealed class WorldSurfacesTests : IDisposable
{
    private readonly WorldFixture _world = new();
    private readonly string _backup = Directory.CreateTempSubdirectory("npc-studio-backup-").FullName;
    private readonly StudioWorkspace _workspace;
    private readonly StudioWorld _studio;

    public WorldSurfacesTests()
    {
        var options = new StudioOptions(string.Empty, "127.0.0.1", 0, ReadOnly: false)
        {
            World = _world.Directory,
            BackupRoot = _backup,
        };

        _workspace = new StudioWorkspace(options);
        _studio = new StudioWorld(options, _workspace);
    }

    public void Dispose()
    {
        _workspace.Dispose();
        _world.Dispose();
        Directory.Delete(_backup, recursive: true);
    }

    /// <summary>
    /// 틀린 선언에는 셋이 같은 코드·자리·줄·힌트를, 맞는 선언에는 같은 콘텐츠 해시를 낸다.
    /// 둘째 구현이 생기면 여기서 갈린다.
    /// </summary>
    [Fact]
    public void SameWorld_GetsTheSameAnswer_FromEverySurface()
    {
        var mcp = new WorldTools(new McpOptions());
        string good = File.ReadAllText(_world.SpecPath);

        _world.Edit(w => w.Set("professions/1/workplace", "\"smithyy\""));

        StudioSpecCheck broken = _studio.Check(File.ReadAllText(_world.SpecPath));
        JsonNode studio = JsonNode.Parse(WorldEnvelope.Render("validate", broken.Ok, broken.Diagnostics))!;

        Assert.Contains(
            broken.Diagnostics, d => d is { Code: "W201", Pointer: "/professions/1/workplace", Line: > 0 });
        Assert.Equal(studio.ToJsonString(), Cli("validate").ToJsonString());
        Assert.Equal(studio.ToJsonString(), JsonNode.Parse(mcp.Validate(_world.Directory))!.ToJsonString());

        File.WriteAllText(_world.SpecPath, good);

        string? hash = _studio.Check(good).ContentHash;

        Assert.NotNull(hash);
        Assert.Equal(hash, (string?)Cli("validate")["contentHash"]);
        Assert.Equal(hash, (string?)JsonNode.Parse(mcp.Validate(_world.Directory))!["contentHash"]);

        Assert.Empty(_studio.Build());
        Assert.Equal(hash, _studio.State().Manifest?.ContentHash);
        Assert.Equal(hash, (string?)Cli("inspect")["manifest"]!["contentHash"]);
    }

    /// <summary>
    /// 틀린 초안과, 읽은 뒤에 디스크가 바뀐 초안은 아무것도 바꾸지 못한다. 맞는 초안은 생성물까지 가고
    /// 저장 직전의 선언이 남는다.
    /// </summary>
    [Fact]
    public void Save_WritesOnlyAValidDraftOfWhatWasRead()
    {
        Assert.Empty(_studio.Build());

        StudioSpec read = _studio.Load();
        Dictionary<string, string> before = _world.Snapshot();
        string draft = read.Text.Replace("\"count\": 24", "\"count\": 23", StringComparison.Ordinal);

        Assert.NotEqual(read.Text, draft);
        Assert.False(_studio.Save(read.Text.Replace("smithy", "smithyy", StringComparison.Ordinal)[..^5], read.Sha256).Ok);
        Assert.Throws<InvalidOperationException>(() => _studio.Save(draft, new string('0', 64)));
        Assert.Equal(before, _world.Snapshot());
        Assert.Empty(_studio.Backups());

        StudioSpecCheck saved = _studio.Save(draft, read.Sha256);

        Assert.True(saved.Ok);
        Assert.Equal(saved.ContentHash, _studio.State().Manifest?.ContentHash);
        Assert.Equal(read.Text, File.ReadAllText(Assert.Single(_studio.Backups())));

        // 만든 것을 화면에서 고치면 다음 빌드가 조용히 지운다.
        Assert.Throws<InvalidOperationException>(() => _workspace.SaveFile(
            "items.json", File.ReadAllText(Path.Combine(_world.Generated, "masterdata", "items.json"))));
    }

    /// <summary>선언에 적은 이름이 화면에 나온다. 기본 사전에 같은 id 가 있으면 그 낱말로 바꿔 부르던 적이 있다.</summary>
    [Fact]
    public async Task DeclaredNames_AreWhatThePagesSay()
    {
        _world.Edit(w =>
        {
            w.Set("regions/0/places/5/name", "\"달맞이장\"");
            w.Set("items/2/name", "\"보리떡\"");
            w.Set("professions/2/name", "\"떡장수\"");
        });
        _world.Build();

        await using WebApplication app = Npc.Studio.Program.Build(
            new StudioOptions(Path.Combine(_world.Generated, "masterdata"), "127.0.0.1", 0, ReadOnly: true) { World = _world.Directory }, []);
        await app.StartAsync();
        using var http = new HttpClient { BaseAddress = new Uri(app.Urls.First()) };

        Assert.Contains("달맞이장", await Page("/places/village"), StringComparison.Ordinal);

        // 제작법에는 이름이 없다. 만들어 내는 물건의 이름으로 부른다.
        string baker = await Page("/archetypes/baker");
        Assert.Contains("떡장수", baker, StringComparison.Ordinal);
        Assert.Matches("""class="chip on">\s*보리떡""", baker);

        await app.StopAsync();

        async Task<string> Page(string path) => WebUtility.HtmlDecode(await http.GetStringAsync(path));
    }

    /// <summary>선언을 쓴 뒤에 생성물을 만들지 못하면 선언도 되돌린다. 둘이 어긋난 채로 남지 않는다.</summary>
    [Fact]
    public void Save_PutsTheSpecBack_WhenTheBuildFails()
    {
        // 생성물이 들어갈 자리를 파일이 막고 있다.
        File.WriteAllText(Path.Combine(_world.Directory, ".npc"), string.Empty);

        StudioSpec read = _studio.Load();
        Dictionary<string, string> before = _world.Snapshot();

        StudioSpecCheck saved = _studio.Save(
            read.Text.Replace("\"count\": 24", "\"count\": 23", StringComparison.Ordinal), read.Sha256);

        Assert.Contains(saved.Diagnostics, d => d.Code == "W602");
        Assert.Equal(before, _world.Snapshot());
    }

    /// <summary>
    /// 감시하던 파일을 남이 쓰는 중이어도 Studio 가 죽지 않는다. 감시자의 콜백에서 난 예외는 받아 줄 곳이 없어
    /// 프로세스가 끝난다 — 세계를 만드는 동안 실제로 그랬다.
    /// </summary>
    [Fact]
    public async Task ExternalChange_OfAFileInUse_IsReported()
    {
        Assert.Empty(_studio.Build());

        var changed = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        _workspace.ExternalChange += file => changed.TrySetResult(file);
        _workspace.Watch();

        using (var held = new FileStream(
            Path.Combine(_world.Generated, "masterdata", "items.json"), FileMode.Append, FileAccess.Write, FileShare.None))
        {
            held.WriteByte((byte)'\n');
            held.Flush(flushToDisk: true);

            Assert.EndsWith("items.json", await changed.Task.WaitAsync(TimeSpan.FromSeconds(10)), StringComparison.Ordinal);
        }
    }

    private JsonNode Cli(string verb) =>
        JsonNode.Parse(DiagnosticCatalogTests.Run("world", verb, _world.Directory, "--json").Output)!;
}
