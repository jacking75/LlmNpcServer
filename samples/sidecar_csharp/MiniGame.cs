using Npc.Contracts;
using Npc.Sdk.Sidecar;

namespace SidecarSample;

/// <summary>
/// 아주 작은 게임. 이동에 시간이 걸리고, 재료가 있어야 물건이 만들어지고, 플레이어 한 명이 돌아다닌다.
///
/// <para>
/// 와이어 이야기가 한 줄도 없다. 명령을 받아 <b>게임이 판정하고</b> 결과를 사건으로 낸다.
/// 실제 게임에서는 <see cref="Handle"/> 의 각 갈래를 길찾기·인벤토리·전투 시스템으로 바꾼다.
/// </para>
/// </summary>
public sealed class MiniGame
{
    // 1m 걷는 데 드는 게임 초. 세계 정의의 MoveTo 와 같은 값이다.
    private const double WalkSecondsPerMeter = 0.6;
    private const double RunFactor = 0.6;
    private const int DefaultWorkSeconds = 300;

    private static readonly PlayerId s_player = new(1);

    private readonly NpcSidecar _npc;
    private readonly ProximityTracker _proximity;
    private readonly int _timeScale;
    private readonly NpcCommand[] _buffer = new NpcCommand[256];
    private readonly SortedDictionary<int, Work> _working = [];
    private readonly Dictionary<(int Npc, ushort Item), int> _bag = [];
    private WorldPos _playerAt;
    private int _playerNext;

    public MiniGame(NpcSidecar npc, int timeScale)
    {
        _npc = npc;
        _timeScale = timeScale;
        _proximity = new ProximityTracker(npc);
        _playerAt = npc.Bundle.Pois[0].Position;

        // 새로 붙으면 지난 세션의 일은 그만둔다. NPC 서버가 곧 새 명령을 낸다.
        npc.LinkChanged += _ => _working.Clear();
    }

    /// <summary>끝낸 명령 수.</summary>
    public long Finished { get; private set; }

    /// <summary>한 틱. 명령을 읽고, 세계를 움직이고, 사건을 낸 뒤 틱을 알린다.</summary>
    public void Step(Tick tick)
    {
        while (_npc.TryReadCommands(_buffer, out int count))
        {
            for (int i = 0; i < count; i++)
            {
                Handle(in _buffer[i], tick);
            }
        }

        foreach ((int id, Work work) in _working.ToArray())
        {
            Advance(id, work, tick);
        }

        WalkPlayer();
        _proximity.SetPlayer(s_player, _playerAt);
        _proximity.Update(tick);

        _npc.PublishTick(tick);
    }

    private void Handle(in NpcCommand command, Tick tick)
    {
        if (!_npc.IsSpawned(command.Npc) && command.Kind != NpcCommandKind.Spawn)
        {
            Reply(CommandReply.Failed(in command, ActionFailReason.TargetGone));

            return;
        }

        switch (command.Kind)
        {
            case NpcCommandKind.MoveTo when command.TargetPoi.Value != 0:
                if (!_npc.Bundle.TryGetPoi(command.TargetPoi, out BundlePoi? poi))
                {
                    Reply(CommandReply.Failed(in command, ActionFailReason.Unreachable));

                    return;
                }

                WorldPos from = _npc.PositionOf(command.Npc);
                double pace = WalkSecondsPerMeter * (command.Flags == (byte)MoveSpeed.Run ? RunFactor : 1);

                Begin(new Work(command, tick.Value, tick.Value + Ticks(Distance(from, poi.Position) * pace), from, poi.Position));

                return;

            case NpcCommandKind.Interact:
                int seconds = _npc.Bundle.TryGetRecipe(command.Item, out BundleRecipe? recipe)
                    ? recipe.DurationSeconds * Math.Max(1, command.Amount)
                    : DefaultWorkSeconds;
                WorldPos here = _npc.PositionOf(command.Npc);

                Begin(new Work(command, tick.Value, tick.Value + Ticks(seconds), here, here));

                return;

            case NpcCommandKind.Stop:
                Interrupt(command.Npc.Value);
                Reply(CommandReply.Succeeded(in command));

                return;

            case NpcCommandKind.InventoryChange when !TryChange(command.Npc, command.Item, command.Amount):
                Reply(CommandReply.Failed(in command, ActionFailReason.InsufficientResource));

                return;

            case NpcCommandKind.Spawn:
                Reply(CommandReply.Succeeded(in command, _npc.PositionOf(command.Npc)));

                return;

            default:
                // 말하기·표정·공격은 이 예제에서 곧바로 끝난다.
                Reply(CommandReply.Succeeded(in command));

                return;
        }
    }

