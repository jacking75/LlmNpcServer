using Npc.Contracts;
using Npc.Core;
using Npc.Core.Plan;
using Npc.MasterData;
using Npc.Planning;

namespace Npc.Runtime;

/// <summary>
/// 플랜 스텝을 실행하고 명령을 발행한다. docs/03 §6.
///
/// SoA 배열을 순서대로 훑는다. <b>루프 안에 <c>await</c> 도 LINQ 도 문자열 보간도 없다</b> (AGENTS.md §2.1).
/// 명령 버퍼는 사전 할당이고, 발행 경로의 할당은 0 이다.
/// </summary>
public sealed class PlanExecutor
{
    /// <summary>
    /// <c>on_step_fail = replan</c> 로 큐에 넣을 때의 점수.
    ///
    /// 인지 스캔의 이탈 판정(최대 40)보다는 급하고 인터럽트(<see cref="ReplanQueue.UrgentBase"/> 이상)보다는
    /// 느긋하다 — 플랜이 실제로 실패한 NPC 는 "곧 이탈할지도 모르는" NPC 보다 먼저 봐야 한다.
    /// </summary>
    public const float ReplanOnFailScore = 50f;

    private readonly NpcStore _store;
    private readonly PlanStore _plans;
    private readonly CorrelationTable _correlations;
    private readonly CommandEmitter _emitter;
    private readonly MasterDataSet _data;
    private readonly int _timeScale;
    private readonly GameClock? _clock;
    private readonly NpcCommand[] _batch = new NpcCommand[CommandEmitter.MaxCommandsPerStep];
    private readonly DurationKind[] _durationKind;
    private readonly int[] _baseSeconds;
    private readonly float[] _perMeterSeconds;
    private readonly int[] _runArgOrdinal;
    private readonly int[] _recipeSeconds;
    private readonly bool[] _npcOwned;
    private readonly int[][] _untilStartSeconds;

    // 게임서버 경로 우회와 Sim의 도착 틱 반올림을 허용한다. timeout_s는 최소 보장이다.
    private const double DeadlineFactor = 1.5;
    private const int DeadlineGraceSeconds = 30;

    // NpcStore.StepRetries 의 칸 (V2-912). 네 비트면 어느 배속에서도 상한까지 센다 (2^14 틱 > RetryPace.MaxRealTicks).
    private const byte RetriedBit = 1;
    private const byte IdleBit = 1 << 5;
    private const int FailuresShift = 1;
    private const int MostFailures = 15;

    private readonly RetryPace _pace;

    /// <summary>
    /// 마지막으로 처리한 틱. <see cref="AssignPlan"/> 이 배정 시각을 남길 때 쓴다 (docs/14 §2).
    /// 실행기가 벽시계를 읽지 않도록 <see cref="Step"/>이 들고 온 틱만 기억한다.
    /// </summary>
    private long _tick;

