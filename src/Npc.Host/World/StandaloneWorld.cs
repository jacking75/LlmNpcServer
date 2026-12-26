using System.Collections.Immutable;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using Npc.Contracts;
using Npc.MasterData;
using Npc.MasterData.Scenarios;
using Npc.Sim;
using Npc.World;
using Npc.World.Storage;

namespace Npc.Host.World;

/// <summary>기동이 세계를 어떻게 이었는가.</summary>
internal enum WorldStart
{
    /// <summary>처음이다.</summary>
    Fresh,

    /// <summary>런타임 스냅숏과 틱이 맞아 둘 다 되살렸다.</summary>
    Paired,

    /// <summary>짝이 안 맞아 둘 다 버리고 저널에서 다시 세웠다. 주민은 집에서 시작한다.</summary>
    Rebuilt,
}

/// <summary>
/// 독립 세계의 어댑터. <c>Npc.Sim</c> 의 판정 자리에 <see cref="WorldEngine"/> 을 끼운다.
///
/// <b>대역의 드라이버 스레드 하나만 이것을 만진다.</b> 틱 루프는 모른다 — 결과는 링크의 이벤트로만 간다.
///
/// 결과는 한 틱 늦게 알린다. 틱 T 에 만든 기록을 저장소에 넘기고, T+1 의 끝에서 확정을 확인한 뒤에 이벤트로 낸다.
/// 저장이 밀리면 거기서 기다리므로 세계가 느려질 뿐 확정 전 성공을 알리는 일은 없다.
/// </summary>
internal sealed partial class StandaloneWorld : IInteractionAuthority, IWorldPresence, IAsyncDisposable
{
    /// <summary>
    /// 쓸 수 있는 가장 높은 배속. 결과는 명령을 낸 뒤 두 틱이 지나 닿으므로 그보다 빠르면
    /// 300초짜리 스텝이 답을 받기 전에 타임아웃으로 끝난다.
    /// </summary>
    public const int MaxTimeScale = 1_200;

    /// <summary>한 주민과 닿은 관계·기억을 지우는 지시.</summary>
    public const string ForgetDirective = "ForgetResident";

    /// <summary>확정을 기다리는 상한. 넘으면 저장소가 고장난 것으로 본다.</summary>
    private static readonly TimeSpan s_durableTimeout = TimeSpan.FromSeconds(30);

    /// <summary>저널 파일을 여는 법. 고장 시험이 자기 호출 흐름에서만 갈아 끼운다.</summary>
    internal static readonly AsyncLocal<Func<string, Stream>?> JournalOpener = new();

    private readonly WorldDefinition _def;
    private readonly WorldEngine _engine;
    private readonly IWorldStore _store;
    private readonly string _identity;
    private readonly TextWriter _log;
    private readonly byte[] _hostSection;
    private readonly long _snapshotEvery;

    private readonly int[] _released;
    private readonly int[] _told;
    private readonly NpcCommandKind[] _retries;
    private readonly List<WorldRecord> _unreleased = [];
    private Outcome[] _carried = [];

    private SimWorld _sim = null!;
    private MovementSim _movement = null!;
    private InteractionSim _interaction = null!;
    private NeedsSim _needs = null!;
    private bool _synced;
    private long _copiedSeq;
    private readonly Dictionary<int, int> _index;
    private string? _fault;

    private StandaloneWorld(
        WorldDefinition def, WorldEngine engine, IWorldStore store, string identity, byte[] hostSection, TextWriter log)
    {
        _def = def;
        _engine = engine;
        _store = store;
        _identity = identity;
        _hostSection = hostSection;
        _log = log;
        _snapshotEvery = def.DayTicks;

        int cells = engine.State.Residents.Length * engine.State.GoodCount;
        _released = new int[cells];
        _told = new int[cells];
        _retries = new NpcCommandKind[engine.State.Residents.Length];
        _index = engine.State.Residents.Select((r, i) => (r.Id, i)).ToDictionary(p => p.Id, p => p.i);
    }

    /// <summary>규칙.</summary>
    public WorldDefinition Definition => _def;

    /// <summary>상태. 드라이버 스레드 밖에서는 <see cref="AskAsync"/> 로만 읽는다.</summary>
    public WorldState State => _engine.State;

    /// <summary>어떻게 시작했는가.</summary>
    public WorldStart Start { get; private set; }

