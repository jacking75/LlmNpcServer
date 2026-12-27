using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using Npc.Contracts;
using Npc.MasterData;

namespace Npc.World;

/// <summary>계정의 역할. 같은 명령이 자리에 따라 다른 뜻이 되는 것을 여기서 가른다.</summary>
public enum AccountRole : byte
{
    /// <summary>사고파는 곳. 재고와 통화를 가진다.</summary>
    Market = 1,

    /// <summary>만드는 곳. 재료를 꺼내고 산출물을 넣는다.</summary>
    Workshop,

    /// <summary>장소가 없는 금고. 임금과 세금이 지나간다.</summary>
    Treasury,
}

/// <summary>선언한 계정. <paramref name="Stock"/> 은 재화 첨자별 초기 수량이다.</summary>
public sealed record AccountDef(
    string Id, AccountRole Role, ImmutableArray<PoiId> Places, ImmutableArray<int> Stock, int Capacity);

/// <summary>공급원. 세계 밖에서 물건이 들어오는 <b>유일한</b> 자리다.</summary>
public sealed record SourceDef(
    string Id, int Good, ImmutableArray<PoiId> Places, int Initial, int Max, int PerDay);

/// <summary>레시피의 재화 한 칸.</summary>
public readonly record struct GoodAmount(int Good, int Count);

/// <summary>경제가 굴리는 레시피. 입력·출력이 전부 추적 재화다.</summary>
public sealed record WorldRecipe(int Output, ImmutableArray<GoodAmount> Inputs, ImmutableArray<GoodAmount> Outputs);

/// <summary>시장이 값을 매기는 재화.</summary>
public sealed record MarketGoodDef(
    int Account, int Good, int BasePrice, int MinPrice, int MaxPrice, int TargetStock, int MaxStepPercent,
    int BuyPercent);

/// <summary>계정 사이 운송. 닫으면 새 짐이 떠나지 않는다. <paramref name="Keep"/> 은 보내는 쪽에 늘 남기는 양이다.</summary>
public sealed record RouteDef(
    string Id, int From, int To, int Good, int Batch, int ReorderBelow, int Keep, long TravelTicks);

/// <summary>주기 이체. 한쪽은 계정, 한쪽은 직업이거나 계정이다.</summary>
/// <param name="Coins">1인당 금액. 0 이면 <paramref name="Keep"/> 을 넘는 만큼 전부다.</param>
/// <param name="Keep">보내는 쪽에 남길 금액.</param>
public sealed record TransferDef(
    string Id, int FromAccount, int FromProfession, int ToAccount, int ToProfession, int Coins, int Keep,
    long EveryTicks);

/// <summary>가계 규칙.</summary>
public sealed record HouseholdDef(int MealHours, int CarryLimit);

/// <summary>관계·기억의 상한과 변화량.</summary>
public sealed record SocialDef(
    int MaxRelations, int RelationTtlDays, int MemoryCapacity, int MemoryTtlDays,
    int TradeDelta, int RefusedDelta, int TalkDelta, int HelpDelta, int HelpThreshold, int TalkCooldownHours);

/// <summary>선택 규칙의 문턱.</summary>
/// <param name="RationBelow">재고가 이보다 적으면 급한 사람에게만 판다. 0 이면 배급하지 않는다.</param>
/// <param name="RationUrgency">배급 중에 살 수 있는 최소 급함(0~100).</param>
/// <param name="PanicPercent">배고프지 않은 사람이 받아들이는 최고 가격(기준가의 %).</param>
/// <param name="RelationWeight">관계 1점이 깎아 주는 점수(천분율).</param>
public sealed record DecisionDef(int RationBelow, int RationUrgency, int PanicPercent, int RelationWeight);

/// <summary>처리 등급의 경계. 관심 존에서 몇 홉까지를 어느 등급으로 볼지다.</summary>
public sealed record FidelityDef(
    ImmutableArray<ZoneId> Focus, int LocalHops, int RemoteHops, long RemoteStepTicks, long AggregateStepTicks);

/// <summary>
/// <c>npc.world.sim/1</c> — 독립 세계의 규칙. 전문은 <c>docs/index.html#manual-design</c> §10.
///
/// 이름은 읽을 때 전부 첨자로 풀린다. 재화 첨자 0 은 언제나 통화이고 나머지는 아이템 code 오름차순이다.
/// </summary>
public sealed class WorldDefinition
{
    /// <summary>파일의 <c>schema</c> 값.</summary>
    public const string Schema = "npc.world.sim/1";

    /// <summary>통화의 재화 첨자.</summary>
    public const int Currency = 0;

    private readonly int[] _goodOfItem;
    private readonly int[] _accountOfPoi;

    internal WorldDefinition(MasterDataSet data, ImmutableArray<ItemId> goods, int[] accountOfPoi)
    {
        Data = data;
        Goods = goods;
        _accountOfPoi = accountOfPoi;
        _goodOfItem = new int[data.Items.MaxCode + 1];
        Array.Fill(_goodOfItem, -1);

        for (int i = 0; i < goods.Length; i++)
        {
            _goodOfItem[goods[i].Value] = i;
        }
    }

