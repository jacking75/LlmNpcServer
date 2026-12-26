using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Text.Json;
using Npc.Contracts;
using Npc.MasterData;
using Npc.Sim;
using Npc.World;
using Npc.World.Storage;

namespace Npc.Host.World;

/// <summary>존 하나를 누가 맡고 있는가.</summary>
internal sealed record ShardZoneView(string Zone, int Owner, int Epoch);

/// <summary>이 샤드가 보는 전체. <c>/world/shards</c> 의 답이다.</summary>
/// <param name="Open">상대와 인사를 마치고 세계를 열었는가.</param>
/// <param name="Residents">지금 이 샤드가 맡은 주민 수.</param>
/// <param name="Present">그 가운데 지금 서 있거나 걷고 있는 수.</param>
internal sealed record ShardsView(
    int Shard, bool Open, long Tick, int Epoch, int Residents, int Present, string? Fault,
    IReadOnlyList<ShardZoneView> Zones, IReadOnlyList<ShardPeerView> Peers);

/// <summary>
/// 나눠 맡는 세계. 대역의 판정 자리에서 <see cref="StandaloneWorld"/> 앞에 한 겹 더 선다.
///
/// 하는 일은 셋이다. 다른 샤드에서 온 것을 틱의 앞에서 적용하고, 맡지 않은 존에 닿은 주민을 그쪽으로 넘기고,
/// 지난 틱에 확정된 것만 상대에게 내보낸다. 전부 드라이버 스레드에서 한다.
/// </summary>
internal sealed partial class StandaloneWorld
{
    private readonly ConcurrentQueue<Action<long>> _directions = new();
    private ShardPort? _port;
    private ShardLink? _link;
    private ImmutableArray<(int Zone, int Shard)> _firstHandoffs = [];
    private bool _joined;

    /// <summary>다른 샤드와 이어지는 자리. 나누지 않은 세계면 null.</summary>
    public ShardPort? Port => _port;

    /// <summary>
    /// 세계를 나눠 맡을 준비를 한다. <see cref="Open"/> 다음, 런타임을 만들기 전에 부른다.
    /// </summary>
    public void JoinShards(HostOptions options, MasterDataSet data)
    {
        if (options.WorldPeers.IsEmpty)
        {
            return;
        }

        int[] peers = [.. options.WorldPeers.Select(p => p.Shard)];

        _engine.Seat = options.Shard;
        _engine.Vitals = i => (_needs.HpOf(i) << 16) | (ushort)_needs.StaminaOf(i);

        // 프로세스를 가리는 표식일 뿐 규칙이 읽지 않는다. 샤드 하나의 저널을 재생하는 데는 적힌 값이 쓰인다.
        _engine.Stamp = Random.Shared.Next(1, int.MaxValue);
        _port = new ShardPort(
            _identity, options.Shard, _engine.Stamp, State,
            ShardMail.Sent(options.WorldState!, _identity), peers);
        _link = new ShardLink(_port, options.WorldPeers, _log);

        if (Start == WorldStart.Fresh && options.Shard == WorldState.FounderShard)
        {
            // 파일은 처음 나눌 때 한 번만 본다. 그 뒤의 소유권은 저널에만 있다.
            ShardTable table = LoadShards(options.ResolveShards(), data);
            _firstHandoffs = [.. table.Shards.Where(s => s.Shard != options.Shard)
                .SelectMany(s => s.Zones.Select(z => ((int)z.Value, (int)s.Shard)))];

            if (_firstHandoffs.FirstOrDefault(h => !peers.Contains(h.Shard)) is { Shard: > 0 } unknown)
            {
                throw BadShards($"샤드 {unknown.Shard} 가 있는데 --world-peers 에 그 주소가 없다.");
            }
        }

        _log.WriteLine($"world: 샤드 {options.Shard} · 상대 {string.Join(", ", options.WorldPeers.Select(p => $"{p.Shard}={p.Url}"))}");
    }

    /// <summary>
    /// 배치 파일을 읽는다. <c>--shards</c> 를 빠뜨리면 기본 파일은 예제 마을의 것이라 존 이름이 맞지 않는다 —
    /// 사람이 옵션을 고칠 일이므로 규칙 파일의 문제와 같은 길로 거절한다.
    /// </summary>
    private static ShardTable LoadShards(string path, MasterDataSet data)
    {
        try
        {
            return ShardTable.Load(path, data);
        }
        catch (Exception e) when (e is InvalidDataException or IOException or JsonException)
        {
            throw BadShards(e.Message);
        }
    }

