using Npc.Contracts;

namespace Npc.Sdk.Sidecar;

/// <summary>
/// 플레이어가 NPC 곁에 왔는지 재서 알린다. 거리 규칙은 연동 규약이 정한 것이다.
///
/// <list type="bullet">
///   <item>NPC 마다 0.5초에 한 번 잰다. 다섯 틱에 나눠 재므로 한 틱에 사건이 몰리지 않는다.</item>
///   <item>200m 안에 들어오면 알리고 220m 밖으로 나가야 떠났다고 알린다. 경계에 선 NPC 가 깜빡이지 않는다.</item>
///   <item>NPC 하나에 한 건 — 가장 가까운 플레이어만 싣는다. 바뀌지 않았으면 아무것도 보내지 않는다.</item>
/// </list>
///
/// <para>NPC 의 위치는 게임이 마지막으로 알린 것(<c>NpcTransform</c> · <c>NpcArrived</c>)을 쓴다.</para>
/// </summary>
public sealed class ProximityTracker
{
    /// <summary>재는 주기(틱).</summary>
    public const int PeriodTicks = 5;

    /// <summary>곁에 왔다고 보는 거리(m).</summary>
    public const float EnterRange = 200f;

    /// <summary>떠났다고 보는 거리(m).</summary>
    public const float LeaveRange = 220f;

    private readonly NpcSidecar _npc;
    private readonly SortedDictionary<int, Player> _players = [];
    private readonly Dictionary<int, Observation> _observed = [];

    /// <summary>만든다. 만든 연결과 같은 게임 스레드에서 쓴다.</summary>
    public ProximityTracker(NpcSidecar npc)
    {
        ArgumentNullException.ThrowIfNull(npc);

        _npc = npc;
    }

    /// <summary>곁에 플레이어가 있다고 알려 둔 NPC 수.</summary>
    public int ObservedNpcs => _observed.Count;

    /// <summary>플레이어의 자리를 알린다. 처음이면 들어온 것이고, 다시 부르면 옮긴 것이다.</summary>
    /// <param name="player">플레이어.</param>
    /// <param name="position">위치.</param>
    /// <param name="hostile">NPC 에게 적대적인가. <b>판정은 게임이 한다</b> — 세력·결투·퀘스트를 아는 쪽이 게임이다.</param>
    /// <param name="faction">세력. 모르면 비운다.</param>
    /// <param name="instance">채널·던전. 다른 인스턴스의 NPC 는 보지 않는다.</param>
    public void SetPlayer(
        PlayerId player, WorldPos position, bool hostile = false,
        FactionId faction = default, InstanceId instance = default) =>
        _players[player.Value] = new Player(position, hostile, faction, instance);

    /// <summary>플레이어가 나갔다.</summary>
    public void RemovePlayer(PlayerId player) => _players.Remove(player.Value);

    /// <summary>재서 바뀐 것만 넣는다. <see cref="NpcSidecar.PublishTick"/> 앞에서 틱마다 부른다.</summary>
    /// <param name="tick">이번에 알릴 틱.</param>
    public void Update(Tick tick)
    {
        // 재동기화가 근접을 방금 다시 알렸다. 한 주기를 비우지 않으면 같은 NPC 에 두 건이 몰린다.
        if (tick.Value - _npc.ResyncedAt.Value < PeriodTicks)
        {
            return;
        }

        for (int i = (int)(tick.Value % PeriodTicks); i < _npc.Actors.Count; i += PeriodTicks)
        {
            WorldMirror.Actor actor = _npc.Actors[i];

            if (actor.Alive)
            {
                Measure(in actor);
            }
            else
            {
                // 사라진 NPC 는 떠났다고 알릴 상대가 없다. 다시 태어나면 처음부터 잰다.
                _observed.Remove(actor.Id.Value);
            }
        }
    }

    private void Measure(in WorldMirror.Actor actor)
    {
        float nearest = float.PositiveInfinity;
        int who = 0;

        foreach ((int id, Player player) in _players)
        {
            if (player.Instance == actor.Instance && Distance(player.Position, actor.Position) is var d && d < nearest)
            {
                nearest = d;
                who = id;
            }
        }

        bool was = _observed.TryGetValue(actor.Id.Value, out Observation before);
        bool now = was ? nearest < LeaveRange : nearest <= EnterRange;

        if (now != was)
        {
            _npc.Submit(new GameEvent
            {
                Kind = GameEventKind.PlayerProximity,
                Sequence = 0,
                OccurredAt = default,
                Npc = actor.Id,
                Player = new PlayerId(now ? who : before.Player),
                Amount = float.IsFinite(nearest) ? (int)nearest : int.MaxValue,
                Code = (byte)(now ? ProximityChange.Enter : ProximityChange.Leave),
                Instance = actor.Instance,
            });
        }

        if (!now)
        {
            _observed.Remove(actor.Id.Value);   // 떠났다는 알림이 적대도 같이 내린다

            return;
        }

        bool hostile = _players[who].Hostile;

        if (hostile != (was && before.Hostile))
        {
            _npc.Submit(new GameEvent
            {
                Kind = GameEventKind.PlayerHostility,
                Sequence = 0,
                OccurredAt = default,
                Npc = actor.Id,
                Player = new PlayerId(hostile ? who : before.Player),
                Faction = _players[who].Faction,
                Code = (byte)(hostile ? Hostility.Hostile : Hostility.Neutral),
                Instance = actor.Instance,
            });
        }

        _observed[actor.Id.Value] = new Observation(who, hostile);
    }

    private static float Distance(in WorldPos a, in WorldPos b)
    {
        float dx = a.X - b.X;
        float dy = a.Y - b.Y;
        float dz = a.Z - b.Z;

        return MathF.Sqrt((dx * dx) + (dy * dy) + (dz * dz));
    }

    private readonly record struct Player(WorldPos Position, bool Hostile, FactionId Faction, InstanceId Instance);

    private readonly record struct Observation(int Player, bool Hostile);
}
