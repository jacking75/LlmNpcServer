using System.Collections.Immutable;
using System.Text.Json.Nodes;
using Npc.Contracts;
using Npc.World;

namespace Npc.Tests.World;

/// <summary>
/// V2-403 — 거래와 값. 요청 → 예약 → 확정 또는 실패이고, 어느 길로 가도 물건과 돈이 생기거나 사라지지 않는다.
/// </summary>
[Trait("Category", "Determinism")]
public sealed class WorldTradeTests
{
    private const int Coin = WorldDefinition.Currency;

    // ── 예약과 확정 ──────────────────────────────────────────────

    [Fact]
    public void Buy_ReservesFirstAndSettlesOnTheNextTick()
    {
        Town town = Town.Open(100);
        int buyer = Shopper(town), bread = town.Good("bread"), market = town.Account("market");
        (int coins, int held, int stock) = (town.State.Balance(buyer, Coin), town.State.Balance(buyer, bread), town.State.Balance(market, bread));

        uint correlation = town.Change(buyer, "bread", 2);
        WorldRecord reserved = town.Collect().Single();
        int cost = 2 * reserved.Args[4];

        // 묶기만 했다. 아무것도 움직이지 않았고 알린 것도 없다.
        Assert.Equal(RecordKind.TradeReserved, reserved.Kind);
        Assert.Empty(reserved.Outbox);
        Assert.Equal(coins, town.State.Balance(buyer, Coin));
        Assert.Equal(coins - cost, town.State.Available(buyer, Coin));
        Assert.Equal(stock - 2, town.State.Available(market, bread));

        WorldRecord settled = town.Step().Single(r => r.Kind == RecordKind.TradeSettled);

        Assert.Equal(reserved.Seq, settled.Cause);
        Assert.Contains(new Outcome(OutcomeKind.Inventory, buyer, correlation, bread, 2, 0), settled.Outbox);
        Assert.Equal(coins - cost, town.State.Balance(buyer, Coin));
        Assert.Equal(held + 2, town.State.Balance(buyer, bread));
        Assert.Equal(stock - 2, town.State.Balance(market, bread));
        Assert.Empty(town.State.CheckInvariants());
    }

    /// <summary>같은 명령이 몇 번을 와도, 확정된 뒤에 와도 값은 한 번만 치른다.</summary>
    [Fact]
    public void RepeatedCommand_IsPaidOnce()
    {
        Town town = Town.Open(100);
        int buyer = Shopper(town);
        int coins = town.State.Balance(buyer, Coin);

        uint correlation = town.Change(buyer, "bread", 1);
        town.Engine.Change(buyer, correlation, Town.Item("bread"), 1, town.Tick);
        town.Step();
        int paid = coins - town.State.Balance(buyer, Coin);
        town.Engine.Change(buyer, correlation, Town.Item("bread"), 1, town.Tick);
        town.Step();

        Assert.True(paid > 0);
        Assert.Equal(coins - paid, town.State.Balance(buyer, Coin));

        // 대조 — 새 명령이면 값을 다시 치른다.
        town.Change(buyer, "bread", 1);
        town.Step();
        Assert.True(town.State.Balance(buyer, Coin) < coins - paid);
    }

    /// <summary>마지막 하나를 둘이 살 수 없다. 먼저 묶은 쪽이 갖고 나머지는 거절된다.</summary>
    [Fact]
    public void LastLoaf_GoesToOnlyOneBuyer()
    {
        Town town = Town.Open(100, WithoutSubstitutes(json =>
        {
            Stock(json, "bread", 1);
            json["decisions"]!["rationBelow"] = 0;
        }));
        int first = Shopper(town), second = Shopper(town, 1), bread = town.Good("bread");
        Assert.Equal(1, town.State.Balance(town.Account("market"), bread));

        town.Change(first, "bread", 1);
        town.Change(second, "bread", 1);
        town.Step();

        Assert.Single(town.Journal, r => r.Kind == RecordKind.TradeSettled);
        WorldRecord refused = Assert.Single(town.Journal, r => r.Kind == RecordKind.TradeFailed);
        Assert.Equal((second, TradeWhy.OutOfStock), (refused.Actor, (TradeWhy)refused.Reason));
        Assert.Equal(0, town.State.Balance(town.Account("market"), bread));
        Assert.Empty(town.State.CheckInvariants());
    }