    /// <summary>실행기를 만든다. 기동 시 1회.</summary>
    /// <param name="data">마스터데이터.</param>
    /// <param name="store">NPC 상태.</param>
    /// <param name="plans">플랜 스토어.</param>
    /// <param name="correlations">상관 ID 표.</param>
    /// <param name="emitter">명령 발행기.</param>
    /// <param name="timeScale">
    /// 게임 시간 배속. <c>timeout_s</c>(게임 초)를 틱으로 바꿀 때 쓴다.
    /// GameClock 을 통째로 받지 않는 이유는 실행기가 현재 시각을 몰라야 하기 때문이다 —
    /// 틱은 인자로만 들어온다.
    /// </param>
    public PlanExecutor(
        MasterDataSet data,
        NpcStore store,
        PlanStore plans,
        CorrelationTable correlations,
        CommandEmitter emitter,
        int timeScale = 1,
        GameClock? clock = null)
    {
        ArgumentNullException.ThrowIfNull(data);
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(plans);
        ArgumentNullException.ThrowIfNull(correlations);
        ArgumentNullException.ThrowIfNull(emitter);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(timeScale);

        _data = data;
        _store = store;
        _plans = plans;
        _correlations = correlations;
        _emitter = emitter;
        _timeScale = timeScale;
        _pace = new RetryPace(timeScale);
        _clock = clock;

        int actionSlots = data.Actions.MaxCode + 1;
        _durationKind = new DurationKind[actionSlots];
        _baseSeconds = new int[actionSlots];
        _perMeterSeconds = new float[actionSlots];
        _runArgOrdinal = new int[actionSlots];
        _npcOwned = new bool[actionSlots];
        _untilStartSeconds = new int[actionSlots][];
        Array.Fill(_runArgOrdinal, -1);
        foreach (ActionDef action in data.Actions.Actions)
        {
            int code = action.Code.Value;
            _durationKind[code] = action.Duration.Kind;
            _baseSeconds[code] = action.Duration.BaseSeconds;
            _perMeterSeconds[code] = action.Duration.PerMeterSeconds;
            bool gameServerOwned = false;
            foreach (EmitDef emit in action.Emits)
            {
                CommandTimeOwner owner = CommandResponses.For(emit.Command).TimeOwner;
                if (owner == CommandTimeOwner.NpcServer) _npcOwned[code] = true;
                if (owner == CommandTimeOwner.GameServer) gameServerOwned = true;
            }
            _npcOwned[code] &= !gameServerOwned;

            if (action.Duration.Kind == DurationKind.UntilTime
                && action.Param(action.Duration.Param ?? string.Empty) is { } target)
            {
                int[] starts = new int[target.EnumValues.Length];
                for (int i = 0; i < starts.Length; i++)
                {
                    if (Enum.TryParse(target.EnumValues[i], out Core.TimeOfDay time))
                    {
                        starts[i] = data.Buckets.GameHoursOf(time).From * 3600;
                    }
                }
                _untilStartSeconds[code] = starts;
            }
            foreach (ParamDef param in action.Params)
            {
                if (param.Type == ParamType.Enum)
                {
                    _runArgOrdinal[code] = param.EnumValues.IndexOf("run");
                    if (_runArgOrdinal[code] >= 0) break;
                }
            }
        }

        _recipeSeconds = new int[data.Items.MaxCode + 1];
        foreach (RecipeDef recipe in data.Items.Recipes)
        {
            if (data.Items.TryGet(recipe.Id, out ItemDef item))
            {
                _recipeSeconds[item.Code.Value] = recipe.DurationSeconds;
            }
        }
    }

    /// <summary>
    /// <c>TargetPlayer</c> 를 찍어 나간 명령 수 (B-06).
    ///
    /// <b>전에는 0 일 수밖에 없었다</b> — <c>Attack</c> 의 대상이 <c>TargetNpc</c> 뿐이라
    /// 플레이어를 찍을 길이 없었다 (FAQ Q6). 이 값이 오르면 그 길이 열린 것이다.
    /// </summary>
    public long PlayerTargetedCommands { get; private set; }

    /// <summary>발행한 명령 수.</summary>
    public long CommandsEmitted { get; private set; }

    /// <summary>전진한 스텝 수.</summary>
    public long StepsAdvanced { get; private set; }

    /// <summary>정책에 따라 폴백으로 전환한 횟수.</summary>
    public long FallbacksTaken { get; private set; }

    /// <summary>재계획을 요청받은 횟수 (on_step_fail = replan).</summary>
    public long ReplansRequested { get; private set; }

    /// <summary>명령 유실을 막으려고 로컬에서 합성한 ActionFailed(Timeout) 수.</summary>
    public long TimeoutsSynthesized { get; private set; }

    /// <summary>실패가 이어져 바로 다시 하지 않고 쉰 횟수 (<see cref="RetryPace"/>).</summary>
    public long RetriesDelayed { get; private set; }

    /// <summary>재계획 요청을 받아 갈 큐. 없으면 요청을 세기만 한다.</summary>
    public ReplanQueue? ReplanQueue { get; init; }

