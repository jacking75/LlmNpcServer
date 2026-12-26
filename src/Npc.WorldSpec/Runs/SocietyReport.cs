using System.Collections.Immutable;
using System.Text.Json;

namespace Npc.WorldSpec.Runs;

/// <summary>한 세력이 다른 세력을 보는 눈. -100~100.</summary>
public sealed record ReputationState(string Faction, string Other, int Value);

/// <summary>관계의 크기와 날마다의 접촉. 보고서의 <c>social</c> 과 같은 모양이다.</summary>
/// <param name="Relations">관계 줄의 총수. 양쪽이 한 줄씩 가진다.</param>
/// <param name="Fullest">한 주민이 가진 가장 많은 줄.</param>
/// <param name="MaxRelations">한 주민의 상한.</param>
public sealed record SocialState(
    int Relations, int Fullest, int MaxRelations, int Memories, ImmutableSortedDictionary<int, int> HelpsByDay,
    ImmutableSortedDictionary<int, int> TalksByDay, ImmutableArray<ReputationState> Reputations);

/// <summary>모델에게 물은 결정이 어떻게 끝났는가. 보고서의 <c>proposals</c> 와 같은 모양이다.</summary>
/// <param name="Asked">물은 수.</param>
/// <param name="Adopted">채택한 수.</param>
/// <param name="Rejected">까닭마다의 거절.</param>
/// <param name="AfterClose">이미 닫힌 물음에 뒤늦게 온 답.</param>
/// <param name="Open">답이 오기 전에 회차가 끝난 수. <b>채택도 거절도 아니다.</b></param>
public sealed record ProposalState(
    long Asked, long Adopted, ImmutableSortedDictionary<string, long> Rejected, long AfterClose, int Open);

/// <summary>역사 한 줄. 세계의 저널에 있는 사실이다. <c>/world/history</c> 와 같은 모양이다.</summary>
/// <param name="Id">번호.</param>
/// <param name="Tick">틱.</param>
/// <param name="Day">0 부터 센다.</param>
/// <param name="Kind">종류.</param>
/// <param name="Cause">근거가 된 원장의 순번.</param>
/// <param name="Npc">당사자.</param>
/// <param name="Other">상대.</param>
/// <param name="Place">장소.</param>
/// <param name="What">무엇의 일인가. <c>market/bread</c> · <c>route:farm_road</c> 꼴이다.</param>
/// <param name="Before">앞의 값.</param>
/// <param name="After">뒤의 값.</param>
public sealed record HistoryFact(
    long Id, long Tick, int Day, string Kind, long Cause, int? Npc, int? Other, string? Place, string What, int Before, int After);

/// <summary>역사 한 쪽.</summary>
/// <param name="Oldest">남아 있는 가장 오래된 번호.</param>
/// <param name="Count">지금까지 적은 줄 수.</param>
/// <param name="Hash">버린 줄까지 이은 해시.</param>
/// <param name="Next">다음 쪽의 <c>after</c>.</param>
/// <param name="Entries">줄.</param>
public sealed record HistorySlice(long Oldest, long Count, string Hash, long Next, ImmutableArray<HistoryFact> Entries);

/// <summary>그때 멈춰 있던 공급원·길·계정.</summary>
public sealed record StoppedPlace(long Seq, long Tick, string What);

/// <summary>주민이 무엇을 왜 샀거나 못 샀는가. <c>/world/decisions</c> 의 한 줄이다.</summary>
/// <param name="Seq">원장의 순번.</param>
/// <param name="Goal">그때의 목표.</param>
/// <param name="Urgency">급한 정도. 0~100.</param>
/// <param name="Wanted">찾던 물건.</param>
/// <param name="Got">산 물건.</param>
/// <param name="From">판 쪽.</param>
/// <param name="Outcome"><c>Bought</c> · <c>Refused</c> · <c>Helped</c>.</param>
/// <param name="Because">고른 까닭. 못 샀으면 못 산 까닭이다.</param>
/// <param name="Candidates">견준 후보.</param>
/// <param name="Affinities">후보마다 파는 이에게 가진 호감. 후보와 차례가 같다.</param>
/// <param name="Upstream">그 물건의 공급 사슬에서 그때 멈춰 있던 곳. <b>원인일 수 있는 것이지 증명이 아니다.</b></param>
public sealed record WorldChoice(
    long Seq, long Tick, int Npc, string? Goal, int? Urgency, string? Wanted, string? Got, int Amount, string? From,
    string Outcome, string Because, ImmutableArray<LedgerCandidate> Candidates, ImmutableArray<int> Affinities,
    ImmutableArray<StoppedPlace> Upstream);

