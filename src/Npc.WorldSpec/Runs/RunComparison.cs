using System.Collections.Immutable;
using System.Globalization;
using Npc.Contracts;
using Npc.MasterData;
using Npc.MasterData.Scenarios;

namespace Npc.WorldSpec.Runs;

/// <summary>두 회차의 조건 하나가 다르다.</summary>
/// <param name="Name"><c>run.json</c> 의 필드 이름.</param>
/// <param name="Left">왼쪽 값.</param>
/// <param name="Right">오른쪽 값.</param>
public sealed record ConditionDifference(string Name, string? Left, string? Right);

/// <summary>사람이 읽을 수 있게 푼 기록 한 줄.</summary>
/// <param name="Line"><c>link.jsonl</c> 의 줄 번호.</param>
/// <param name="Tick">틱.</param>
/// <param name="Npc">NPC 이름.</param>
/// <param name="What">명령이나 이벤트의 종류.</param>
/// <param name="Place">장소.</param>
/// <param name="Reason">실패 사유.</param>
public sealed record RunRowView(int Line, long Tick, string? Npc, string What, string? Place, string? Reason);

/// <summary>처음 갈라진 곳.</summary>
/// <param name="Tick">틱.</param>
/// <param name="Npc">NPC 이름. 세계의 사건이면 null.</param>
/// <param name="Left">왼쪽에만 있는 줄.</param>
/// <param name="Right">오른쪽에만 있는 줄.</param>
/// <param name="Cause">원인.</param>
public sealed record RunDivergence(long Tick, string? Npc, RunRowView? Left, RunRowView? Right, RunCause Cause);

/// <summary>센 것 하나가 다르다.</summary>
/// <param name="Profession">직업. 세계의 사건이면 null.</param>
/// <param name="Name">장소·명령·사유·사건의 이름.</param>
/// <param name="Left">왼쪽 횟수.</param>
/// <param name="Right">오른쪽 횟수.</param>
public sealed record CountDifference(string? Profession, string Name, long Left, long Right);

/// <summary>행동·결과·사건에 미친 영향.</summary>
/// <param name="AffectedNpcs">하루가 달라진 NPC 수.</param>
/// <param name="TotalNpcs">두 회차에 나온 NPC 수.</param>
/// <param name="FirstAffected">먼저 달라진 순서로 몇 명. 전부가 아니다.</param>
/// <param name="Arrivals">도착.</param>
/// <param name="Actions">끝낸 명령.</param>
/// <param name="Failures">실패.</param>
/// <param name="Events">세계의 사건.</param>
public sealed record RunImpact(
    int AffectedNpcs,
    int TotalNpcs,
    ImmutableArray<RunDivergence> FirstAffected,
    ImmutableArray<CountDifference> Arrivals,
    ImmutableArray<CountDifference> Actions,
    ImmutableArray<CountDifference> Failures,
    ImmutableArray<CountDifference> Events);

