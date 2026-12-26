using System.Collections.Immutable;
using System.Text.Json;
using Npc.WorldSpec.Diagnostics;

namespace Npc.WorldSpec.Runs;

/// <summary>분개 한 줄. 계정은 <c>npc:번호</c> · 선언 계정 id · <c>source:</c> · <c>route:</c> · 경계 이름이다.</summary>
public sealed record LedgerPosting(string Account, string Good, int Amount);

/// <summary>거래에서 견준 후보 하나.</summary>
/// <param name="Amount">살 수 있던 양. 시장의 재고가 아니다.</param>
/// <param name="Cost">점수. 가장 낮은 것을 산다. 값 ÷ 기준가의 천분율에 갈음과 관계를 더하고 뺀 것이다.</param>
/// <param name="Why">살 수 없던 까닭. <c>None</c> 이면 살 수 있었다.</param>
public sealed record LedgerCandidate(string Good, string Seller, int Price, int Amount, int Cost, string Why);

/// <summary>
/// 원장 한 줄. <c>/world/ledger</c> 와 같은 모양이다. 주민은 NPC id 로 말한다.
/// </summary>
/// <param name="Seq">순번.</param>
/// <param name="Tick">틱.</param>
/// <param name="Kind">종류.</param>
/// <param name="Cause">원인이 된 기록의 순번. 없으면 0.</param>
/// <param name="Npc">당사자.</param>
/// <param name="Other">상대.</param>
/// <param name="Place">장소.</param>
/// <param name="Correlation">이 일을 부른 명령의 상관 번호.</param>
/// <param name="Why">성립하지 않은 까닭.</param>
/// <param name="Good">재화.</param>
/// <param name="Amount">수량.</param>
/// <param name="Postings">분개.</param>
/// <param name="Candidates">거래에서 견준 후보.</param>
public sealed record LedgerEntry(
    long Seq, long Tick, string Kind, long Cause, int? Npc, int? Other, string? Place, uint Correlation, string? Why,
    string? Good, int Amount, ImmutableArray<LedgerPosting> Postings, ImmutableArray<LedgerCandidate> Candidates);

/// <summary>원장 한 쪽.</summary>
/// <param name="Oldest">남아 있는 가장 오래된 순번. 그 앞은 세계의 저널에만 있다.</param>
/// <param name="Last">마지막 순번.</param>
/// <param name="Next">다음 쪽의 <c>after</c>.</param>
/// <param name="Entries">줄.</param>
public sealed record LedgerSlice(long Oldest, long Last, long Next, ImmutableArray<LedgerEntry> Entries);

/// <summary>끝난 회차의 원장 파일(<c>npc.world.ledger/1</c>).</summary>
public sealed class EconomyLedger
{
    /// <summary>파일 형식 이름.</summary>
    public const string Schema = "npc.world.ledger/1";

    private EconomyLedger(long oldest, long last, ImmutableArray<LedgerEntry> entries) =>
        (Oldest, Last, Entries) = (oldest, last, entries);

    /// <summary>남은 가장 오래된 순번. 1 보다 크면 앞이 잘렸다.</summary>
    public long Oldest { get; }

    /// <summary>마지막 순번.</summary>
    public long Last { get; }

    /// <summary>전부. 순번 오름차순이다.</summary>
    public ImmutableArray<LedgerEntry> Entries { get; }

    /// <summary>파일을 읽는다.</summary>
    /// <exception cref="WorldSpecException">모르는 형식이거나 깨졌다.</exception>
    public static EconomyLedger Read(string path)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);

        try
        {
            using IEnumerator<string> lines = File.ReadLines(path).GetEnumerator();
            Header head = lines.MoveNext()
                ? JsonSerializer.Deserialize<Header>(lines.Current, EconomyReport.Json)!
                : throw EconomyReport.Broke(path, "비어 있다");

            if (head.Schema != Schema)
            {
                throw EconomyReport.Broke(path, $"형식이 {Schema} 이 아니라 {head.Schema} 다");
            }

            var entries = ImmutableArray.CreateBuilder<LedgerEntry>();

            while (lines.MoveNext())
            {
                entries.Add(JsonSerializer.Deserialize<LedgerEntry>(lines.Current, EconomyReport.Json)!);
            }

            return new EconomyLedger(head.Oldest, head.Last, entries.ToImmutable());
        }
        catch (JsonException e)
        {
            throw EconomyReport.Broke(path, e.Message);
        }
    }

    /// <summary>한 쪽. 서버의 <c>/world/ledger</c> 와 같은 뜻이다.</summary>
    /// <param name="after">이 순번 뒤부터.</param>
    /// <param name="limit">줄 수.</param>
    /// <param name="npc">이 NPC 가 당사자이거나 상대인 것만.</param>
    /// <param name="kind">이 종류만.</param>
    public LedgerSlice Page(long after, int limit, int? npc = null, string? kind = null)
    {
        ImmutableArray<LedgerEntry> page =
        [
            .. Entries
                .SkipWhile(e => e.Seq <= after)
                .Where(e => (npc is null || e.Npc == npc || e.Other == npc)
                    && (kind is null || string.Equals(e.Kind, kind, StringComparison.OrdinalIgnoreCase)))
                .Take(limit),
        ];

        return new LedgerSlice(Oldest, Last, page.Length == limit ? page[^1].Seq : Last, page);
    }

    /// <summary>이 틱보다 앞선 마지막 순번. <see cref="Page"/> 의 <c>after</c> 에 넣으면 그 틱부터 나온다.</summary>
    /// <param name="tick">틱.</param>
    public long Before(long tick) => Entries.LastOrDefault(e => e.Tick < tick)?.Seq ?? Oldest - 1;

    /// <summary>
    /// 이 명령이 부른 거래. 성립했거나 실패한 줄이다. 거래가 아니었거나 앞이 잘려 나갔으면 null.
    /// </summary>
    /// <param name="npc">NPC id.</param>
    /// <param name="correlation">명령의 상관 번호.</param>
    public LedgerEntry? TradeOf(int npc, uint correlation) => Entries.FirstOrDefault(
        e => e.Correlation == correlation && e.Npc == npc && e.Kind is "TradeSettled" or "TradeFailed");

    private sealed record Header(string Schema, long Oldest, long Last);
}
