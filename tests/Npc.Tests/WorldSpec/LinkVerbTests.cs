using System.Diagnostics;
using System.Text.Json.Nodes;
using Npc.Contracts;
using Npc.Host;
using Npc.Host.Config;
using Npc.Sdk.Sidecar;
using SidecarSample;

namespace Npc.Tests.WorldSpec;

/// <summary>
/// V2-303 — <c>npc world export-link · conformance</c>. 게임서버는 <c>samples/sidecar_csharp</c> 의 게임이고
/// 붙는 쪽은 진짜 서버와 진짜 적합성 키트다.
/// </summary>
[Trait("Category", "TestBed")]
[Collection(Npc.Tests.Runtime.AllocationCollection.Name)]
public sealed class LinkVerbTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("npc-link-verb-").FullName;

    private string World => Path.Combine(_root, "Town");

    public void Dispose() => Directory.Delete(_root, recursive: true);

    /// <summary>
    /// 한 번에 낸 두 파일이 서로 맞는다 — 번들을 든 게임서버에 그 설정으로 뜬 서버가 붙는다.
    /// 존을 좁혔을 때 두 쪽이 다른 NPC 를 고르면 핸드셰이크가 거절된다.
    /// </summary>
    [Fact]
    public async Task ExportLink_WritesTwoFilesThatMeet()
    {
        Export("--npcs", "12", "--zone", "village", "--port", "1");

        string settings = Path.Combine(World, ".npc", "link", "npc.settings.json");

        await using NpcSidecar npc = Listen();
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        Task game = PlayAsync(npc, violate: false, stop.Token);

        HostOptions options = Parse(settings, profile: null) with { GameServerPort = npc.Port, NoDashboard = true };
        NpcHost host = NpcHost.Create(options, TextWriter.Null);
        Task run = host.RunAsync(stop.Token);

        while (npc.Stats.CommandsReceived == 0 && !run.IsCompleted && !stop.IsCancellationRequested)
        {
            await Task.Delay(50);
        }

        Assert.Equal(12, npc.Bundle.Npcs.Length);
        Assert.True(npc.Stats.CommandsReceived > 0, npc.Stats.ToString());

        await stop.CancelAsync();
        await Task.WhenAll(run, game);

        // 다른 기계에 둘 때의 프로파일은 인증과 TLS 를 켠 채로 읽힌다.
        HostOptions service = Parse(settings, "service");

        Assert.True(service.RequireLinkAuth);
        Assert.NotEqual(options.LinkTls, service.LinkTls);
    }

    /// <summary>지킨 게임은 통과하고 어긴 게임은 무엇을 어겼는지와 함께 실패한다. 못 본 것은 통과로 세지 않는다.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Conformance_TellsGoodGamesFromBadOnes(bool violate)
    {
        Export("--npcs", "20");

        await using NpcSidecar npc = Listen();
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        Task game = PlayAsync(npc, violate, stop.Token);

        (int code, string output, string error) = await Task.Run(() => DiagnosticCatalogTests.Run(
            "world", "conformance", World, "--port", npc.Port.ToString(System.Globalization.CultureInfo.InvariantCulture),
            "--seconds", "5", "--json"));

        await stop.CancelAsync();
        await game;

        JsonNode envelope = JsonNode.Parse(output)!;
        string combat = envelope["checks"]!.AsArray()
            .Single(c => c!["id"]!.GetValue<string>() == "C5.combat")!["verdict"]!.GetValue<string>();

        Assert.True((code == 0) == !violate, error);
        Assert.Equal(!violate, envelope["ok"]!.GetValue<bool>());
        Assert.Equal(violate ? "fail" : "notchecked", combat);
        Assert.Equal(violate, output.Contains("W662", StringComparison.Ordinal));

        if (!violate)
        {
            // 이 게임은 전투를 내지 않는다. 합격이어도 못 본 것이 있다고 말한다.
            Assert.True(envelope["notChecked"]!.GetValue<int>() > 0);
            Assert.Contains("통과가 아니다", error, StringComparison.Ordinal);
        }
    }

    private void Export(params string[] options)
    {
        Assert.Equal(0, DiagnosticCatalogTests.Run("world", "init", World).Code);

        (int code, _, string error) = DiagnosticCatalogTests.Run(["world", "export-link", World, .. options]);

        Assert.True(code == 0, error);
    }

    private NpcSidecar Listen() => NpcSidecar.Listen(new SidecarOptions
    {
        Bundle = WorldBundle.Load(Path.Combine(World, ".npc", "link", "bundle.json")),
        Port = 0,
        TimeScale = 60,
    });

    private static HostOptions Parse(string settings, string? profile)
    {
        Assert.True(HostOptionsSource.TryFromFile(settings, profile, out string[] argv, out string? error), error);
        Assert.True(HostOptions.TryParse([.. argv, "--no-llm"], out HostOptions options, out error), error);

        return options;
    }

    /// <summary>벽시계 10Hz 로 게임을 돌린다. 밀리면 따라잡으므로 바쁜 기계에서도 평균은 10Hz 다.</summary>
    private static Task PlayAsync(NpcSidecar npc, bool violate, CancellationToken stop) => Task.Run(
        async () =>
        {
            var game = new MiniGame(npc, 60);
            var clock = Stopwatch.StartNew();

            for (long tick = 1; !stop.IsCancellationRequested; tick++)
            {
                while (clock.ElapsedMilliseconds < tick * 100)
                {
                    await Task.Delay(5, CancellationToken.None);
                }

                if (violate && tick % 10 == 0)
                {
                    // 전투가 시작됐다고 하지 않고 때린다.
                    npc.Submit(new GameEvent
                    {
                        Kind = GameEventKind.DamageTaken,
                        Sequence = 0,
                        OccurredAt = default,
                        Npc = npc.Bundle.Npcs[0].Id,
                        Amount = 5,
                    });
                }

                game.Step(new Tick(tick));
            }
        },
        CancellationToken.None);
}