    /// <summary>이 틱까지 이미 지났다. 드라이버는 다음 틱부터 민다.</summary>
    public long StartTick { get; private set; }

    /// <summary>저장소가 고장났으면 그 까닭. 그 뒤로 경제 명령은 전부 거절한다.</summary>
    public string? Fault => Volatile.Read(ref _fault);

    /// <summary>저장소가 고장났을 때 한 번 부른다.</summary>
    public Action<string>? OnFault { get; set; }

    /// <summary>런타임에 알린 재고. 대역이 멈춘 뒤에만 읽는다.</summary>
    public int ToldOf(int resident, int good) => _told[(resident * State.GoodCount) + good];

    /// <summary>원장에는 올랐지만 아직 알리지 않은 재고 변화. 결과는 한 틱 늦게 나간다.</summary>
    public int UntoldOf(int resident, int good) => _unreleased.SelectMany(r => r.Outbox).Concat(_carried)
        .Where(o => o.Kind == OutcomeKind.Inventory && o.Resident == resident && o.Good == good).Sum(o => o.Amount);

    /// <summary>독립 세계와 같이 쓸 수 없는 옵션이 있으면 그 까닭. 없으면 null.</summary>
    /// <param name="options"><c>--world</c> 를 준 설정.</param>
    public static string? Refusal(HostOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        if (options.Link is not (LinkKind.Loopback or LinkKind.Record) || options.UsesGameServer || options.DynamicRoster)
        {
            return "--world 는 우리가 게임서버 자리에 설 때만 쓴다. --link loopback(기본) 과 정적 로스터가 필요하다.";
        }

        return options.TimeScale > MaxTimeScale
            ? $"--world 는 --time-scale {MaxTimeScale} 까지다. 그보다 빠르면 결과가 스텝 타임아웃보다 늦게 닿는다."
            : null;
    }

    /// <summary>정의를 읽고 저장소를 연다. <c>--world</c> 가 없으면 null.</summary>
    public static StandaloneWorld? Open(HostOptions options, MasterDataSet data, NpcRoster roster, TextWriter log)
    {
        if (options.World is not { } path)
        {
            return null;
        }

        if (Refusal(options) is { } reason)
        {
            throw new ArgumentException(reason, nameof(options));
        }

        WorldDefinition def = WorldDefinitionParser.Parse(File.ReadAllText(path), data, roster.Count, options.TimeScale);
        ImmutableArray<Resident> residents =
            [.. roster.Npcs.Select(n => new Resident(n.Id, n.Archetype.Value, n.Faction.Value, n.Home, n.Workplace, n.Zone))];
        string identity = def.IdentityOf(residents, options.TimeScale);

        WorldState state;
        IWorldStore store;
        byte[] host = [];
        bool exact = false;

        if (options.WorldState is { } dir)
        {
            store = FileWorldStore.Open(dir, def, residents, identity, out WorldRecovery recovery, JournalOpener.Value);
            (state, host, exact) = (recovery.State, recovery.Host, recovery.IsExactlySnapshot);

            foreach (string note in recovery.Notes)
            {
                log.WriteLine($"warn: world — {note}");
            }

            log.WriteLine(
                $"world: {dir} · 스냅숏 틱 {recovery.SnapshotTick} · 저널에서 재생 {recovery.ReplayedRecords} · "
                + $"기록 {state.Seq} · 틱 {state.Tick}");
        }
        else
        {
            (state, store) = (new WorldState(def, residents), new MemoryWorldStore());
            log.WriteLine("world: --world-state 가 없어 메모리에만 둔다. 끝나면 사라진다");
        }

        var presence = new Presence();
        var world = new StandaloneWorld(def, new WorldEngine(state, presence), store, identity, host, log)
        {
            Start = state.Seq == 0 ? WorldStart.Fresh : exact ? WorldStart.Paired : WorldStart.Rebuilt,
            StartTick = exact ? HostTick(host) : state.Tick,
        };

        presence.World = world;
        return world;
    }

    /// <summary>
    /// 런타임 스냅숏을 되살릴 경로. 세계 스냅숏 뒤로 확정된 기록이 없을 때만 그 틱의 것을 고른다.
    /// 없으면 null 이고 런타임도 새로 시드한다 — 한쪽만 되살리면 NPC 는 빵을 들었는데 원장에는 없다.
    /// </summary>
    public string? RuntimeSnapshot(string dir)
    {
        string path = Path.Combine(dir, Persistence.SnapshotFile.NameOf(StartTick));
        return Start == WorldStart.Paired && File.Exists(path) ? path : null;
    }

