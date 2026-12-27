using System.Collections.Immutable;
using System.Globalization;
using Npc.Contracts;
using Npc.Core;
using Npc.Core.Plan;
using Npc.MasterData;
using Npc.WorldSpec.Diagnostics;

namespace Npc.WorldSpec.Runs;

/// <summary>결정에 쓰인 사실 하나.</summary>
/// <param name="Fact">사실. 상태 이름이거나 <c>RegionState=War</c> 꼴이다.</param>
/// <param name="Source"><c>event</c>(통보로 알았다) · <c>state</c>(결정한 순간의 상태) · <c>scenario</c>(NPC 서버는 모른다).</param>
/// <param name="Sequence">근거 이벤트의 시퀀스.</param>
public sealed record ExplainedFact(string Fact, string Source, long? Sequence);

/// <summary>
/// 정의에서 셈한 행동 후보. <b>런타임이 견준 것이 아니다</b> — 런타임은 플랜의 다음 스텝을 할 뿐이다.
/// </summary>
/// <param name="Action">행동.</param>
/// <param name="Allowed">그 순간의 상태로 할 수 있었는가.</param>
/// <param name="Reason">할 수 없었던 이유.</param>
public sealed record ExplainedCandidate(string Action, bool Allowed, string? Reason)
{
    /// <summary>언제나 <c>definition</c> 이다.</summary>
    public string Basis { get; } = "definition";
}

/// <summary>고른 것.</summary>
/// <param name="Action">행동.</param>
/// <param name="Target">실제로 나간 명령의 대상 장소. 장소가 없는 행동이면 null.</param>
/// <param name="Origin">플랜의 출처. 규칙이 강제했으면 <c>interrupt</c>.</param>
/// <param name="Policy">실패 정책이 고른 것이면 그 정책.</param>
/// <param name="Rule">인터럽트 규칙이 강제했으면 그 규칙.</param>
public sealed record ExplainedChoice(string Action, string? Target, string? Origin, string? Policy, string? Rule);

/// <summary>결과로 돌아온 이벤트.</summary>
/// <param name="Event">종류.</param>
/// <param name="Reason">실패 사유.</param>
/// <param name="Tick">틱.</param>
/// <param name="Certainty">
/// 그렇게 답한 쪽이 실제 세계인가. 대역이 답했으면 <c>assumed</c> 다 — 실제 게임은 다르게 답할 수 있다.
/// </param>
public sealed record ExplainedResult(string Event, string? Reason, long Tick, Certainty Certainty);

/// <summary>새 계획을 청한 결정에 돌아온 답.</summary>
/// <param name="Status">
/// <c>adopted</c>(새 계획으로 갈아탔다) · <c>rejected</c>(답을 버렸다) · <c>pending</c>(회차가 끝날 때까지 모른다) ·
/// <c>notAsked</c>(이 회차는 모델을 부르지 않았다). <b>모르는 것을 거절로 세지 않는다.</b>
/// </param>
/// <param name="Reason">버린 까닭.</param>
/// <param name="Tick">답이 반영되거나 버려진 틱.</param>
public sealed record ExplainedAnswer(string Status, string? Reason, long? Tick);

/// <summary>실패가 이어져 다음 행동을 미룬 것. NPC 가 그동안 가만히 있는 까닭이다.</summary>
/// <param name="Failures">이번까지 이어진 실패 수.</param>
/// <param name="UntilTick">이 틱에 다시 움직인다. 그 전에 플랜이 바뀌거나 돌발 반응이 오면 더 일찍 움직인다.</param>
public sealed record ExplainedWait(int Failures, long UntilTick);

/// <summary>다른 회차와 이 NPC 가 갈라진 곳.</summary>
/// <param name="Against">견준 회차의 이름.</param>
/// <param name="FirstTick">처음 갈라진 틱.</param>
/// <param name="Cause">원인의 이름. 모르면 <c>unknown</c>.</param>
public sealed record ExplainedDivergence(string Against, long FirstTick, string Cause);

/// <summary>결정 하나를 가리키는 줄. 이 결정을 부른 결정들과 NPC 의 결정 목록에 쓴다.</summary>
/// <param name="DecisionId">번호.</param>
/// <param name="Tick">틱.</param>
/// <param name="Kind">종류.</param>
/// <param name="Cause">원인.</param>
public sealed record ExplainedLink(string DecisionId, long Tick, string Kind, string Cause);

