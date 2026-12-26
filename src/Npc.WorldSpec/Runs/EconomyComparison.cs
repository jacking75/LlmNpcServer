using System.Collections.Immutable;

namespace Npc.WorldSpec.Runs;

/// <summary>한 주기의 두 값.</summary>
/// <param name="Tick">주기가 끝난 틱.</param>
/// <param name="Left">왼쪽 회차.</param>
/// <param name="Right">오른쪽 회차.</param>
public sealed record EconomyGap(long Tick, long Left, long Right);

/// <summary>달라진 수치 하나.</summary>
/// <param name="What"><c>price</c> · <c>stock</c>(시장마다) · <c>produced</c> · <c>consumed</c>(재화마다) · <c>trades</c> · <c>refused</c> · <c>hungry</c>.</param>
/// <param name="Subject">시장(<c>계정/재화</c>)이나 재화. 마을 전체의 것이면 null.</param>
/// <param name="First">처음 달라진 주기.</param>
/// <param name="Largest">가장 많이 달라진 주기.</param>
/// <param name="Last">마지막 주기. 두 값이 같으면 회차가 끝날 때는 돌아온 것이다.</param>
public sealed record EconomyShift(string What, string? Subject, EconomyGap First, EconomyGap Largest, EconomyGap Last);

/// <summary>하루 동안 시장 하나.</summary>
/// <param name="Market"><c>계정/재화</c>.</param>
/// <param name="Price">그날 끝의 값.</param>
/// <param name="LowestStock">그날 가장 적었던 재고.</param>
public sealed record MarketDay(string Market, int Price, int LowestStock);

/// <summary>하루 동안 재화 하나.</summary>
public sealed record GoodDay(string Good, long Produced, long Consumed);

/// <summary>회차의 하루. 주기의 기록을 하루씩 묶은 것이다.</summary>
/// <param name="Day">0 부터 센다. 보고서의 <c>trips</c> · <c>refusals</c> 와 같은 날이다.</param>
/// <param name="Markets">시장.</param>
/// <param name="Goods">재화.</param>
/// <param name="Trades">성립한 거래.</param>
/// <param name="Refused">성립하지 않은 거래.</param>
/// <param name="Hungry">그날 가장 많았던 굶은 주민 수.</param>
public sealed record EconomyDay(
    int Day, ImmutableArray<MarketDay> Markets, ImmutableArray<GoodDay> Goods, int Trades, int Refused, int Hungry)
{
    /// <summary>주기의 기록을 묶는다.</summary>
    /// <param name="series">주기의 기록.</param>
    /// <param name="ticksPerDay">게임 하루의 틱 수.</param>
    public static ImmutableArray<EconomyDay> Of(EconomySeries series, long ticksPerDay)
    {
        ArgumentNullException.ThrowIfNull(series);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(ticksPerDay);

        // 주기의 틱은 끝난 틱이다. 날이 바뀌는 틱에 끝난 주기는 앞날의 것이다.
        return [.. series.Points.GroupBy(p => (int)((p.Tick - 1) / ticksPerDay)).Select(day => new EconomyDay(
            day.Key,
            [.. series.Markets.Select((m, i) => new MarketDay(m, day.Last().Prices[i], day.Min(p => p.Stocks[i])))],
            [.. series.Goods.Select((g, i) => new GoodDay(g, day.Sum(p => p.Produced[i]), day.Sum(p => p.Consumed[i])))],
            day.Sum(p => p.Trades), day.Sum(p => p.Refused), day.Max(p => p.Hungry)))];
    }
}

/// <summary>하루 동안 센 것 하나가 다르다.</summary>
/// <param name="Day">0 부터 센다.</param>
/// <param name="Profession">직업.</param>
/// <param name="Name">장소나 재화.</param>
/// <param name="Why">거절의 까닭. 이동이면 null.</param>
/// <param name="Left">왼쪽 횟수.</param>
/// <param name="Right">오른쪽 횟수.</param>
public sealed record EconomyCount(int Day, string Profession, string Name, string? Why, long Left, long Right);