/// <summary>
/// 두 회차의 비교. <b>기록만 견준다</b> — 서버를 띄우지 않고 예측을 섞지 않는다.
/// </summary>
/// <param name="Same">기록이 같은가.</param>
/// <param name="Comparable">시나리오만 다른가. 아니면 차이를 시나리오 탓으로 돌릴 수 없다.</param>
/// <param name="Reproducible">
/// 두 회차 모두 다시 돌려도 같은가. 모델이 답한 회차가 끼면 아니고, 그때는 조건이 같아도 차이의 원인을 조건에서 끌어내지 않는다.
/// </param>
/// <param name="Conditions">다른 조건. 세계 · 서버 판 · 시드가 앞에 온다.</param>
/// <param name="FirstDivergence">처음 갈라진 곳. 같으면 null.</param>
/// <param name="Impact">영향.</param>
/// <param name="Economy">값과 재고의 차이. 둘 다 독립 세계의 회차가 아니면 null.</param>
/// <param name="Society">관계와 역사와 고른 까닭의 차이. 둘 다 그것을 기록한 회차가 아니면 null.</param>
public sealed record RunComparison(
    bool Same,
    bool Comparable,
    bool Reproducible,
    ImmutableArray<ConditionDifference> Conditions,
    RunDivergence? FirstDivergence,
    RunImpact Impact,
    EconomyComparison? Economy,
    SocietyComparison? Society)
{
    /// <summary>먼저 달라진 NPC 를 몇 명까지 싣는가.</summary>
    private const int ShownNpcs = 10;

    /// <summary>견준다.</summary>
    public static RunComparison Of(RunRecord left, RunRecord right)
    {
        ArgumentNullException.ThrowIfNull(left);
        ArgumentNullException.ThrowIfNull(right);

        ImmutableArray<ConditionDifference> conditions = ConditionsOf(left.Manifest, right.Manifest);
        bool comparable = conditions.All(c => c.Name == "scenario");
        var pair = new Pair(new RunEvidence(left), new RunEvidence(right), comparable);

        ImmutableArray<LinkRow> leftRows = left.Link.Rows;
        ImmutableArray<LinkRow> rightRows = Aligned(left, right);
        RunDivergence? first = pair.FirstOf(leftRows, rightRows);

        Dictionary<int, List<LinkRow>> leftByNpc = ByNpc(leftRows);
        Dictionary<int, List<LinkRow>> rightByNpc = ByNpc(rightRows);
        int[] npcs = [.. leftByNpc.Keys.Union(rightByNpc.Keys).Order()];
        var affected = new List<(int Npc, long Tick)>();

        foreach (int npc in npcs)
        {
            if (MismatchTick(leftByNpc.GetValueOrDefault(npc) ?? [], rightByNpc.GetValueOrDefault(npc) ?? []) is { } tick)
            {
                affected.Add((npc, tick));
            }
        }

        RunSummary leftSummary = RunSummary.Of(left);
        RunSummary rightSummary = RunSummary.Of(right);

        return new RunComparison(
            first is null,
            comparable,
            left.Manifest.Reproducible && right.Manifest.Reproducible,
            conditions,
            first,
            new RunImpact(
                affected.Count,
                npcs.Length,
                [.. affected
                    .OrderBy(a => a.Tick).ThenBy(a => a.Npc)
                    .Take(ShownNpcs)
                    .Select(a => pair.FirstOf(
                        leftByNpc.GetValueOrDefault(a.Npc) ?? [], rightByNpc.GetValueOrDefault(a.Npc) ?? [])!)],
                Differences(leftSummary, rightSummary, p => p.Arrivals),
                Differences(leftSummary, rightSummary, p => p.Actions),
                Differences(leftSummary, rightSummary, p => p.Failures),
                EventDifferences(leftRows, rightRows)),
            EconomyComparison.Of(left, right),
            SocietyComparison.Of(left, right));
    }

    /// <summary>같은지 알 수 없는 조건을 한 문장으로. 다 알면 null.</summary>
    public static string? UnknownConditionOf(RunManifest left, RunManifest right)
    {
        ArgumentNullException.ThrowIfNull(left);
        ArgumentNullException.ThrowIfNull(right);

        return left.Plans is null || right.Plans is null
            ? "어느 플랜으로 돌았는지 적혀 있지 않은 회차라 플랜이 같은지 모른다."
            : null;
    }

    /// <summary>한 NPC 가 처음 갈라진 곳. 그 NPC 의 하루가 같거나 두 회차에 다 없으면 null.</summary>
    /// <param name="left">왼쪽 회차.</param>
    /// <param name="right">오른쪽 회차.</param>
    /// <param name="name">NPC 이름. 번호는 세계마다 다른 사람일 수 있어 받지 않는다.</param>
    public static RunDivergence? DivergenceOf(RunRecord left, RunRecord right, string name)
    {
        ArgumentNullException.ThrowIfNull(left);
        ArgumentNullException.ThrowIfNull(right);

        int npc = left.Names.TryFind(name, out NpcInstanceDef here) ? here.Id
            : right.Names.TryFind(name, out NpcInstanceDef there) ? -there.Id
            : 0;

        if (npc == 0)
        {
            return null;
        }

        var pair = new Pair(
            new RunEvidence(left), new RunEvidence(right),
            ConditionsOf(left.Manifest, right.Manifest).All(c => c.Name == "scenario"));

        return pair.FirstOf(
            [.. left.Link.Rows.Where(r => r.Npc == npc)], [.. Aligned(left, right).Where(r => r.Npc == npc)]);
    }

    /// <summary>
    /// 오른쪽 기록을 왼쪽의 번호로 옮긴다. 인원을 바꾸면 뒤 직업의 번호가 밀려서, 번호로 짝지으면 농부와 대장장이를 견주게 된다.
    /// 왼쪽에 없는 이름은 음수로 둔다.
    /// </summary>
    private static ImmutableArray<LinkRow> Aligned(RunRecord left, RunRecord right)
    {
        if (left.Manifest.RosterHash == right.Manifest.RosterHash)
        {
            return right.Link.Rows;
        }

        var numbers = new Dictionary<int, int> { [0] = 0 };

        return [.. right.Link.Rows.Select(row => row with { Npc = NumberOf(row.Npc) })];

        int NumberOf(int npc)
        {
            if (!numbers.TryGetValue(npc, out int number))
            {
                numbers[npc] = number = left.Names.TryFind(right.Names.Of(npc), out NpcInstanceDef same) ? same.Id : -npc;
            }

            return number;
        }
    }

    private static ImmutableArray<ConditionDifference> ConditionsOf(RunManifest left, RunManifest right)
    {
        var differences = ImmutableArray.CreateBuilder<ConditionDifference>();

        // 앞의 셋이 다르면 나머지 비교의 뜻이 달라진다. 그래서 먼저 말한다.
        Add("worldHash", left.WorldHash, right.WorldHash);
        Add("contentHash", left.ContentHash, right.ContentHash);
        Add("simulationSha256", left.SimulationSha256, right.SimulationSha256);
        Add("serverVersion", BuildOf(left.ServerVersion), BuildOf(right.ServerVersion));
        Add("seed", Text(left.Seed), Text(right.Seed));
        Add("npcs", Text(left.Npcs), Text(right.Npcs));
        Add("rosterHash", left.RosterHash, right.RosterHash);
        Add("timeScale", Text(left.TimeScale), Text(right.TimeScale));
        Add("startHour", Text(left.StartHour), Text(right.StartHour));
        Add("startTick", Text(left.StartTick), Text(right.StartTick));
        Add("days", Text(left.Days), Text(right.Days));

        // 한쪽이라도 모르면 다르다고도 같다고도 하지 않는다. 모른다는 말은 UnknownConditionOf 가 한다.
        if (left.Plans is { } a && right.Plans is { } b)
        {
            Add("plans", a.ToString(), b.ToString());
        }

        Add("prefixSha256", left.PrefixSha256, right.PrefixSha256);
        Add("tier", left.Tier, right.Tier);
        Add("gameServer", left.GameServer ? "true" : "false", right.GameServer ? "true" : "false");

        if (left.Scenario?.Sha256 != right.Scenario?.Sha256)
        {
            differences.Add(new ConditionDifference("scenario", left.Scenario?.Id, right.Scenario?.Id));
        }

        return differences.ToImmutable();

        void Add(string name, string? a, string? b)
        {
            if (a != b)
            {
                differences.Add(new ConditionDifference(name, a, b));
            }
        }

        static string Text(long value) => value.ToString(CultureInfo.InvariantCulture);

        // 판 뒤에는 읽은 세계의 해시(+md.…)가 붙는다. 그대로 견주면 세계만 고쳐도 서버까지 다르다고 말한다.
        static string BuildOf(string version) => version.Split("+md.")[0];
    }

    private static Dictionary<int, List<LinkRow>> ByNpc(ImmutableArray<LinkRow> rows)
    {
        var byNpc = new Dictionary<int, List<LinkRow>>();

        foreach (LinkRow row in rows)
        {
            if (row.Npc == 0)
            {
                continue;
            }

            if (!byNpc.TryGetValue(row.Npc, out List<LinkRow>? list))
            {
                byNpc[row.Npc] = list = [];
            }

            list.Add(row);
        }

        return byNpc;
    }

    private static int MismatchIndex(IReadOnlyList<LinkRow> left, IReadOnlyList<LinkRow> right)
    {
        int common = Math.Min(left.Count, right.Count);
        int index = 0;

        while (index < common && KeyOf(left[index]) == KeyOf(right[index]))
        {
            index++;
        }

        return index == left.Count && index == right.Count ? -1 : index;
    }

    private static (int, ulong) KeyOf(LinkRow row) => (row.Npc, row.Signature);

    private static long? MismatchTick(IReadOnlyList<LinkRow> left, IReadOnlyList<LinkRow> right) =>
        MismatchIndex(left, right) is >= 0 and int index ? TickAt(left, right, index) : null;

    private static long TickAt(IReadOnlyList<LinkRow> left, IReadOnlyList<LinkRow> right, int index) => Math.Min(
        index < left.Count ? left[index].Tick : long.MaxValue,
        index < right.Count ? right[index].Tick : long.MaxValue);

    private static ImmutableArray<CountDifference> Differences(
        RunSummary left, RunSummary right, Func<ProfessionSummary, ImmutableArray<RunCount>> pick)
    {
        Dictionary<(string? Profession, string Name), long> a = Flatten(left);
        Dictionary<(string? Profession, string Name), long> b = Flatten(right);

        return Differences(a, b);

        Dictionary<(string?, string), long> Flatten(RunSummary summary) => summary.Professions
            .SelectMany(p => pick(p).Select(c => (Key: ((string?)p.Profession, c.Name), c.Count)))
            .ToDictionary(x => x.Key, x => x.Count);
    }

    private static ImmutableArray<CountDifference> EventDifferences(
        ImmutableArray<LinkRow> left, ImmutableArray<LinkRow> right)
    {
        return Differences(Count(left), Count(right));

        static Dictionary<(string?, string), long> Count(ImmutableArray<LinkRow> rows) => rows
            .Where(r => !r.IsCommand && r.Npc == 0)
            .GroupBy(r => ((GameEventKind)r.Kind).ToString())
            .ToDictionary(g => ((string?)null, g.Key), g => g.LongCount());
    }

    private static ImmutableArray<CountDifference> Differences(
        Dictionary<(string? Profession, string Name), long> left, Dictionary<(string? Profession, string Name), long> right) =>
        [.. left.Keys.Union(right.Keys)
            .Select(k => new CountDifference(
                k.Profession, k.Name, left.GetValueOrDefault(k), right.GetValueOrDefault(k)))
            .Where(d => d.Left != d.Right)
            .OrderByDescending(d => Math.Abs(d.Left - d.Right))
            .ThenBy(d => d.Profession, StringComparer.Ordinal)
            .ThenBy(d => d.Name, StringComparer.Ordinal)];

    /// <summary>원인을 찾을 수 있는 두 회차.</summary>
    private sealed class Pair(RunEvidence left, RunEvidence right, bool comparable)
    {
        private readonly bool _reproducible = left.Run.Manifest.Reproducible && right.Run.Manifest.Reproducible;
        private readonly RunShock? _shock = comparable ? RunShock.Between(left.Run, right.Run) : null;

        public RunDivergence? FirstOf(IReadOnlyList<LinkRow> leftRows, IReadOnlyList<LinkRow> rightRows)
        {
            int index = MismatchIndex(leftRows, rightRows);

            if (index < 0)
            {
                return null;
            }

            long tick = TickAt(leftRows, rightRows, index);

            // 같은 틱 안에서는 줄의 순서가 밀렸을 뿐일 수 있다. 그 틱에서 한쪽에만 있는 줄을 본다.
            List<LinkRow> onlyLeft = OnlyIn(leftRows, rightRows, index, tick);
            List<LinkRow> onlyRight = OnlyIn(rightRows, leftRows, index, tick);

            (LinkRow? Row, bool FromRight, RunCause? Cause) found = Explain(onlyLeft, onlyRight);
            LinkRow? leftRow = found is { Cause: not null, FromRight: false } ? found.Row : Match(onlyLeft, found.Row);
            LinkRow? rightRow = found is { Cause: not null, FromRight: true } ? found.Row : Match(onlyRight, found.Row);
            int npc = (found.Row ?? leftRow ?? rightRow)?.Npc ?? 0;

            return new RunDivergence(
                tick,
                NameOf(npc),
                View(left, leftRow),
                View(right, rightRow),
                found.Cause ?? _shock?.CauseOf(tick) ?? RunCause.Unexplained(comparable
                    ? _reproducible
                        ? string.Join(' ', new[]
                        {
                            "이 차이를 일으킨 사건이 두 회차의 기록에 없다.",
                            UnknownConditionOf(left.Run.Manifest, right.Run.Manifest),
                        }.OfType<string>())
                        : "다시 돌리면 달라질 수 있는 회차다. 모델이나 게임서버의 답이 달랐던 것인지 조건 때문인지 가를 수 없다."
                    : "세계 · 서버 · 시드 · 플랜 같은 조건이 달라 어느 것 때문인지 가를 수 없다."));
        }

        private (LinkRow?, bool, RunCause?) Explain(List<LinkRow> onlyLeft, List<LinkRow> onlyRight)
        {
            if (!comparable)
            {
                return default;
            }

            foreach (LinkRow row in onlyRight)
            {
                if (CauseIn(right, left, row) is { } cause)
                {
                    return (row, true, cause);
                }
            }

            foreach (LinkRow row in onlyLeft)
            {
                if (CauseIn(left, right, row) is { } cause)
                {
                    return (row, false, cause);
                }
            }

            return default;
        }

        /// <summary>
        /// 그 회차의 시나리오에만 있는 줄이 일으켰는가. 두 회차에 다 있는 줄은 차이의 원인이 아니다.
        /// </summary>
        private static RunCause? CauseIn(RunEvidence here, RunEvidence there, LinkRow row) =>
            here.ScenarioCauseOf(row) is { } cause
            && (cause.Scenario is null || there.Run.Scenario.Steps.All(s => s.Sim?.Text != cause.Scenario))
                ? cause
                : null;

        private static List<LinkRow> OnlyIn(IReadOnlyList<LinkRow> rows, IReadOnlyList<LinkRow> other, int index, long tick)
        {
            var remaining = new Dictionary<(int, ulong), int>();

            for (int i = index; i < other.Count && other[i].Tick <= tick; i++)
            {
                remaining[KeyOf(other[i])] = remaining.GetValueOrDefault(KeyOf(other[i])) + 1;
            }

            var only = new List<LinkRow>();

            for (int i = index; i < rows.Count && rows[i].Tick <= tick; i++)
            {
                if (remaining.GetValueOrDefault(KeyOf(rows[i])) is > 0 and int left)
                {
                    remaining[KeyOf(rows[i])] = left - 1;
                }
                else
                {
                    only.Add(rows[i]);
                }
            }

            return only;
        }

        /// <summary>반대쪽에서 같은 NPC 가 그 틱에 한 것. 없으면 그쪽에는 대응하는 줄이 없다.</summary>
        private static LinkRow? Match(List<LinkRow> rows, LinkRow? found) => found is { } row
            ? rows.Where(r => r.Npc == row.Npc).Select(r => (LinkRow?)r).FirstOrDefault()
            : rows.Select(r => (LinkRow?)r).FirstOrDefault();

        /// <summary>번호는 왼쪽의 것이고, 음수는 오른쪽에만 있는 사람이다 (<see cref="Aligned"/>).</summary>
        private string? NameOf(int npc) => npc switch
        {
            0 => null,
            > 0 => left.Run.Names.Of(npc),
            _ => right.Run.Names.Of(-npc),
        };

        private RunRowView? View(RunEvidence evidence, LinkRow? found) => found is not { } row
            ? null
            : new RunRowView(
                row.Line,
                row.Tick,
                NameOf(row.Npc),
                row.IsCommand ? ((NpcCommandKind)row.Kind).ToString() : ((GameEventKind)row.Kind).ToString(),
                evidence.Run.PlaceOf(evidence.PlaceOf(row)),
                row.Is(GameEventKind.NpcActionFailed) ? ((ActionFailReason)row.Code).ToString() : null);
    }
}