    /// <summary>
    /// 플랜 스왑기. 스텝 경계마다 대기 중인 플랜이 있는지 확인한다 (docs/03 §6).
    /// 없으면 스왑을 하지 않는다.
    /// </summary>
    public PlanSwapper? Swapper { get; init; }

    /// <summary>결정 기록 (V2-110). 없으면 null 검사 하나로 끝난다. <see cref="NpcServerLoop.Decisions"/> 가 붙인다.</summary>
    public DecisionRing? Decisions { get; set; }

    /// <summary>
    /// 한 틱. 전원을 훑으며 완료·실패를 처리하고 준비된 스텝의 명령을 낸다.
    /// </summary>
    public void Step(Tick tick, IGameServerLink link) => Step(tick, link, null);

    internal void Step(Tick tick, IGameServerLink link, StepWorkers? workers)
    {
        ArgumentNullException.ThrowIfNull(link);

        _tick = tick.Value;

        for (int i = 0; i < _store.Count; i++)
        {
            var status = (StepStatus)_store.StepStatus[i];
            if (status is StepStatus.Unspawned or StepStatus.Done)
            {
                // 끝에 빈 슬롯만 남아도 앞서 모은 명령은 반드시 게시한다.
                int next = _store.StepStatus.AsSpan(i + 1).IndexOfAnyExcept(
                    (byte)StepStatus.Unspawned, (byte)StepStatus.Done);
                if (next < 0) break;
                i += next;
                continue;
            }

            switch (status)
            {
                case StepStatus.Waiting:
                    if (!SynthesizeTimeout(i, tick))
                    {
                        continue;
                    }

                    ApplyFailPolicy(i);
                    break;

                case StepStatus.Completed:
                    if (BeginHolding(i, tick)) continue;
                    AdvanceStep(i);
                    break;

                case StepStatus.Holding:
                    if (tick.Value < _store.StepDeadlineTick[i]) continue;
                    AdvanceStep(i);
                    break;

                case StepStatus.Failed:
                    ApplyFailPolicy(i);
                    break;

                case StepStatus.Ready:
                default:
                    break;
            }

            // 실패가 이어진 NPC 는 Ready 인 채로 그 틱까지 쉰다. 플랜 교체와 인터럽트는 Ready 를 기다리지 않는다.
            if ((StepStatus)_store.StepStatus[i] == StepStatus.Ready && tick.Value >= _store.StepDeadlineTick[i])
            {
                Emit(i, tick, link, workers);
            }
        }

        workers?.Flush(tick, link);
    }

    /// <summary>
    /// 인터럽트가 강제하는 즉시 액션. docs/01 §7.
    /// 진행 중인 명령은 상관 ID 무효화로 무시된다 (docs/03 §6).
    /// </summary>
    public void ForceAction(
        int npc, in CompiledStep step, Tick tick, IGameServerLink link, NpcId target = default)
    {
        ArgumentNullException.ThrowIfNull(link);

        if ((StepStatus)_store.StepStatus[npc] == StepStatus.Unspawned)
        {
            return;
        }

        _tick = tick.Value;
        _correlations.Invalidate(npc);

        CorrelationId correlation = _correlations.Next(npc);
        EmitContext ctx = ContextOf(npc, tick, correlation) with { Target = target };
        int count = _emitter.Emit(step, ctx, _store.ReadInventoryOf(npc), _batch);

        for (int c = 0; c < count; c++)
        {
            link.Enqueue(in _batch[c]);

            // B-06 — 플레이어를 찍은 명령을 센다. 비교 한 번이라 틱 예산에 영향이 없다.
            if (_batch[c].TargetPlayer.Value != 0)
            {
                PlayerTargetedCommands++;
            }
        }

        CommandsEmitted += count;

        // 돌발 반응을 해내면 한 일이 있는 것이다.
        _store.StepRetries[npc] &= unchecked((byte)~IdleBit);

        // 인터럽트 액션이 끝나면 원래 플랜의 현재 스텝을 다시 낸다.
        _store.StepStatus[npc] = (byte)StepStatus.Waiting;
        _store.StepDeadlineTick[npc] = DeadlineFor(npc, step, _batch.AsSpan(0, count), tick.Value);
    }