    private static WorldDefinitionException BadShards(string message) => new([new DefinitionProblem("--shards", message)]);

    /// <summary>대역의 판정 자리에 한 겹 더 선다. <see cref="Attach"/> 다음에 부른다.</summary>
    public void TakeDesk()
    {
        if (_port is not null)
        {
            _sim.Authority = new ShardDesk(this);
        }
    }

    /// <summary>상대와 말하기 시작한다. 웹이 열린 뒤에 부른다.</summary>
    public void StartShards() => _link?.Start();

    /// <summary>상대와 말하기를 그친다. 보낸 것은 저널에 남아 있어 다음 기동이 이어 보낸다.</summary>
    public ValueTask StopShardsAsync() => _link?.DisposeAsync() ?? ValueTask.CompletedTask;

    /// <summary>존을 넘기라는 지시를 줄에 세우고 결과를 기다린다. 받아들였으면 null, 아니면 까닭이다.</summary>
    public async Task<string?> HandOffAsync(string zone, int shard, CancellationToken ct)
    {
        if (_port is not { } port)
        {
            return "나눠 맡는 세계가 아니다 (--world-peers).";
        }

        if (!_def.Data.Zones.TryGet(zone, out ZoneDef def))
        {
            return $"존 '{zone}' 가 없다.";
        }

        if (port.Peers().All(p => p.Shard != shard))
        {
            return $"샤드 {shard} 의 주소를 모른다.";
        }

        var answer = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        _directions.Enqueue(tick => answer.TrySetResult(
            _engine.Release(def.Code.Value, shard, tick) ? null : $"샤드 {State.Shard} 는 존 '{zone}' 를 맡고 있지 않다."));

        try
        {
            return await answer.Task.WaitAsync(TimeSpan.FromSeconds(5), ct).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            return Fault is { } fault ? $"세계가 멈춰 있다: {fault}" : "세계가 아직 열리지 않았거나 응답하지 않는다. 결과를 /world/shards 에서 확인한다.";
        }
    }

    /// <summary>누가 무엇을 맡고 있는가. 드라이버 스레드에서만 읽는다.</summary>
    public ShardsView ShardsView() => new(
        State.Shard, _joined, State.Tick, State.Epoch,
        Enumerable.Range(0, State.Residents.Length).Count(State.Owns),
        Enumerable.Range(0, State.Residents.Length).Count(i => _sim.IsSpawned(i)),
        Fault,
        [.. _def.Data.Zones.Zones.Select(z => new ShardZoneView(z.Id, State.ZoneOwner(z.Code.Value), State.ZoneEpoch(z.Code.Value)))],
        _port!.Peers());

    private void EndShardTick(Tick now)
    {
        ShardPort port = _port!;

        if (Fault is null && port.Fault is { } fault)
        {
            Halt(fault, now);
        }

        // 처음 여는 샤드는 상대가 자기를 정말 처음 보는지 확인하고서야 연다. 폴더를 잃고 새로 선 것이면
        // 상대가 옛 epoch 을 기억하고 있어 여기서 멈춘다. 이어 가는 샤드는 상대가 없어도 자기 몫을 돌린다.
        if (!_joined && (Fault is not null || (Start == WorldStart.Fresh && !port.MetEveryone)))
        {
            return;
        }

        bool first = !_joined;
        _joined = true;
        WorldRecord[] due =
            [.. _unreleased.Where(r => r.Kind is RecordKind.EpochOpened or RecordKind.Sent or RecordKind.Received)];

        if (Fault is null)
        {
            try
            {
                Cross(now, first);
            }
            catch (WorldInvariantException e)
            {
                Halt(e.Message, now);
            }
        }

        EndTick(now);

        foreach (WorldRecord record in due)
        {
            if (record.Seq <= _store.DurableSeq)
            {
                port.Commit(record);
                Land(record, now);
            }
        }

        for (int i = 0; first && i < State.Residents.Length; i++)
        {
            if (!State.Owns(i))
            {
                Stage(i, present: false, now);
            }
        }
    }

