using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Serialization;
using Npc.WorldSpec.Diagnostics;

namespace Npc.WorldSpec.Runs;

/// <summary>재화 하나의 수지. 보유 = 초기 + 생산 − 소비 − 폐기 − 내보냄.</summary>
/// <param name="Away">다른 샤드로 내보낸 것에서 받은 것을 뺀 양. 나누지 않은 세계면 0 이고 파일에 없다.</param>
public sealed record GoodStock(
    string Id, long Initial, long Produced, long Consumed, long Discarded, long Held,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] long Away = 0);

/// <summary>시장이 값을 매기는 재화 하나.</summary>
/// <param name="Unmet">지난 주기에 사려다 못 산 양.</param>
/// <param name="Stockout">바닥났는가.</param>
/// <param name="Closed">시장이 닫혔는가.</param>
public sealed record MarketState(
    string Account, string Good, int Price, int BasePrice, int Stock, int TargetStock, int Unmet, bool Stockout, bool Closed);

/// <summary>선언 계정 하나가 가진 것.</summary>
public sealed record AccountState(string Id, string Role, bool Closed, ImmutableSortedDictionary<string, int> Holdings);

/// <summary>공급원에 남은 양이나 길 위에 있는 짐.</summary>
/// <param name="Stopped">끊겼는가.</param>
public sealed record FlowState(string Id, string Good, int Amount, bool Stopped);

/// <summary>경제 한 장. <c>/world/economy</c> 와 보고서의 <c>economy</c> 가 같은 모양이다.</summary>
public sealed record EconomyState(
    long Tick, ImmutableArray<GoodStock> Goods, ImmutableArray<MarketState> Markets, ImmutableArray<AccountState> Accounts,
    ImmutableArray<FlowState> Sources, ImmutableArray<FlowState> Routes);

/// <summary>경제 주기 하나. 배열의 차례는 <see cref="EconomySeries"/> 의 이름표와 같다.</summary>
/// <param name="Tick">주기가 끝난 틱.</param>
/// <param name="Hungry">끼니를 두 번 넘게 거른 주민 수.</param>
public sealed record EconomyPoint(
    long Tick, ImmutableArray<int> Prices, ImmutableArray<int> Stocks, ImmutableArray<long> Produced,
    ImmutableArray<long> Consumed, int Trades, int Refused, int Hungry);

/// <summary>주기마다의 값·재고·생산·소비. <c>/world/series</c> 와 같은 모양이다.</summary>
/// <param name="Markets"><c>계정/재화</c>.</param>
/// <param name="Goods">재화.</param>
/// <param name="Points">오래된 것이 앞이다.</param>
public sealed record EconomySeries(
    ImmutableArray<string> Markets, ImmutableArray<string> Goods, ImmutableArray<EconomyPoint> Points);

/// <summary>하루 동안 한 직업이 한 장소로 떠난 횟수.</summary>
public sealed record TripCount(int Day, string Profession, string Place, int Count);

/// <summary>하루 동안 한 직업이 한 까닭으로 거래하지 못한 횟수.</summary>
public sealed record RefusalCount(int Day, string Profession, string Good, string Why, int Count);

/// <summary>직업마다 가진 것의 합.</summary>
public sealed record GroupState(string Profession, int Residents, ImmutableSortedDictionary<string, int> Holdings, int Hungry);

/// <summary>세계 갱신이 틱에 쓴 벽시계 시간과 할당. 돌릴 때마다 다르므로 판정에 쓰지 않는다.</summary>
public sealed record WorldTiming(double CostP50Ms, double CostP99Ms, double CostMaxMs, long CostBytesPerTick);

/// <summary>
/// 독립 세계의 보고서(<c>npc.world.report/1</c>)를 읽은 것. <b>여기서 셈하지 않는다</b> — 값·재고·합계는 전부 세계가 낸 것이다.
/// </summary>
public sealed record EconomyReport
{
    /// <summary>파일 형식 이름.</summary>
    public const string CurrentSchema = "npc.world.report/1";

    /// <summary>세계의 JSON 표기. 살아 있는 서버의 질의도 이것으로 읽는다.</summary>
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true,
        NumberHandling = JsonNumberHandling.Strict,
    };

    /// <summary>파일 형식 이름.</summary>
    public required string Schema { get; init; }

    /// <summary>규칙 파일이 정한 이름.</summary>
    public required string WorldId { get; init; }

    /// <summary>끝난 틱.</summary>
    public required long Tick { get; init; }

    /// <summary>원장의 줄 수.</summary>
    public long Seq { get; init; }

    /// <summary>주민 수.</summary>
    public required int Residents { get; init; }

    /// <summary>세계 상태의 해시. 같은 입력이면 같다.</summary>
    public required string StateHash { get; init; }

    /// <summary>저장소가 고장났으면 그 까닭.</summary>
    public string? Fault { get; init; }

    /// <summary>처리 등급마다의 주민 수. 끝난 순간의 것이다.</summary>
    public ImmutableSortedDictionary<string, int> Tiers { get; init; } = ImmutableSortedDictionary<string, int>.Empty;

    /// <summary>깨진 원장 규칙. 비어 있어야 정상이다.</summary>
    public required ImmutableArray<string> Broken { get; init; }

    /// <summary>끝난 순간의 경제.</summary>
    public required EconomyState Economy { get; init; }

    /// <summary>주기마다의 기록.</summary>
    public required EconomySeries Series { get; init; }

    /// <summary>날마다 누가 어디로 떠났는가.</summary>
    public required ImmutableArray<TripCount> Trips { get; init; }

    /// <summary>날마다 누가 무엇을 왜 못 사고팔았는가.</summary>
    public required ImmutableArray<RefusalCount> Refusals { get; init; }

    /// <summary>직업마다의 형편.</summary>
    public required ImmutableArray<GroupState> Groups { get; init; }

    /// <summary>관계의 크기와 날마다의 접촉. 사회를 기록하기 전의 서버가 쓴 보고서면 null.</summary>
    public SocialState? Social { get; init; }

    /// <summary>역사의 마지막 500줄. 전부는 역사 파일에 있다.</summary>
    public HistorySlice? History { get; init; }

    /// <summary>세계 갱신에 든 시간.</summary>
    public WorldTiming? Timing { get; init; }

    /// <summary>모델에게 물은 결정. 기록하기 전의 서버가 쓴 보고서면 null.</summary>
    public ProposalState? Proposals { get; init; }

    /// <summary>파일을 읽는다.</summary>
    /// <exception cref="WorldSpecException">모르는 형식이거나 깨졌다.</exception>
    public static EconomyReport Read(string path)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);

        try
        {
            EconomyReport report = JsonSerializer.Deserialize<EconomyReport>(File.ReadAllBytes(path), Json)!;

            return report.Schema == CurrentSchema
                ? report
                : throw Broke(path, $"형식이 {CurrentSchema} 이 아니라 {report.Schema} 다");
        }
        catch (JsonException e)
        {
            throw Broke(path, e.Message);
        }
    }

    internal static WorldSpecException Broke(string path, string why)
    {
        var bag = new DiagnosticBag();
        bag.Error("W651", string.Empty, $"{path}: {why}");

        return new WorldSpecException(bag.Items);
    }
}
