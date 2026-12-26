using System.Text.Json.Nodes;
using Npc.World;

namespace Npc.Tests.World;

/// <summary>V2-503 — 역사에는 일어난 일만 있고, 기록만 있으면 똑같이 다시 나온다.</summary>
[Trait("Category", "Determinism")]
public sealed class WorldHistoryTests
{
    /// <summary>모든 줄이 저널의 한 기록을 가리키고, 그 기록은 같은 틱의 같은 일이다.</summary>
    [Fact]
    public void Entries_PointAtTheRecordThatHappened()
    {
        // 목표 재고를 낮춰 품절과 회복이 이 짧은 회차 안에 다 나오게 한다.
        Town town = Town.Open(60, json =>
        {
            foreach (JsonNode? good in json["markets"]!.AsArray().SelectMany(m => m!["goods"]!.AsArray()))
            {
                good!["targetStock"] = 40;
            }
        });
        town.Riot(5, 4_000);
        Dictionary<long, WorldRecord> journal = town.Journal.ToDictionary(r => r.Seq);

        Assert.All(town.State.History, entry =>
        {
            WorldRecord cause = journal[entry.Cause];
            Assert.Equal(cause.Tick, entry.Tick);
            RecordKind[] allowed = entry.Kind switch
            {
                HistoryKind.Stopped or HistoryKind.Resumed => [RecordKind.Shock],
                HistoryKind.PriceHigh or HistoryKind.PriceNormal => [RecordKind.PeriodClosed],
                HistoryKind.Helped => [RecordKind.Helped],
                HistoryKind.Befriended => [RecordKind.Talked, RecordKind.TradeSettled, RecordKind.Helped],
                HistoryKind.DayPassed => [RecordKind.DayClosed],
                _ => [cause.Kind],
            };
            Assert.Contains(cause.Kind, allowed);
        });

        // 아무 일도 없었으면 위의 단언은 뜻이 없다.
        HistoryKind[] expected =
            [HistoryKind.Stopped, HistoryKind.Resumed, HistoryKind.Stockout, HistoryKind.Restocked, HistoryKind.Befriended,
             HistoryKind.DayPassed];
        Assert.Empty(expected.Except(town.State.History.Select(h => h.Kind)));
    }

    /// <summary>
    /// 저널을 다시 재생하거나 중간의 스냅숏에서 이어도 역사·관계·기억이 같다. 대조 — 다른 하루는 다른 역사다.
    /// </summary>
    [Fact]
    public void Replay_WritesTheSameHistory()
    {
        Town town = Town.Open(60);
        town.Riot(7, 2_000);
        byte[] middle = town.State.Save();
        int at = town.Journal.Count;
        town.Riot(9, 2_000);

        var replayed = new WorldState(town.Def, town.State.Residents);
        var resumed = WorldState.Load(town.Def, town.State.Residents, middle);

        foreach ((WorldRecord record, int i) in town.Journal.Select((r, i) => (r, i)))
        {
            replayed.Apply(record);

            if (i >= at)
            {
                resumed.Apply(record);
            }
        }

        foreach (WorldState other in (WorldState[])[replayed, resumed])
        {
            Assert.Equal(town.State.History, other.History);
            Assert.Equal(town.State.HistoryHash, other.HistoryHash);
            Assert.Equal(town.State.Hash(), other.Hash());

            for (int i = 0; i < 60; i++)
            {
                Assert.Equal(town.State.RelationsOf(i), other.RelationsOf(i));
                Assert.Equal(town.State.MemoriesOf(i), other.MemoriesOf(i));
            }
        }

        Town different = Town.Open(60);
        different.Riot(7, 2_000);
        different.Riot(10, 2_000);
        Assert.NotEqual(town.State.HistoryHash, different.State.HistoryHash);
    }

    /// <summary>오래 돌아도 들고 있는 줄 수는 상한이다. 버린 줄도 해시에는 남아 있어 앞을 고친 역사와 갈린다.</summary>
    [Fact]
    public void History_IsBoundedButTheHashCoversAll()
    {
        Town town = Town.Open(20), other = Town.Open(20);
        other.Engine.Shock(ShockKind.Source, 0, on: true, 0);
        other.Engine.Shock(ShockKind.Source, 0, on: false, 0);

        foreach (Town t in (Town[])[town, other])
        {
            for (int i = 0; i <= WorldState.HistoryLimit; i++)
            {
                t.Engine.Shock(ShockKind.Route, 0, on: i % 2 == 0, t.Tick);
            }
        }

        Assert.Equal(WorldState.HistoryLimit, town.State.History.Count);
        Assert.Equal(WorldState.HistoryLimit + 1, town.State.HistoryCount);
        Assert.NotEqual(town.State.HistoryHash, other.State.HistoryHash);
    }
}