    /// <summary>
    /// 플랜을 갈아끼운다. 스텝은 0 으로 되돌리고 상관 ID 를 무효화한다.
    ///
    /// 배정 시각과 긴급도도 여기서 정리한다 — 재계획 점수의 "노후"·"긴급" 항의 기준점이다
    /// (docs/14 §2). 시각은 마지막 <see cref="Step"/> 의 틱이다. 기동 시 인구 배치처럼
    /// 틱 루프 밖에서 부르면 0 이고, 그것이 곧 "게임 시작부터 이 플랜" 이라 맞다.
    /// </summary>
    /// <param name="npc">슬롯.</param>
    /// <param name="plan">새 플랜.</param>
    /// <param name="cause">기록에 남길 이유. 모르면 기록기가 요청자를 되짚는다 — 동작에는 영향이 없다.</param>
    /// <param name="decision">이 배정을 부른 결정 번호. 0 = 없음.</param>
    public void AssignPlan(
        int npc, PlanId plan, DecisionCause cause = DecisionCause.Unknown, long decision = 0)
    {
        int previous = _store.PlanId[npc];

        _store.PlanId[npc] = plan.Value;
        _store.StepIndex[npc] = 0;
        _store.StepRetries[npc] = 0;
        _store.PlanAssignedTick[npc] = _tick;
        _store.PendingUrgency[npc] = 0;
        _store.StepDeadlineTick[npc] = 0;
        _correlations.Invalidate(npc);

        // 개별 플랜에서 벗어나면 슬롯을 즉시 놓아준다. LRU 회수만 믿으면 512칸이
        // 죽은 플랜으로 차서 새 재계획이 남의 슬롯을 뺏는다 (docs/13 §6 풀 회전율).
        if (previous != plan.Value && IndividualPlanPool.IsIndividual(previous))
        {
            _plans.Individual?.Release(previous, npc);
        }

        if ((StepStatus)_store.StepStatus[npc] != StepStatus.Unspawned)
        {
            _store.StepStatus[npc] = (byte)StepStatus.Ready;
        }

        Decisions?.PlanChanged(npc, _tick, previous, cause, decision);
    }

    // ---------------------------------------------------------------- 내부

    /// <summary>
    /// 이 NPC 의 현재 플랜. 개별 풀 슬롯(음수 id)이 회수됐으면 아키타입 폴백으로 되돌린다.
    ///
    /// <b>되돌리는 것이 이 메서드의 요점이다.</b> 개별 플랜은 512칸 링이라 LRU 로 회수되는데
    /// (docs/13 §2), 예전 주인이 회수된 슬롯을 계속 읽으면 최후 플랜(Wait·Emote·Rest)에 갇힌다.
    /// </summary>
    private CompiledPlan PlanOf(int npc)
    {
        if (_plans.TryFor(npc, _store.PlanId[npc], _tick, out CompiledPlan plan))
        {
            return plan;
        }

        SwitchToFallback(npc, DecisionCause.PlanReclaimed);
        return _plans[_store.PlanId[npc]];
    }