    /// <summary>예약한 뒤에 시장이 닫히면 돈도 물건도 제자리로 돌아간다.</summary>
    [Fact]
    public void MarketClosingInBetween_ReturnsEverything()
    {
        Town town = Town.Open(100);
        int buyer = Shopper(town), market = town.Account("market"), bread = town.Good("bread");
        (int coins, int stock) = (town.State.Balance(buyer, Coin), town.State.Balance(market, bread));

        uint correlation = town.Change(buyer, "bread", 1);
        town.Engine.Shock(ShockKind.Account, market - town.State.DeclaredAccount(0), on: true, town.Tick);
        WorldRecord failed = town.Step().Single(r => r.Kind == RecordKind.TradeFailed);

        Assert.Equal(TradeWhy.MarketClosed, (TradeWhy)failed.Reason);
        Assert.Contains(failed.Outbox, o => o.Kind == OutcomeKind.Failed && o.Correlation == correlation);
        Assert.Equal((coins, stock), (town.State.Available(buyer, Coin), town.State.Available(market, bread)));
    }

    /// <summary>P06 의 대조군 — 거래를 막으면 자원이 움직이지 않는다.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ClosedMarket_MovesNothing(bool closed)
    {
        Town town = Town.Open(100);
        int market = town.Account("market");

        if (closed)
        {
            town.Engine.Shock(ShockKind.Account, market - town.State.DeclaredAccount(0), on: true, town.Tick);
        }

        string before = Holdings(town);

        for (int n = 0; n < 10; n++)
        {
            town.Change(Shopper(town, n), "bread", 1);
        }

        town.Step();
        Assert.Equal(closed, before == Holdings(town));
    }

    // ── 왜 안 팔렸는가 ───────────────────────────────────────────

    /// <summary>실패는 까닭을 남기고, 런타임에는 그 뜻에 맞는 사유로 닿는다.</summary>
    [Fact]
    public void Refusal_SaysWhy()
    {
        Assert.Equal((TradeWhy.NoCoins, ActionFailReason.InsufficientResource), Refused(null, t => Drain(t, Shopper(t))));
        Assert.Equal((TradeWhy.OutOfStock, ActionFailReason.InsufficientResource), Refused(json => Stock(json, "bread", 0)));
        Assert.Equal((TradeWhy.NotHere, ActionFailReason.PreconditionFailed), Refused(null, t => t.Go(Shopper(t), "temple")));
        Assert.Equal(
            (TradeWhy.BagFull, ActionFailReason.InventoryFull),
            Refused(null, t => Give(t, Shopper(t), "bread", t.Def.Household.CarryLimit)));

        // 남은 것이 적으면 급하지 않은 사람에게는 팔지 않는다. 배고픈 사람에게는 판다.
        Action<JsonObject> scarce = json =>
        {
            Stock(json, "bread", 20);
            json["decisions"] = new JsonObject { ["rationBelow"] = 400, ["rationUrgency"] = 40 };
        };
        Assert.Equal((TradeWhy.Rationed, ActionFailReason.InsufficientResource), Refused(scarce));

        Town hungry = Town.Open(100, WithoutSubstitutes(scarce));
        hungry.StepTo(hungry.State.MealTicks);
        hungry.Change(Shopper(hungry), "bread", 1);
        Assert.Equal(RecordKind.TradeReserved, hungry.Collect()[^1].Kind);
    }

