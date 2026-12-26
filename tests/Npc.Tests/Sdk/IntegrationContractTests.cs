using System.Collections.Immutable;
using Npc.Conformance;
using Npc.Conformance.Checks;
using Npc.Contracts;
using Npc.Sdk;

namespace Npc.Tests.Sdk;

/// <summary>
/// 게임과 SDK 사이의 연동 계약 (V2-204). 항목마다 지키는 게임과 어기는 게임을 나란히 둔다 —
/// 어긴 쪽이 드러나지 않으면 지킨 쪽의 통과도 뜻이 없다.
///
/// 시간은 전부 틱이다. 잠금 보조라 <c>PublishTick</c> 이 돌아오면 그 틱이 끝나 있고, 벽시계를 기다릴 일이 없다.
/// </summary>
public sealed class IntegrationContractTests
{
    // ---------------------------------------------------------------- 틱

    /// <summary>프레임이 끊겨 틱을 건너뛰어도 사이의 틱을 다 돈다. 한 틱씩 온 것과 같은 명령이 나온다.</summary>
    [Fact]
    public async Task Tick_SkippedFramesGiveTheSameCommandsAsEveryFrame()
    {
        await using var everyFrame = await ScriptedGame.OpenAsync();
        await using var oneJump = await ScriptedGame.OpenAsync();

        for (long tick = 1; tick <= 300; tick++)
        {
            everyFrame.Tick(tick, Reply.None);
        }

        oneJump.Tick(300, Reply.None);

        Assert.NotEmpty(everyFrame.Commands);
        Assert.Equal(everyFrame.Commands, oneJump.Commands);
    }

    /// <summary>되감긴 틱은 부른 자리에서 막히고, 막힌 뒤에도 세계는 그대로 쓸 수 있다.</summary>
    [Fact]
    public async Task Tick_RewindIsRefusedAndRepeatIsANoOp()
    {
        await using var game = await ScriptedGame.OpenAsync();
        game.Tick(10, Reply.Done);

        Assert.Throws<ArgumentOutOfRangeException>(() => game.World.PublishTick(new Tick(9)));
        Assert.False(game.World.PublishTick(new Tick(10)));
        Assert.True(game.World.PublishTick(new Tick(11)));
        Assert.Equal(11, game.World.Diagnostics.LastCommittedTick);
    }

    // ---------------------------------------------------------------- 번호

    /// <summary>
    /// 다른 NPC 의 요청 번호로 답하면 어느 쪽의 일도 끝나지 않는다.
    /// 섞였는데 조용히 넘어가면 엉뚱한 NPC 가 도착한 것이 된다.
    /// </summary>
    [Fact]
    public async Task Ids_AnswerForAnotherNpcFinishesNothing()
    {
        await using var game = await ScriptedGame.OpenAsync();
        game.Tick(1, Reply.None);
        NpcCommand[] moves = [.. game.Commands.Where(c => c.Kind == NpcCommandKind.MoveTo).Take(2)];

        game.World.ReportDone(moves[0] with { Npc = moves[1].Npc });
        game.Tick(2, Reply.None);

        Assert.Equal(1, game.World.Diagnostics.StaleResponses);
        Assert.All(moves, m => Assert.Equal(NpcActivity.Waiting, game.World.Inspect(m.Npc).Activity));

        // 대조군 — 맞는 짝이면 둘 다 다음 행동으로 넘어간다.
        game.World.ReportDone(in moves[0]);
        game.World.ReportDone(in moves[1]);
        int before = game.Commands.Count;
        game.Tick(3, Reply.None);

        Assert.Equal(moves.Select(m => m.Npc).ToHashSet(), [.. game.Commands.Skip(before).Select(c => c.Npc)]);
    }

    // ---------------------------------------------------------------- 일시정지 · 재개