    /// <summary>다음 스텝으로 간다.</summary>
    /// <param name="npc">슬롯.</param>
    /// <param name="failures">실패해서 건너뛰는 것이면 이어진 실패 수, 해낸 것이면 0.</param>
    /// <returns>쓰던 플랜 안에서 나아갔으면 true, 걸려 있던 새 플랜으로 갈아탔으면 false.</returns>
    private bool AdvanceStep(int npc, int failures = 0)
    {
        StepsAdvanced++;

        // 해냈으면 이어지던 실패가 끊긴다. 시간이 들지 않은 것은 예외다 — 막힌 스텝 앞의 "이미 있는 일터로 가기" 와
        // "소지품 꺼내기" 는 되돌아올 때마다 성공해서, 그것까지 세면 이 고리는 언제나 첫 실패다.
        if (failures == 0 && (_store.StepRetries[npc] & IdleBit) != 0)
        {
            failures = FailuresOf(npc);
        }

        _store.StepRetries[npc] = (byte)(failures << FailuresShift);

        // 스텝 경계다. 워커가 걸어둔 새 플랜이 있으면 여기서 갈아끼운다 (docs/03 §6).
        // 스텝 중간에 바꾸면 직전 스텝의 응답이 새 스텝의 완료로 오인된다.
        if (Swapper is not null && Swapper.TryTake(npc, out PlanId swapped))
        {
            AssignPlan(npc, swapped);
            return false;
        }

        CompiledPlan plan = PlanOf(npc);
        int next = _store.StepIndex[npc] + 1;

        if (next < plan.Steps.Length || plan.Loop)
        {
            _store.StepIndex[npc] = (byte)(next < plan.Steps.Length ? next : 0);
            _store.MakeReady(npc);
            return true;
        }

        _store.StepIndex[npc] = (byte)(plan.Steps.Length - 1);
        _store.StepStatus[npc] = (byte)StepStatus.Done;
        return true;
    }

    /// <summary>이어진 실패 수. 그 사이에 한 일이 없다는 뜻이다.</summary>
    private int FailuresOf(int npc) => (_store.StepRetries[npc] >> FailuresShift) & MostFailures;

    /// <summary>
    /// 방금 만든 명령들이 게임 시간을 들이지 않는가. 이미 있는 곳으로 가는 이동과, 계약이 즉시 끝난다고 적은 것
    /// (소지품 바꾸기)이다. 장소 없는 이동(<c>Wander</c>)은 어딘가로 움직이므로 한 일이다.
    /// </summary>
    private bool TakesNoTime(int npc, ReadOnlySpan<NpcCommand> commands)
    {
        for (int c = 0; c < commands.Length; c++)
        {
            ref readonly NpcCommand command = ref commands[c];
            bool standing = command.Kind == NpcCommandKind.MoveTo
                && command.TargetPoi.Value != 0
                && command.TargetPoi.Value == _store.CurrentPoi[npc];

            if (!standing && CommandResponses.For(command.Kind).TimeOwner != CommandTimeOwner.Instant)
            {
                return false;
            }
        }

        return true;
    }

    private void ApplyFailPolicy(int npc)
    {
        CompiledPlan plan = PlanOf(npc);

        if (plan.OnFail == StepFailPolicy.RetryOnce && (_store.StepRetries[npc] & RetriedBit) == 0)
        {
            _store.StepRetries[npc] |= RetriedBit;
            _store.MakeReady(npc);
            Decisions?.PolicyApplied(npc, _tick, StepFailPolicy.RetryOnce);
            return;
        }

        int failures = Math.Min(FailuresOf(npc) + 1, MostFailures);
        long policy;

        switch (plan.OnFail)
        {
            case StepFailPolicy.Replan:
                ReplansRequested++;
                bool queued = ReplanQueue?.TryEnqueue(npc, ReplanOnFailScore) ?? false;
                bool replanning = AdvanceStep(npc, failures);
                policy = Decisions?.PolicyApplied(npc, _tick, StepFailPolicy.Replan) ?? 0;

                if (queued)
                {
                    Decisions?.ReplanRequested(npc, _tick, DecisionCause.StepFailed, policy);
                }

                if (replanning)
                {
                    Pause(npc, failures, policy);
                }

                return;

            case StepFailPolicy.Skip:
                bool skipped = AdvanceStep(npc, failures);
                policy = Decisions?.PolicyApplied(npc, _tick, StepFailPolicy.Skip) ?? 0;

                if (skipped)
                {
                    Pause(npc, failures, policy);
                }

                return;

            case StepFailPolicy.RetryOnce:
            case StepFailPolicy.Fallback:
            default:
                policy = Decisions?.PolicyApplied(npc, _tick, StepFailPolicy.Fallback) ?? 0;
                SwitchToFallback(npc, DecisionCause.StepFailed, policy);
                _store.StepRetries[npc] = (byte)(failures << FailuresShift);
                Pause(npc, failures, policy);
                return;
        }
    }