    private void Begin(Work work)
    {
        Interrupt(work.Command.Npc.Value);
        _working[work.Command.Npc.Value] = work;
    }

    private void Interrupt(int npc)
    {
        if (_working.Remove(npc, out Work? old))
        {
            Reply(CommandReply.Failed(in old.Command, ActionFailReason.Interrupted));
        }
    }

    private void Advance(int id, Work work, Tick tick)
    {
        if (tick.Value < work.Due)
        {
            // 걷는 중에는 1초에 한 번 위치를 알린다. 근접 판정이 이 위치를 쓴다.
            if (work.From != work.To && (tick.Value - work.Started) % Tick.PerSecond == 0)
            {
                _npc.Submit(CommandReply.Moving(in work.Command, work.At(tick)));
            }

            return;
        }

        _working.Remove(id);

        if (work.Command.Kind == NpcCommandKind.Interact)
        {
            Produce(in work.Command);
        }

        Reply(CommandReply.Succeeded(in work.Command, work.To));
    }

    /// <summary>재료를 빼고 나온 것을 넣는다. 재료가 모자라면 있는 만큼만 뺀다.</summary>
    private void Produce(in NpcCommand command)
    {
        int batches = Math.Max(1, command.Amount);

        if (command.Item.Value == 0)
        {
            return;
        }

        if (!_npc.Bundle.TryGetRecipe(command.Item, out BundleRecipe? recipe))
        {
            Change(in command, command.Item, batches);

            return;
        }

        foreach (BundleStack input in recipe.Inputs)
        {
            int have = _bag.GetValueOrDefault((command.Npc.Value, input.Item.Value));

            Change(in command, input.Item, -Math.Min(have, input.Count * batches));
        }

        foreach (BundleStack output in recipe.Outputs)
        {
            Change(in command, output.Item, output.Count * batches);
        }
    }

    private void Change(in NpcCommand command, ItemId item, int amount)
    {
        if (amount != 0 && TryChange(command.Npc, item, amount))
        {
            _npc.Submit(CommandReply.ItemChanged(in command, item, amount));
        }
    }

    private bool TryChange(NpcId npc, ItemId item, int amount)
    {
        int after = _bag.GetValueOrDefault((npc.Value, item.Value)) + amount;

        if (after < 0)
        {
            return false;
        }

        _bag[(npc.Value, item.Value)] = after;

        return true;
    }

    private void Reply(in GameEvent ev)
    {
        _npc.Submit(in ev);
        Finished++;
    }

    /// <summary>플레이어는 장소를 차례로 돈다. 틱마다 5m 를 간다.</summary>
    private void WalkPlayer()
    {
        WorldPos target = _npc.Bundle.Pois[_playerNext].Position;
        float left = (float)Distance(_playerAt, target);

        if (left <= 5f)
        {
            _playerAt = target;
            _playerNext = (_playerNext + 1) % _npc.Bundle.Pois.Length;

            return;
        }

        _playerAt = Between(_playerAt, target, 5f / left);
    }

    private long Ticks(double gameSeconds) =>
        Math.Max(1, (long)Math.Round(gameSeconds * Tick.PerSecond / _timeScale));

    private static double Distance(in WorldPos a, in WorldPos b) =>
        Math.Sqrt(Math.Pow(a.X - b.X, 2) + Math.Pow(a.Y - b.Y, 2) + Math.Pow(a.Z - b.Z, 2));

    private static WorldPos Between(in WorldPos a, in WorldPos b, float t) =>
        new(a.X + ((b.X - a.X) * t), a.Y + ((b.Y - a.Y) * t), a.Z + ((b.Z - a.Z) * t));

    /// <summary>시간이 걸리는 일 하나. 명령을 통째로 들고 있어야 끝났을 때 답할 수 있다.</summary>
    private sealed class Work(NpcCommand command, long started, long due, WorldPos from, WorldPos to)
    {
        public readonly NpcCommand Command = command;

        public long Started { get; } = started;

        public long Due { get; } = due;

        public WorldPos From { get; } = from;

        public WorldPos To { get; } = to;

        public WorldPos At(Tick tick) =>
            Between(From, To, Math.Clamp((float)(tick.Value - Started) / (Due - Started), 0f, 1f));
    }
}
