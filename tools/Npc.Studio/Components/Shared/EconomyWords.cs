using System.Collections.Immutable;
using System.Globalization;
using Npc.MasterData;
using Npc.Narrative;
using Npc.WorldSpec.Runs;

namespace Npc.Studio.Components.Shared;

/// <summary>
/// 화면이 보는 경제 한 벌. 돌고 있는 서버의 답이든 끝난 회차의 보고서든 같은 모양이라 같은 화면이 그린다.
/// </summary>
/// <param name="Data">물건과 직업의 이름을 찾는 데 쓴다.</param>
/// <param name="State">지금(끝난 순간)의 재고와 값.</param>
/// <param name="Series">주기마다의 기록.</param>
/// <param name="Clock">틱을 시각으로 옮기는 법. 서버가 시간을 맡기지 않았으면 null.</param>
/// <param name="Broken">깨진 원장 규칙.</param>
/// <param name="Fault">저장소가 고장났으면 그 까닭.</param>
/// <param name="Report">끝난 회차의 보고서. 도는 중이면 null.</param>
public sealed record EconomyScreen(
    MasterDataSet Data, EconomyState State, EconomySeries Series, GameClock? Clock,
    ImmutableArray<string> Broken, string? Fault, EconomyReport? Report)
{
    /// <summary>스냅숏을 남기지 못하고 있으면 그 까닭. 세계는 멈추지 않는다.</summary>
    public string? Snapshot { get; init; }

    /// <summary>끝난 회차의 것.</summary>
    /// <returns>독립 세계의 회차가 아니면 null.</returns>
    public static EconomyScreen? Of(RunRecord run) => run.Economy is not { } report ? null : new EconomyScreen(
        run.Data, report.Economy, report.Series, GameClock.Of(run.Manifest), report.Broken, report.Fault, report);

    /// <summary>틱의 게임 시각. 모르면 틱 번호다.</summary>
    public string At(long tick) => Clock?.At(tick) ?? EconomyWords.Tick(tick);
}

/// <summary>원장과 경제 기록의 이름을 화면 말로 바꾼다. 모르는 이름은 그대로 보인다.</summary>
internal static class EconomyWords
{
    /// <summary>원장에서 골라 볼 수 있는 종류. 화면에 보이는 순서다.</summary>
    public static readonly ImmutableArray<string> Kinds =
    [
        "TradeSettled", "TradeFailed", "WorkSettled", "WorkFailed", "Consumed", "ConsumeFailed", "ShipmentSent",
        "ShipmentArrived", "PeriodClosed", "Shock", "Transferred", "Moved", "Talked", "Helped", "TierChanged",
        "DecisionOpened", "DecisionClosed",
    ];

    /// <summary>원장 줄의 종류.</summary>
    public static string Kind(string kind) => kind switch
    {
        "EpochOpened" => "세계가 열렸다",
        "WorkReserved" => "일을 시작했다",
        "WorkSettled" => "일을 마쳤다",
        "WorkFailed" => "일을 못 했다",
        "TradeReserved" => "거래를 잡았다",
        "TradeSettled" => "거래했다",
        "TradeFailed" => "거래를 못 했다",
        "Consumed" => "먹었다",
        "ConsumeFailed" => "먹을 것이 없었다",
        "Moved" => "일터에 넣거나 꺼냈다",
        "Transferred" => "정기 이체",
        "ShipmentSent" => "짐이 떠났다",
        "ShipmentArrived" => "짐이 닿았다",
        "PeriodClosed" => "주기를 마감했다",
        "Shock" => "밖에서 끊거나 이었다",
        "Talked" => "이야기했다",
        "Helped" => "먹을 것을 나눴다",
        "DayClosed" => "하루를 마감했다",
        "TierChanged" => "처리 등급이 바뀌었다",
        "RemoteStepped" => "먼 주민을 셈했다",
        "AggregateStepped" => "먼 지역을 셈했다",
        "DecisionOpened" => "중요한 결정을 물었다",
        "DecisionClosed" => "중요한 결정이 끝났다",
        "Forgotten" => "관계와 기억을 지웠다",
        "Sent" => "다른 샤드로 보냈다",
        "Received" => "다른 샤드에서 받았다",
        _ => kind,
    };