/// <summary>결정 한 쪽.</summary>
public sealed record ChoiceSlice(long Oldest, long Last, long Next, ImmutableArray<WorldChoice> Decisions);

/// <summary>관계 한 줄. 실제로 상대한 사람만 있다.</summary>
public sealed record RelationState(int Npc, string Profession, int Affinity, int Interactions, long LastTick);

/// <summary>기억 한 줄. <paramref name="Cause"/> 는 근거가 된 원장의 순번이다.</summary>
public sealed record MemoryState(string Kind, int Npc, string? Good, int Importance, long Tick, long Cause);

/// <summary>주민 한 사람. <c>/world/residents/{npc}</c> 와 같은 모양이다.</summary>
/// <param name="Goal">목표. 욕구와 가진 것에서 규칙으로 나온다.</param>
/// <param name="Urgency">배고픈 정도. 0~100.</param>
public sealed record ResidentState(
    int Npc, string Profession, string Zone, string Tier, string Goal, int GoalVersion, int Urgency,
    ImmutableSortedDictionary<string, int> Holdings, ImmutableArray<RelationState> Relations, ImmutableArray<MemoryState> Memories);

/// <summary>
/// 끝난 회차가 보고서 옆에 남긴 줄 파일. 첫 줄이 형식이고 나머지는 살아 있는 서버의 읽기 질의가 주는 한 줄과 같다.
/// </summary>
internal static class WorldRows
{
    /// <summary>읽는다.</summary>
    /// <typeparam name="THead">첫 줄. <c>schema</c> 말고 있는 것.</typeparam>
    /// <typeparam name="TRow">나머지 줄.</typeparam>
    /// <exception cref="Diagnostics.WorldSpecException">모르는 형식이거나 깨졌다.</exception>
    public static (THead Head, ImmutableArray<TRow> Rows) Read<THead, TRow>(string path, string schema)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);

        try
        {
            using IEnumerator<string> lines = File.ReadLines(path).GetEnumerator();

            if (!lines.MoveNext())
            {
                throw EconomyReport.Broke(path, "비어 있다");
            }

            string? found = JsonSerializer.Deserialize<Named>(lines.Current, EconomyReport.Json)!.Schema;

            if (found != schema)
            {
                throw EconomyReport.Broke(path, $"형식이 {schema} 이 아니라 {found} 다");
            }

            THead head = JsonSerializer.Deserialize<THead>(lines.Current, EconomyReport.Json)!;
            var rows = ImmutableArray.CreateBuilder<TRow>();

            while (lines.MoveNext())
            {
                rows.Add(JsonSerializer.Deserialize<TRow>(lines.Current, EconomyReport.Json)!);
            }

            return (head, rows.ToImmutable());
        }
        catch (JsonException e)
        {
            throw EconomyReport.Broke(path, e.Message);
        }
    }

    private sealed record Named(string? Schema);
}

/// <summary>끝난 회차의 역사 파일(<c>npc.world.history/1</c>).</summary>
/// <param name="Oldest">남은 가장 오래된 번호. 1 보다 크면 앞이 잘렸다.</param>
/// <param name="Count">지금까지 적은 줄 수.</param>
/// <param name="Hash">버린 줄까지 이은 해시. 두 세계의 역사가 같은지 이것으로 견준다.</param>
/// <param name="Facts">줄. 일어난 순서다.</param>
public sealed record WorldHistory(long Oldest, long Count, string Hash, ImmutableArray<HistoryFact> Facts)
{
    private sealed record Header(long Oldest, long Count, string Hash);

    /// <summary>파일을 읽는다.</summary>
    public static WorldHistory Read(string path)
    {
        (Header head, ImmutableArray<HistoryFact> facts) = WorldRows.Read<Header, HistoryFact>(path, "npc.world.history/1");

        return new WorldHistory(head.Oldest, head.Count, head.Hash, facts);
    }