    /// <summary>
    /// 실패가 이어졌으면 다음 명령을 미룬다 (V2-912). Ready 인 채로 두므로 플랜 교체와 인터럽트는 바로 듣는다.
    /// 응답이 없어 실패로 친 것은 미루지 않는다 — 이미 마감까지 기다렸고, 연결이 돌아왔을 때 늦게 움직일 뿐이다.
    /// </summary>
    private void Pause(int npc, int failures, long decision)
    {
        int ticks = _pace.TicksFor(_store.GlobalOf(npc), _tick, failures);

        if (ticks == 0
            || (StepStatus)_store.StepStatus[npc] != StepStatus.Ready
            || (ActionFailReason)_store.LastFailReason[npc] == ActionFailReason.Timeout)
        {
            return;
        }

        _store.StepDeadlineTick[npc] = _tick + ticks;
        RetriesDelayed++;
        Decisions?.RetryDelayed(npc, _tick, ticks, failures, decision);
    }

    /// <summary>거주자가 나갈 때 활성 대여와 아직 소비하지 않은 대여를 모두 반납한다.</summary>
    internal void LeaveSlot(int npc)
    {
        int active = _store.PlanId[npc];
        int pending = _store.ClearSlotAndTakePending(npc);
        _correlations.Invalidate(npc);
        ReplanQueue?.RemoveResident(npc);
        if (active < 0) _plans.Individual?.Release(active, npc);
        if (pending < 0) _plans.Individual?.Release(pending, npc);
    }

    /// <summary>아키타입 폴백으로 전환한다. PlanStore.Resolve 는 절대 null 이 아니다.</summary>
    private void SwitchToFallback(int npc, DecisionCause cause, long decision = 0)
    {
        var bucket = new Core.BucketKey(
            new ArchetypeId(_store.ArchetypeCode[npc]),
            Core.TimeOfDay.Morning,
            Core.RegionState.Peace,
            Core.Climate.Fair);

        CompiledPlan fallback = _plans.Resolve(bucket with { A = new ArchetypeId(_store.ArchetypeCode[npc]) });

        FallbacksTaken++;
        AssignPlan(npc, fallback.Id, cause, decision);
    }

    private void Emit(int npc, Tick tick, IGameServerLink link, StepWorkers? workers)
    {
        CompiledPlan plan = PlanOf(npc);

        if (plan.Steps.IsEmpty)
        {
            _store.StepStatus[npc] = (byte)StepStatus.Done;
            return;
        }

        int index = Math.Min(_store.StepIndex[npc], plan.Steps.Length - 1);
        CompiledStep step = plan.Steps[index];

        CorrelationId correlation = _correlations.Next(npc);
        if (workers is not null)
        {
            workers.Add(npc, _store.ZoneCode[npc], step, correlation, tick, link);
            return;
        }

        int count = Prepare(npc, step, correlation, tick, _batch, out long deadline);
        Commit(npc, step, _batch.AsSpan(0, count), deadline, link);
    }

    // 이 구간만 병렬 실행한다. 상관 ID와 플랜은 이미 확정됐고 쓰기는 자기 출력 범위뿐이다.
    internal int Prepare(int npc, in CompiledStep step, CorrelationId correlation, Tick tick,
        Span<NpcCommand> commands, out long deadline)
    {
        int count = _emitter.Emit(step, ContextOf(npc, tick, correlation), _store.ReadInventoryOf(npc), commands);
        deadline = DeadlineFor(npc, step, commands[..count], tick.Value);
        return count;
    }