    /// <summary>런타임을 되살렸는지 알린다. 못 했으면 세계도 스냅숏의 대역 상태를 버린다. 시계는 시드할 때 이미 이어져 있다.</summary>
    public void Resume(bool runtimeRestored)
    {
        if (Start == WorldStart.Paired && !runtimeRestored)
        {
            Start = WorldStart.Rebuilt;
        }

        _log.WriteLine($"world: {Start switch
        {
            WorldStart.Fresh => "새 세계",
            WorldStart.Paired => $"틱 {StartTick} 의 짝 맞는 스냅숏 둘을 되살렸다",
            _ => $"런타임 스냅숏과 짝이 맞지 않아 둘 다 버리고 저널의 틱 {StartTick} 에서 다시 세웠다. 주민은 집에서 시작한다",
        }}");
    }

    /// <summary>대역에 끼운다. 인구를 올린 뒤에 부른다.</summary>
    public void Attach(
        SimWorld sim, MovementSim movement, InteractionSim interaction, NeedsSim needs, ScenarioRunner scenario)
    {
        (_sim, _movement, _interaction, _needs) = (sim, movement, interaction, needs);

        if (Start == WorldStart.Paired)
        {
            ReadHostSection();
        }
        else
        {
            SeedTold();
        }

        _engine.Open(StartTick);
        CopyBalances();
        StartSeries();

        // 없는 대상을 그 틱에 가서야 알면 회차가 중간에 죽는다.
        foreach (ScenarioStep step in scenario.Steps)
        {
            if (step.World is not { } line)
            {
                continue;
            }

            try
            {
                _ = line.Name == ForgetDirective ? ResidentOf(line.Target) : Resolve(line.Name, line.Target).Target;
            }
            catch (InvalidDataException e)
            {
                throw new WorldDefinitionException([new DefinitionProblem($"시나리오 틱 {step.AtTick}", e.Message)]);
            }
        }

        scenario.SkipTo(new Tick(StartTick));
        sim.Authority = this;
    }

    // ── IWorldPresence ───────────────────────────────────────────

    /// <inheritdoc/>
    public PoiId PlaceOf(int resident) => _sim.PoiOf(resident);

    /// <inheritdoc/>
    public bool IsPresent(int resident) => _sim.IsSpawned(resident) && !_movement.IsMoving(resident);

    /// <summary>엔진이 어댑터보다 먼저 만들어지므로 사이에 하나 끼운다.</summary>
    private sealed class Presence : IWorldPresence
    {
        public StandaloneWorld World { get; set; } = null!;

        public PoiId PlaceOf(int resident) => World.PlaceOf(resident);

        public bool IsPresent(int resident) => World.IsPresent(resident);
    }

    // ── IInteractionAuthority ────────────────────────────────────

    /// <inheritdoc/>
    public bool TryBegin(in NpcCommand command, Tick now, out int amount)
    {
        amount = 0;

        if (_def.GoodOf(command.Item) < 0)
        {
            return false;
        }

        if (!Intercept(in command, now))
        {
            Cost started = Cost.Now;
            amount = _engine.BeginWork(command.Npc.Value, command.Correlation.Value, command.Item, command.Amount, now.Value);
            Charge(started);
        }

        return true;
    }

    /// <inheritdoc/>
    public bool TryFinish(int npc, CorrelationId correlation, ItemId item, Tick now)
    {
        if (_def.GoodOf(item) < 0)
        {
            return false;
        }

        if (Fault is null)
        {
            Cost started = Cost.Now;
            _engine.FinishWork(npc, correlation.Value, now.Value);
            Charge(started);
        }

        return true;
    }

    /// <inheritdoc/>
    public bool TryChange(in NpcCommand command, Tick now)
    {
        if (command.Amount == 0 || _def.GoodOf(command.Item) < 0)
        {
            return false;
        }

        if (!Intercept(in command, now))
        {
            Cost started = Cost.Now;
            _engine.Change(command.Npc.Value, command.Correlation.Value, command.Item, command.Amount, now.Value);
            Charge(started);
        }

        return true;
    }