    /// <summary>거래나 일이 성립하지 않은 까닭.</summary>
    public static string Why(string why) => why switch
    {
        "None" => "살 수 있었다",
        "OutOfStock" => "물건이 없다",
        "Rationed" => "재고가 적어 급한 사람에게만 판다",
        "TooExpensive" => "값이 비싸다",
        "NoCoins" => "돈이 없다",
        "MarketClosed" => "시장이 닫혔다",
        "NothingToSell" => "팔 물건이 없다",
        "MarketFull" => "시장 창고가 찼다",
        "MarketNoCoins" => "시장에 돈이 없다",
        "NotHere" => "사고팔 자리가 아니다",
        "SellerKeeps" => "파는 이가 자기 몫을 남겼다",
        "Cancelled" => "도중에 끊겼다",
        "BagFull" => "더 들 수 없다",
        _ => RunWords.Failure(why),
    };

    /// <summary>선언 계정의 구실.</summary>
    public static string Role(string role) => role switch
    {
        "Market" => "사고파는 곳",
        "Workshop" => "만드는 곳",
        "Treasury" => "금고",
        _ => role,
    };

    /// <summary>
    /// 장소의 이름. 개체 id 면 세계가 정한 이름에 번호를 붙이고, 유형이면 유형의 이름이다. 둘 다 아니면 그대로 보인다.
    /// </summary>
    public static string Place(MasterDataSet data, string id) =>
        data.Pois.TryGet(id, out PoiDef poi) ? Lexicon.PlaceName(data, poi) : Lexicon.PlaceType(data, id);

    /// <summary>원장의 계정. 계정에는 이름이 없다. id 가 장소의 것이면 그 장소의 이름으로 부르고 아니면 적은 그대로다.</summary>
    public static string Account(MasterDataSet data, string account) => account switch
    {
        "initial" => "처음 재고",
        "produced" => "세계 밖(생김)",
        "consumed" => "세계 밖(먹음)",
        "discarded" => "세계 밖(버림)",
        "away" => "다른 샤드",
        _ when account.StartsWith("source:", StringComparison.Ordinal) => "공급원 " + Place(data, account["source:".Length..]),
        _ when account.StartsWith("route:", StringComparison.Ordinal) => "길 " + account["route:".Length..],
        _ => Place(data, account),
    };

    /// <summary>원장의 계정. 주민이면 그 이름이다.</summary>
    /// <param name="data">장소의 이름을 찾는 데 쓴다.</param>
    /// <param name="account">계정. 없으면 빈 문자열이다.</param>
    /// <param name="nameOf">NPC 의 이름.</param>
    public static string Party(MasterDataSet data, string? account, Func<int, string> nameOf) =>
        account is null ? string.Empty
        : account.StartsWith("npc:", StringComparison.Ordinal) && int.TryParse(account.AsSpan(4), CultureInfo.InvariantCulture, out int npc)
            ? nameOf(npc)
            : Account(data, account);

    /// <summary>두 회차에서 달라진 수치.</summary>
    public static string What(string what) => what switch
    {
        "price" => "값",
        "stock" => "재고",
        "produced" => "만든 양",
        "consumed" => "쓴 양",
        "trades" => "거래",
        "refused" => "거래 못 함",
        "hungry" => "굶은 주민",
        _ => what,
    };

    /// <summary>시장(<c>계정/재화</c>)이나 재화의 이름.</summary>
    public static string Subject(MasterDataSet data, string? subject)
    {
        if (subject is null)
        {
            return "마을 전체";
        }

        int slash = subject.IndexOf('/', StringComparison.Ordinal);

        return slash < 0 ? Good(data, subject) : $"{Good(data, subject[(slash + 1)..])} ({Account(data, subject[..slash])})";
    }

    /// <summary>재화의 이름. 통화는 아이템이 아니라 사전에 없을 수 있다.</summary>
    public static string Good(MasterDataSet data, string good) => Lexicon.ItemName(data, good);

    /// <summary>수.</summary>
    public static string Count(long value) => value.ToString("N0", CultureInfo.InvariantCulture);

    /// <summary>보고서의 날. 회차가 시작한 시각부터 24시간씩 끊은 것이라 달력의 날과 어긋난다.</summary>
    public static string Day(int day) => string.Create(CultureInfo.InvariantCulture, $"{day + 1}번째 24시간");

    /// <summary>시각을 모를 때의 틱.</summary>
    public static string Tick(long tick) => string.Create(CultureInfo.InvariantCulture, $"{tick:N0}틱");
}
