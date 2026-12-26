using Npc.Contracts;
using Npc.Hosting;
using Npc.MasterData;

namespace Npc.Tests.Hosting;

/// <summary>인프로세스 경로도 서비스와 같은 루프 계약을 지키는가 (V2-201).</summary>
public sealed class InProcessSessionTests
{
    /// <summary>같은 입력이면 같은 명령이 같은 순서로 나온다. 잠금 보조가 루프백과 같은 등급이라는 뜻이다 (D6).</summary>
    [Fact]
    public async Task Lockstep_SameInputGivesTheSameCommandStream()
    {
        List<NpcCommand> first = await PlayDayAsync();
        List<NpcCommand> second = await PlayDayAsync();

        Assert.NotEmpty(first);
        Assert.Equal(first, second);
    }

    /// <summary>잠금 보조면 그 틱의 명령이 돌아온 자리에서 바로 읽힌다.</summary>
    [Fact]
    public async Task Lockstep_CommandsOfTheTickAreReadableOnReturn()
    {
        await using var session = new InProcessSession(Core());

        session.Publish(new Tick(1), waitForCommit: true);

        Assert.True(session.TryRead(out NpcCommand command));
        Assert.Equal(1, command.IssuedAt.Value);
    }

    /// <summary>
    /// 한 프로세스의 두 세계는 킬 스위치를 나눠 쓰지 않는다.
    /// 기본값이 프로세스에 하나뿐인 객체라, 한 세계를 끊으면 옆 세계도 끊겼다.
    /// </summary>
    [Fact]
    public void KillSwitch_StopsOnlyItsOwnWorld()
    {
        NpcRuntimeCore one = Core();
        NpcRuntimeCore other = Core();

        one.Plans.Switches.Fire(Npc.Core.KillSwitchTarget.PlanStore);

        Assert.True(one.Plans.Switches.AnyFired);
        Assert.False(other.Plans.Switches.AnyFired);
    }

    /// <summary>
    /// 시간대 경계를 게임이 따로 알리지 않아도 근무 플래그가 바뀐다.
    /// 안 바뀌면 위병이 첫 시간대의 근무 상태로 하루를 보내고 아무 오류가 없다.
    /// </summary>
    [Fact]
    public async Task TimeOfDay_FollowsTheTickWithoutTheGameSayingSo()
    {
        NpcRuntimeCore core = Core();
        await using var session = new InProcessSession(core);

        session.Publish(new Tick(1), waitForCommit: true);
        Npc.Core.WorldFlags dawn = core.Store.Flags[0];

        // 배속 600 — 게임 하루가 1,440틱이고 06시에 시작한다. 960틱 뒤는 22시다.
        session.Publish(new Tick(960), waitForCommit: true);

        Assert.Equal((Npc.Core.WorldFlags)0, dawn & Npc.Core.WorldFlags.IsNight);
        Assert.NotEqual((Npc.Core.WorldFlags)0, core.Store.Flags[0] & Npc.Core.WorldFlags.IsNight);
    }

    /// <summary>이어 하는 게임은 지난 틱을 다시 돌지 않고, 시각은 그 틱의 것이다.</summary>
    [Fact]
    public async Task StartTick_ResumesAtThatTimeWithoutReplayingThePast()
    {
        NpcRuntimeCore core = Core(startTick: 960);
        await using var session = new InProcessSession(core);

        session.Publish(new Tick(961), waitForCommit: true);

        Assert.Equal(1, session.Loop.TicksProcessed);
        Assert.Equal(22, core.Clock.GameHour);
        Assert.Throws<ArgumentOutOfRangeException>(() => session.Publish(new Tick(960), waitForCommit: true));
    }

    private static async Task<List<NpcCommand>> PlayDayAsync()
    {
        await using var session = new InProcessSession(Core());
        var commands = new List<NpcCommand>();

        for (long tick = 1; tick <= 400; tick++)
        {
            session.Publish(new Tick(tick), waitForCommit: true);

            while (session.TryRead(out NpcCommand command))
            {
                commands.Add(command);
                session.Submit(Answer(in command));
            }
        }

        return commands;
    }

    /// <summary>모든 요청을 바로 들어주는 게임.</summary>
    private static GameEvent Answer(in NpcCommand command)
    {
        CommandResponseSpec spec = CommandResponses.For(command.Kind);
        bool toPoi = command.TargetPoi.Value != 0;

        return new GameEvent
        {
            Kind = command.Kind == NpcCommandKind.MoveTo && !toPoi ? spec.AlternativeSuccess!.Value : spec.Success,
            Sequence = 0,
            OccurredAt = default,
            Npc = command.Npc,
            Correlation = command.Correlation,
            Poi = command.TargetPoi,
            Item = command.Item,
            Amount = command.Amount,
        };
    }

    private static NpcRuntimeCore Core(long startTick = 0)
    {
        WorldSource source = WorldSource.Locate(TestPaths.At("samples", "worlds", "minimal"));
        MasterDataSet data = MasterDataLoader.Load(source.MasterData);
        NpcInstanceTable instances = NpcInstanceTable.Load(
            Path.Combine(source.MasterData, "npc_instances.json"), data);

        return NpcRuntimeCore.Build(
            data,
            RosterPlan.Select(new RosterRequest { Npcs = 20 }, data, instances, TextWriter.Null),
            PlanStoreBoot.Load(new PlanStoreRequest(), data, TextWriter.Null),
            new RuntimeCoreOptions { TimeScale = 600, StartTick = startTick });
    }
}