    internal void Commit(int npc, in CompiledStep step, ReadOnlySpan<NpcCommand> commands,
        long deadline, IGameServerLink link)
    {
        int count = commands.Length;

        // 이어진 실패가 있을 때만 본다. 없으면 무엇을 해내든 0 에서 0 이다.
        if (_store.StepRetries[npc] != 0)
        {
            _store.StepRetries[npc] = TakesNoTime(npc, commands)
                ? (byte)(_store.StepRetries[npc] | IdleBit)
                : (byte)(_store.StepRetries[npc] & ~IdleBit);
        }

        for (int c = 0; c < count; c++)
        {
            link.Enqueue(in commands[c]);

            // B-06 — 플레이어를 찍은 명령을 센다. 비교 한 번이라 틱 예산에 영향이 없다.
            if (commands[c].TargetPlayer.Value != 0)
            {
                PlayerTargetedCommands++;
            }
        }

        // D-04 — 순찰 스텝을 냈으면 다음 지점으로 나아간다. 스텝 번호로 돌리면
        // loop: true 인 플랜에서 같은 번호가 영원히 돌아와 한 지점만 오간다.
        if (step.Poi == PoiSymbol.PatrolRoute)
        {
            _store.AdvancePatrol(npc);
        }

        CommandsEmitted += count;
        _store.StepStatus[npc] = (byte)StepStatus.Waiting;
        _store.StepDeadlineTick[npc] = deadline;
    }

    /// <summary>
    /// 발행 맥락. <b><see cref="EmitContext.Npc"/> 는 전역 id 다</b> (A-08) —
    /// 와이어로 나가는 값이고, 슬롯 번호는 우리 안쪽 사정이라 게임서버가 알 이유가 없다.
    /// POI 지터의 씨앗도 이 값이다: 슬롯을 씨앗으로 쓰면 같은 슬롯에 다시 앉은 NPC 가
    /// 이전 거주자의 POI 취향을 물려받는다 (B-05 의 동적 로스터에서 실제로 생긴다).
    /// </summary>
    private EmitContext ContextOf(int npc, Tick tick, CorrelationId correlation) => new(
        new NpcId(_store.GlobalOf(npc)),
        new ArchetypeId(_store.ArchetypeCode[npc]),
        tick,
        correlation,
        new PoiId(_store.HomePoi[npc]),
        new PoiId(_store.WorkPoi[npc]),
        new PoiId(_store.CurrentPoi[npc]),
        new ZoneId(_store.ZoneCode[npc]),
        default,
        new InstanceId(_store.Instance[npc]),
        new PlayerId(_store.HostilePlayer[npc]),

        // D-04 — 지금 갈 순찰 지점. 나아가는 것은 스텝을 낸 뒤다 (Emit).
        _store.PatrolPointOf(npc),
        new FactionId(_store.HostileFaction[npc]));

    /// <summary>
    /// 명령 유실 방어. docs/02 §1 · docs/03 §6.
    ///
    /// <b>명령은 유실된다고 가정한다.</b> 게임서버가 응답 이벤트를 보내지 않아도 NPC 가
    /// 영원히 멈추면 안 되므로, timeout_s 가 지나면 로컬에서 ActionFailed(Timeout) 을 합성한다.
    /// 이 경로는 Npc.Sim --drop-rate 로 상시 테스트한다.
    /// </summary>
    /// <returns>타임아웃이 발생해 스텝이 실패로 바뀌었으면 true.</returns>
    private bool SynthesizeTimeout(int npc, Tick tick)
    {
        if (tick.Value < _store.StepDeadlineTick[npc])
        {
            return false;
        }

        Decisions?.Failed(npc, tick.Value, DecisionKind.StepTimeout, sequence: 0, ActionFailReason.Timeout);

        _correlations.Invalidate(npc);
        _store.StepStatus[npc] = (byte)StepStatus.Failed;
        _store.LastFailReason[npc] = (byte)ActionFailReason.Timeout;
        TimeoutsSynthesized++;
        return true;
    }