    /// <inheritdoc/>
    public void Observe(in NpcCommand command, Tick now)
    {
        int npc = command.Npc.Value;

        if (command.Kind == NpcCommandKind.MoveTo)
        {
            CountTrip(npc, command.TargetPoi.Value, now.Value);
            _retries[npc] = default;

            if (Fault is null && State.Open(npc) is { Kind: RecordKind.WorkReserved })
            {
                _engine.Abandon(npc, now.Value);
                _interaction.Cancel(npc);
            }
        }
        else if (command.Kind == NpcCommandKind.Speak && command.Priority == CommandPriority.Cosmetic && Fault is null)
        {
            // 급한 외침(Critical)은 상대가 없다. 말 걸기만 대화로 센다.
            Cost started = Cost.Now;
            _engine.Talk(npc, command.Archetype.Value, now.Value);
            Charge(started);
        }
    }

    /// <inheritdoc/>
    public void Direct(string directive, string target, bool on, Tick now)
    {
        if (directive == ForgetDirective)
        {
            int resident = ResidentOf(target);

            // 지운 것은 되살릴 수 없다. until_tick 이 만든 끄는 줄에는 할 일이 없다.
            if (on && Fault is null)
            {
                _engine.Forget(resident, now.Value);
            }

            return;
        }

        (ShockKind kind, int index) = Resolve(directive, target);

        if (Fault is null)
        {
            _engine.Shock(kind, index, on, now.Value);
        }
    }

    private int ResidentOf(string target) =>
        int.TryParse(target, NumberStyles.None, CultureInfo.InvariantCulture, out int id) && IndexOf(id) is var resident and >= 0
            ? resident
            : throw new InvalidDataException($"세계 지시 {ForgetDirective} 의 대상 '{target}' 가 없다. 이 회차에 있는 NPC id 를 적는다.");

    /// <summary>지시와 대상을 푼다. 모르는 이름이면 던진다.</summary>
    public (ShockKind Kind, int Target) Resolve(string directive, string target)
    {
        (ShockKind kind, int index) = directive switch
        {
            "StopSource" => (ShockKind.Source, IndexOf(_def.Sources.Select(s => s.Id), target)),
            "CloseRoute" => (ShockKind.Route, IndexOf(_def.Routes.Select(r => r.Id), target)),
            "CloseAccount" => (ShockKind.Account, IndexOf(_def.Accounts.Select(a => a.Id), target)),
            "FocusZone" => (ShockKind.Focus, _def.Data.Zones.TryGet(target, out ZoneDef zone) ? zone.Code.Value : -1),
            _ => throw new InvalidDataException(
                $"모르는 세계 지시 '{directive}'. StopSource · CloseRoute · CloseAccount · FocusZone · ForgetResident 중 하나다."),
        };

        return index >= 0 ? (kind, index) : throw new InvalidDataException($"세계 지시 {directive} 의 대상 '{target}' 가 없다.");
    }

    /// <inheritdoc/>
    public void EndTick(Tick now)
    {
        Cost started = Cost.Now;

        if (!_synced)
        {
            // 되살린 원장과 막 시드한 런타임의 재고를 여기서 맞춘다. 짝 맞는 복원이면 차이가 없다.
            _synced = true;

            EmitAll(_carried, now);
            _carried = [];

            for (int i = 0; i < State.Residents.Length; i++)
            {
                // 맡지 않은 주민은 다른 샤드에 있다. 여기서 올리면 런타임이 없던 사람을 보았다고 듣는다.
                Stage(i, State.Owns(i) && State.TierOf(i) <= Fidelity.Local, now);
                Sync(i, now);
            }
        }

        Release(now);

        if (Fault is null)
        {
            TakeAnswers(now);
            _engine.Step(now.Value);
            Store(_engine.Drain());

            if (now.Value % _def.PeriodTicks == 0)
            {
                SamplePeriod(now.Value);
            }

            if (now.Value % _snapshotEvery == 0)
            {
                WarnSnapshot();
                _store.TrySnapshot(Capture(now.Value));
            }
        }

        // 구경꾼의 질문에 답한 시간은 세계의 비용이 아니다.
        Charge(started);
        CloseTick();
        Answer();
    }