    /// <summary>멈춘 동안 틱을 안 알리면 NPC 의 시간도 멈춘다. 이어 가면 하던 일이 그대로 이어진다.</summary>
    [Fact]
    public async Task Pause_WithoutTicksCostsNothing()
    {
        await using var game = await ScriptedGame.OpenAsync();
        game.Tick(1, Reply.None);
        NpcCommand pending = game.Commands[0];

        // 멈춘 게임이 하는 일은 이것뿐이다 — 같은 틱을 되풀이하거나 아예 부르지 않는다.
        game.Tick(1, Reply.None);

        game.World.ReportDone(in pending);
        game.Tick(2, Reply.None);

        Assert.Equal(0, game.World.Diagnostics.Timeouts);
        Assert.Equal(0, game.World.Diagnostics.StaleResponses);
    }

    /// <summary>멈춘 시간만큼 틱을 건너뛰어 이어 가면, 기다리던 요청이 전부 시간 초과가 된다.</summary>
    [Fact]
    public async Task Pause_ResumedByJumpingTheClockTimesEverythingOut()
    {
        await using var game = await ScriptedGame.OpenAsync();
        game.Tick(1, Reply.None);
        NpcCommand pending = game.Commands[0];

        game.Tick(5_000, Reply.None);
        game.World.ReportDone(in pending);
        game.Tick(5_001, Reply.None);

        Assert.True(game.World.Diagnostics.Timeouts > 0);
        Assert.Equal(1, game.World.Diagnostics.StaleResponses);
    }

    // ---------------------------------------------------------------- 종료 · 이어하기

    /// <summary>요청이 남은 채로 닫아도 끝나고, 닫은 뒤의 호출은 조용히 사라지지 않는다.</summary>
    [Fact]
    public async Task Stop_WithPendingRequestsEndsCleanly()
    {
        ScriptedGame game = await ScriptedGame.OpenAsync();
        game.Tick(1, Reply.None);
        NpcCommand pending = game.Commands[0];

        await game.DisposeAsync();
        await game.DisposeAsync();

        Assert.Equal(WorldState.Stopped, game.World.State);
        Assert.Throws<ObjectDisposedException>(() => game.World.PublishTick(new Tick(2)));
        Assert.Throws<ObjectDisposedException>(() => game.World.ReportDone(in pending));
    }

    /// <summary>저장한 틱에서 이어 열면 그 다음 틱부터 돈다. 앞선 세계의 답은 새 세계에 통하지 않는다.</summary>
    [Fact]
    public async Task Resume_FromASavedTickDoesNotReplayThePast()
    {
        await using var game = await ScriptedGame.OpenAsync(new WorldOptions { StartTick = 5_000 });

        Assert.Throws<ArgumentOutOfRangeException>(() => game.World.PublishTick(new Tick(4_999)));

        game.Tick(5_001, Reply.None);

        Assert.All(game.Commands, c => Assert.Equal(5_001, c.IssuedAt.Value));
        Assert.Equal(0, game.World.Diagnostics.Timeouts);
    }

    // ---------------------------------------------------------------- 낡은 응답 · 시간 초과

    /// <summary>답하지 않는 게임에서도 NPC 는 멈추지 않는다. 대신 시간 초과로 드러난다.</summary>
    [Fact]
    public async Task Timeout_SilentGameIsVisibleAndNpcsKeepMoving()
    {
        await using var answering = await ScriptedGame.OpenAsync();
        await using var silent = await ScriptedGame.OpenAsync();

        for (long tick = 1; tick <= 2_000; tick++)
        {
            answering.Tick(tick, Reply.Done);
            silent.Tick(tick, Reply.None);
        }

        Assert.Equal(0, answering.World.Diagnostics.Timeouts);
        Assert.True(silent.World.Diagnostics.Timeouts > 0);
        Assert.True(silent.Commands.Count > silent.World.Catalog.Npcs.Length, "한 번 막히고 끝났다.");

        Assert.Equal(Verdict.Pass, new CommandResponseCheck().Run(answering.Observe()).Verdict);
        Assert.Equal(Verdict.Fail, new CommandResponseCheck().Run(silent.Observe()).Verdict);
    }