    private long DeadlineFor(int npc, in CompiledStep step, ReadOnlySpan<NpcCommand> commands, long tick)
    {
        double expected = 0;
        int code = step.Action.Value;

        for (int c = 0; c < commands.Length; c++)
        {
            NpcCommand command = commands[c];
            if (command.Kind == NpcCommandKind.MoveTo && _durationKind[code] == DurationKind.Distance
                && command.TargetPoi.Value != 0)
            {
                float meters = MetersTo(npc, command.TargetPoi);
                if (meters > 0)
                {
                    double speed = _runArgOrdinal[code] == step.ArgFlags
                        ? ActionDuration.RunSpeedFactor : 1;
                    expected = _baseSeconds[code] + meters * _perMeterSeconds[code] * speed;
                }
            }
            else if (command.Kind == NpcCommandKind.Interact)
            {
                int recipe = command.Item.Value < _recipeSeconds.Length
                    ? _recipeSeconds[command.Item.Value] : 0;
                expected = recipe > 0
                    ? (double)recipe * Math.Max(command.Amount, 1)
                    : _baseSeconds[code];
            }
            else if (command.Kind == NpcCommandKind.CombatAction)
            {
                expected = _baseSeconds[code];
            }
        }

        int seconds = expected > 0
            ? Math.Max(step.TimeoutSeconds, checked((int)Math.Ceiling(expected * DeadlineFactor) + DeadlineGraceSeconds))
            : step.TimeoutSeconds;
        return tick + TimeoutTicks(seconds);
    }

    /// <summary>
    /// 갈 거리. 장소에서 떠나는 것이면 거리표, 길 위에 있으면 그 자리에서의 직선거리도 본다.
    ///
    /// 마지막 장소만 보면 길 중간에서 막힌 NPC 가 떠난 곳으로 돌아갈 때 거리가 0 이 되고, 걷는 중에
    /// 시간 초과로 실패한다. 게임서버가 위치를 안 알려 주면 자리는 마지막 장소라 거리표와 같다.
    /// </summary>
    private float MetersTo(int npc, PoiId target)
    {
        WorldPos at = _store.Pos[npc];
        WorldPos to = _data.Pois[target].Pos;
        float dx = to.X - at.X;
        float dz = to.Z - at.Z;
        float straight = MathF.Sqrt((dx * dx) + (dz * dz));

        var from = new PoiId(_store.CurrentPoi[npc]);
        float table = from.Value != 0 && from != target ? _data.Pois.Distance(from, target) : 0;

        return float.IsInfinity(table) ? straight : Math.Max(table, straight);
    }

    private bool BeginHolding(int npc, Tick tick)
    {
        CompiledPlan plan = PlanOf(npc);
        if (plan.Steps.IsEmpty) return false;

        CompiledStep step = plan.Steps[Math.Min(_store.StepIndex[npc], plan.Steps.Length - 1)];
        int code = step.Action.Value;
        if (!_npcOwned[code]) return false;

        long seconds = _durationKind[code] switch
        {
            DurationKind.Param => step.Count > 0 ? step.Count : _baseSeconds[code],
            DurationKind.UntilTime => SecondsUntil(code, step.ArgFlags, tick.Value),
            _ => _baseSeconds[code],
        };

        // 올림 환산: "아침까지"가 한 틱 일찍 끝나서는 안 된다.
        long ticks = Math.Max(1, (Math.Max(seconds, 1) * Tick.PerSecond + _timeScale - 1) / _timeScale);
        _store.StepDeadlineTick[npc] = tick.Value + ticks;
        _store.StepStatus[npc] = (byte)StepStatus.Holding;
        return true;
    }

    private long SecondsUntil(int code, byte ordinal, long tick)
    {
        int[] starts = _untilStartSeconds[code] ?? [];
        if (ordinal >= starts.Length) return Math.Max(_baseSeconds[code], 1);

        long gameSeconds = _clock?.GameSeconds ?? 6 * 3600 + tick * _timeScale / Tick.PerSecond;
        long now = gameSeconds % GameClock.SecondsPerGameDay;
        long remaining = starts[ordinal] - now;
        if (remaining <= 0) remaining += GameClock.SecondsPerGameDay;
        return remaining;
    }

    /// <summary>게임 초 → 틱. 게임초 = 틱 × TimeScale ÷ 10 의 역이다 (docs/11 §5).</summary>
    public long TimeoutTicks(int timeoutSeconds)
    {
        long ticks = (long)timeoutSeconds * Tick.PerSecond / _timeScale;
        return ticks < 1 ? 1 : ticks;
    }
}
