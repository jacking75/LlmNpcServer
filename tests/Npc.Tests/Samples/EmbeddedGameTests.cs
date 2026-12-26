using EmbeddedGame;
using Npc.Contracts;
using Npc.Sdk;
using Npc.Tests.WorldSpec;

namespace Npc.Tests.Samples;

/// <summary>
/// 샘플 게임에서 명령이 게임 상태를 실제로 바꾸고, 안 되는 일이 실패와 기본 행동으로 이어지는가 (V2-203 · P07).
/// </summary>
public sealed class EmbeddedGameTests
{
    private static readonly string s_world = Path.Combine(AppContext.BaseDirectory, "world");

    /// <summary>하루를 돌리면 물건이 밭에서 시장을 거쳐 사람에게 가고, 장부가 맞는다.</summary>
    [Fact]
    public async Task Day_CommandsMoveRealGoodsAndTheLedgerBalances()
    {
        GameResult result = await Game.RunAsync(s_world, npcs: 40, days: 1, TextWriter.Null);

        Assert.True(result.Passed, result.ToString());
        Assert.True(result.Village.Harvested > 0, result.ToString());
        Assert.True(result.Village.WheatSold > 0, result.ToString());
        Assert.True(result.Village.BreadSold > 0, result.ToString());

        // 끊긴 다리와 떨어진 물건은 서로 다른 이유로 거절된다.
        Assert.Contains(ActionFailReason.Unreachable, result.Bridge.Refused.Keys);
        Assert.Contains(ActionFailReason.InsufficientResource, result.Bridge.Refused.Keys);
        Assert.True(result.Npcs.Fallbacks > 0, result.ToString());
    }

    /// <summary>같은 게임을 두 번 돌리면 같은 결과다. 잠금 보조가 기본인 이유다.</summary>
    [Fact]
    public async Task Day_IsReproducible()
    {
        GameResult first = await Game.RunAsync(s_world, npcs: 20, days: 1, TextWriter.Null);
        GameResult second = await Game.RunAsync(s_world, npcs: 20, days: 1, TextWriter.Null);

        Assert.Equal(first.ToString(), second.ToString());
    }

    /// <summary>
    /// 손으로 쓴 계획도 4단 검증기를 통과한다. 하루를 채우지 못하는 반복 계획을 넣은 적이 있는데,
    /// 적재할 때는 모의 실행을 하지 않아 샘플은 멀쩡히 돌았다.
    /// </summary>
    [Fact]
    public void PinnedPlans_PassTheValidator()
    {
        foreach (string file in Directory.EnumerateFiles(Path.Combine(s_world, "planstore", "pinned"), "*.json"))
        {
            (int code, string output, string error) = DiagnosticCatalogTests.Run(
                "plan", "validate", file,
                "--bucket", Path.GetFileNameWithoutExtension(file),
                "--masterdata", Path.Combine(s_world, "masterdata"));

            Assert.True(code == 0, output + error);
        }
    }

    /// <summary>
    /// 다리가 끊기면 농부는 강을 건너지 못하고, 정오 계획을 버리고 기본 행동으로 돌아간다.
    /// 다리가 있는 같은 회차가 대조군이다.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Bridge_DecidesWhetherTheNoonPlanSurvives(bool open)
    {
        await using NpcWorld world = await NpcWorld.OpenAsync(
            s_world, new WorldOptions { Npcs = 10, TimeScale = 60, InitialHour = 10 });

        var village = new Village(world.Catalog) { BridgeOpen = open };
        var bridge = new NpcBridge(world, village, secondsPerTick: 6);
        Character farmer = village.Characters.Values.First(c => c.Npc.Job == "farmer");
        var refusals = new List<ActionFailReason>();
        bool followed = false;
        bool abandoned = false;
        bool harvested = false;

        bridge.OnRefused = (who, _, reason) =>
        {
            if (who == farmer && followed && !abandoned)
            {
                refusals.Add(reason);
            }
        };

        // 10시부터 13시 반까지. 정오 계획은 11시에 시작한다.
        for (long tick = 1; tick <= 2_100; tick++)
        {
            bridge.Update(new Tick(tick));

            NpcStatus status = world.Inspect(farmer.Npc.Id);
            followed |= status.Goal == "noon_harvest_and_sell";
            abandoned |= followed && status.OnDefaultPlan;
            harvested |= followed && village.IsAt(farmer, "field");
        }

        Assert.True(followed);
        Assert.Equal(open, harvested);
        Assert.Equal(!open, abandoned);
        Assert.Equal(open, refusals.Count == 0);
        Assert.All(refusals, r => Assert.Equal(ActionFailReason.Unreachable, r));
    }
}
