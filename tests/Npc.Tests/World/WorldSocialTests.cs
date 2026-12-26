using System.Text.Json.Nodes;
using Npc.Contracts;
using Npc.World;

namespace Npc.Tests.World;

/// <summary>
/// V2-501 · V2-502 — 관계와 기억은 일어난 일에서만 나오고, 크기에 상한과 기한이 있고, 고르는 것을 바꾼다.
/// </summary>
[Trait("Category", "Determinism")]
public sealed class WorldSocialTests
{
    private const int Coin = WorldDefinition.Currency;

    // ── 일어난 일만 ──────────────────────────────────────────────

    /// <summary>상대가 없는 말은 일어난 일이 아니다. 있으면 양쪽에 남고, 쉬는 시간 안의 되풀이는 세지 않는다.</summary>
    [Fact]
    public void Talk_CountsOnlyWhenSomeoneIsThere()
    {
        Town town = Town.Open(100);
        int a = town.Who("villager"), b = town.Who("villager", 1);
        town.Go(a, "temple");
        string before = town.State.Hash();

        Assert.False(town.Engine.Talk(a, profession: -1, town.Tick));
        Assert.Equal(before, town.State.Hash());

        town.Go(b, "temple");
        town.Step();
        Assert.True(town.Engine.Talk(a, profession: -1, town.Tick));
        int delta = town.Def.SocialRules.TalkDelta;
        Assert.Equal((delta, delta), (town.State.Affinity(a, b), town.State.Affinity(b, a)));
        Assert.Equal(b, town.State.MemoriesOf(a).Single().Other);

        Assert.False(town.Engine.Talk(a, profession: -1, town.Tick));
        Assert.Equal(delta, town.State.Affinity(a, b));

        town.StepTo(town.Tick + (town.Def.DayTicks * town.Def.SocialRules.TalkCooldownHours / 24));
        Assert.True(town.Engine.Talk(a, profession: -1, town.Tick));
        Assert.Equal(delta * 2, town.State.Affinity(a, b));
    }

    /// <summary>같은 기록을 다시 재생해도 관계가 두 번 오르지 않는다.</summary>
    [Fact]
    public void ReplayedRecord_ChangesNothing()
    {
        Town town = Town.Open(100);
        (int a, int b) = Pair(town, "temple");
        town.Engine.Talk(a, profession: -1, town.Tick);
        WorldRecord talked = town.Collect().Single();
        string hash = town.State.Hash();

        Assert.False(town.State.Apply(talked));
        Assert.Equal(hash, town.State.Hash());
        Assert.Equal(1, town.State.RelationsOf(a).Single(r => r.Other == b).Interactions);
    }

    /// <summary>예약만 하고 끊긴 거래는 일어난 일이 아니다. 확정된 거래만 사이를 바꾼다.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void CancelledTrade_LeavesNoRelation(bool cancelled)
    {
        Town town = Town.Open(100, json => json["accounts"]![2]!["stock"]!["bread"] = 0);
        (int buyer, int baker) = BuyerAndBaker(town);
        town.Change(buyer, "bread", 1);
        Assert.Equal(baker, town.Collect()[^1].Subject);

        if (cancelled)
        {
            town.Engine.Shock(ShockKind.Account, town.Account("market") - town.State.DeclaredAccount(0), on: true, town.Tick);
        }

        town.Step();
        Assert.Equal(cancelled ? 0 : town.Def.SocialRules.TradeDelta, town.State.Affinity(buyer, baker));
    }

    [Fact]
    public void SocialOff_RemembersNothing()
    {
        Town town = Town.Open(100, json =>
        {
            json["features"]!["social"] = false;
            json["accounts"]![2]!["stock"]!["bread"] = 0;
        });
        (int buyer, int baker) = BuyerAndBaker(town);
        town.Change(buyer, "bread", 1);
        town.Step();

        Assert.Equal(baker, town.Journal.Last(r => r.Kind == RecordKind.TradeSettled).Subject);
        Assert.False(town.Engine.Talk(buyer, profession: -1, town.Tick));
        Assert.Equal(0, town.State.RelationCount);
        Assert.Empty(town.State.MemoriesOf(buyer));
    }

    // ── 상한 · 기한 · 삭제 ───────────────────────────────────────

    /// <summary>다른 세력에게 한 일은 세력의 평판으로도 남는다. 말만 섞은 것, 같은 세력끼리의 일, 다시 재생한 기록은 아니다.</summary>
    [Fact]
    public void Reputation_MovesOnlyByDeedsAcrossFactions()
    {
        var town = Town.Resume(new WorldState(
            Town.Define(20), [.. Town.People(20).Select((r, i) => r with { Faction = i < 10 ? 0 : 1 })]));
        const int Mine = 0, Same = 1, Theirs = 19;

        Record(town, RecordKind.Talked, Mine, Theirs);
        Record(town, RecordKind.Helped, Mine, Same, town.Good("bread"), 1);
        Assert.Equal((0, 0), (town.State.Reputation(0, 1), town.State.Reputation(0, 0)));

        WorldRecord helped = Record(town, RecordKind.Helped, Mine, Theirs, town.Good("bread"), 1);
        Assert.Equal((1, 1), (town.State.Reputation(0, 1), town.State.Reputation(1, 0)));

        town.State.Apply(helped);
        Assert.Equal((1, 1), (town.State.Reputation(0, 1), town.State.Reputation(1, 0)));
    }