    /// <summary>
    /// 런타임의 마지막 틱에 맞춰 닫는다. 이 스냅숏과 같은 틱의 런타임 스냅숏이 짝이다.
    /// </summary>
    public string Close(long tick)
    {
        StopAnswering();

        if (Fault is { } fault)
        {
            return $"저장소가 고장나 스냅숏을 남기지 않는다: {fault}";
        }

        long last = State.Seq;

        if (!_store.TrySnapshot(Capture(tick)) && _store is FileWorldStore)
        {
            return "스냅숏을 줄에 세우지 못했다. 다음 기동은 저널에서 다시 세운다";
        }

        _store.Dispose();
        WarnSnapshot();
        return _store.DurableSeq == last
            ? $"tick {tick} · 기록 {last} · {State.Hash()[..12]}"
            : $"기록 {last} 가운데 {_store.DurableSeq} 까지만 확정했다";
    }

    /// <inheritdoc/>
    public ValueTask DisposeAsync()
    {
        _store.Dispose();
        return ValueTask.CompletedTask;
    }

    // ── 결과 알리기 ──────────────────────────────────────────────

    /// <summary>고장이면 거절하고, 되살리기 전에 끝난 명령의 재발행이면 결과만 준다.</summary>
    private bool Intercept(in NpcCommand command, Tick now)
    {
        int npc = command.Npc.Value;

        if (Fault is not null)
        {
            _sim.Fail(in command, now, ActionFailReason.Rejected);
            return true;
        }

        // 되살리기 전에 이미 확정된 명령이면 두 번 하지 않는다. 재고 변화는 따로 알렸으니 끝났다고만 답한다.
        bool settled = _retries[npc] == command.Kind;
        _retries[npc] = default;

        if (settled)
        {
            _sim.Complete(in command, now);
        }

        return settled;
    }

    /// <summary>지난 틱의 기록이 확정됐는지 보고 결과를 이벤트로 낸다.</summary>
    private void Release(Tick now)
    {
        if (_unreleased.Count == 0)
        {
            return;
        }

        bool durable = _store.WaitDurable(_unreleased[^1].Seq, s_durableTimeout);

        if (!durable)
        {
            Break(_store.Fault ?? $"{s_durableTimeout.TotalSeconds:0}초 안에 확정되지 않았다");
        }

        foreach (WorldRecord record in _unreleased)
        {
            if (!durable && record.Seq > _store.DurableSeq)
            {
                Refuse(record, now);
                continue;
            }

            // 끼울 때의 잔고에 이미 든 기록이다. 여기서 또 더하면 등급이 바뀌는 날 없던 돈과 빵이 생긴다.
            foreach (Posting posting in record.Seq <= _copiedSeq ? [] : record.Postings)
            {
                if (posting.Account >= 0 && posting.Account < State.Residents.Length)
                {
                    _released[(posting.Account * State.GoodCount) + posting.Good] += posting.Amount;
                }
            }

            Publish(record);
            OnDecision(record, now);
            EmitAll(record.Outbox.AsSpan(), now);

            if (record.Kind == RecordKind.TierChanged)
            {
                Restage(record, now);
            }
        }

        _unreleased.Clear();

        if (!durable)
        {
            // 이번 틱에 막 받은 명령의 기록은 아직 저장소에 넘기지도 않았다.
            foreach (WorldRecord record in _engine.Drain())
            {
                Refuse(record, now);
            }

            RefuseOpen(now);
        }
    }

    /// <summary>확정하지 못한 성공은 알리지 않는다. 기다리던 스텝에는 거절로 답해 다음으로 넘어가게 한다.</summary>
    private void Refuse(WorldRecord record, Tick now)
    {
        foreach (Outcome outcome in record.Outbox)
        {
            if (outcome.Correlation != 0)
            {
                Emit(outcome with { Kind = OutcomeKind.Failed, Reason = (byte)ActionFailReason.Rejected }, now);
            }
        }
    }

    /// <summary>묶어 둔 채 끝나지 않을 작업과 거래에 거절로 답한다. 답이 없으면 그 NPC 는 타임아웃까지 서 있는다.</summary>
    private void RefuseOpen(Tick now)
    {
        for (int i = 0; i < State.Residents.Length; i++)
        {
            if (State.Open(i) is { } op)
            {
                _interaction.Cancel(i);
                Emit(new Outcome(OutcomeKind.Failed, i, op.Correlation, 0, 0, (byte)ActionFailReason.Rejected), now);
            }
        }
    }

