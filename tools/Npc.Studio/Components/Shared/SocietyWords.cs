using System.Globalization;
using Npc.MasterData;
using Npc.Narrative;
using Npc.WorldSpec.Runs;

namespace Npc.Studio.Components.Shared;

/// <summary>관계 · 역사 · 결정의 이름을 화면 말로 바꾼다. 모르는 이름은 그대로 보인다.</summary>
internal static class SocietyWords
{
    /// <summary>모델이나 게임서버가 답해서 같은 조건으로 다시 돌려도 같지 않을 수 있는 것.</summary>
    public const string Varies = "다시 돌리면 다를 수 있다";

    /// <summary>답이 오기 전에 기록이 끝난 것. 거절과 다르다.</summary>
    public const string Pending = "미확정";

    /// <summary>역사 한 줄의 종류.</summary>
    public static string Fact(string kind) => kind switch
    {
        "Stopped" => "멈췄다",
        "Resumed" => "다시 이어졌다",
        "Stockout" => "바닥났다",
        "Restocked" => "다시 찼다",
        "PriceHigh" => "값이 기준의 두 배가 됐다",
        "PriceNormal" => "값이 기준으로 돌아왔다",
        "Helped" => "먹을 것을 나눴다",
        "Befriended" => "가까워졌다",
        "DayPassed" => "하루가 지났다",
        "TierChanged" => "처리 등급이 바뀌었다",
        "OwnerChanged" => "맡은 샤드가 바뀌었다",
        "DecisionAdopted" => "모델의 제안을 받아들였다",
        "DecisionRejected" => "모델의 제안을 버렸다",
        _ => kind,
    };

    /// <summary>역사 한 줄이 무엇의 일인가.</summary>
    /// <param name="data">물건의 이름을 찾는 데 쓴다.</param>
    /// <param name="fact">사건.</param>
    public static string What(MasterDataSet data, HistoryFact fact)
    {
        ArgumentNullException.ThrowIfNull(fact);

        return fact.Kind switch
        {
            "Befriended" => string.Create(CultureInfo.InvariantCulture, $"호감 {fact.Before} → {fact.After}"),
            "Helped" => EconomyWords.Good(data, fact.What),
            "Stockout" or "Restocked" or "PriceHigh" or "PriceNormal" => EconomyWords.Subject(data, fact.What),
            "DecisionRejected" when fact.What.Split('/') is [_, { } why] => Rejection(why),
            "DecisionAdopted" => string.Empty,
            "OwnerChanged" => string.Create(CultureInfo.InvariantCulture, $"{Place(data, fact.What)} · 샤드 {fact.Before} → {fact.After}"),
            _ => Place(data, fact.What),
        };
    }

    /// <summary>멈추거나 이어진 곳. <c>route:farm_road</c> 꼴이다.</summary>
    public static string Place(MasterDataSet data, string what) => what.Split(':', 2) switch
    {
        ["zone", { } zone] => "지역 " + Lexicon.Zone(data, zone),
        ["account", { } account] => EconomyWords.Account(data, account),
        _ => EconomyWords.Account(data, what),
    };

    /// <summary>고른 까닭이나 못 산 까닭.</summary>
    public static string Because(string because) => because switch
    {
        "Usual" => "찾던 것을 시장에서 샀다",
        "Substitute" => "다른 물건이 나아서 바꿨다",
        "Friend" => "가까운 사이라서",
        "OtherSeller" => "시장에 없어 곁의 장사꾼에게 샀다",
        "Hungry" => "급해서 비싼 값을 받아들였다",
        _ => EconomyWords.Why(because),
    };

    /// <summary>비교가 센 이름(<c>Bought/Friend</c>).</summary>
    public static string Reason(string name) => name.Split('/', 2) switch
    {
        ["Bought", { } because] => "샀다 — " + Because(because),
        ["Refused", { } because] => "못 샀다 — " + Because(because),
        ["Helped", _] => "먹을 것을 나눠 받았다",
        _ => name,
    };

    /// <summary>모델의 제안을 버린 까닭.</summary>
    public static string Rejection(string why) => why switch
    {
        "Blocked" => "모델을 부를 수 없었다",
        "OverBudget" => "하루 예산을 넘었다",
        "Unreachable" => "모델이 답하지 않았다",
        "Invalid" => "답이 검증을 통과하지 못했다",
        "Late" => "답이 늦었다",
        "Stale" => "그사이 사정이 바뀌었다",
        "Gone" => "그 주민이 이미 없었다",
        _ => why,
    };

    /// <summary>주민의 목표.</summary>
    public static string Goal(string? goal) => goal switch
    {
        null => "모름",
        "Routine" => "하던 일과를 한다",
        "FindFood" => "먹을 것을 구한다",
        "EarnCoins" => "먹을 것을 살 돈을 번다",
        _ => goal,
    };

    /// <summary>처리 등급.</summary>
    public static string Tier(string tier) => tier switch
    {
        "Active" => "관심 지역",
        "Local" => "가까운 지역",
        "Remote" => "먼 지역 — 한 사람씩 가끔",
        "Aggregate" => "먼 지역 — 한 덩어리로",
        _ => tier,
    };

    /// <summary>기억의 종류.</summary>
    public static string Memory(string kind) => kind switch
    {
        "Traded" => "거래했다",
        "Refused" => "거절당했다",
        "Talked" => "말을 섞었다",
        "WasHelped" => "도움을 받았다",
        "GaveHelp" => "도와주었다",
        _ => kind,
    };

    /// <summary>새 계획을 청한 결정에 돌아온 답.</summary>
    public static string Answer(ExplainedAnswer answer) => answer?.Status switch
    {
        "adopted" => "새 계획으로 갈아탔다",
        "rejected" => "답을 버렸다" + (answer.Reason is { } why ? " — " + why : null),
        "notAsked" => "이 회차는 모델을 부르지 않았다. 하던 계획을 그대로 따른다.",
        _ => "기록이 끝날 때까지 답이 오지 않았다. 거절된 것이 아니다.",
    };

    /// <summary>소수 한두 자리.</summary>
    public static string Rate(double value) => value.ToString(value < 10 ? "0.##" : "#,0.#", CultureInfo.InvariantCulture);

    /// <summary>직업의 이름.</summary>
    public static string Profession(MasterDataSet data, string id) => Lexicon.ArchetypeName(data, id);
}