    private void Cross(Tick now, bool first)
    {
        foreach ((int zone, int shard) in first ? _firstHandoffs : [])
        {
            _engine.Release(zone, shard, now.Value);
        }

        while (_port!.TryTake(out int from, out WorldRecord sent))
        {
            _engine.Receive(from, sent, now.Value);
        }

        while (_directions.TryDequeue(out Action<long>? direction))
        {
            direction(now.Value);
        }

        for (int i = 0; i < State.Residents.Length; i++)
        {
            // 걷는 중에는 떠난 곳에 있는 것으로 센다. 닿은 뒤에 넘긴다.
            if (State.Owns(i) && _sim.IsSpawned(i) && !_movement.IsMoving(i)
                && !State.OwnsZone(_def.Data.Pois[_sim.PoiOf(i)].Zone.Value))
            {
                _engine.Depart(i, _sim.PoiOf(i), now.Value);
            }
        }
    }

    /// <summary>확정된 이전을 대역에 옮긴다. 떠난 사람은 내리고 온 사람은 올린다.</summary>
    private void Land(WorldRecord record, Tick now)
    {
        if (record.Kind == RecordKind.EpochOpened || (ShardCargo)record.Args[2] is not (ShardCargo.Zone or ShardCargo.Person))
        {
            return;
        }

        foreach ((int resident, int place, int vitals) in State.PeopleIn(record))
        {
            if (!State.Owns(resident) || State.TierOf(resident) > Fidelity.Local)
            {
                Stage(resident, present: false, now);
                continue;
            }

            if (record.Kind == RecordKind.Received && !_sim.IsSpawned(resident))
            {
                Enter(resident, new PoiId((ushort)place), vitals, now);
            }

            Sync(resident, now);
        }
    }

    private void Enter(int resident, PoiId place, int vitals, Tick now)
    {
        Resident who = State.Residents[resident];
        _sim.MoveTo(resident, place);

        var command = new NpcCommand
        {
            Kind = NpcCommandKind.Spawn,
            Npc = new NpcId(who.Id),
            IssuedAt = now,
            Correlation = default,
            Priority = CommandPriority.Critical,
            Archetype = new ArchetypeId((ushort)who.Profession),
            Zone = _def.Data.Pois[place].Zone,
            TargetPoi = place,
        };

        _sim.ApplyCommand(in command, now);
        _needs.Resume(resident, (short)(vitals >> 16), (short)vitals);
        _needs.Restore(resident, 0, 0, now);   // 바뀐 것은 없고 런타임에 값만 알린다.
    }

    /// <summary>옛 소유자였거나 기록을 잃었다. 원장을 얼린다 — 더 쓰면 같은 존에 소유자가 둘이 된다.</summary>
    private void Halt(string reason, Tick now)
    {
        Volatile.Write(ref _fault, reason);
        _log.WriteLine($"error: world 샤드 {State.Shard} 를 멈춘다 — {reason}. 지금부터 경제 명령을 전부 거절하고 아무것도 보내지 않는다");

        foreach (WorldRecord record in _engine.Drain())
        {
            Refuse(record, now);
        }

        RefuseOpen(now);
        OnFault?.Invoke(reason);
    }

    /// <summary>맡지 않은 주민의 명령을 거절하고, 나머지는 그대로 넘긴다.</summary>
    private sealed class ShardDesk(StandaloneWorld world) : IInteractionAuthority
    {
        public bool TryBegin(in NpcCommand command, Tick now, out int amount)
        {
            amount = 0;
            return TurnAway(in command, now) || world.TryBegin(in command, now, out amount);
        }

        public bool TryFinish(int npc, CorrelationId correlation, ItemId item, Tick now) =>
            world.TryFinish(npc, correlation, item, now);

        public bool TryChange(in NpcCommand command, Tick now) =>
            TurnAway(in command, now) || world.TryChange(in command, now);

        public void Observe(in NpcCommand command, Tick now) => world.Observe(in command, now);

        public void Direct(string directive, string target, bool on, Tick now) => world.Direct(directive, target, on, now);

        public void EndTick(Tick now) => world.EndShardTick(now);

        /// <summary>떠나보낸 뒤 대역에서 내려가기까지, 또는 세계를 열기 전에 온 명령이다.</summary>
        private bool TurnAway(in NpcCommand command, Tick now)
        {
            if (world._joined && world.State.Owns(command.Npc.Value))
            {
                return false;
            }

            world._sim.Fail(in command, now, ActionFailReason.Rejected);
            return true;
        }
    }
}
