using System.Collections.Immutable;
using System.Text.Json.Nodes;
using Npc.World;

namespace Npc.Tests.World;

/// <summary>V2-401 — 원장과 기록. 상태는 기록으로만 바뀌고, 규칙을 깨는 기록은 들어가지 않는다.</summary>
[Trait("Category", "Determinism")]
public sealed class WorldLedgerTests
{
    private static WorldRecord Next(Town town, params Posting[] postings) => new()
    {
        Seq = town.State.Seq + 1,
        Tick = town.Tick,
        Kind = RecordKind.Moved,
        Args = [0, 0, 0],
        Postings = [.. postings],
    };

    /// <summary>무엇을 어떤 순서로 해도 음수가 없고, 합계가 경계를 지난 양과 맞고, 예약이 보유를 넘지 않는다.</summary>
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void Riot_KeepsTheBooks(int seed)
    {
        // 일터가 비고 곳간이 남기는 몫이 없어야 운송도 난장판에 낀다.
        Town town = Town.Open(60, json =>
        {
            json["accounts"]![1]!["stock"] = new JsonObject();
            json["routes"]![0]!["keep"] = 0;
        });

        for (int day = 0; day < 3; day++)
        {
            town.Riot(seed + (day * 100), (int)town.Def.DayTicks / 2);
            Assert.Empty(town.State.CheckInvariants());
        }

        // 아무 일도 없었으면 위의 단언은 뜻이 없다.
        RecordKind[] expected =
            [RecordKind.WorkSettled, RecordKind.WorkFailed, RecordKind.TradeSettled, RecordKind.TradeFailed,
             RecordKind.Consumed, RecordKind.ShipmentArrived, RecordKind.Transferred, RecordKind.Shock];
        Assert.Empty(expected.Except(town.Journal.Select(r => r.Kind)));
    }

    /// <summary>저널만 재생해도, 저장했다 읽어도 같은 세계다. 그리고 같은 입력은 같은 세계다.</summary>
    [Fact]
    public void Journal_RebuildsTheSameWorld()
    {
        Town town = Town.Open(60);
        town.Riot(7, 2_000);

        var replayed = new WorldState(town.Def, town.State.Residents);

        foreach (WorldRecord record in town.Journal)
        {
            Assert.True(replayed.Apply(record));
        }

        Assert.Equal(town.State.Hash(), replayed.Hash());
        Assert.Equal(town.State.Hash(), WorldState.Load(town.Def, town.State.Residents, town.State.Save()).Hash());

        Town again = Town.Open(60), other = Town.Open(60);
        again.Riot(7, 2_000);
        other.Riot(8, 2_000);

        Assert.Equal(town.State.Hash(), again.State.Hash());
        Assert.NotEqual(town.State.Hash(), other.State.Hash());
    }

    /// <summary>되살린 세계가 이어서도 같은 길을 간다. 저장에서 빠진 상태가 있으면 여기서 갈라진다.</summary>
    [Fact]
    public void RestoredWorld_ContinuesTheSameWay()
    {
        Town town = Town.Open(60);
        town.Riot(7, 1_000);

        Town copy = Town.Resume(WorldState.Load(town.Def, town.State.Residents, town.State.Save()));
        Town live = Town.Resume(town.State);
        copy.Riot(9, 1_000);
        live.Riot(9, 1_000);

        Assert.Equal(live.State.Hash(), copy.State.Hash());
    }

    [Fact]
    public void Apply_IgnoresWhatItHasSeenAndRefusesAGap()
    {
        Town town = Town.Open(60);
        town.Riot(3, 200);
        string hash = town.State.Hash();

        Assert.All(town.Journal, r => Assert.False(town.State.Apply(r)));
        Assert.Equal(hash, town.State.Hash());

        Assert.Throws<WorldInvariantException>(() => town.State.Apply(Next(town) with { Seq = town.State.Seq + 2 }));
        Assert.Equal(hash, town.State.Hash());
    }

