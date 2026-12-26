using Npc.Contracts;
using Npc.Sdk;

namespace Npc.Tests.Sdk;

/// <summary>공개 API 가 게임에 약속하는 것 (V2-202). 연동 계약의 정상·위반 쌍은 따로 있다.</summary>
public sealed class NpcWorldTests
{
    /// <summary>이름으로 찾은 번호가 명령에 실리는 번호와 같다.</summary>
    [Fact]
    public async Task Catalog_NamesResolveToTheIdsOnTheCommands()
    {
        await using NpcWorld world = await OpenAsync();

        NpcInfo farmer = world.Catalog.Npc("farmer_01");
        world.PublishTick(new Tick(1));
        NpcCommand first = ReadAll(world).First(c => c.Npc == farmer.Id);

        Assert.Equal("farmer", world.Catalog.Npc(first.Npc).Job);
        Assert.Equal("field", world.Catalog.Place(first.TargetPoi).Kind);
        Assert.Contains(farmer.Inventory, s => world.Catalog.Item(s.Item).Name == "hoe");
        Assert.Throws<KeyNotFoundException>(() => world.Catalog.Npc("farmer_99"));
    }

    /// <summary>적게 뽑아 열어도 같은 NPC 는 같은 이름이다. 게임의 저장 파일이 이름을 적기 때문이다.</summary>
    [Fact]
    public async Task Catalog_NamesDoNotDependOnHowManyNpcsAreOpened()
    {
        await using NpcWorld all = await OpenAsync();
        await using NpcWorld some = await OpenAsync(new WorldOptions { Npcs = 7 });

        Assert.Equal(7, some.Catalog.Npcs.Length);
        Assert.All(some.Catalog.Npcs, npc => Assert.Equal(npc.Name, all.Catalog.Npc(npc.Id).Name));
    }

    /// <summary>
    /// 런타임 안에서 터질 값을 부른 자리에서 막고, 묶음에 틀린 것이 있으면 앞의 것도 싣지 않는다.
    /// </summary>
    [Fact]
    public async Task SubmitEvents_RejectsABadBatchAsAWhole()
    {
        await using NpcWorld world = await OpenAsync();
        NpcId npc = world.Catalog.Npcs[0].Id;
        GameEvent good = Fact(GameEventKind.NpcVitalsChanged, npc) with { Hp = 10, Stamina = 10 };

        Assert.Throws<ArgumentException>(() => world.SubmitEvents(
            [good, Fact(GameEventKind.NpcArrived, npc) with { Poi = new PoiId(9_999) }]));
        Assert.Throws<ArgumentException>(() => world.SubmitEvents([good, Fact(GameEventKind.TickSync, default)]));

        world.PublishTick(new Tick(1));

        // 남은 것은 틱 통보 한 건뿐이다.
        Assert.Equal(1, world.Diagnostics.EventsApplied);
    }

    /// <summary>처음에 없는 NPC 는 나타났다고 알리기 전까지 명령을 내지 않는다.</summary>
    [Fact]
    public async Task Spawned_FalseWaitsForTheGame()
    {
        await using NpcWorld world = await OpenAsync(new WorldOptions { Spawned = false });
        NpcInfo npc = world.Catalog.Npcs[0];

        world.PublishTick(new Tick(1));
        Assert.Empty(ReadAll(world));
        Assert.Equal(NpcActivity.Absent, world.Inspect(npc.Id).Activity);

        world.ReportSpawned(npc.Id, npc.Position, npc.Home);
        world.PublishTick(new Tick(2));
        Assert.All(ReadAll(world), c => Assert.Equal(npc.Id, c.Npc));

        world.ReportDespawned(npc.Id);
        world.PublishTick(new Tick(200));
        Assert.Empty(ReadAll(world));
    }

    /// <summary>자유 주행은 기다리지 않을 뿐, 알린 틱은 전부 돈다.</summary>
    [Fact]
    public async Task FreeRun_EveryPublishedTickIsEventuallyRun()
    {
        NpcWorld world = await OpenAsync(new WorldOptions { TickMode = TickMode.FreeRun });

        for (long tick = 1; tick <= 50; tick++)
        {
            world.PublishTick(new Tick(tick));
        }

        await world.DisposeAsync();

        Assert.Equal(50, world.Diagnostics.LastCommittedTick);
        Assert.Equal(WorldState.Stopped, world.State);
        Assert.Throws<ObjectDisposedException>(() => world.PublishTick(new Tick(51)));
    }

    /// <summary>못 여는 이유가 SDK 예외 한 가지로 나오고 할 일을 말한다.</summary>
    [Fact]
    public async Task Open_FailuresAreOneExceptionThatSaysWhatToDo()
    {
        string empty = Directory.CreateTempSubdirectory("npc-sdk").FullName;

        try
        {
            await Assert.ThrowsAsync<NpcWorldException>(() => NpcWorld.OpenAsync(empty));
            await Assert.ThrowsAsync<NpcWorldException>(() => OpenAsync(new WorldOptions { Npcs = 100_000 }));

            File.WriteAllText(Path.Combine(empty, "world.json"), "{}");
            NpcWorldException e = await Assert.ThrowsAsync<NpcWorldException>(() => NpcWorld.OpenAsync(empty));

            Assert.Contains("npc world build", e.Message);
        }
        finally
        {
            Directory.Delete(empty, recursive: true);
        }
    }

    private static Task<NpcWorld> OpenAsync(WorldOptions? options = null) =>
        NpcWorld.OpenAsync(TestPaths.At("samples", "worlds", "minimal"), options);

    private static GameEvent Fact(GameEventKind kind, NpcId npc) =>
        new() { Kind = kind, Sequence = 0, OccurredAt = default, Npc = npc };

    private static List<NpcCommand> ReadAll(NpcWorld world)
    {
        var commands = new List<NpcCommand>();
        var buffer = new NpcCommand[16];

        while (world.TryReadCommands(buffer, out int count))
        {
            commands.AddRange(buffer.AsSpan(0, count));
        }

        return commands;
    }
}
