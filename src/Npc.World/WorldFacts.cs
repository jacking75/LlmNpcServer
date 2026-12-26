using System.Collections.Immutable;

namespace Npc.World;

/// <summary>거래가 성립하지 않은 까닭.</summary>
public enum TradeWhy : byte
{
    /// <summary>성립했다.</summary>
    None = 0,

    /// <summary>파는 이에게 물건이 없다.</summary>
    OutOfStock,

    /// <summary>재고가 적어 급한 사람에게만 판다.</summary>
    Rationed,

    /// <summary>받아들일 값을 넘었다.</summary>
    TooExpensive,

    /// <summary>사는 이에게 통화가 없다.</summary>
    NoCoins,

    /// <summary>시장이 닫혔다.</summary>
    MarketClosed,

    /// <summary>팔 물건을 들고 있지 않다.</summary>
    NothingToSell,

    /// <summary>시장 창고가 찼다.</summary>
    MarketFull,

    /// <summary>시장에 값을 치를 통화가 없다.</summary>
    MarketNoCoins,

    /// <summary>사고팔 자리가 아니다.</summary>
    NotHere,

    /// <summary>파는 이가 자기 몫을 남기느라 거절했다.</summary>
    SellerKeeps,

    /// <summary>예약한 뒤 끊겼다.</summary>
    Cancelled,

    /// <summary>사는 이가 그 물건을 이미 한도까지 들고 있다.</summary>
    BagFull,
}

/// <summary>주민의 지금 목표.</summary>
public enum Goal : byte
{
    /// <summary>하던 일과를 한다.</summary>
    Routine = 0,

    /// <summary>먹을 것을 구한다.</summary>
    FindFood,

    /// <summary>먹을 것을 살 돈을 번다.</summary>
    EarnCoins,
}

/// <summary>처리 등급. 인지 LOD 와 다른 축이다.</summary>
public enum Fidelity : byte
{
    /// <summary>관심 존. 런타임이 전부 돌린다.</summary>
    Active = 0,

    /// <summary>가까운 존. 런타임이 돌리고 목표 검토만 뜸하다.</summary>
    Local,

    /// <summary>먼 존. 런타임에서 내리고 개체별로 거칠게 갱신한다.</summary>
    Remote,

    /// <summary>비활성 존. 존 하나를 한 덩어리로 갱신한다.</summary>
    Aggregate,
}

/// <summary>충격의 대상.</summary>
public enum ShockKind : byte
{
    /// <summary>공급원.</summary>
    Source = 1,

    /// <summary>운송로.</summary>
    Route,

    /// <summary>계정(시장·일터).</summary>
    Account,

    /// <summary>관심 존.</summary>
    Focus,
}

/// <summary>기억의 종류.</summary>
public enum MemoryKind : byte
{
    /// <summary>거래했다.</summary>
    Traded = 1,

    /// <summary>거절당했다.</summary>
    Refused,

    /// <summary>말을 섞었다.</summary>
    Talked,

    /// <summary>도움을 받았다.</summary>
    WasHelped,

    /// <summary>도왔다.</summary>
    GaveHelp,
}

/// <summary>관계 한 줄. 실제로 부딪친 상대만 있다.</summary>
public readonly record struct Relation(int Other, int Affinity, int Interactions, long LastTick, long LastTalkTick);

/// <summary>기억 한 줄. <paramref name="Cause"/> 는 근거가 된 저널 순번이다.</summary>
public readonly record struct Memory(MemoryKind Kind, int Other, int Good, int Importance, long Tick, long Cause);

/// <summary>역사에 적는 사실의 종류.</summary>
public enum HistoryKind : byte
{
    /// <summary>밖에서 멈췄다.</summary>
    Stopped = 1,

    /// <summary>밖에서 되살렸다.</summary>
    Resumed,

    /// <summary>시장의 재고가 0 이 됐다.</summary>
    Stockout,

    /// <summary>품절이 풀렸다.</summary>
    Restocked,

    /// <summary>값이 기준가의 두 배에 닿았다.</summary>
    PriceHigh,

    /// <summary>값이 기준가로 돌아왔다.</summary>
    PriceNormal,

    /// <summary>먹을 것을 나눠 주었다.</summary>
    Helped,

    /// <summary>도울 만큼 가까워졌다.</summary>
    Befriended,

    /// <summary>하루가 지났다. 앞뒤 값은 그날의 거래 건수와 실패 건수다.</summary>
    DayPassed,

    /// <summary>존의 처리 등급이 바뀌었다.</summary>
    TierChanged,

    /// <summary>고중요도 결정이 채택됐다.</summary>
    DecisionAdopted,

    /// <summary>고중요도 결정이 거절됐다.</summary>
    DecisionRejected,

    /// <summary>존을 맡은 샤드가 바뀌었다. 앞뒤 값은 샤드 번호다.</summary>
    OwnerChanged,
}

/// <summary>역사 한 줄. 전부 저널에 있는 사실에서 나온다. 만들어 낸 문장은 없다.</summary>
public readonly record struct HistoryEntry(
    long Id, long Tick, HistoryKind Kind, long Cause, int Actor, int Subject, int Place, int Target, int Before,
    int After);

/// <summary>열려 있는 예약 하나.</summary>
public sealed record OpenOp(
    RecordKind Kind, uint Correlation, long Seq, long Tick, int Place, int Subject,
    ImmutableArray<int> Args, ImmutableArray<Posting> Holds);

/// <summary>제안을 거절한 까닭. 번호는 저널에 남으므로 바꾸지 않는다.</summary>
public enum DecisionWhy : byte
{
    /// <summary>거절하지 않았다. 채택이다.</summary>
    None = 0,

    /// <summary>쓸 모델이 없다. 킬스위치나 브레이커가 끊었다.</summary>
    Blocked,

    /// <summary>예산이 없다.</summary>
    OverBudget,

    /// <summary>모델에 닿지 못했다.</summary>
    Unreachable,

    /// <summary>답이 검증을 통과하지 못했다.</summary>
    Invalid,

    /// <summary>기한 안에 답이 없었다.</summary>
    Late,

    /// <summary>기다리는 사이에 목표가 바뀌었다.</summary>
    Stale,

    /// <summary>그 주민이 관심 밖으로 나갔다.</summary>
    Gone,
}

/// <summary>답을 기다리는 고중요도 결정.</summary>
public readonly record struct OpenDecision(int RequestId, int Resident, int GoalVersion, long Seq, long Tick, long Deadline);

/// <summary>그날의 합계.</summary>
public enum DayCount
{
    /// <summary>확정된 거래.</summary>
    Trades = 0,

    /// <summary>성립하지 않은 거래.</summary>
    Failures,

    /// <summary>끼니.</summary>
    Meals,

    /// <summary>거른 끼니.</summary>
    MissedMeals,

    /// <summary>나눔.</summary>
    Helps,

    /// <summary>대화.</summary>
    Talks,

    /// <summary>칸 수.</summary>
    Length,
}

/// <summary>원장의 규칙을 깨는 기록이다. 적용하지 않았다.</summary>
public sealed class WorldInvariantException(string message) : Exception(message);