/// <summary>결정 하나의 설명. 필드는 <c>docs/index.html#manual-design</c> §7 의 계약이다.</summary>
/// <param name="Trade">
/// 이 명령이 부른 거래의 원장 줄. 견준 후보마다 값과 재고와 까닭이 있다. <paramref name="Candidates"/> 와 달리
/// <b>세계가 그 순간에 실제로 견준 것이다</b>. 거래가 아니었거나 원장이 없는 회차면 null.
/// </param>
/// <param name="Choice">
/// 그 거래에서 무엇을 왜 골랐는가. 그때의 목표와 급한 정도, 파는 이에게 가진 호감, 공급 사슬에서 멈춰 있던 곳이 있다.
/// 살 것을 고른 거래가 아니면 null.
/// </param>
/// <param name="Answer">새 계획을 청한 결정이면 그 답. 아니면 null.</param>
/// <param name="Reproducible">
/// 같은 조건으로 다시 돌려도 이 결정이 나오는가. 모델이 돌면서 세운 계획을 따른 것이면 아니다.
/// </param>
/// <param name="Wait">실패가 이어져 미룬 결정이면 언제까지인가. 다른 결정이면 null.</param>
public sealed record DecisionExplanation(
    string DecisionId,
    string NpcId,
    long Tick,
    string WorldHash,
    string? PlanVersion,
    string Kind,
    string? Goal,
    RunCause Cause,
    ImmutableArray<ExplainedFact> Facts,
    ImmutableArray<ExplainedCandidate> Candidates,
    ExplainedChoice? Chosen,
    long? Correlation,
    ExplainedResult? Result,
    ImmutableArray<ExplainedLink> Chain,
    ExplainedDivergence? Divergence,
    Certainty Certainty,
    LedgerEntry? Trade = null,
    WorldChoice? Choice = null,
    ExplainedAnswer? Answer = null,
    bool Reproducible = true,
    ExplainedWait? Wait = null);

/// <summary>
/// 결정 기록과 링크 기록을 이어 한 결정을 설명한다. 없는 것은 null 이나 <c>unknown</c> 이고 짐작으로 채우지 않는다.
/// </summary>
public static class DecisionExplainer
{
    /// <summary>번호의 표기.</summary>
    public static string IdOf(long id) => string.Create(CultureInfo.InvariantCulture, $"d-{id:D6}");

    /// <summary><c>d-000123</c> 이나 <c>123</c> 을 읽는다.</summary>
    public static bool TryParseId(string text, out long id)
    {
        ArgumentNullException.ThrowIfNull(text);

        return long.TryParse(
            text.StartsWith("d-", StringComparison.Ordinal) ? text[2..] : text,
            NumberStyles.None, CultureInfo.InvariantCulture, out id);
    }

    /// <summary>한 NPC 의 결정 목록. 일어난 순서다. 모르는 이름이면 비어 있다.</summary>
    public static ImmutableArray<ExplainedLink> ListOf(RunRecord run, string npc)
    {
        ArgumentNullException.ThrowIfNull(run);
        ArgumentNullException.ThrowIfNull(npc);

        return run.Names.TryFind(npc, out NpcInstanceDef instance) && run.Decisions is { } log
            ? [.. log.Rows.Where(d => d.Npc == instance.Id).Select(LinkTo)]
            : [];
    }