    /// <summary>
    /// 그 틱에 멈춰 있던 곳. 역사에 적힌 것만 짚는다 — <b>그것이 원인이라는 뜻은 아니다.</b>
    /// </summary>
    /// <param name="facts">역사.</param>
    /// <param name="before">이 사건보다 앞선 것만 본다.</param>
    public static ImmutableArray<HistoryFact> StoppedBefore(IEnumerable<HistoryFact> facts, HistoryFact before)
    {
        ArgumentNullException.ThrowIfNull(facts);
        ArgumentNullException.ThrowIfNull(before);

        var stopped = new Dictionary<string, HistoryFact>(StringComparer.Ordinal);

        foreach (HistoryFact fact in facts.TakeWhile(f => f.Id < before.Id))
        {
            if (fact.Kind == "Stopped")
            {
                stopped[fact.What] = fact;
            }
            else if (fact.Kind == "Resumed")
            {
                stopped.Remove(fact.What);
            }
        }

        return [.. stopped.Values.OrderBy(f => f.Id)];
    }

    /// <summary>한 쪽. 서버의 <c>/world/history</c> 와 같은 뜻이다.</summary>
    public HistorySlice Page(long after, int limit, string? kind = null)
    {
        ImmutableArray<HistoryFact> page = [.. Facts.SkipWhile(f => f.Id <= after)
            .Where(f => kind is null || string.Equals(f.Kind, kind, StringComparison.OrdinalIgnoreCase)).Take(limit)];

        return new HistorySlice(Oldest, Count, Hash, page.Length == limit ? page[^1].Id : Count, page);
    }
}

/// <summary>끝난 회차에서 주민이 고른 것(<c>npc.world.choices/1</c>).</summary>
/// <param name="Oldest">남은 가장 오래된 원장의 순번.</param>
/// <param name="Last">마지막 원장의 순번.</param>
/// <param name="Rows">줄. 일어난 순서다.</param>
public sealed record WorldChoices(long Oldest, long Last, ImmutableArray<WorldChoice> Rows)
{
    private sealed record Header(long Oldest, long Last);

    /// <summary>파일을 읽는다.</summary>
    public static WorldChoices Read(string path)
    {
        (Header head, ImmutableArray<WorldChoice> rows) = WorldRows.Read<Header, WorldChoice>(path, "npc.world.choices/1");

        return new WorldChoices(head.Oldest, head.Last, rows);
    }

    /// <summary>한 쪽. 서버의 <c>/world/decisions</c> 와 같은 뜻이다.</summary>
    public ChoiceSlice Page(long after, int limit, int? npc = null)
    {
        ImmutableArray<WorldChoice> page =
            [.. Rows.SkipWhile(r => r.Seq <= after).Where(r => npc is null || r.Npc == npc).Take(limit)];

        return new ChoiceSlice(Oldest, Last, page.Length == limit ? page[^1].Seq : Last, page);
    }

    /// <summary>이 거래의 결정. 성립한 거래의 결정은 그 앞의 예약 줄에 있다.</summary>
    public WorldChoice? Of(LedgerEntry trade)
    {
        ArgumentNullException.ThrowIfNull(trade);

        return Rows.FirstOrDefault(r => r.Seq == trade.Seq || (trade.Cause != 0 && r.Seq == trade.Cause));
    }
}

/// <summary>회차가 끝난 순간의 주민들(<c>npc.world.residents/1</c>).</summary>
public sealed class WorldResidents
{
    private readonly Dictionary<int, ResidentState> _byNpc;

    private WorldResidents(ImmutableArray<ResidentState> all) => (All, _byNpc) = (all, all.ToDictionary(r => r.Npc));

    private sealed record Header;

    /// <summary>전부. NPC id 순서다.</summary>
    public ImmutableArray<ResidentState> All { get; }

    /// <summary>파일을 읽는다.</summary>
    public static WorldResidents Read(string path) =>
        new([.. WorldRows.Read<Header, ResidentState>(path, "npc.world.residents/1").Rows.OrderBy(r => r.Npc)]);

    /// <summary>한 사람. 이 회차에 없었으면 null.</summary>
    public ResidentState? Of(int npc) => _byNpc.GetValueOrDefault(npc);
}