    /// <summary>찾는 것이 없으면 갈음할 것을 산다. 갈음할 것을 적지 않았으면 빈손이다.</summary>
    [Fact]
    public void MissingGoods_AreReplacedOnlyByDeclaredSubstitutes()
    {
        Town town = Town.Open(100, json => Stock(json, "bread", 0));
        int buyer = Shopper(town), greens = town.State.Balance(buyer, town.Good("vegetable"));
        town.Change(buyer, "bread", 1);
        town.Step();
        Assert.Equal(greens + 1, town.State.Balance(buyer, town.Good("vegetable")));

        // 후보와 까닭이 기록에 남는다. 화면과 설명은 이것만 읽는다.
        WorldRecord reserved = town.Journal.Single(r => r.Kind == RecordKind.TradeReserved);
        Assert.Equal((int)TradeWhy.OutOfStock, reserved.Args[11]);

        Assert.Equal(TradeWhy.OutOfStock, Refused(json => Stock(json, "bread", 0)).Why);
    }

    /// <summary>
    /// 값은 평소에 견준다. 원래 싼 물건이 늘 이기면 빵이 멀쩡해도 아무도 안 사고, 값이 올라도 그만이면
    /// 부족이 고르는 것을 바꾸지 못한다.
    /// </summary>
    [Fact]
    public void Substitute_WinsOnlyWhenTheWantedGoodsGetDear()
    {
        Town town = Town.Open(100, json => Stock(json, "bread", 10));
        int buyer = Shopper(town), bread = town.Good("bread"), greens = town.Good("vegetable");
        Assert.True(BasePrice(town, "vegetable") < BasePrice(town, "bread"));

        town.Change(buyer, "bread", 1);
        Assert.Equal(bread, town.Collect()[^1].Args[0]);

        town.StepTo(town.Def.PeriodTicks * 6);
        town.Change(Shopper(town, 1), "bread", 1);
        WorldRecord later = town.Collect()[^1];
        Assert.Equal((RecordKind.TradeReserved, greens), (later.Kind, later.Args[0]));
    }

    /// <summary>같은 틱에 여럿이 팔아도 목표의 두 배를 넘겨 사지 않는다. 넘기면 시장 돈이 한 물건에 묶인다.</summary>
    [Fact]
    public void ManySellersAtOnce_DoNotOverfillTheMarket()
    {
        Town town = Town.Open(100);
        int market = town.Account("market"), greens = town.Good("vegetable");
        int target = town.Def.Markets[town.Def.MarketIndex(market - town.State.DeclaredAccount(0), greens)].TargetStock;

        for (int n = 0; n < 10; n++)
        {
            int seller = town.Who("gardener", n);
            town.Go(seller, "market");
            Give(town, seller, "vegetable", target);
            town.Change(seller, "vegetable", target);
        }

        town.Step();

        Assert.Equal(target * 2, town.State.Balance(market, greens));
        Assert.Contains(town.Journal, r => r.Kind == RecordKind.TradeFailed && (TradeWhy)r.Reason == TradeWhy.MarketFull);
    }

    /// <summary>
    /// 밀가루를 한도까지 든 제빵사도 굽는다. 못 구우면 밀가루를 내려놓을 길이 없어 빵집이 영영 멈춘다.
    /// 일터의 재료로 하는 몫은 가방에 들어갈 만큼만이다.
    /// </summary>
    [Fact]
    public void FullBag_BlocksOnlyWorkOnTheShopsMaterial()
    {
        Town town = Town.Open(100);
        int limit = town.Def.Household.CarryLimit;
        int baker = town.Who("baker"), other = town.Who("baker", 1);

        foreach ((int who, string item) in new[] { (baker, "flour"), (other, "vegetable") })
        {
            town.Go(who, "bakery");
            Give(town, who, item, limit - town.State.StockOf(who));
        }

        town.Begin(baker, "bread", 10, out int own);
        town.Begin(other, "bread", 10, out int shop);
        Assert.Equal((10, 0), (own, shop));
    }

