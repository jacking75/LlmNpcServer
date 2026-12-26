using Npc.Contracts;
using Npc.Core;
using Npc.Host;
using Npc.MasterData;
using Npc.MasterData.Scenarios;
using Npc.Sim;
using Npc.Tests.Sim;

namespace Npc.Tests.Scenarios;

/// <summary>시나리오 형식과 대역에게 거는 조건.</summary>
public sealed class ScenarioScriptTests
{
    private static readonly MasterDataSet s_data = MasterDataLoader.Load(TestPaths.MasterData);

    /// <summary>
    /// 오타 난 줄은 조용히 지나가지 않는다. 지나가면 걸리지 않은 조건이나 사라진 기대가 통과로 세어진다.
    /// </summary>
    [Theory]
    [InlineData("""{"at_tick": 1, "sim": "ClosePlace", "palce": "market"}""", "palce")]
    [InlineData("""{"at_tick": 1, "sim": "ClosePlace"}""", "ClosePlace 에는 place")]
    [InlineData("""{"at_tick": 1, "sim": "ClosePlace", "place": "market", "reason": "Rejected"}""", "reason")]
    [InlineData("""{"at_tick": 1, "sim": "ClosePlace", "place": "market", "untill_tick": 9}""", "untill_tick")]
    [InlineData("""{"at_tick": 1, "sim": "ClosePlace", "place": "no_such_place"}""", "no_such_place")]
    [InlineData("""{"at_tick": 9, "sim": "ClosePlace", "place": "market", "until_tick": 9}""", "until_tick")]
    [InlineData("""{"at_tick": 1, "sim": "FailCommand", "command": "MoveTo", "reason": "TargetDead"}""", "TargetDead")]
    [InlineData("""{"expect": "Event", "event": "NpcActionFaild"}""", "NpcActionFaild")]
    [InlineData("""{"expect": "NpcAt", "npc": "farmer"}""", "place")]
    [InlineData("""{"expect": "Decision", "decision": "PlanSwap", "from_tick": 9, "to_tick": 3}""", "시작 틱")]
    [InlineData("""{"expect_nt": "NpcAt", "place": "market"}""", "expect_nt")]
    [InlineData("""{"control": "positive"}""", "negative")]
    [InlineData("""{"at_tick": 1, "world": "CloseRoute"}""", "target")]
    [InlineData("""{"at_tick": 1, "sim": "ClosePlace", "place": "market", "expect": "NpcAt"}""", "하나만")]
    public void Script_RejectsMistakeWithLineNumber(string line, string expected)
    {
        var problems = new List<ScenarioProblem>();

        ScenarioScript.Read(["""{"_comment": "메모"}""", "", line], s_data, problems);

        ScenarioProblem problem = Assert.Single(problems);
        Assert.Equal(3, problem.Line);
        Assert.Contains(expected, problem.Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// 닫힌 장소로 가는 이동은 이미 있는 실패 사유로 돌아온다. 구간은 명령을 <b>낸</b> 틱으로 잰다 —
    /// 적용 틱으로 재면 링크 지연에 따라 경계가 움직인다.
    /// </summary>
    [Theory]
    [InlineData(99, false)]
    [InlineData(100, true)]
    [InlineData(199, true)]
    [InlineData(200, false)]
    public void Sim_ClosedPlaceRefusesOnlyInsideWindow(long issuedAt, bool refused)
    {
        PoiId market = s_data.Pois.OfSubtype("market_stall")[0];
        SimWorld world = SimWorldTests.NewWorld(1);
        ScenarioRunner scenario = ScenarioRunner.Parse(
            ["""{"at_tick": 100, "sim": "ClosePlace", "place": "market", "until_tick": 200}"""], s_data);

        NpcCommand spawn = Command(NpcCommandKind.Spawn, default, 1);
        world.ApplyCommand(in spawn, new Tick(1));

        // 조건을 미리 걸어 두고 구간만 본다.
        scenario.Tick(new Tick(100), world);

        NpcCommand move = Command(NpcCommandKind.MoveTo, market, issuedAt);
        world.ApplyCommand(in move, new Tick(issuedAt));

        List<GameEvent> events = SimWorldTests.Drain(world);

        // 이동 시뮬을 붙이지 않은 대역이라 조건에 걸리지 않은 이동은 다른 사유로 거절된다.
        Assert.Equal(refused, events.Any(e =>
            e.Kind == GameEventKind.NpcActionFailed
            && e.Code == (byte)ActionFailReason.Unreachable
            && e.Correlation.Value == issuedAt));
    }

    /// <summary>
    /// 되살린 회차는 지난 줄을 건너뛰지만, 아직 구간 안인 조건까지 버리면 닫아 둔 시장이 조용히 열린다.
    /// </summary>
    [Fact]
    public void Sim_ConditionSurvivesSkippingPastItsLine()
    {
        PoiId market = s_data.Pois.OfSubtype("market_stall")[0];
        SimWorld world = SimWorldTests.NewWorld(1);
        ScenarioRunner scenario = ScenarioRunner.Parse(
            ["""{"at_tick": 100, "sim": "ClosePlace", "place": "market"}"""], s_data);

        NpcCommand spawn = Command(NpcCommandKind.Spawn, default, 1);
        world.ApplyCommand(in spawn, new Tick(1));

        scenario.SkipTo(new Tick(150));
        scenario.Tick(new Tick(151), world);

        NpcCommand move = Command(NpcCommandKind.MoveTo, market, 151);
        world.ApplyCommand(in move, new Tick(151));

        Assert.Contains(SimWorldTests.Drain(world), e =>
            e.Kind == GameEventKind.NpcActionFailed && e.Code == (byte)ActionFailReason.Unreachable);
    }

    /// <summary>독립 세계의 지시는 끝나는 틱에 끄는 줄을 하나 더 만든다. 없으면 끊은 공급이 돌아오지 않는다.</summary>
    [Fact]
    public void Script_WorldDirectiveEndsAtUntilTick()
    {
        ScenarioScript script = ScenarioScript.Parse(
            ["""{"at_tick": 2880, "world": "CloseRoute", "target": "farm_road", "until_tick": 5760}"""], s_data);

        Assert.Equal([2880L, 5760L], script.Steps.Select(s => s.AtTick));
        Assert.Equal(new WorldDirective("CloseRoute", "farm_road", On: true), script.Steps[0].World);
        Assert.Equal(new WorldDirective("CloseRoute", "farm_road", On: false), script.Steps[1].World);
    }

    /// <summary>막힌 길은 양방향이고, 다른 길로 가는 이동은 그대로 둔다.</summary>
    [Fact]
    public void Sim_BlockedRouteIsTwoWayAndLeavesOtherRoutesOpen()
    {
        ScenarioSim route = ScenarioScript.Parse(
            ["""{"at_tick": 0, "sim": "BlockRoute", "from": "house", "to": "market"}"""], s_data).Steps[0].Sim!;

        PoiId house = s_data.Pois.OfSubtype("house")[0];
        PoiId market = s_data.Pois.OfSubtype("market_stall")[0];
        PoiId smithy = s_data.Pois.OfSubtype("smithy")[0];

        Assert.Equal(ActionFailReason.Unreachable, route.Refuses(NpcCommandKind.MoveTo, market, house, 5));
        Assert.Equal(ActionFailReason.Unreachable, route.Refuses(NpcCommandKind.MoveTo, house, market, 5));
        Assert.Null(route.Refuses(NpcCommandKind.MoveTo, smithy, house, 5));
        Assert.Null(route.Refuses(NpcCommandKind.MoveTo, market, smithy, 5));
    }

    /// <summary>
    /// 실제 게임서버에 붙인 회차에서 <c>sim</c> 은 걸 상대가 없다. 조용히 지나가면 닫지 않은 시장을
    /// 닫았다고 믿게 된다.
    /// </summary>
    [Theory]
    [InlineData(LinkKind.Tcp, false)]
    [InlineData(LinkKind.Loopback, true)]
    [InlineData(LinkKind.Record, true)]
    [InlineData(LinkKind.Replay, true)]
    public void Guard_BlocksSimLinesWithoutBuiltInGame(LinkKind link, bool allowed)
    {
        string path = Path.Combine(Path.GetTempPath(), $"npc-guard-{Environment.ProcessId}-{link}.jsonl");
        File.WriteAllText(path, """{"at_tick": 10, "sim": "ClosePlace", "place": "market"}""");

        try
        {
            var options = new HostOptions { Link = link, Scenario = path, TimeScale = 600 };

            Assert.Equal(allowed, ScenarioGuard.TryCheck(options, out _, out string? error));
            Assert.Equal(allowed, error is null);
        }
        finally
        {
            File.Delete(path);
        }
    }

    /// <summary>독립 세계의 지시는 받을 세계가 있어야 한다. 없으면 기동하지 않는다.</summary>
    [Theory]
    [InlineData(null, false)]
    [InlineData("world.sim.json", true)]
    public void Guard_WorldLinesNeedTheStandaloneWorld(string? world, bool allowed)
    {
        string path = WriteDirective();

        try
        {
            var options = new HostOptions { Scenario = path, TimeScale = 600, World = world };

            Assert.Equal(allowed, ScenarioGuard.TryCheck(options, out _, out _));
        }
        finally
        {
            File.Delete(path);
        }
    }

    /// <summary>
    /// 틱을 미는 쪽이 죽으면 회차가 끝난다. 틱 루프가 오지 않을 틱을 기다리며 멎어 있던 적이 있다 —
    /// 서버는 살아 있는데 아무 일도 하지 않고, 그것을 기다리는 <c>world test</c> 도 끝나지 않았다.
    /// </summary>
    [Fact]
    public async Task Host_EndsWhenTheTickPumpFails()
    {
        string path = WriteDirective();

        try
        {
            // 기동 검사를 거치지 않고 만들어 회차 도중에 던지게 한다.
            await using NpcHost host = NpcHost.Create(
                new HostOptions
                {
                    MasterData = TestPaths.MasterData,
                    Scenario = path,
                    Npcs = 20,
                    TimeScale = 600,
                    Days = 1,
                    MaxSpeed = true,
                },
                TextWriter.Null);

            await Assert.ThrowsAsync<InvalidOperationException>(
                () => host.RunAsync(CancellationToken.None).WaitAsync(TimeSpan.FromMinutes(1)));
        }
        finally
        {
            File.Delete(path);
        }
    }

    /// <summary>
    /// 한 프로세스의 두 호스트는 시나리오의 상태를 나눠 갖지 않는다. 시나리오를 주지 않은 호스트들이 빈 시나리오
    /// 하나를 같이 써서, 한쪽의 틱이 다른 쪽의 목록을 고치는 순간 틱을 미는 스레드가 죽고 회차가 멎은 적이 있다.
    /// </summary>
    [Fact]
    public async Task Hosts_DoNotShareScenarioState()
    {
        var options = new HostOptions { MasterData = TestPaths.MasterData, Npcs = 20, TimeScale = 600, Days = 1, MaxSpeed = true };
        await using NpcHost cut = NpcHost.Create(options, TextWriter.Null);
        await using NpcHost other = NpcHost.Create(options, TextWriter.Null);

        cut.Switches.Fire(KillSwitchTarget.T2);

        Assert.True(cut.Switches.IsDisabled(KillSwitchTarget.T2));
        Assert.False(other.Switches.IsDisabled(KillSwitchTarget.T2));
    }

    private static string WriteDirective()
    {
        string path = Path.Combine(Path.GetTempPath(), $"npc-directive-{Guid.NewGuid():N}.jsonl");
        File.WriteAllText(path, """{"at_tick": 10, "world": "CloseRoute", "target": "farm_road"}""");

        return path;
    }

    private static NpcCommand Command(NpcCommandKind kind, PoiId target, long issuedAt) => new()
    {
        Kind = kind,
        Npc = new NpcId(1),
        IssuedAt = new Tick(issuedAt),
        Correlation = new CorrelationId((uint)issuedAt),
        Priority = CommandPriority.Normal,
        TargetPoi = target,
    };
}