    private void Store(IReadOnlyList<WorldRecord> batch)
    {
        if (batch.Count == 0)
        {
            return;
        }

        while (!_store.TryAppend(batch))
        {
            // 줄이 찼다. 앞의 것이 하나라도 확정되기를 기다린다 — 버리면 원장에 구멍이 난다.
            if (_store.Fault is not null || !_store.WaitDurable(_store.DurableSeq + 1, s_durableTimeout))
            {
                break;
            }
        }

        _unreleased.AddRange(batch);
    }

    private void Break(string reason)
    {
        Volatile.Write(ref _fault, reason);
        _log.WriteLine($"error: world 저장소가 고장났다 — {reason}. 지금부터 경제 명령을 전부 거절한다");
        OnFault?.Invoke(reason);
    }

    /// <summary>처리 등급이 바뀐 존의 주민을 런타임에서 내리거나 올린다.</summary>
    private void Restage(WorldRecord record, Tick now)
    {
        bool present = (Fidelity)record.Args[1] <= Fidelity.Local;

        foreach (int resident in record.Args.AsSpan()[3..])
        {
            Stage(resident, present, now);
            Sync(resident, now);
        }
    }

    private void Stage(int resident, bool present, Tick now)
    {
        if (_sim.IsSpawned(resident) == present)
        {
            return;
        }

        _movement.Cancel(resident);
        _interaction.Cancel(resident);
        Resident who = State.Residents[resident];

        if (present)
        {
            _sim.MoveTo(resident, who.Home);
        }

        var command = new NpcCommand
        {
            Kind = present ? NpcCommandKind.Spawn : NpcCommandKind.Despawn,
            Npc = new NpcId(who.Id),
            IssuedAt = now,
            Correlation = default,
            Priority = CommandPriority.Critical,
            Archetype = new ArchetypeId((ushort)who.Profession),
            Zone = who.Zone,
            TargetPoi = who.Home,
        };

        _sim.ApplyCommand(in command, now);
    }

    /// <summary>런타임이 아는 재고를 확정된 원장에 맞춘다.</summary>
    private void Sync(int resident, Tick now)
    {
        for (int good = 0; good < State.GoodCount; good++)
        {
            int at = (resident * State.GoodCount) + good;

            if (_released[at] != _told[at] && _sim.IsSpawned(resident))
            {
                Emit(new Outcome(OutcomeKind.Inventory, resident, 0, good, _released[at] - _told[at], 0), now);
            }
        }
    }

    private void EmitAll(ReadOnlySpan<Outcome> outbox, Tick now)
    {
        foreach (Outcome outcome in outbox)
        {
            Emit(outcome, now);
        }
    }

    private void Emit(Outcome outcome, Tick now)
    {
        if (outcome.Kind == OutcomeKind.Inventory)
        {
            _told[(outcome.Resident * State.GoodCount) + outcome.Good] += outcome.Amount;
        }

        _sim.Emit(new GameEvent
        {
            Kind = outcome.Kind switch
            {
                OutcomeKind.Inventory => GameEventKind.NpcInventoryChanged,
                OutcomeKind.Completed => GameEventKind.NpcActionCompleted,
                _ => GameEventKind.NpcActionFailed,
            },
            Sequence = 0,
            OccurredAt = now,
            Npc = _sim.NpcIdOf(outcome.Resident),
            Correlation = new CorrelationId(outcome.Correlation),
            Item = outcome.Kind == OutcomeKind.Failed ? default : _def.Goods[outcome.Good],
            Amount = outcome.Kind == OutcomeKind.Failed ? 0 : outcome.Amount,
            Code = outcome.Kind == OutcomeKind.Failed ? outcome.Reason : (byte)0,
        });
    }

    // ── 스냅숏의 대역 몫 ─────────────────────────────────────────

    /// <summary>앞의 스냅숏을 남기지 못했으면 말한다. 세계는 계속된다.</summary>
    private void WarnSnapshot()
    {
        if ((_store as FileWorldStore)?.SnapshotError is { } error)
        {
            _log.WriteLine($"warn: world 스냅숏을 남기지 못했다 — {error}. 세계는 계속된다. 다시 띄울 때 저널에서 더 길게 재생한다");
        }
    }