    /// <summary>설명한다.</summary>
    /// <param name="run">회차.</param>
    /// <param name="npc">NPC 이름이나 번호.</param>
    /// <param name="decisionId">결정 번호. 없으면 그 NPC 가 할 일을 정한 마지막 결정이다. 재계획을 청한 것은 치지 않는다.</param>
    /// <param name="against">견줄 회차. 없으면 갈라진 곳을 말하지 않는다.</param>
    /// <exception cref="WorldSpecException">그런 NPC 나 결정이 없다.</exception>
    public static DecisionExplanation Explain(RunRecord run, string npc, string? decisionId, RunRecord? against = null)
    {
        ArgumentNullException.ThrowIfNull(run);
        ArgumentNullException.ThrowIfNull(npc);

        if (run.Decisions is not { } log)
        {
            throw Fail("W658", $"{run.Folder} 에 {RunFiles.Decisions} 이 없다.");
        }

        if (!run.Names.TryFind(npc, out NpcInstanceDef instance))
        {
            throw Fail("W658", $"'{npc}' 라는 NPC 가 이 세계에 없다. 이름은 `<직업>_<두 자리 순번>` 이다.");
        }

        DecisionRow decision = Find(log, instance.Id, npc, decisionId);
        var evidence = new RunEvidence(run);
        ImmutableArray<DecisionRow> chain = log.ChainOf(decision);
        RunCause cause = CauseOf(evidence, chain, instance.Archetype);
        LinkRow? command = CommandOf(run, decision);
        LedgerEntry? trade = command is { } sent ? run.Ledger?.TradeOf(instance.Id, sent.Correlation) : null;
        RunDivergence? divergence = against is null ? null : RunComparison.DivergenceOf(against, run, run.Names.Of(instance.Id));

        return new DecisionExplanation(
            IdOf(decision.Id),
            run.Names.Of(instance.Id),
            decision.Tick,
            run.Manifest.WorldHash,
            decision.PlanVersion?.ToString(CultureInfo.InvariantCulture),
            decision.Kind.ToString(),
            decision.Goal,
            cause,
            FactsOf(evidence, decision, chain, cause),
            CandidatesOf(run.Data, instance.Archetype, decision),
            ChosenOf(run, decision, command),
            command?.Correlation,
            ResultOf(run, command),
            [.. chain.Skip(1).Select(LinkTo)],
            divergence is null ? null : new ExplainedDivergence(against!.Name, divergence.Tick, divergence.Cause.Kind),
            cause.Certainty,
            trade,
            trade is null ? null : run.Choices?.Of(trade),
            AnswerOf(run, log, decision),
            run.Manifest.LlmCalls == 0 || decision.Origin is not ("Runtime" or "Repaired"),
            decision is { Failures: { } failures, UntilTick: { } until } ? new ExplainedWait(failures, until) : null);
    }

    /// <summary>
    /// 청한 뒤에 처음 온 답. 갈아탄 기록이 먼저면 채택이고 버린 기록이 먼저면 거절이다. 둘 다 없으면 모르는 것이다.
    /// </summary>
    private static ExplainedAnswer? AnswerOf(RunRecord run, DecisionLog log, DecisionRow decision)
    {
        if (decision.Kind != DecisionKind.ReplanRequested)
        {
            return null;
        }

        long? adopted = log.Rows.FirstOrDefault(d => d.Id > decision.Id && d.Npc == decision.Npc
            && d is { Kind: DecisionKind.PlanSwap, Cause: DecisionCause.Replan })?.Tick;
        WorkerAnswer? rejected = log.Answers.FirstOrDefault(
            a => a.Npc == decision.Npc && a.Tick >= decision.Tick && a.Reason is not null);

        return (adopted, rejected) switch
        {
            ({ } at, _) when rejected is null || at <= rejected.Tick => new ExplainedAnswer("adopted", null, at),
            (_, { } answer) => new ExplainedAnswer("rejected", answer.Reason, answer.Tick),
            _ => new ExplainedAnswer(run.Manifest.LlmCalls == 0 ? "notAsked" : "pending", null, null),
        };
    }

    private static ExplainedLink LinkTo(DecisionRow decision) =>
        new(IdOf(decision.Id), decision.Tick, decision.Kind.ToString(), decision.Cause.ToString());

    private static DecisionRow Find(DecisionLog log, int npc, string name, string? decisionId)
    {
        if (decisionId is null)
        {
            return log.Rows.LastOrDefault(d => d.Npc == npc && d.Kind != DecisionKind.ReplanRequested)
                ?? log.Rows.LastOrDefault(d => d.Npc == npc)
                ?? throw Fail("W658", $"{name} 의 결정이 이 회차에 없다. 회차의 로스터에 들지 않았을 수 있다.");
        }

        if (!TryParseId(decisionId, out long id))
        {
            throw Fail("W658", $"결정 번호를 읽지 못했다: {decisionId}. `d-000123` 이나 `123` 으로 적는다.");
        }

        if (log.Find(id) is not { } found)
        {
            throw Fail("W658", log.Whole
                ? $"결정 {IdOf(id)} 이 이 회차에 없다."
                : $"결정 {IdOf(id)} 을 찾지 못했다. 이 회차는 결정 {log.Lost}건을 잃어 있었는지 없었는지 알 수 없다.");
        }

        // 다른 NPC 의 번호를 조용히 설명하면 엉뚱한 이유를 이 NPC 의 것으로 읽는다.
        return found.Npc == npc ? found : throw Fail("W658", $"결정 {IdOf(id)} 은 {name} 의 것이 아니다.");
    }