    [Fact]
    public void Sale_MovesGoodsAndCoinsTheOtherWay()
    {
        Town town = Town.Open(100);
        int farmer = town.Who("farmer"), wheat = town.Good("wheat"), granary = town.Account("granary");
        town.Go(farmer, "wheat_farm");
        uint work = town.Begin(farmer, "wheat", 5, out int got);
        town.Engine.FinishWork(farmer, work, town.Tick);
        (int coins, int funds) = (town.State.Balance(farmer, Coin), town.State.Balance(granary, Coin));

        town.Change(farmer, "wheat", 5);
        town.Step();

        int earned = town.State.Balance(farmer, Coin) - coins;
        Assert.True(got == 5 && earned >= 5);
        Assert.Equal(funds - earned, town.State.Balance(granary, Coin));
        Assert.Equal(0, town.State.Balance(farmer, wheat));
    }

    // ── 값 ───────────────────────────────────────────────────────

    /// <summary>비면 오르고 차면 내리되 한 주기에 정한 폭을 넘지 않고, 상한과 하한을 지킨다.</summary>
    [Fact]
    public void Price_FollowsStockWithinItsBounds()
    {
        Town town = Town.Open(100, json => Stock(json, "bread", 0));
        int m = town.Def.MarketIndex(town.Account("market") - town.State.DeclaredAccount(0), town.Good("bread"));
        MarketGoodDef def = town.Def.Markets[m];
        var prices = new List<int> { town.State.Price(m) };

        for (int n = 0; n < 30; n++)
        {
            town.StepTo(town.Tick + town.Def.PeriodTicks);
            prices.Add(town.State.Price(m));
        }

        Assert.Equal(def.MaxPrice, prices[^1]);
        Assert.All(prices.Zip(prices.Skip(1)), p => Assert.InRange(
            p.Second, p.First, p.First + Math.Max(1, p.First * def.MaxStepPercent / 100)));

        // 대조 — 재고가 목표만큼 있으면 값은 기준가에 머문다.
        Town full = Town.Open(100, json => Stock(json, "bread", def.TargetStock));
        full.StepTo(full.Def.PeriodTicks * 10);
        Assert.Equal(def.BasePrice, full.State.Price(m));

        Town glut = Town.Open(100, json => Stock(json, "bread", def.TargetStock * 2));
        glut.StepTo(glut.Def.PeriodTicks * 30);
        Assert.Equal(def.MinPrice, glut.State.Price(m));
    }

    /// <summary>공급은 하루 단위로 정확하고 상한을 넘지 않는다. 멈추면 한 톨도 나지 않는다.</summary>
    [Fact]
    public void Source_YieldsExactlyItsDailyAmount()
    {
        Town town = Town.Open(97);
        int s = Enumerable.Range(0, town.Def.Sources.Length).First(i => town.Def.Sources[i].Good == town.Good("wheat"));
        int account = town.State.SourceAccount(s), wheat = town.Good("wheat");
        SourceDef source = town.Def.Sources[s];
        town.StepTo(town.Def.DayTicks);
        Assert.Equal(Math.Min(source.Max, source.Initial + source.PerDay), town.State.Balance(account, wheat));

        Town stopped = Town.Open(97);
        stopped.Engine.Shock(ShockKind.Source, s, on: true, stopped.Tick);
        stopped.StepTo(stopped.Def.DayTicks);
        Assert.Equal(source.Initial, stopped.State.Balance(account, wheat));
    }

    /// <summary>운송은 보내는 쪽의 몫을 남긴다. 다 가져가면 곳간의 밀 값이 늘 상한에 붙는다.</summary>
    [Fact]
    public void Route_LeavesTheSendersShare()
    {
        int Left(int keep)
        {
            Town town = Town.Open(1_000, json =>
            {
                json["accounts"]![1]!["stock"] = new JsonObject();
                json["routes"]![0]!["keep"] = keep;
                json["routes"]![0]!["batch"] = 5_000;
            });
            town.StepTo(town.Def.PeriodTicks * 3);
            return town.State.Balance(town.Account("granary"), town.Good("wheat"));
        }

        Assert.Equal((250, 0), (Left(250), Left(0)));
    }

