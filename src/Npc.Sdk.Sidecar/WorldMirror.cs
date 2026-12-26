using Npc.Contracts;

namespace Npc.Sdk.Sidecar;

/// <summary>
/// 게임이 낸 이벤트에서 읽어 낸 <b>지금 상태</b>. 다시 붙을 때 이것으로 상대를 맞춘다.
/// 게임 스레드에서만 쓴다.
/// </summary>
internal sealed class WorldMirror
{
    private readonly Dictionary<int, int> _index;
    private readonly List<Actor> _actors;
    private readonly BundleZone[] _zones;
    private readonly byte[] _region;
    private readonly byte[] _climate;
    private readonly WorldBundle _bundle;

    // 켜졌다가 꺼지는 상태 셋. 상대가 켜진 줄 아는 것과 지금 켜져 있는 것을 따로 든다.
    private readonly OpenEvents _nearby = new();
    private readonly OpenEvents _combat = new();
    private readonly OpenEvents _hostile = new();

    public WorldMirror(WorldBundle bundle)
    {
        _bundle = bundle;
        _zones = [.. bundle.Zones];
        _region = [.. bundle.Zones.Select(z => z.DefaultRegionState)];
        _climate = [.. bundle.Zones.Select(z => z.DefaultClimate)];
        _actors = [.. bundle.Npcs.Select(n => new Actor(n.Id, true, n.Spawn, n.Home, n.Zone, n.Instance))];
        _index = _actors.Select((a, i) => (a.Id.Value, i)).ToDictionary(p => p.Value, p => p.i);
    }

    public bool TryGet(NpcId id, out Actor actor)
    {
        if (_index.TryGetValue(id.Value, out int at))
        {
            actor = _actors[at];

            return true;
        }

        actor = default;

        return false;
    }

    /// <summary>살아 있는 NPC. 로스터 순서다.</summary>
    public IEnumerable<Actor> Spawned => _actors.Where(a => a.Alive);

    /// <summary>사라진 것까지 전부. 자리는 바뀌지 않고 뒤에만 붙는다.</summary>
    public IReadOnlyList<Actor> Actors => _actors;

    /// <summary>이벤트 하나를 반영한다. 규약을 어겼으면 그 이유를 준다.</summary>
    /// <param name="ev">게임이 낸 이벤트.</param>
    /// <param name="tick">마지막으로 알린 틱.</param>
    public string? Apply(in GameEvent ev, long tick)
    {
        switch (ev.Kind)
        {
            case GameEventKind.ZoneStateChanged:
            case GameEventKind.WeatherChanged:
                ZoneId zone = ev.Zone;
                int z = Array.FindIndex(_zones, d => d.Id == zone);

                if (z < 0)
                {
                    return $"{ev.Kind}: 번들에 없는 존 {ev.Zone.Value} 이다.";
                }

                (ev.Kind == GameEventKind.ZoneStateChanged ? _region : _climate)[z] = ev.Code;

                return null;

            case GameEventKind.TickSync:
            case GameEventKind.GameTimeChanged:
                return null;

            default:
                break;
        }

        if (!_index.TryGetValue(ev.Npc.Value, out int at))
        {
            if (ev.Kind != GameEventKind.NpcSpawned || !_bundle.DynamicRoster)
            {
                return $"{ev.Kind}: 번들에 없는 NPC {ev.Npc.Value} 이다. NPC 서버가 버린다.";
            }

            at = _actors.Count;
            _actors.Add(new Actor(ev.Npc, false, default, default, default, default));
            _index.Add(ev.Npc.Value, at);
        }

        Actor actor = _actors[at];

        switch (ev.Kind)
        {
            case GameEventKind.NpcSpawned:
                actor = actor with
                {
                    Alive = true,
                    Position = ev.Pos,
                    Poi = ev.Poi,
                    Zone = ev.Zone.Value != 0 ? ev.Zone : ZoneOf(ev.Poi, actor.Zone),
                    Instance = ev.Instance,
                };
                break;

            case GameEventKind.NpcDespawned:
                actor = actor with { Alive = false };
                _nearby.Forget(ev.Npc);
                _combat.Forget(ev.Npc);
                _hostile.Forget(ev.Npc);
                break;

            case GameEventKind.NpcTransform:
                // 장소를 떼지 않으면 다시 붙은 NPC 서버가 위치 대신 그 장소로 옮겨 놓는다.
                actor = actor with { Position = ev.Pos, Poi = default };
                break;

            case GameEventKind.NpcArrived:
                actor = actor with
                {
                    Poi = ev.Poi,
                    Zone = ZoneOf(ev.Poi, actor.Zone),
                    Position = ev.Pos != default ? ev.Pos
                        : _bundle.TryGetPoi(ev.Poi, out BundlePoi? poi) ? poi.Position : actor.Position,
                };
                break;

            case GameEventKind.PlayerProximity:
                _nearby.Set(in ev, ev.Code == (byte)ProximityChange.Enter, tick);

                if (ev.Code == (byte)ProximityChange.Leave)
                {
                    _hostile.Forget(ev.Npc);   // 떠나면 적대도 같이 내려간다
                }

                break;

            case GameEventKind.PlayerHostility:
                _hostile.Set(in ev, ev.Code == (byte)Hostility.Hostile, tick);
                break;

            case GameEventKind.CombatStarted:
                _combat.Set(in ev, true, tick);
                break;

            case GameEventKind.CombatEnded:
                _combat.Set(in ev, false, tick);
                break;

            default:
                break;
        }

        _actors[at] = actor;

        return null;
    }