    /// <summary>뿌리까지 올라가 원인을 찾는다.</summary>
    private static RunCause CauseOf(RunEvidence evidence, ImmutableArray<DecisionRow> chain, ArchetypeId archetype)
    {
        DecisionRow root = chain[^1];

        if (root.Parent != 0)
        {
            return RunCause.Unexplained($"이 결정을 부른 결정 {IdOf(root.Parent)} 을 잃었다.");
        }

        if (root.Sequence != 0)
        {
            if (evidence.EventOf(root.Sequence) is not { } row)
            {
                return RunCause.Unexplained($"근거 이벤트(시퀀스 {root.Sequence})가 기록에 없다.");
            }

            return evidence.ScenarioCauseOf(row) ?? new RunCause(
                ((GameEventKind)row.Kind).ToString(),
                $"게임서버가 {row.Tick}틱에 {evidence.FactOf(row)} 을 알렸다",
                Certainty.Confirmed,
                row.Sequence);
        }

        return root.Cause == DecisionCause.Unknown
            ? RunCause.Unexplained("런타임이 원인을 남기지 않았다.")
            : new RunCause(
                root.Cause.ToString(),
                root.Cause == DecisionCause.Deviation ? DescribeDeviation(evidence.Run, root, archetype) : Describe(root),
                Certainty.Confirmed);
    }

    /// <summary>
    /// 이탈 판정이 실제로 본 것을 말한다. 판정은 플랜 전체의 조건을 한꺼번에 견주므로 두 곳을 들르는 플랜은
    /// 어디에 있든 걸린다. "상황이 달라졌다" 고만 하면 멀쩡한 하루를 사고로 읽는다.
    /// </summary>
    private static string DescribeDeviation(RunRecord run, DecisionRow root, ArchetypeId archetype)
    {
        // 조건을 아는 플랜은 마스터데이터에 든 폴백뿐이다. 구운 플랜과 개체 플랜은 이름만 기록에 있다.
        CompiledPlan? plan = run.Data.Fallbacks?.For(archetype) is { } fallback && fallback.Goal == root.Goal
            && root.Origin == nameof(PlanOrigin.Fallback) ? fallback : null;
        WorldFlags state = StateOf(run.Data, root);
        string detail = "플랜 전체의 조건을 지금 상태와 한꺼번에 견주는 검사에 걸려 새 플랜을 청했다";

        if (plan is not null && (plan.RequiredFlags & ~state) is var missing && missing != default)
        {
            detail += $" (지금 없는 것: {run.Data.Flags.Format(missing)})";
        }

        if (plan is not null && (plan.ForbiddenFlags & state) is var blocking && blocking != default)
        {
            detail += $" (없어야 하는 것: {run.Data.Flags.Format(blocking)})";
        }

        detail += ". 플랜이 나중에 찾아갈 곳도 조건에 들어 시작하자마자 걸리기도 한다";

        return run.Manifest.Tier == "none"
            ? detail + ". LLM 을 끈 회차라 청한 것을 처리하지 않았고 행동은 그대로다"
            : detail;
    }

    private static string Describe(DecisionRow root) => root.Cause switch
    {
        DecisionCause.Startup => "회차가 시작할 때 받은 플랜이다",
        DecisionCause.Spawned => "막 스폰되어 플랜을 받았다",
        DecisionCause.TimeOfDay => "하루의 시간대가 바뀌었다",
        DecisionCause.ZoneState => "있는 구역의 상태가 바뀌었다",
        DecisionCause.Weather => "날씨가 바뀌었다",
        DecisionCause.NoResponse => "게임서버가 제시간에 답하지 않아 실패로 쳤다",
        DecisionCause.Replan => "재계획한 플랜이 도착했다",
        DecisionCause.PlanReclaimed => "쓰던 플랜이 회수됐다",
        _ => root.Cause.ToString(),
    };

    private static ImmutableArray<ExplainedFact> FactsOf(
        RunEvidence evidence, DecisionRow decision, ImmutableArray<DecisionRow> chain, RunCause cause)
    {
        var facts = ImmutableArray.CreateBuilder<ExplainedFact>();

        if (chain.FirstOrDefault(d => d.Sequence != 0) is { } heard && evidence.EventOf(heard.Sequence) is { } row)
        {
            facts.Add(new ExplainedFact(evidence.FactOf(row), "event", row.Sequence));

            if (evidence.Run.PlaceOf(evidence.PlaceOf(row)) is { } place)
            {
                facts.Add(new ExplainedFact($"Place={place}", "event", row.Sequence));
            }
        }

        if (cause.Scenario is { } line)
        {
            facts.Add(new ExplainedFact(line, "scenario", null));
        }

        facts.AddRange(decision.Flags.Select(f => new ExplainedFact(f, "state", null)));

        return facts.ToImmutable();
    }

