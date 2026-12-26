using Npc.Contracts;
using Npc.Core;
using Npc.Core.Plan;
using Npc.Hosting;
using Npc.MasterData;
using Npc.MasterData.Validation;
using Npc.Runtime;

namespace Npc.Sdk;

/// <summary>
/// 게임 프로세스 안에서 도는 NPC 세계. 별도 서버도 네트워크도 없다.
///
/// <para>
/// <b>프레임마다 셋을 한다.</b> 게임에서 일어난 일을 알리고(<see cref="SubmitEvent"/> 와 <c>Report…</c>),
/// 틱을 알리고(<see cref="PublishTick"/>), 나온 명령을 읽어 판정한다(<see cref="TryReadCommands"/>).
/// 명령은 요청이다. 들어줄지는 게임이 정하고 <see cref="ReportDone(in NpcCommand)"/> 이나 <see cref="ReportFailed"/> 로 답한다.
/// 답이 없으면 그 요청은 시간 초과로 실패한다.
/// </para>
///
/// <para>
/// <b>한 스레드에서만 부른다.</b> 보통 게임의 메인 스레드다. 안쪽 틱 루프는 따로 돈다.
/// 멈추고 싶으면 틱을 안 알리면 된다 — NPC 시간은 틱으로만 흐른다.
/// </para>
/// </summary>
public sealed class NpcWorld : IAsyncDisposable
{
    private readonly MasterDataSet _data;
    private readonly NpcRuntimeCore _core;
    private readonly InProcessSession _session;
    private readonly int[] _fallbackOf;
    private readonly bool _lockstep;
    private bool _disposed;

    private NpcWorld(string id, MasterDataSet data, NpcRuntimeCore core, int[] fallbackOf, TickMode mode)
    {
        Id = id;
        Catalog = new WorldCatalog(data, core.Roster);
        _data = data;
        _core = core;
        _fallbackOf = fallbackOf;
        _lockstep = mode == TickMode.Lockstep;
        _session = new InProcessSession(core);
    }

    /// <summary>세계 이름.</summary>
    public string Id { get; }

    /// <summary>이름과 번호를 잇는 표.</summary>
    public WorldCatalog Catalog { get; }

    /// <summary>지금 상태.</summary>
    public WorldState State =>
        _session.Fault is not null ? WorldState.Faulted
        : _disposed ? WorldState.Stopped
        : WorldState.Running;

    /// <summary>누적 통계.</summary>
    public WorldDiagnostics Diagnostics => new(
        _session.LastPublished.Value,
        _session.Loop.TicksCommitted,
        _core.Applier.EventsApplied,
        _core.Executor.CommandsEmitted,
        _session.LinkStats.CommandsDropped + _session.CommandsOverflowed,
        _core.Applier.StaleResponsesIgnored,
        _core.Executor.TimeoutsSynthesized,
        _core.Executor.FallbacksTaken);

    /// <summary>
    /// 세계를 연다.
    /// </summary>
    /// <param name="path">
    /// 세계 폴더나 그 안의 <c>world.json</c>. 배포할 때는 <c>npc world build</c> 가 만든
    /// <c>.npc/generated</c> 폴더만 있어도 된다. v1 <c>masterdata</c> 폴더도 받는다.
    /// </param>
    /// <param name="options">설정. 비우면 선언이 정한 대로다.</param>
    /// <param name="ct">여는 것을 그만둔다.</param>
    /// <exception cref="NpcWorldException">세계가 없거나, 생성물이 낡았거나, 검증에 걸렸다.</exception>
    public static async Task<NpcWorld> OpenAsync(
        string path, WorldOptions? options = null, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        WorldOptions chosen = options ?? new WorldOptions();

        ArgumentOutOfRangeException.ThrowIfNegative(chosen.StartTick, nameof(options));

        try
        {
            return await Task.Run(() => Open(path, chosen, ct), ct).ConfigureAwait(false);
        }
        catch (Exception e) when (e is IOException or InvalidDataException or InvalidOperationException
            or MasterDataValidationException or PlanCompilationException or UnauthorizedAccessException)
        {
            throw new NpcWorldException($"세계를 열지 못했다: {e.Message}", e);
        }
    }