    /// <summary>막힌 길의 짐은 사라지지 않고 길 위에 있다. 열리면 그 짐이 닿는다.</summary>
    [Fact]
    public void ClosedRoute_HoldsTheLoadAndDeliversItLater()
    {
        Town town = Town.Open(100, json => json["accounts"]![1]!["stock"] = new JsonObject());
        int wheat = town.Good("wheat"), shop = town.Account("bakery"), road = town.State.RouteAccount(0);
        town.StepTo(town.Def.PeriodTicks);
        int load = town.State.Balance(road, wheat);
        Assert.True(load > 0);

        town.Engine.Shock(ShockKind.Route, 0, on: true, town.Tick);
        town.StepTo(town.Def.PeriodTicks * 6);
        Assert.Equal((load, 0), (town.State.Balance(road, wheat), town.State.Balance(shop, wheat)));

        town.Engine.Shock(ShockKind.Route, 0, on: false, town.Tick);
        town.Step();
        Assert.Equal((0, load), (town.State.Balance(road, wheat), town.State.Balance(shop, wheat)));
        Assert.Empty(town.State.CheckInvariants());
    }

    // ── 도우미 ───────────────────────────────────────────────────

    /// <summary>시장에 선 n 번째 주민.</summary>
    private static int Shopper(Town town, int n = 0)
    {
        int who = town.Who("villager", n);
        town.Go(who, town.PlaceOf(who) == Town.Poi("temple") ? "temple" : "market");
        return who;
    }

    private static (TradeWhy Why, ActionFailReason Told) Refused(Action<JsonObject>? edit, Action<Town>? arrange = null)
    {
        Town town = Town.Open(100, WithoutSubstitutes(edit));
        arrange?.Invoke(town);
        uint correlation = town.Change(Shopper(town), "bread", 1);
        WorldRecord record = town.Collect()[^1];
        Assert.Equal(RecordKind.TradeFailed, record.Kind);
        Outcome told = Assert.Single(record.Outbox);
        Assert.Equal((OutcomeKind.Failed, correlation), (told.Kind, told.Correlation));
        return ((TradeWhy)record.Reason, (ActionFailReason)told.Reason);
    }

    /// <summary>가진 돈을 전부 쓴다.</summary>
    private static void Drain(Town town, int who)
    {
        int market = town.Account("market"), coins = town.State.Balance(who, Coin);
        town.State.Apply(new WorldRecord
        {
            Seq = town.State.Seq + 1,
            Tick = town.Tick,
            Kind = RecordKind.Moved,
            Args = [0, 0, 0],
            Postings = [new Posting(who, Coin, -coins), new Posting(market, Coin, coins)],
        });
    }

    /// <summary>주민의 손에 물건을 쥐여 준다.</summary>
    private static void Give(Town town, int who, string item, int count) => town.State.Apply(new WorldRecord
    {
        Seq = town.State.Seq + 1,
        Tick = town.Tick,
        Kind = RecordKind.Moved,
        Args = [0, 0, 0],
        Postings = [new Posting(Boundary.Produced, town.Good(item), -count), new Posting(who, town.Good(item), count)],
    });

    private static int BasePrice(Town town, string item) =>
        town.Def.Markets.Single(m => m.Good == town.Good(item)).BasePrice;

    private static Action<JsonObject> WithoutSubstitutes(Action<JsonObject>? also) => json =>
    {
        json.Remove("substitutes");
        also?.Invoke(json);
    };

    /// <summary>시장의 재고를 기준 인구 100명에 맞춘 수로 정한다.</summary>
    private static void Stock(JsonObject json, string item, int count) =>
        json["accounts"]![2]!["stock"]![item] = count * 10;

    private static string Holdings(Town town) => string.Join(',', ImmutableArray.CreateRange(
        Enumerable.Range(0, town.State.AccountCount * town.State.GoodCount)
            .Select(i => town.State.Balance(i / town.State.GoodCount, i % town.State.GoodCount))));
}