    /// <summary>새 세션의 첫 묶음 — 살아 있는 NPC 전원, 그다음 존 상태와 날씨.</summary>
    public void Resync(List<GameEvent> into, Tick tick)
    {
        foreach (Actor actor in _actors)
        {
            if (actor.Alive)
            {
                into.Add(new GameEvent
                {
                    Kind = GameEventKind.NpcSpawned,
                    Sequence = 0,
                    OccurredAt = tick,
                    Npc = actor.Id,
                    Pos = actor.Position,
                    Poi = actor.Poi,
                    Zone = actor.Zone,
                    Instance = actor.Instance,
                });
            }
        }

        for (int i = 0; i < _zones.Length; i++)
        {
            into.Add(ZoneEvent(GameEventKind.ZoneStateChanged, i, _region[i], tick));
        }

        for (int i = 0; i < _zones.Length; i++)
        {
            into.Add(ZoneEvent(GameEventKind.WeatherChanged, i, _climate[i], tick));
        }
    }

    /// <summary>
    /// 켜져 있는 상태를 다시 알린다. 끊긴 사이에 꺼진 것은 꺼졌다고 알린다 —
    /// 알리지 않으면 같은 프로세스가 다시 붙었을 때 떠난 플레이어가 영원히 곁에 있다.
    /// </summary>
    public void ResyncOpen(List<GameEvent> into, Tick tick)
    {
        _nearby.Resync(into, tick, npc => new GameEvent
        {
            Kind = GameEventKind.PlayerProximity,
            Sequence = 0,
            OccurredAt = tick,
            Npc = npc,
            Code = (byte)ProximityChange.Leave,
        });
        _combat.Resync(into, tick, npc => new GameEvent
        {
            Kind = GameEventKind.CombatEnded,
            Sequence = 0,
            OccurredAt = tick,
            Npc = npc,
        });
        _hostile.Resync(into, tick, npc => new GameEvent
        {
            Kind = GameEventKind.PlayerHostility,
            Sequence = 0,
            OccurredAt = tick,
            Npc = npc,
            Code = (byte)Hostility.Neutral,
        });
    }

    /// <summary>세션이 끝났다. 상대 프로세스가 스스로 끝냈으면 그쪽이 알던 것도 사라졌다.</summary>
    public void EndSession(bool peerGone, long tick)
    {
        _nearby.EndSession(peerGone, tick);
        _combat.EndSession(peerGone, tick);
        _hostile.EndSession(peerGone, tick);
    }

    private ZoneId ZoneOf(PoiId poi, ZoneId fallback) =>
        _bundle.TryGetPoi(poi, out BundlePoi? found) ? found.Zone : fallback;

    private GameEvent ZoneEvent(GameEventKind kind, int zone, byte code, Tick tick) => new()
    {
        Kind = kind,
        Sequence = 0,
        OccurredAt = tick,
        Zone = _zones[zone].Id,
        Code = code,
    };

    /// <summary>NPC 하나의 지금 상태.</summary>
    internal readonly record struct Actor(
        NpcId Id, bool Alive, WorldPos Position, PoiId Poi, ZoneId Zone, InstanceId Instance);

    /// <summary>켜졌다 꺼지는 상태 한 종류.</summary>
    private sealed class OpenEvents
    {
        /// <summary>끊긴 것을 알아채기까지 걸리는 시간(틱). 그 사이에 보낸 "꺼짐" 은 안 닿았을 수 있다.</summary>
        private const long InFlightTicks = 50;

        private readonly SortedDictionary<int, GameEvent> _open = [];
        private readonly Dictionary<int, long> _closedAt = [];
        private readonly SortedSet<int> _peerKnows = [];

        public void Set(in GameEvent ev, bool open, long tick)
        {
            if (open)
            {
                _open[ev.Npc.Value] = ev;
                _closedAt.Remove(ev.Npc.Value);
            }
            else if (_open.Remove(ev.Npc.Value))
            {
                _closedAt[ev.Npc.Value] = tick;
            }
        }

        public void Forget(NpcId npc) => _open.Remove(npc.Value);

        public void EndSession(bool peerGone, long tick)
        {
            if (peerGone)
            {
                _peerKnows.Clear();
            }
            else
            {
                _peerKnows.UnionWith(_open.Keys);
                _peerKnows.UnionWith(_closedAt.Where(p => tick - p.Value <= InFlightTicks).Select(p => p.Key));
            }

            _closedAt.Clear();
        }

        public void Resync(List<GameEvent> into, Tick tick, Func<NpcId, GameEvent> closed)
        {
            foreach (int npc in _peerKnows.Where(n => !_open.ContainsKey(n)))
            {
                into.Add(closed(new NpcId(npc)));
            }

            foreach (GameEvent ev in _open.Values)
            {
                into.Add(ev with { OccurredAt = tick, Sequence = 0, Correlation = default });
            }

            _peerKnows.Clear();
            _closedAt.Clear();
        }
    }
}