    /// <summary>
    /// 게임에서 일어난 일 하나를 알린다. 다음 <see cref="PublishTick"/> 의 틱에 실린다.
    /// </summary>
    /// <param name="gameEvent">통보. <c>Sequence</c> 와 <c>OccurredAt</c> 은 SDK 가 채우므로 무엇이든 좋다.</param>
    /// <exception cref="ArgumentException">
    /// 이 세계에 없는 번호이거나, 틱이 대신 알리는 종류(<c>TickSync</c> · <c>GameTimeChanged</c>)다.
    /// </exception>
    public void SubmitEvent(in GameEvent gameEvent)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        Check(in gameEvent);
        _session.Submit(in gameEvent);
    }

    /// <summary>여러 건을 한 번에 알린다. 하나라도 틀리면 아무것도 싣지 않는다.</summary>
    /// <param name="gameEvents">통보들. 준 순서대로 반영된다.</param>
    /// <exception cref="ArgumentException"><see cref="SubmitEvent"/> 와 같다.</exception>
    public void SubmitEvents(ReadOnlySpan<GameEvent> gameEvents)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        foreach (ref readonly GameEvent gameEvent in gameEvents)
        {
            Check(in gameEvent);
        }

        foreach (ref readonly GameEvent gameEvent in gameEvents)
        {
            _session.Submit(in gameEvent);
        }
    }

    /// <summary>
    /// 게임의 지금 틱을 알린다. 1초가 10틱이다. 앞서 알린 일들이 이 틱에 함께 반영된다.
    ///
    /// 잠금 보조(기본)면 이 틱의 명령이 나온 뒤에 돌아온다. 틱을 건너뛰면 NPC 는 사이의 틱을
    /// 빠짐없이 지난다 — 끊긴 프레임 뒤에 한 번에 따라잡아도 된다.
    /// </summary>
    /// <param name="tick">지금 틱. 직전과 같으면 아무 일도 하지 않는다.</param>
    /// <param name="ct">기다리기를 그만둔다. 알린 틱은 취소되지 않는다.</param>
    /// <returns>새 틱이면 true, 직전과 같은 틱이면 false.</returns>
    /// <exception cref="ArgumentOutOfRangeException">틱이 되감겼다.</exception>
    /// <exception cref="NpcWorldException">런타임이 멈췄다.</exception>
    public bool PublishTick(Tick tick, CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (tick.Value < _session.LastPublished.Value)
        {
            throw new ArgumentOutOfRangeException(
                nameof(tick), tick.Value, $"틱이 되감겼다. 마지막으로 알린 틱은 {_session.LastPublished.Value} 다.");
        }

        ThrowIfFaulted();

        try
        {
            return _session.Publish(tick, _lockstep, ct);
        }
        catch (Exception) when (_session.Fault is not null)
        {
            ThrowIfFaulted();
            throw;
        }
    }

    /// <summary>나온 명령을 버퍼에 담는다. 할당하지 않는다.</summary>
    /// <param name="buffer">담을 곳.</param>
    /// <param name="count">담은 개수.</param>
    /// <returns>하나라도 담았으면 true. <c>while</c> 로 빌 때까지 읽는다.</returns>
    public bool TryReadCommands(Span<NpcCommand> buffer, out int count)
    {
        count = 0;

        while (count < buffer.Length && _session.TryRead(out NpcCommand command))
        {
            buffer[count++] = command;
        }

        return count > 0;
    }

    /// <summary>
    /// 요청을 들어줬다고 답한다. 종류에 맞는 통보를 SDK 가 고른다 — 장소로 간 이동은 도착,
    /// 인벤토리 변경은 그 개수만큼의 증감, 나머지는 완료다.
    ///
    /// 채집·제작처럼 물건이 생기는 일은 <see cref="ReportInventory"/> 를 먼저 부르고 이것으로 끝낸다.
    /// </summary>
    /// <param name="command">들어준 명령.</param>
    public void ReportDone(in NpcCommand command) => ReportDone(in command, command.Amount);

    /// <summary>
    /// 요청을 들어줬고, 개수는 요청과 달랐다고 답한다. 두 개만 남은 물건을 다섯 개 달라고 했거나,
    /// 게임 규칙이 거래의 방향을 정하는 경우다.
    /// </summary>
    /// <param name="command">들어준 명령.</param>
    /// <param name="amount">실제로 바뀐 개수. 줄었으면 음수다.</param>
    public void ReportDone(in NpcCommand command, int amount)
    {
        bool toPlace = command.TargetPoi.Value != 0;
        CommandResponseSpec spec = CommandResponses.For(command.Kind);

        SubmitEvent(new GameEvent
        {
            Kind = command.Kind == NpcCommandKind.MoveTo && !toPlace ? spec.AlternativeSuccess!.Value : spec.Success,
            Sequence = 0,
            OccurredAt = default,
            Npc = command.Npc,
            Correlation = command.Correlation,
            Poi = command.TargetPoi,
            Pos = command.TargetPos,
            Item = command.Item,
            Amount = amount,
            Instance = command.Instance,
        });
    }

    /// <summary>요청을 들어줄 수 없다고 답한다. NPC 는 계획이 정한 대로 다시 하거나, 건너뛰거나, 기본 행동으로 돌아간다.</summary>
    /// <param name="command">들어주지 못한 명령.</param>
    /// <param name="reason">이유.</param>
    public void ReportFailed(in NpcCommand command, ActionFailReason reason) => SubmitEvent(new GameEvent
    {
        Kind = GameEventKind.NpcActionFailed,
        Sequence = 0,
        OccurredAt = default,
        Npc = command.Npc,
        Correlation = command.Correlation,
        Code = (byte)reason,
        Instance = command.Instance,
    });

    /// <summary>NPC 가 세계에 나타났다. 죽었다 되살아난 때도 부른다.</summary>
    /// <param name="npc">번호.</param>
    /// <param name="position">자리.</param>
    /// <param name="place">장소. 장소 밖이면 비운다.</param>
    public void ReportSpawned(NpcId npc, WorldPos position, PoiId place = default) =>
        SubmitEvent(Fact(GameEventKind.NpcSpawned, npc) with { Pos = position, Poi = place });

    /// <summary>NPC 가 세계에서 사라졌다. 다시 나타날 때까지 명령을 내지 않는다.</summary>
    /// <param name="npc">번호.</param>
    public void ReportDespawned(NpcId npc) => SubmitEvent(Fact(GameEventKind.NpcDespawned, npc));

    /// <summary>NPC 의 자리가 바뀌었다. 매 프레임 부를 필요는 없다.</summary>
    /// <param name="npc">번호.</param>
    /// <param name="position">자리.</param>
    /// <param name="heading">바라보는 방향.</param>
    public void ReportPosition(NpcId npc, WorldPos position, float heading = 0) =>
        SubmitEvent(Fact(GameEventKind.NpcTransform, npc) with { Pos = position, Heading = heading });

    /// <summary>체력이나 기력이 바뀌었다.</summary>
    /// <param name="npc">번호.</param>
    /// <param name="hp">체력 0~100.</param>
    /// <param name="stamina">기력 0~100.</param>
    public void ReportVitals(NpcId npc, short hp, short stamina) =>
        SubmitEvent(Fact(GameEventKind.NpcVitalsChanged, npc) with { Hp = hp, Stamina = stamina });

    /// <summary>NPC 가 가진 물건이 늘거나 줄었다. 증감을 준다 — 남은 개수가 아니다.</summary>
    /// <param name="npc">번호.</param>
    /// <param name="item">아이템.</param>
    /// <param name="delta">늘었으면 양수, 줄었으면 음수.</param>
    public void ReportInventory(NpcId npc, ItemId item, int delta) =>
        SubmitEvent(Fact(GameEventKind.NpcInventoryChanged, npc) with { Item = item, Amount = delta });

    /// <summary>NPC 하나가 지금 무엇을 하는지 본다. 자유 주행이면 도는 중의 값이라 조금 어긋날 수 있다.</summary>
    /// <param name="npc">번호.</param>
    /// <exception cref="ArgumentException">이 세계에 없는 NPC 다.</exception>
    public NpcStatus Inspect(NpcId npc)
    {
        int slot = _core.Store.SlotOf(npc.Value);

        if (slot < 0)
        {
            throw Unknown("NPC", npc.Value);
        }

        int planId = _core.Store.PlanId[slot];
        CompiledPlan plan = _core.Plans[planId];
        int step = Math.Min(_core.Store.StepIndex[slot], plan.Steps.Length - 1);

        return new NpcStatus(
            npc,
            (StepStatus)_core.Store.StepStatus[slot] switch
            {
                StepStatus.Waiting => NpcActivity.Waiting,
                StepStatus.Holding => NpcActivity.Holding,
                StepStatus.Unspawned => NpcActivity.Absent,
                StepStatus.Done => NpcActivity.Idle,
                _ => NpcActivity.Deciding,
            },
            plan.Goal,
            step < 0 ? string.Empty : _data.ActionName(plan.Steps[step].Action),
            new PoiId(_core.Store.CurrentPoi[slot]),
            planId == _fallbackOf[_core.Store.ArchetypeCode[slot]],
            (ActionFailReason)_core.Store.LastFailReason[slot]);
    }

    /// <summary>닫는다. 이미 알린 틱은 마저 돌고 끝난다. 두 번 불러도 된다.</summary>
    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        await _session.DisposeAsync().ConfigureAwait(false);
    }

    private static NpcWorld Open(string path, WorldOptions options, CancellationToken ct)
    {
        TextWriter log = options.Log ?? TextWriter.Null;
        WorldSource source = WorldSource.Locate(path);
        MasterDataSet data = MasterDataLoader.Load(source.MasterData);

        ct.ThrowIfCancellationRequested();

        NpcInstanceTable instances = NpcInstanceTable.Load(
            Path.Combine(source.MasterData, "npc_instances.json"), data);
        int npcs = options.Npcs ?? source.Npcs ?? instances.Count;

        if (npcs < 1 || npcs > instances.Count)
        {
            throw new InvalidDataException(
                $"NPC {npcs} 명으로 열 수 없다. 이 세계에는 1~{instances.Count} 명이 있다.");
        }

        RosterPlan roster = RosterPlan.Select(new RosterRequest { Npcs = npcs }, data, instances, log);
        PlanStoreBoot plans = PlanStoreBoot.Load(
            new PlanStoreRequest
            {
                Root = options.PlanStore ?? source.PlanStore,
                PlanStoreSha = options.PlanStoreSha,
                NoLlm = true,
            },
            data,
            log);

        ct.ThrowIfCancellationRequested();

        NpcRuntimeCore core = NpcRuntimeCore.Build(data, roster, plans, new RuntimeCoreOptions
        {
            TimeScale = options.TimeScale ?? source.TimeScale ?? 60,
            InitialHour = options.InitialHour ?? source.InitialHour ?? 6,
            StartTick = options.StartTick,
            Spawned = options.Spawned,
        });

        return new NpcWorld(source.WorldId, data, core, plans.FallbackOf, options.TickMode);
    }

    private static GameEvent Fact(GameEventKind kind, NpcId npc) => new()
    {
        Kind = kind,
        Sequence = 0,
        OccurredAt = default,
        Npc = npc,
    };

    /// <summary>
    /// 틀린 번호를 부른 자리에서 막는다. 안쪽 루프까지 가면 어느 줄이 넣었는지 알 수 없다.
    /// </summary>
    private void Check(in GameEvent ev)
    {
        switch (ev.Kind)
        {
            case GameEventKind.TickSync or GameEventKind.GameTimeChanged:
                throw new ArgumentException($"{ev.Kind} 는 PublishTick 이 대신 알린다. 따로 넣지 않는다.", nameof(ev));

            case GameEventKind.ZoneStateChanged or GameEventKind.WeatherChanged:
                if (!Catalog.Has(ev.Zone))
                {
                    throw Unknown("구역", ev.Zone.Value);
                }

                return;

            default:
                break;
        }

        if (_core.Store.SlotOf(ev.Npc.Value) < 0)
        {
            throw Unknown("NPC", ev.Npc.Value);
        }

        if (ev.Poi.Value != 0 && !Catalog.Has(ev.Poi))
        {
            throw Unknown("장소", ev.Poi.Value);
        }

        if (ev.Item.Value != 0 && !Catalog.Has(ev.Item))
        {
            throw Unknown("아이템", ev.Item.Value);
        }
    }

    private void ThrowIfFaulted()
    {
        if (_session.Fault is { } fault)
        {
            throw new NpcWorldException($"NPC 런타임이 멈췄다: {fault.Message}", fault);
        }
    }

    private static ArgumentException Unknown(string kind, int id) => new($"이 세계에 없는 {kind} 번호다: {id}");
}