    private WorldSnapshot Capture(long tick) => new(tick, State.Seq, State.Epoch, State.Save(), WriteHostSection(tick));

    private byte[] WriteHostSection(long tick)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream, Encoding.UTF8);
        writer.Write(tick);
        writer.Write(_sim.Sequence);

        for (int i = 0; i < State.Residents.Length; i++)
        {
            writer.Write(_sim.IsSpawned(i));
            writer.Write(_sim.PoiOf(i).Value);
            writer.Write(_needs.HpOf(i));
            writer.Write(_needs.StaminaOf(i));

            foreach (int held in _sim.InventoryOf(i))
            {
                writer.Write7BitEncodedInt(held);
            }
        }

        foreach (int cell in _told)
        {
            writer.Write7BitEncodedInt(cell);
        }

        Outcome[] pending = [.. _unreleased.SelectMany(r => r.Outbox)];
        writer.Write(pending.Length);

        foreach (Outcome o in pending)
        {
            writer.Write((byte)o.Kind);
            writer.Write(o.Resident);
            writer.Write(o.Correlation);
            writer.Write(o.Good);
            writer.Write(o.Amount);
            writer.Write(o.Reason);
        }

        writer.Flush();
        return stream.ToArray();
    }

    private static long HostTick(byte[] section) => BitConverter.ToInt64(section);

    private void ReadHostSection()
    {
        // 대역이 기동하며 낸 스폰은 런타임이 이미 아는 것이다. 흘리면 시퀀스가 1 부터 다시 시작해 갭으로 잡힌다.
        while (_sim.Events.TryRead(out _))
        {
        }

        using var reader = new BinaryReader(new MemoryStream(_hostSection), Encoding.UTF8);
        reader.ReadInt64();
        _sim.ResumeSequence(reader.ReadInt64());

        for (int i = 0; i < State.Residents.Length; i++)
        {
            bool spawned = reader.ReadBoolean();
            _sim.MoveTo(i, new PoiId(reader.ReadUInt16()));
            _sim.SetSpawned(i, spawned);
            _needs.Resume(i, reader.ReadInt16(), reader.ReadInt16());

            foreach (ref int held in _sim.InventoryOf(i))
            {
                held = reader.Read7BitEncodedInt();
            }
        }

        for (int i = 0; i < _told.Length; i++)
        {
            _told[i] = reader.Read7BitEncodedInt();
        }

        _carried = new Outcome[reader.ReadInt32()];

        for (int i = 0; i < _carried.Length; i++)
        {
            _carried[i] = new Outcome(
                (OutcomeKind)reader.ReadByte(), reader.ReadInt32(), reader.ReadUInt32(), reader.ReadInt32(),
                reader.ReadInt32(), reader.ReadByte());
        }

        foreach (Outcome o in _carried)
        {
            // 상관 ID 가 있는 줄이 그 명령의 답이다. 런타임은 답을 못 받았으므로 같은 스텝을 새 번호로 다시 낸다.
            // 실패는 원장을 바꾸지 않았으니 다시 해 봐도 된다.
            if (o.Correlation != 0 && o.Kind != OutcomeKind.Failed)
            {
                _retries[o.Resident] = o.Kind == OutcomeKind.Completed
                    ? NpcCommandKind.Interact : NpcCommandKind.InventoryChange;
            }
        }
    }

    private void SeedTold()
    {
        for (int i = 0; i < State.Residents.Length; i++)
        {
            foreach (InventorySlot slot in _def.Data.Archetypes[new ArchetypeId((ushort)State.Residents[i].Profession)].InitialInventory)
            {
                if (_def.GoodOf(slot.Item) is var good and >= 0)
                {
                    _told[(i * State.GoodCount) + good] = slot.Count;
                }
            }
        }
    }

    private void CopyBalances()
    {
        _copiedSeq = State.Seq;

        for (int i = 0; i < State.Residents.Length; i++)
        {
            for (int good = 0; good < State.GoodCount; good++)
            {
                _released[(i * State.GoodCount) + good] = State.Balance(i, good);
            }
        }
    }

    private static int IndexOf(IEnumerable<string> ids, string id)
    {
        int i = 0;

        foreach (string candidate in ids)
        {
            if (candidate == id)
            {
                return i;
            }

            i++;
        }

        return -1;
    }
}