    /// <summary>몇을 만나든 줄 수가 상한을 넘지 않고, 밀려나는 것은 옅은 사이다.</summary>
    [Fact]
    public void Relations_AreCappedAndTheFaintestGoesFirst()
    {
        const int Cap = 3;
        Town town = Town.Open(100, json => json["social"] = new JsonObject { ["maxRelations"] = Cap, ["memoryCapacity"] = 4 });
        int me = town.Who("villager"), close = town.Who("villager", 1);

        foreach (int other in Enumerable.Range(1, 8).Select(n => town.Who("villager", n)))
        {
            Record(town, RecordKind.Talked, me, other);

            if (other == close)
            {
                Record(town, RecordKind.Talked, me, other);
            }
        }

        Assert.Equal(Cap, town.State.RelationsOf(me).Count);
        Assert.Contains(town.State.RelationsOf(me), r => r.Other == close);
        Assert.Equal(4, town.State.MemoriesOf(me).Count);
    }

    /// <summary>기한이 지난 사이는 하루가 끝날 때 사라진다. 그 사이에 다시 만난 것은 남는다.</summary>
    [Fact]
    public void Relations_ExpireUnlessRenewed()
    {
        Town town = Town.Open(100, json => json["social"] = new JsonObject { ["relationTtlDays"] = 3, ["memoryTtlDays"] = 1 });
        int me = town.Who("villager"), kept = town.Who("villager", 1), lost = town.Who("villager", 2);
        Record(town, RecordKind.Talked, me, kept);
        Record(town, RecordKind.Talked, me, lost);
        town.StepTo((town.Def.DayTicks * 2) + 1);
        Assert.Equal(2, town.State.RelationsOf(me).Count);
        Assert.Empty(town.State.MemoriesOf(me));

        Record(town, RecordKind.Talked, me, kept);
        town.StepTo(town.Def.DayTicks * 4);
        Assert.Equal([kept], town.State.RelationsOf(me).Select(r => r.Other));
        Assert.Equal(0, town.State.Affinity(lost, me));
    }

    /// <summary>한 주민을 지우면 남들 쪽의 줄까지 사라진다. 물건과 돈, 남들끼리의 사이는 그대로다.</summary>
    [Fact]
    public void Forget_RemovesEveryTrace()
    {
        Town town = Town.Open(60);
        town.Riot(5, 3_000);
        int gone = Enumerable.Range(0, 60).Where(i => town.State.History.Any(h => h.Actor == i || h.Subject == i))
            .MaxBy(i => town.State.RelationsOf(i).Count);
        int others = Enumerable.Range(0, 60).Where(i => i != gone).Sum(i => town.State.RelationsOf(i).Count(r => r.Other != gone));
        int[] holdings = [.. Enumerable.Range(0, town.State.GoodCount).Select(g => town.State.Balance(gone, g))];
        Assert.True(town.State.RelationsOf(gone).Count > 0 && others > 0);

        town.Engine.Forget(gone, town.Tick);

        Assert.Empty(town.State.RelationsOf(gone));
        Assert.Empty(town.State.MemoriesOf(gone));
        Assert.DoesNotContain(town.State.History, h => h.Actor == gone || h.Subject == gone);
        Assert.All(Enumerable.Range(0, 60), i =>
        {
            Assert.DoesNotContain(town.State.RelationsOf(i), r => r.Other == gone);
            Assert.DoesNotContain(town.State.MemoriesOf(i), m => m.Other == gone);
        });
        Assert.Equal(others, town.State.RelationCount);
        Assert.Equal(holdings, Enumerable.Range(0, town.State.GoodCount).Select(g => town.State.Balance(gone, g)));
    }

    // ── 고르는 것이 바뀐다 ───────────────────────────────────────

    /// <summary>
    /// 값이 같으면 시장에서 산다. 가까운 제빵사가 옆에 있으면 그에게 산다.
    /// 대조 — 관계의 무게가 0 이면 친해도 시장이다. 그러니 바꾼 것은 관계다.
    /// </summary>
    [Theory]
    [InlineData(0, 5, false)]
    [InlineData(30, 5, true)]
    [InlineData(30, 0, false)]
    public void Friendship_ChangesWhoSells(int affinity, int weight, bool fromFriend)
    {
        Town town = Town.Open(100, json => json["decisions"]!["relationWeight"] = weight);
        (int buyer, int baker) = BuyerAndBaker(town);
        Befriend(town, buyer, baker, affinity);

        town.Change(buyer, "bread", 1);
        Assert.Equal(fromFriend ? baker : -1, town.Collect()[^1].Subject);
    }

