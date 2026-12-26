using Npc.Contracts;
using Npc.Sdk;

namespace EmbeddedGame;

/// <summary>
/// 게임과 NPC 런타임을 잇는 유일한 파일. 자기 게임에 옮길 때 본뜨는 곳이다.
///
/// 명령은 요청이다. 게임 규칙(<see cref="Village"/>)이 되는지 정하고, 결과만 돌려준다.
/// 시간이 드는 일은 여기서 진행 중으로 들고 있다가 끝난 틱에 답한다.
/// </summary>
internal sealed class NpcBridge(NpcWorld world, Village village, double secondsPerTick)
{
    private const int HarvestSecondsPerUnit = 60;

    private readonly NpcCommand[] _buffer = new NpcCommand[64];
    private readonly Dictionary<NpcId, Order> _orders = [];

    /// <summary>종류별로 거절한 수.</summary>
    public SortedDictionary<ActionFailReason, int> Refused { get; } = [];

    /// <summary>들어준 요청 수.</summary>
    public int Done { get; private set; }

    /// <summary>거절할 때마다 불린다. 화면에 한 줄을 남기는 데 쓴다.</summary>
    public Action<Character, NpcCommand, ActionFailReason>? OnRefused { get; set; }

    /// <summary>게임의 한 틱. 게임 루프에서 이것만 부르면 된다.</summary>
    public void Update(Tick tick)
    {
        // 1. 진행 중인 일을 한 틱 밀고, 끝난 것을 알린다.
        foreach (Character who in village.Characters.Values)
        {
            if (_orders.TryGetValue(who.Npc.Id, out Order order))
            {
                Continue(who, order);
            }
        }

        // 2. 게임의 틱을 알린다. 돌아오면 이 틱의 명령이 나와 있다.
        world.PublishTick(tick);

        // 3. 새 요청을 받는다.
        while (world.TryReadCommands(_buffer, out int count))
        {
            for (int i = 0; i < count; i++)
            {
                Begin(village.Characters[_buffer[i].Npc], in _buffer[i]);
            }
        }
    }

    private void Begin(Character who, in NpcCommand command)
    {
        // 새 요청은 하던 일을 대신한다. 옛 요청에는 답하지 않아도 된다.
        _orders.Remove(who.Npc.Id);

        switch (command.Kind)
        {
            case NpcCommandKind.MoveTo:
                Cell target = command.TargetPoi.Value != 0
                    ? village.CellOf(world.Catalog.Place(command.TargetPoi).Position)
                    : NearbyCell(who, in command);

                if (village.TryWalkTo(who, target))
                {
                    _orders[who.Npc.Id] = new Order(command, 0);
                }
                else
                {
                    Refuse(who, in command, ActionFailReason.Unreachable);
                }

                return;

            case NpcCommandKind.Interact:
                _orders[who.Npc.Id] = new Order(command, Math.Max(command.Amount, 1) * HarvestSecondsPerUnit);
                return;

            case NpcCommandKind.InventoryChange:
                ActionFailReason reason = village.Trade(who, command.Item, command.Amount, out int change);

                if (reason != ActionFailReason.None)
                {
                    Refuse(who, in command, reason);
                    return;
                }

                world.ReportInventory(who.Npc.Id, village.Coin, -change);
                world.ReportDone(in command, change);
                Done++;
                return;

            default:
                // 자세 · 말 · 몸짓. 이 게임에는 보여 줄 것이 없으니 바로 끝났다고 한다.
                // 얼마나 그러고 있을지는 NPC 런타임이 안다.
                world.ReportDone(in command);
                Done++;
                return;
        }
    }

    private void Continue(Character who, Order order)
    {
        NpcCommand command = order.Command;

        if (command.Kind == NpcCommandKind.MoveTo)
        {
            switch (village.Walk(who, secondsPerTick, command.Flags == (byte)MoveSpeed.Run))
            {
                case true:
                    Finish(who, in command);
                    break;

                case null:
                    Refuse(who, in command, ActionFailReason.Unreachable);
                    break;

                default:
                    break;
            }

            return;
        }

        if (order.SecondsLeft > secondsPerTick)
        {
            _orders[who.Npc.Id] = order with { SecondsLeft = order.SecondsLeft - secondsPerTick };
            return;
        }

        ActionFailReason reason = village.Harvest(who, command.Item, command.Amount);

        if (reason != ActionFailReason.None)
        {
            Refuse(who, in command, reason);
            return;
        }

        world.ReportInventory(who.Npc.Id, command.Item, command.Amount);
        Finish(who, in command);
    }

    private void Finish(Character who, in NpcCommand command)
    {
        _orders.Remove(who.Npc.Id);
        world.ReportDone(in command);
        Done++;
    }

    private void Refuse(Character who, in NpcCommand command, ActionFailReason reason)
    {
        _orders.Remove(who.Npc.Id);

        // 길 중간에서 막혔을 수 있다. 지금 자리를 알려야 다음 이동에 걸릴 시간을 맞게 잡는다.
        world.ReportPosition(who.Npc.Id, village.PositionOf(who.Cell));
        world.ReportFailed(in command, reason);
        Refused[reason] = Refused.GetValueOrDefault(reason) + 1;
        OnRefused?.Invoke(who, command, reason);
    }

    /// <summary>어슬렁거릴 옆 칸. 난수 대신 번호와 틱을 쓴다 — 같은 회차는 같은 결과가 나온다.</summary>
    private Cell NearbyCell(Character who, in NpcCommand command)
    {
        int turn = (int)((command.Npc.Value + command.IssuedAt.Value) % 4);
        var next = new Cell(who.Cell.X + (turn - 1) % 2, who.Cell.Y + (turn - 2) % 2);

        return next.X < 0 || next.Y < 0 || next.X >= village.Width || next.Y >= village.Height || village.IsRiver(next)
            ? who.Cell
            : next;
    }

    /// <summary>진행 중인 요청.</summary>
    private readonly record struct Order(NpcCommand Command, double SecondsLeft);
}