/// <summary>
/// 두 회차의 값·재고·거래가 언제부터 어떻게 달라졌는가. <b>세계가 남긴 주기의 기록만 견준다.</b>
/// </summary>
/// <param name="Shock">두 회차에서 하나만 다른 세계 지시. 없거나 둘 이상이면 null.</param>
/// <param name="Shifts">
/// 달라진 수치. 먼저 달라진 순서다. <b>순서이지 인과의 증명이 아니다</b> — 무엇이 무엇을 불렀는지는 원장의 원인을 따라간다.
/// </param>
/// <param name="LeftDays">왼쪽 회차의 날마다.</param>
/// <param name="RightDays">오른쪽 회차의 날마다.</param>
/// <param name="Trips">날 · 직업 · 장소마다 떠난 횟수의 차이. 많이 달라진 순서다.</param>
/// <param name="Refusals">날 · 직업 · 재화 · 까닭마다 거절의 차이. 많이 달라진 순서다.</param>
public sealed record EconomyComparison(
    RunShock? Shock,
    ImmutableArray<EconomyShift> Shifts,
    ImmutableArray<EconomyDay> LeftDays,
    ImmutableArray<EconomyDay> RightDays,
    ImmutableArray<EconomyCount> Trips,
    ImmutableArray<EconomyCount> Refusals)
{
    /// <summary>견준다. 둘 다 독립 세계의 회차가 아니면 null.</summary>
    public static EconomyComparison? Of(RunRecord left, RunRecord right)
    {
        ArgumentNullException.ThrowIfNull(left);
        ArgumentNullException.ThrowIfNull(right);

        if (left.Economy is not { } a || right.Economy is not { } b)
        {
            return null;
        }

        return new EconomyComparison(
            RunShock.Between(left, right),
            [.. Shift(a.Series, b.Series).OrderBy(s => s.First.Tick).ThenBy(s => s.What, StringComparer.Ordinal)
                .ThenBy(s => s.Subject, StringComparer.Ordinal)],
            EconomyDay.Of(a.Series, RunTimeline.TicksPerDay(left.Manifest)),
            EconomyDay.Of(b.Series, RunTimeline.TicksPerDay(right.Manifest)),
            Differences(
                a.Trips.ToDictionary(t => (t.Day, t.Profession, t.Place, (string?)null), t => t.Count),
                b.Trips.ToDictionary(t => (t.Day, t.Profession, t.Place, (string?)null), t => t.Count)),
            Differences(
                a.Refusals.ToDictionary(r => (r.Day, r.Profession, r.Good, (string?)r.Why), r => r.Count),
                b.Refusals.ToDictionary(r => (r.Day, r.Profession, r.Good, (string?)r.Why), r => r.Count)));
    }

    private static IEnumerable<EconomyShift> Shift(EconomySeries left, EconomySeries right)
    {
        Dictionary<long, EconomyPoint> other = right.Points.ToDictionary(p => p.Tick);
        (EconomyPoint Left, EconomyPoint Right)[] pairs =
            [.. left.Points.Where(p => other.ContainsKey(p.Tick)).Select(p => (p, other[p.Tick]))];
        var shifts = new List<EconomyShift>();

        // 규칙이 다르면 시장과 재화가 다를 수 있다. 양쪽에 다 있는 것만 견준다.
        foreach (string market in left.Markets.Intersect(right.Markets))
        {
            (int i, int j) = (left.Markets.IndexOf(market), right.Markets.IndexOf(market));
            Add("price", market, p => p.Prices[i], p => p.Prices[j]);
            Add("stock", market, p => p.Stocks[i], p => p.Stocks[j]);
        }

        foreach (string good in left.Goods.Intersect(right.Goods))
        {
            (int i, int j) = (left.Goods.IndexOf(good), right.Goods.IndexOf(good));
            Add("produced", good, p => p.Produced[i], p => p.Produced[j]);
            Add("consumed", good, p => p.Consumed[i], p => p.Consumed[j]);
        }

        Add("trades", null, p => p.Trades, p => p.Trades);
        Add("refused", null, p => p.Refused, p => p.Refused);
        Add("hungry", null, p => p.Hungry, p => p.Hungry);

        return shifts;

        void Add(string what, string? subject, Func<EconomyPoint, long> a, Func<EconomyPoint, long> b)
        {
            EconomyGap[] gaps = [.. pairs.Select(p => new EconomyGap(p.Left.Tick, a(p.Left), b(p.Right)))];

            if (gaps.FirstOrDefault(g => g.Left != g.Right) is { } first)
            {
                shifts.Add(new EconomyShift(what, subject, first, gaps.MaxBy(g => Math.Abs(g.Left - g.Right))!, gaps[^1]));
            }
        }
    }

    private static ImmutableArray<EconomyCount> Differences(
        Dictionary<(int Day, string Profession, string Name, string? Why), int> left,
        Dictionary<(int Day, string Profession, string Name, string? Why), int> right) =>
        [.. left.Keys.Union(right.Keys)
            .Select(k => new EconomyCount(
                k.Day, k.Profession, k.Name, k.Why, left.GetValueOrDefault(k), right.GetValueOrDefault(k)))
            .Where(d => d.Left != d.Right)
            .OrderByDescending(d => Math.Abs(d.Left - d.Right)).ThenBy(d => d.Day)
            .ThenBy(d => d.Profession, StringComparer.Ordinal).ThenBy(d => d.Name, StringComparer.Ordinal)
            .ThenBy(d => d.Why, StringComparer.Ordinal)];
}