    /// <summary>
    /// 돈도 먹을 것도 없는 사람을 곁의 친구가 먹인다. 모르는 사이거나, 아직 급하지 않거나, 친구에게 하나뿐이면 안 준다.
    /// </summary>
    [Theory]
    [InlineData(30, true, 3, true)]
    [InlineData(0, true, 3, false)]
    [InlineData(30, false, 3, false)]
    [InlineData(30, true, 1, false)]
    public void Friend_FeedsTheHungry(int affinity, bool hungry, int friendHas, bool fed)
    {
        Town town = Town.Open(100);
        int poor = town.Who("villager"), friend = town.Who("villager", 1), bread = town.Good("bread");
        town.Go(poor, "market");
        town.Go(friend, "market");
        Befriend(town, friend, poor, affinity);

        if (hungry)
        {
            town.StepTo(town.State.MealTicks * 2);
        }

        Empty(town, poor);
        Empty(town, friend);
        Post(town, Boundary.Produced, friend, bread, friendHas);

        town.Change(poor, "bread", 1);
        WorldRecord[] records = [.. town.Collect()];

        Assert.Equal(fed ? 1 : 0, town.State.Balance(poor, bread));
        Assert.Equal(fed ? friendHas - 1 : friendHas, town.State.Balance(friend, bread));
        Assert.Equal(fed, records.Any(r => r.Kind == RecordKind.Helped));

        // 도움을 받았으면 산 것과 똑같이 스텝이 끝난다. 실패를 함께 알리면 같은 명령이 두 번 끝난다.
        Assert.Equal(!fed, records.SelectMany(r => r.Outbox).Any(o => o.Kind == OutcomeKind.Failed));
        Assert.Empty(town.State.CheckInvariants());
    }

    /// <summary>비싼 빵을 배부른 사람은 안 사고 굶은 사람은 산다. 부족이 받아들이는 값을 바꾼다.</summary>
    [Theory]
    [InlineData(false, TradeWhy.TooExpensive)]
    [InlineData(true, TradeWhy.None)]
    public void Hunger_AcceptsAPanicPrice(bool hungry, TradeWhy expected)
    {
        Town town = Town.Open(100, json =>
        {
            json.Remove("substitutes");
            json["accounts"]![2]!["stock"]!["bread"] = 100;
        });
        int who = town.Who("villager");
        town.Go(who, "market");

        while (town.State.Price(MarketOf(town, "bread")) * 100 <= 8 * town.Def.Decisions.PanicPercent)
        {
            Post(town, town.Account("market"), Boundary.Discarded, town.Good("bread"), town.State.Balance(town.Account("market"), town.Good("bread")) - 6);
            town.StepTo(town.Tick + town.Def.PeriodTicks);
        }

        Empty(town, who);
        Post(town, Boundary.Initial, who, Coin, 100);

        if (!hungry)
        {
            Post(town, Boundary.Produced, who, town.Good("vegetable"), 1);
            town.Change(who, "vegetable", -1);
        }

        town.StepTo(town.Tick + town.Def.PeriodTicks);
        town.Change(who, "bread", 1);
        Assert.Equal(expected, (TradeWhy)town.Collect()[^1].Reason);
    }

    // ── 도우미 ───────────────────────────────────────────────────

    private static (int First, int Second) Pair(Town town, string place)
    {
        (int a, int b) = (town.Who("villager"), town.Who("villager", 1));
        town.Go(a, place);
        town.Go(b, place);
        return (a, b);
    }

    /// <summary>시장에 선 주민과, 팔 빵을 든 제빵사.</summary>
    private static (int Buyer, int Baker) BuyerAndBaker(Town town)
    {
        (int buyer, int baker) = (town.Who("villager"), town.Who("baker"));
        town.Go(buyer, "market");
        town.Go(baker, "market");
        Post(town, Boundary.Produced, baker, town.Good("bread"), 5);
        return (buyer, baker);
    }

    private static int MarketOf(Town town, string item) =>
        town.Def.MarketIndex(town.Account("market") - town.State.DeclaredAccount(0), town.Good(item));

    /// <summary>말을 섞어 호감을 그만큼 올린다.</summary>
    private static void Befriend(Town town, int a, int b, int affinity)
    {
        while (town.State.Affinity(a, b) < affinity)
        {
            Record(town, RecordKind.Talked, a, b);
        }
    }

    private static WorldRecord Record(Town town, RecordKind kind, int actor, int subject, params int[] args)
    {
        var record = new WorldRecord
        {
            Seq = town.State.Seq + 1,
            Tick = town.Tick,
            Kind = kind,
            Actor = actor,
            Subject = subject,
            Args = [.. args],
        };
        Assert.True(town.State.Apply(record));
        return record;
    }

    private static void Empty(Town town, int who)
    {
        for (int good = 0; good < town.State.GoodCount; good++)
        {
            Post(town, who, Boundary.Discarded, good, town.State.Balance(who, good));
        }
    }

    private static void Post(Town town, int from, int to, int good, int count)
    {
        if (count > 0)
        {
            town.State.Apply(new WorldRecord
            {
                Seq = town.State.Seq + 1,
                Tick = town.Tick,
                Kind = RecordKind.Moved,
                Args = [good, count, 0],
                Postings = [new Posting(from, good, -count), new Posting(to, good, count)],
            });
        }
    }
}
