namespace Npc.WorldSpec.Spec;

/// <summary>
/// <c>economy</c> 의 구조. 세계를 닫는 데 꼭 있어야 하는 것(통화 · 처음 재고 · 들어오는 길 · 값)만 필수다.
/// 나머지의 기본값은 설명에만 적고 채우지 않는다 — 값은 규칙을 실행하는 쪽이 갖고 있다.
/// </summary>
internal static partial class WorldShape
{
    /// <summary>한 값의 상한. 규칙을 읽는 쪽(<c>Npc.World</c>)이 받는 폭과 같다.</summary>
    private const int MaxAmount = 100_000_000;

    private static ObjectShape Economy() => new(
        "독립 세계의 경제 규칙. `simulation.economy` 를 켜야 쓰인다. 여기서 이름이 나온 아이템만 재고와 돈을 따지고 나머지는 전처럼 다룬다.",
        new("currency", Id("돈으로 쓰는 아이템."), Required: true),
        new("accounts", new ListShape("재고와 돈을 갖는 곳.", Account(), Min: 1), Required: true),
        new("sources", new ListShape("물건이 세계로 들어오는 자리. 여기 말고는 만들어야 생긴다.", Source(), Min: 1), Required: true),
        new("recipes", Names("재료를 따지는 레시피. `recipes` 의 이름이다. 재료와 결과도 같이 재고를 따진다.")),
        new("markets", new ListShape("물건마다의 값. 재고가 `targetStock` 보다 적으면 오르고 많으면 내린다.", Market(), Min: 1), Required: true),
        new("traders", new ListShape("물건을 파는 직업. 여기 없는 직업은 사기만 한다.", Trader())),
        new("substitutes", new ListShape("서로 갈음하는 아이템의 묶음. 하나가 떨어지거나 비싸면 다른 것을 산다.",
            new ListShape("한 묶음.", new TextShape("아이템."), Min: 2))),
        new("routes", new ListShape("두 계정 사이의 운송로. 길 하나에 짐은 하나다.", Route())),
        new("transfers", new ListShape("품삯과 세금처럼 거래 없이 오가는 돈.", Transfer())),
        new("periodMinutes", new NumberShape("값·공급·운송·이체를 마감하는 간격(게임 분). 기본 60.", 1, 1440)),
        new("households", new ObjectShape(
            "살림.",
            new("mealHours", new NumberShape("이만큼 굶으면 배가 고프다(게임 시간). 기본 12.", 1, 240)),
            new("carryLimit", new NumberShape("한 사람이 들 수 있는 수. 기본 60.", 1, 100_000)))),
        new("decisions", new ObjectShape(
            "사고팔 때의 판단.",
            new("rationBelow", Amount("재고가 이보다 적으면 급하지 않은 사람에게 팔지 않는다. 기본 0.")),
            new("rationUrgency", new NumberShape("급하다고 보는 배고픔(0~100). 기본 50.", 0, 100)),
            new("panicPercent", new NumberShape("값이 기준가의 이 퍼센트를 넘으면 굶지 않는 사람은 사지 않는다. 기본 1000.", 1, 100_000)),
            new("relationWeight", new NumberShape("사이가 좋은 장사꾼에게 얹는 점수. 기본 5.", 0, 1_000)))),
        new("social", new ObjectShape(
            "관계와 기억. `simulation.social` 을 켜야 쓰인다.",
            new("maxRelations", new NumberShape("한 사람이 갖는 관계의 수. 넘으면 가장 옅은 사이가 밀려난다. 기본 12.", 1, 1_000)),
            new("relationTtlDays", new NumberShape("이만큼 다시 만나지 않으면 잊는다(게임 일). 기본 14.", 1, 10_000)),
            new("memoryCapacity", new NumberShape("한 사람이 갖는 기억의 수. 기본 8.", 1, 1_000)),
            new("memoryTtlDays", new NumberShape("기억이 남는 날(게임 일). 기본 7.", 1, 10_000)),
            new("tradeDelta", new NumberShape("거래할 때마다 가까워지는 정도. 기본 3.", 0, 100)),
            new("refusedDelta", new NumberShape("거절당할 때의 변화. 0 이나 음수. 기본 -2.", -100, 0)),
            new("talkDelta", new NumberShape("이야기할 때마다 가까워지는 정도. 기본 2.", 0, 100)),
            new("helpDelta", new NumberShape("먹을 것을 나눴을 때 가까워지는 정도. 기본 20.", 0, 100)),
            new("helpThreshold", new NumberShape("주는 쪽의 호감이 이만큼이면 굶는 사람에게 나눈다. 기본 10.", 1, 100)),
            new("talkCooldownHours", new NumberShape("같은 사람과의 이야기를 다시 세기까지(게임 시간). 기본 6.", 1, 240)))),
        new("fidelity", new ObjectShape(
            "주민이 많은 세계에서 관심 구역 가까이만 한 사람씩 돌리고 먼 곳은 셈만 한다. 셈만 하는 구역은 거두고 팔고 먹을 뿐 레시피로 물건을 만들지 않는다(빵을 굽지 않는다). 적지 않으면 전원을 한 사람씩 돌린다.",
            new("focusZones", new ListShape("관심 구역. 여기서 몇 구역 떨어졌는지로 나눈다.", new TextShape("구역의 이름."), Min: 1), Required: true),
            new("localHops", new NumberShape("이만큼 떨어진 구역까지 한 사람씩 돌린다. 기본 1.", 0, 1_000)),
            new("remoteHops", new NumberShape("이만큼 떨어진 구역까지 한 사람씩 셈한다. 그 밖은 구역을 통째로 셈한다. 기본 2.", 0, 1_000)),
            new("remoteStepMinutes", new NumberShape("한 사람씩 셈하는 간격(게임 분). 기본 240.", 1, 14_400)),
            new("aggregateStepMinutes", new NumberShape("구역을 통째로 셈하는 간격(게임 분). 기본 60.", 1, 14_400)))));

