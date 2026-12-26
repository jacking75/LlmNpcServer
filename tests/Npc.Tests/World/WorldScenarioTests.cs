using System.Globalization;
using System.Text.Json;
using Npc.Core;
using Npc.Host;
using Npc.MasterData;
using Npc.Sim;
using Npc.Tests.Runtime;

namespace Npc.Tests.World;

/// <summary>
/// V2-401 — 있던 루프백 시나리오가 세계를 끼운 채로도 통과한다. 기본 마스터데이터 위에서 돈다 —
/// 세계가 표본 마을에서만 서면 어댑터가 아니라 표본에 맞춘 것이다.
/// </summary>
[Collection(AllocationCollection.Name)]
public sealed class WorldScenarioTests : IDisposable
{
    private const int TicksPerDay = 1_440;

    private static readonly MasterDataSet s_data = MasterDataLoader.Load(TestPaths.MasterData);

    private readonly string _sim = Path.GetTempFileName();

    public WorldScenarioTests() => File.WriteAllText(_sim, Definition());

    public void Dispose() => File.Delete(_sim);

    [Theory]
    [InlineData("siege.jsonl", 2)]
    [InlineData("blackout.jsonl", 5)]
    public async Task Scenario_PassesWithTheWorldAttached(string scenario, int days)
    {
        (HostSnapshot with, KillSwitchTarget[] cut) = await RunAsync(scenario, days, ["--world", _sim]);
        (HostSnapshot without, KillSwitchTarget[] expected) = await RunAsync(scenario, days, []);

        // 시나리오의 사건은 세계와 상관없이 같은 NPC 에 닿는다. 공성은 인터럽트로, 차단은 스위치로 드러난다.
        Assert.NotEmpty(expected);
        Assert.Equal(expected, cut);
        Assert.Equal(without.InterruptsForced > 0, with.InterruptsForced > 0);
        Assert.True(with.StepsAdvanced > with.Npcs * 10);
    }

    private async Task<(HostSnapshot Snapshot, KillSwitchTarget[] Cut)> RunAsync(string scenario, int days, string[] extra)
    {
        string[] args =
        [
            "--loopback", "--no-llm", "--max-speed", "--no-dashboard", "--npcs", "100", "--time-scale", "600",
            "--days", days.ToString(CultureInfo.InvariantCulture),
            "--scenario", TestPaths.At("scenarios", scenario), "--masterdata", TestPaths.MasterData, .. extra,
        ];
        Assert.True(HostOptions.TryParse(args, out HostOptions options, out string? error), error);
        Assert.True(options.TryResolvePaths(out options, out error), error);

        await using NpcHost host = NpcHost.Create(options, TextWriter.Null);
        await host.RunAsync(CancellationToken.None);

        HostSnapshot snapshot = host.Snapshot();
        Assert.Equal(days * TicksPerDay, snapshot.TicksProcessed);
        Assert.Equal(0, snapshot.TimeoutsSynthesized);
        Assert.Equal(0, host.Metrics.Snapshot().Link.EventGaps);

        if (host.World is { } world)
        {
            Assert.Empty(world.State.CheckInvariants());
            Assert.True(world.State.Totals(0).Initial > 0);
        }

        return (snapshot, [.. host.Driver!.Scenario.KillSwitchesFired]);
    }

    /// <summary>기본 마스터데이터의 장소로 만든 가장 작은 경제.</summary>
    private static string Definition()
    {
        string[] Places(string subtype) => [.. s_data.Pois.Pois.Where(p => p.Subtype == subtype).Select(p => p.Id)];

        return JsonSerializer.Serialize(new Dictionary<string, object>
        {
            ["schema"] = "npc.world.sim/1",
            ["worldId"] = "default-village",
            ["currency"] = "coin",
            ["goods"] = new[] { "wheat", "flour", "bread" },
            ["accounts"] = new object[]
            {
                new { id = "market", role = "market", places = Places("market_stall"), coins = 20_000, stock = new { bread = 200 }, capacity = 5_000 },
                new { id = "bakery", role = "workshop", places = Places("bakery"), stock = new { wheat = 400 }, capacity = 2_000 },
            },
            ["sources"] = new object[] { new { id = "fields", item = "wheat", places = Places("farm"), stock = 500, max = 2_000, perDay = 1_000 } },
            ["recipes"] = new[] { "flour" },
            ["markets"] = new object[]
            {
                new
                {
                    account = "market",
                    goods = new[]
                    {
                        new { item = "bread", basePrice = 4, minPrice = 2, maxPrice = 16, targetStock = 200 },
                        new { item = "flour", basePrice = 2, minPrice = 1, maxPrice = 8, targetStock = 100 },
                    },
                },
            },
            ["traders"] = new object[] { new { profession = "baker", sells = new[] { "flour" } } },
        });
    }
}