    /// <summary>이 정의가 딛고 선 마스터데이터.</summary>
    public MasterDataSet Data { get; }

    /// <summary>세계 이름.</summary>
    public required string WorldId { get; init; }

    /// <summary>사회 규칙을 켰는가.</summary>
    public required bool Social { get; init; }

    /// <summary>역사 투영을 켰는가.</summary>
    public required bool History { get; init; }

    /// <summary>추적하는 재화의 아이템. 첨자 0 은 통화다.</summary>
    public ImmutableArray<ItemId> Goods { get; }

    /// <summary>경제 갱신 주기(틱).</summary>
    public required long PeriodTicks { get; init; }

    /// <summary>게임 하루의 틱 수.</summary>
    public required long DayTicks { get; init; }

    /// <summary>선언한 계정.</summary>
    public required ImmutableArray<AccountDef> Accounts { get; init; }

    /// <summary>공급원.</summary>
    public required ImmutableArray<SourceDef> Sources { get; init; }

    /// <summary>레시피. 출력 재화로 찾는다.</summary>
    public required ImmutableArray<WorldRecipe> Recipes { get; init; }

    /// <summary>시장 가격 정책.</summary>
    public required ImmutableArray<MarketGoodDef> Markets { get; init; }

    /// <summary>직업(아키타입 code)별로 파는 재화의 비트마스크.</summary>
    public required ImmutableArray<ulong> Sells { get; init; }

    /// <summary>
    /// 직업별 하루 산출. 먼 존(L2 · L3)의 거친 갱신만 읽는다 — 가까운 존에서는 실제 작업이 정한다.
    /// 재화가 -1 이면 만드는 것이 없다.
    /// </summary>
    public required ImmutableArray<GoodAmount> CoarseOutput { get; init; }

    /// <summary>서로 갈음하는 재화 묶음.</summary>
    public required ImmutableArray<ImmutableArray<int>> Substitutes { get; init; }

    /// <summary>운송로.</summary>
    public required ImmutableArray<RouteDef> Routes { get; init; }

    /// <summary>주기 이체.</summary>
    public required ImmutableArray<TransferDef> Transfers { get; init; }

    /// <summary>가계.</summary>
    public required HouseholdDef Household { get; init; }

    /// <summary>사회 규칙의 수치.</summary>
    public required SocialDef SocialRules { get; init; }

    /// <summary>선택 규칙의 수치.</summary>
    public required DecisionDef Decisions { get; init; }

    /// <summary>처리 등급. 없으면 전원이 활성이다.</summary>
    public FidelityDef? Fidelity { get; init; }

    /// <summary>정의 원문의 SHA-256.</summary>
    public required string SourceSha256 { get; init; }

    /// <summary>아이템의 재화 첨자. 추적하지 않으면 -1.</summary>
    public int GoodOf(ItemId item) => (uint)item.Value < (uint)_goodOfItem.Length ? _goodOfItem[item.Value] : -1;

    /// <summary>그 장소를 맡은 선언 계정의 첨자. 없으면 -1.</summary>
    public int AccountAt(PoiId poi) => (uint)poi.Value < (uint)_accountOfPoi.Length ? _accountOfPoi[poi.Value] : -1;

    /// <summary>재화의 이름.</summary>
    public string NameOf(int good) => Data.Items[Goods[good]].Id;

    /// <summary>재화가 먹을 것인가.</summary>
    public bool IsFood(int good) => Data.Items[Goods[good]].Category == ItemCategory.Food;

    /// <summary>그 계정이 값을 매기는 재화의 첨자. 없으면 -1.</summary>
    public int MarketIndex(int account, int good)
    {
        for (int i = 0; i < Markets.Length; i++)
        {
            if (Markets[i].Account == account && Markets[i].Good == good)
            {
                return i;
            }
        }

        return -1;
    }

    /// <summary>그 재화를 만드는 레시피. 없으면 null.</summary>
    public WorldRecipe? RecipeFor(int good)
    {
        foreach (WorldRecipe recipe in Recipes)
        {
            if (recipe.Output == good)
            {
                return recipe;
            }
        }

        return null;
    }

    /// <summary>
    /// 세계의 신원. 정의·마스터데이터·주민이 하나라도 다르면 다른 세계다 —
    /// 저널과 스냅숏은 이 값이 같을 때만 읽는다.
    /// </summary>
    public string IdentityOf(IReadOnlyList<Resident> residents, int timeScale)
    {
        ArgumentNullException.ThrowIfNull(residents);

        var text = new StringBuilder(SourceSha256.Length + (residents.Count * 8))
            .Append(SourceSha256).Append('\n').Append(Data.ContentHash).Append('\n').Append(timeScale);

        foreach (Resident resident in residents)
        {
            text.Append('\n').Append(resident.Id).Append(',').Append(resident.Profession)
                .Append(',').Append(resident.Home.Value).Append(',').Append(resident.Work.Value);
        }

        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text.ToString())));
    }
}

/// <summary>주민 한 사람. <paramref name="Id"/> 는 전역 NPC id 라 회차가 바뀌어도 같다.</summary>
public readonly record struct Resident(
    int Id, int Profession, int Faction, PoiId Home, PoiId Work, ZoneId Zone);