    /// <summary>시간 초과 뒤에 온 답은 지금 하는 일을 끝내지 않는다.</summary>
    [Fact]
    public async Task Stale_LateAnswerDoesNotFinishTheCurrentRequest()
    {
        await using var game = await ScriptedGame.OpenAsync();
        game.Tick(1, Reply.None);
        NpcCommand first = game.Commands[0];
        long tick = 1;

        while (game.Commands.Count(c => c.Npc == first.Npc) < 2)
        {
            game.Tick(++tick, Reply.None);
        }

        game.World.ReportDone(in first);
        int before = game.Commands.Count(c => c.Npc == first.Npc);
        game.Tick(++tick, Reply.None);

        Assert.Equal(1, game.World.Diagnostics.StaleResponses);
        Assert.Equal(NpcActivity.Waiting, game.World.Inspect(first.Npc).Activity);
        Assert.Equal(before, game.Commands.Count(c => c.Npc == first.Npc));
    }

    // ---------------------------------------------------------------- 중복

    /// <summary>
    /// 같은 답을 두 번 해도 한 번 한 것과 같다. 인벤토리까지 두 번 반영되면 NPC 는 없는 물건을 가진 줄 안다.
    /// </summary>
    [Fact]
    public async Task Duplicate_AnsweringTwiceEqualsAnsweringOnce()
    {
        await using var once = await ScriptedGame.OpenAsync();
        await using var twice = await ScriptedGame.OpenAsync();

        for (long tick = 1; tick <= 2_000; tick++)
        {
            once.Tick(tick, Reply.Done);
            twice.Tick(tick, Reply.DoneTwice);
        }

        int answered = twice.Commands.Count;
        once.Tick(2_001, Reply.None);
        twice.Tick(2_001, Reply.None);

        Assert.Contains(once.Commands, c => c.Kind == NpcCommandKind.InventoryChange);
        Assert.Equal(once.Commands, twice.Commands);

        // 중복은 사라지지 않고 세어진다.
        Assert.Equal(0, once.World.Diagnostics.StaleResponses);
        Assert.Equal(answered, twice.World.Diagnostics.StaleResponses);
    }

    // ---------------------------------------------------------------- 게임

    private enum Reply
    {
        None,
        Done,
        DoneTwice,
    }

    /// <summary>받은 명령에 정해진 방식으로만 답하는 게임. 주고받은 것을 전부 적어 둔다.</summary>
    private sealed class ScriptedGame(NpcWorld world) : IAsyncDisposable
    {
        private readonly NpcCommand[] _buffer = new NpcCommand[32];
        private readonly List<Observed> _answers = [];
        private long _tick;

        public NpcWorld World { get; } = world;

        public List<NpcCommand> Commands { get; } = [];

        public static async Task<ScriptedGame> OpenAsync(WorldOptions? options = null) =>
            new(await NpcWorld.OpenAsync(TestPaths.At("samples", "worlds", "minimal"), options));

        public void Tick(long tick, Reply reply)
        {
            _tick = tick;
            World.PublishTick(new Tick(tick));

            while (World.TryReadCommands(_buffer, out int count))
            {
                foreach (NpcCommand command in _buffer.AsSpan(0, count))
                {
                    Commands.Add(command);

                    for (int i = 0; i < (int)reply; i++)
                    {
                        World.ReportDone(in command);
                        Record(in command);
                    }
                }
            }
        }

        /// <summary>적합성 검사가 읽는 모양으로 옮긴다. TCP 게임서버에 쓰는 것과 같은 검사다.</summary>
        public Observation Observe() => new()
        {
            NpcCount = World.Catalog.Npcs.Length,
            Events = [.. _answers],
            Commands =
            [
                .. Commands.Select(c => new Issued(
                    c.Correlation, c.Kind, c.Npc, c.IssuedAt.Value, 300, c.TargetPoi.Value != 0)),
            ],
            LastTick = _tick,
        };

        public ValueTask DisposeAsync() => World.DisposeAsync();

        private void Record(in NpcCommand command)
        {
            CommandResponseSpec spec = CommandResponses.For(command.Kind);
            bool stroll = command.Kind == NpcCommandKind.MoveTo && command.TargetPoi.Value == 0;

            _answers.Add(new Observed(
                new GameEvent
                {
                    Kind = stroll ? spec.AlternativeSuccess!.Value : spec.Success,
                    Sequence = _answers.Count + 1,
                    OccurredAt = new Tick(_tick + 1),
                    Npc = command.Npc,
                    Correlation = command.Correlation,
                },
                0,
                0));
        }
    }
}