    /// <summary>규칙을 깨는 기록은 던지고, 던진 뒤의 상태는 던지기 전과 같다.</summary>
    [Fact]
    public void Apply_RefusesWhatBreaksTheBooks()
    {
        Town town = Town.Open(60);
        int bread = town.Good("bread"), market = town.Account("market"), stock = town.State.Balance(market, bread);
        string hash = town.State.Hash();

        WorldRecord[] bad =
        [
            Next(town, new Posting(0, bread, 1)),                                                    // 어디서 났는지 없다
            Next(town, new Posting(market, bread, -stock - 1), new Posting(0, bread, stock + 1)),    // 가진 것보다 많다
            Next(town, new Posting(town.State.AccountCount, bread, 1), new Posting(market, bread, -1)),
            Next(town) with { Kind = RecordKind.TradeReserved, Actor = 0, Correlation = 1, Holds = [new Posting(market, bread, stock + 1)] },
            Next(town) with { Tick = -1 },
        ];

        foreach (WorldRecord record in bad)
        {
            Assert.Throws<WorldInvariantException>(() => town.State.Apply(record));
            Assert.Equal(hash, town.State.Hash());
        }

        // 대조 — 가진 만큼 옮기는 것은 된다.
        Assert.True(town.State.Apply(Next(town, new Posting(market, bread, -stock), new Posting(0, bread, stock))));
    }

    /// <summary>검사기 자체의 시험. 한 칸만 바꾼 본문을 규칙이 잡아야 한다.</summary>
    [Fact]
    public void Load_RefusesATamperedBalance()
    {
        Town town = Town.Open(60);
        byte[] body = town.State.Save();
        int caught = 0;

        // 형식 머리말과 순번 뒤에 잔액이 이어진다. 어느 칸이든 하나를 늘리면 합이 어긋난다.
        for (int at = 12; at < 40; at++)
        {
            byte[] tampered = [.. body];
            tampered[at] ^= 0x02;
            caught += Record.Exception(() => WorldState.Load(town.Def, town.State.Residents, tampered)) is InvalidDataException ? 1 : 0;
        }

        Assert.Equal(28, caught);
    }

    // ── 작업 ─────────────────────────────────────────────────────

    /// <summary>재료는 시작할 때 묶이고 끝날 때 빠진다. 중간에 떠나면 재료도 산출물도 없던 일이다.</summary>
    [Fact]
    public void Work_TakesMaterialsOnlyWhenItFinishes()
    {
        Town town = Town.Open(100);
        int baker = town.Who("baker"), flour = town.Good("flour"), wheat = town.Good("wheat"), shop = town.Account("bakery");
        town.Go(baker, "bakery");
        int wheatBefore = town.State.Balance(shop, wheat), flourBefore = town.State.Balance(baker, flour);

        town.Begin(baker, "flour", 3, out int granted);
        Assert.Equal(3, granted);
        Assert.Equal(wheatBefore, town.State.Balance(shop, wheat));
        Assert.True(town.State.Available(shop, wheat) < wheatBefore);

        town.Engine.Abandon(baker, town.Tick);
        Assert.Equal(wheatBefore, town.State.Available(shop, wheat));
        Assert.Equal(flourBefore, town.State.Balance(baker, flour));

        uint second = town.Begin(baker, "flour", 3, out _);
        town.Engine.FinishWork(baker, second, town.Tick);
        int made = town.State.Balance(baker, flour) - flourBefore;
        Assert.True(made > 0);

        // 같은 완료가 두 번 와도 한 번만 생긴다.
        town.Engine.FinishWork(baker, second, town.Tick);
        Assert.Equal(made, town.State.Balance(baker, flour) - flourBefore);
        Assert.Empty(town.State.CheckInvariants());
    }

    [Fact]
    public void Work_NeedsTheRightPlaceAndMaterials()
    {
        Town town = Town.Open(100);
        int baker = town.Who("baker"), villager = town.Who("villager");

        // 집에서는 빻을 밀이 없다.
        town.Begin(baker, "flour", 1, out int atHome);
        Assert.Equal(0, atHome);

        // 밀밭이 아닌 곳에서 밀을 거둘 수 없다.
        town.Go(villager, "market");
        town.Begin(villager, "wheat", 1, out int atMarket);
        Assert.Equal(0, atMarket);

        town.Go(villager, "wheat_farm");
        town.Begin(villager, "wheat", 1, out int atFarm);
        Assert.Equal(1, atFarm);

        ImmutableArray<Outcome> failures =
            [.. town.Collect().Where(r => r.Kind == RecordKind.WorkFailed).SelectMany(r => r.Outbox)];
        Assert.Equal(2, failures.Length);
        Assert.All(failures, f => Assert.Equal(OutcomeKind.Failed, f.Kind));
    }
}