    private static ImmutableArray<ExplainedCandidate> CandidatesOf(
        MasterDataSet data, ArchetypeId archetype, DecisionRow decision)
    {
        WorldFlags state = StateOf(data, decision);

        return [.. data.Archetypes[archetype].AllowedActions.Select(id =>
        {
            ActionDef action = data.Actions[id];
            WorldFlags missing = action.Requires & ~state;
            WorldFlags forbidden = action.Forbids & state;

            string? reason = missing != default
                ? $"PRECONDITION_UNMET:{data.Flags.Format(missing)}"
                : action.RequiresAny != default && (action.RequiresAny & state) == default
                    ? $"PRECONDITION_UNMET_ANY:{data.Flags.Format(action.RequiresAny)}"
                    : forbidden != default
                        ? $"FORBIDDEN_BY:{data.Flags.Format(forbidden)}"
                        : null;

            return new ExplainedCandidate(action.Id, reason is null, reason);
        })];
    }

    /// <summary>결정한 순간의 상태.</summary>
    private static WorldFlags StateOf(MasterDataSet data, DecisionRow decision)
    {
        WorldFlags state = default;

        foreach (string name in decision.Flags)
        {
            state |= data.Flags.TryParse(name, out WorldFlags flag) ? flag : default;
        }

        return state;
    }

    /// <summary>실패와 버킷 변경은 고른 것이 아니라 겪은 것이다. 그때는 null 이다.</summary>
    private static ExplainedChoice? ChosenOf(RunRecord run, DecisionRow decision, LinkRow? command)
    {
        bool chose = decision.Kind
            is DecisionKind.PlanSwap or DecisionKind.FailPolicy or DecisionKind.RetryDelayed or DecisionKind.Interrupt;

        return !chose || decision.Action is not { } action
            ? null
            : new ExplainedChoice(
                action,
                command is { } sent ? run.PlaceOf(sent.Poi) : null,
                decision.Kind == DecisionKind.Interrupt ? "interrupt" : decision.Origin?.ToLowerInvariant(),
                decision.Policy,
                decision.Rule);
    }

    /// <summary>
    /// 이 결정의 명령. 플랜 교체 · 실패 정책 · 미룬 것은 다음에 발급될 번호를 적어 두므로 그 뒤의 첫 명령이고,
    /// 나머지는 그 번호의 명령 자체다.
    /// </summary>
    private static LinkRow? CommandOf(RunRecord run, DecisionRow decision)
    {
        if (decision.Correlation == 0)
        {
            return null;
        }

        bool next = decision.Kind is DecisionKind.PlanSwap or DecisionKind.FailPolicy or DecisionKind.RetryDelayed;

        foreach (LinkRow row in run.Link.Rows)
        {
            if (row.IsCommand
                && row.Npc == decision.Npc
                && (next ? row.Correlation >= decision.Correlation : row.Correlation == decision.Correlation))
            {
                return row;
            }
        }

        return null;
    }

    private static ExplainedResult? ResultOf(RunRecord run, LinkRow? command)
    {
        if (command is not { } sent)
        {
            return null;
        }

        foreach (LinkRow row in run.Link.Rows)
        {
            if (row.IsCommand || row.Correlation != sent.Correlation || row.Npc != sent.Npc)
            {
                continue;
            }

            if (row.Is(GameEventKind.NpcActionFailed))
            {
                return new ExplainedResult(
                    nameof(GameEventKind.NpcActionFailed), ((ActionFailReason)row.Code).ToString(), row.Tick,
                    run.Manifest.ResultCertainty);
            }

            if (row.Is(GameEventKind.NpcArrived) || row.Is(GameEventKind.NpcActionCompleted))
            {
                return new ExplainedResult(
                    ((GameEventKind)row.Kind).ToString(), null, row.Tick, run.Manifest.ResultCertainty);
            }
        }

        return null;
    }

    private static WorldSpecException Fail(string code, string message)
    {
        var bag = new DiagnosticBag();
        bag.Error(code, string.Empty, message);

        return new WorldSpecException(bag.Items);
    }
}
