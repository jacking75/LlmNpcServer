using System.Collections.Immutable;

namespace Npc.WorldSpec.Spec;

/// <summary>
/// 독립 세계의 경제 규칙. 빌드가 <c>world.sim.json</c>(<c>npc.world.sim/1</c>)으로 옮긴다.
/// 비워 둔 값은 여기서 채우지 않는다 — 기본값은 규칙을 실행하는 쪽(<c>Npc.World</c>) 한 곳에만 있다.
/// </summary>
public sealed record EconomySpec
{
    public string Currency { get; init; } = string.Empty;

    public int? PeriodMinutes { get; init; }

    public ImmutableArray<AccountSpec> Accounts { get; init; } = [];

    public ImmutableArray<SupplySpec> Sources { get; init; } = [];

    /// <summary>원장에 올릴 레시피. <c>recipes[]</c> 의 이름이다.</summary>
    public ImmutableArray<string> Recipes { get; init; } = [];

    public ImmutableArray<MarketSpec> Markets { get; init; } = [];

    public ImmutableArray<TraderSpec> Traders { get; init; } = [];

    public ImmutableArray<ImmutableArray<string>> Substitutes { get; init; } = [];

    public ImmutableArray<RouteSpec> Routes { get; init; } = [];

    public ImmutableArray<TransferSpec> Transfers { get; init; } = [];

    public HouseholdSpec? Households { get; init; }

    public TradeDecisionSpec? Decisions { get; init; }

    public SocialSpec? Social { get; init; }

    public FidelitySpec? Fidelity { get; init; }
}

/// <summary>관계와 기억의 상한과 변화량. <c>simulation.social</c> 을 켜야 쓰인다.</summary>
public sealed record SocialSpec
{
    public int? MaxRelations { get; init; }

    public int? RelationTtlDays { get; init; }

    public int? MemoryCapacity { get; init; }

    public int? MemoryTtlDays { get; init; }

    public int? TradeDelta { get; init; }

    public int? RefusedDelta { get; init; }

    public int? TalkDelta { get; init; }

    public int? HelpDelta { get; init; }

    public int? HelpThreshold { get; init; }

    public int? TalkCooldownHours { get; init; }
}

/// <summary>세계를 얼마나 잘게 돌릴지. 적지 않으면 전원을 한 사람씩 돌린다.</summary>
public sealed record FidelitySpec
{
    public ImmutableArray<string> FocusZones { get; init; } = [];

    public int? LocalHops { get; init; }

    public int? RemoteHops { get; init; }

    public int? RemoteStepMinutes { get; init; }

    public int? AggregateStepMinutes { get; init; }
}

/// <summary>재고와 돈을 갖는 곳.</summary>
public sealed record AccountSpec
{
    public string Id { get; init; } = string.Empty;

    public string Role { get; init; } = string.Empty;

    public ImmutableArray<string> Places { get; init; } = [];

    /// <summary>처음에 가진 돈. 적지 않은 것과 0 은 다르다.</summary>
    public int? Coins { get; init; }

    /// <summary>처음 재고. 적지 않은 것과 빈 것은 다르다.</summary>
    public ImmutableSortedDictionary<string, int>? Stock { get; init; }

    public int? Capacity { get; init; }
}

/// <summary>물건이 세계로 들어오는 자리.</summary>
public sealed record SupplySpec
{
    public string Id { get; init; } = string.Empty;

    public string Item { get; init; } = string.Empty;

    public ImmutableArray<string> Places { get; init; } = [];

    public int Stock { get; init; }

    public int Max { get; init; }

    public int PerDay { get; init; }
}

/// <summary>값을 매기는 규칙.</summary>
public sealed record MarketSpec
{
    public string Account { get; init; } = string.Empty;

    public int? BuyPercent { get; init; }

    public ImmutableArray<MarketGoodSpec> Goods { get; init; } = [];
}

/// <summary>시장에서 사고파는 물건 하나.</summary>
public sealed record MarketGoodSpec
{
    public string Item { get; init; } = string.Empty;

    public int BasePrice { get; init; }

    public int? MinPrice { get; init; }

    public int? MaxPrice { get; init; }

    public int TargetStock { get; init; }

    public int? MaxStepPercent { get; init; }
}

/// <summary>물건을 파는 직업.</summary>
public sealed record TraderSpec
{
    public string Profession { get; init; } = string.Empty;

    public ImmutableArray<string> Sells { get; init; } = [];

    public int? OutputPerDay { get; init; }
}

/// <summary>두 계정 사이의 운송로.</summary>
public sealed record RouteSpec
{
    public string Id { get; init; } = string.Empty;

    public string From { get; init; } = string.Empty;

    public string To { get; init; } = string.Empty;

    public string Item { get; init; } = string.Empty;

    public int Batch { get; init; }

    public int ReorderBelow { get; init; }

    public int? Keep { get; init; }

    public int TravelMinutes { get; init; }
}

/// <summary>품삯과 세금처럼 거래 없이 오가는 돈.</summary>
public sealed record TransferSpec
{
    public string Id { get; init; } = string.Empty;

    public string? From { get; init; }

    public string? FromProfession { get; init; }

    public string? To { get; init; }

    public string? ToProfession { get; init; }

    public int? Coins { get; init; }

    public int? Keep { get; init; }

    public int? EveryHours { get; init; }
}

/// <summary>살림.</summary>
public sealed record HouseholdSpec
{
    public int? MealHours { get; init; }

    public int? CarryLimit { get; init; }
}

/// <summary>사고팔 때의 판단.</summary>
public sealed record TradeDecisionSpec
{
    public int? RationBelow { get; init; }

    public int? RationUrgency { get; init; }

    public int? PanicPercent { get; init; }

    public int? RelationWeight { get; init; }
}