    private static ObjectShape Account() => new(
        "재고와 돈을 갖는 곳 하나.",
        new("id", Id("계정의 이름."), Required: true),
        new("role", new TextShape("`market` 은 사고팔고, `workshop` 은 재료를 쌓아 두고, `treasury` 는 돈만 갖는다.")
        {
            Allowed = ["market", "workshop", "treasury"],
        }, Required: true),
        new("places", Names("이 계정이 맡는 장소. 장소의 이름이나 `type`. `treasury` 가 아니면 하나는 있어야 하고 한 장소는 한 계정만 맡는다.")),
        new("coins", Amount("처음에 가진 돈. `market` 과 `treasury` 는 꼭 적는다.")),
        new("stock", new MapShape("처음 재고. `market` 과 `workshop` 은 비었어도 `{}` 로 적는다.", Amount("개수."))),
        new("capacity", new NumberShape("쌓아 둘 수 있는 수. 기본은 백만.", 1, MaxAmount)));

    private static ObjectShape Source() => new(
        "물건이 들어오는 자리 하나. 거기서 `farm` · `gather` 로 거둔다.",
        new("id", Id("공급원의 이름. 시나리오가 이 이름으로 끊는다."), Required: true),
        new("item", Id("나는 아이템."), Required: true),
        new("places", new ListShape("거두는 장소. 장소의 이름이나 `type`.", new TextShape("이름."), Min: 1), Required: true),
        new("stock", Amount("처음에 있는 수."), Required: true),
        new("max", new NumberShape("쌓이는 한도.", 1, MaxAmount), Required: true),
        new("perDay", Amount("하루에 새로 나는 수."), Required: true));

    private static ObjectShape Market() => new(
        "시장 하나의 값.",
        new("account", Id("값을 매기는 계정. `role` 이 `market` 이어야 한다."), Required: true),
        new("buyPercent", new NumberShape("시장이 사들이는 값의 비율(%). 기본 75.", 1, 100)),
        new("goods", new ListShape("사고파는 물건.", new ObjectShape(
            "물건 하나.",
            new("item", Id("아이템."), Required: true),
            new("basePrice", new NumberShape("재고가 `targetStock` 일 때의 값.", 1, MaxAmount), Required: true),
            new("minPrice", new NumberShape("값의 하한. 기본은 기준가의 절반.", 1, MaxAmount)),
            new("maxPrice", new NumberShape("값의 상한. 기본은 기준가의 네 배.", 1, MaxAmount)),
            new("targetStock", new NumberShape("알맞은 재고. 시장은 이것의 두 배까지만 사들인다.", 1, MaxAmount), Required: true),
            new("maxStepPercent", new NumberShape("한 번 마감할 때 움직일 수 있는 폭(%). 기본 15.", 1, 1_000))), Min: 1), Required: true));

    private static ObjectShape Trader() => new(
        "파는 직업 하나. `trade` 로 이 물건을 꺼내면 팔고, 다른 물건을 꺼내면 산다.",
        new("profession", Id("직업."), Required: true),
        new("sells", new ListShape("파는 아이템.", new TextShape("아이템."), Min: 1), Required: true),
        new("outputPerDay", Amount("한 사람이 하루에 내는 수. 멀리 있는 구역을 어림할 때만 쓴다. 기본 0.")));

    private static ObjectShape Route() => new(
        "운송로 하나.",
        new("id", Id("운송로의 이름. 시나리오가 이 이름으로 막는다."), Required: true),
        new("from", Id("보내는 계정."), Required: true),
        new("to", Id("받는 계정."), Required: true),
        new("item", Id("나르는 아이템."), Required: true),
        new("batch", new NumberShape("한 번에 나르는 수.", 1, MaxAmount), Required: true),
        new("reorderBelow", new NumberShape("받는 쪽 재고가 이보다 적으면 보낸다.", 1, MaxAmount), Required: true),
        new("keep", Amount("보내는 쪽에 남기는 수. 기본 0. 시장에서 보낼 때 적지 않으면 재고가 바닥나 값이 상한까지 오른다.")),
        new("travelMinutes", new NumberShape("걸리는 게임 시간(분).", 1, 100_000), Required: true));

    private static ObjectShape Transfer() => new(
        "이체 하나. 보내는 쪽과 받는 쪽 가운데 하나는 계정이어야 한다.",
        new("id", Id("이체의 이름."), Required: true),
        new("from", Id("보내는 계정.")),
        new("fromProfession", Id("보내는 직업. 그 직업의 모두가 저마다 낸다.")),
        new("to", Id("받는 계정.")),
        new("toProfession", Id("받는 직업. 그 직업의 모두가 저마다 받는다.")),
        new("coins", Amount("옮기는 돈. 직업 쪽이면 한 사람 몫이다. 적지 않으면 `keep` 을 넘는 만큼 전부다.")),
        new("keep", Amount("보내는 쪽에 남기는 돈. 기본 0.")),
        new("everyHours", new NumberShape("간격(게임 시간). 기본 24.", 1, 8_760)));

    private static NumberShape Amount(string desc) => new(desc, 0, MaxAmount);
}
