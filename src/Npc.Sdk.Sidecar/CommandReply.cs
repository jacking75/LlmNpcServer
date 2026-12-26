using Npc.Contracts;

namespace Npc.Sdk.Sidecar;

/// <summary>
/// 명령에 대한 답을 만든다. <b>어느 이벤트로 답해야 하는지는 여기가 안다</b> —
/// 장소로 가는 이동은 <c>NpcArrived</c>, 소지품 변경은 <c>NpcInventoryChanged</c>, 나머지는
/// <c>NpcActionCompleted</c> 다. 만든 이벤트는 <see cref="NpcSidecar.Submit(in GameEvent)"/> 에 넣는다.
/// 시퀀스와 틱은 SDK 가 채운다.
/// </summary>
public static class CommandReply
{
    /// <summary>
    /// 끝났다. 명령 종류에 맞는 성공 이벤트를 만든다.
    /// </summary>
    /// <param name="command">받은 명령 그대로.</param>
    /// <param name="position">끝난 뒤의 위치. 이동이면 반드시 준다.</param>
    public static GameEvent Succeeded(in NpcCommand command, WorldPos position = default)
    {
        bool toPoi = command.TargetPoi.Value != 0;
        GameEventKind kind = command.Kind == NpcCommandKind.MoveTo
            ? toPoi ? GameEventKind.NpcArrived : GameEventKind.NpcActionCompleted
            : CommandResponses.For(command.Kind).Success;

        return new GameEvent
        {
            Kind = kind,
            Sequence = 0,
            OccurredAt = default,
            Npc = command.Npc,
            Correlation = command.Correlation,
            Pos = position,
            Poi = kind == GameEventKind.NpcArrived ? command.TargetPoi : default,
            Zone = kind == GameEventKind.NpcSpawned ? command.Zone : default,
            Item = command.Item,
            Amount = command.Amount,
            Instance = command.Instance,
        };
    }

    /// <summary>
    /// 안 됐다. NPC 는 다른 행동으로 넘어간다.
    /// </summary>
    /// <param name="command">받은 명령 그대로.</param>
    /// <param name="reason">이유. <see cref="ActionFailReason.Timeout"/> 은 NPC 서버가 스스로 붙이는 값이라 쓰지 않는다.</param>
    public static GameEvent Failed(in NpcCommand command, ActionFailReason reason)
    {
        if (reason is ActionFailReason.None or ActionFailReason.Timeout)
        {
            throw new ArgumentException(
                $"{reason} 은 게임서버가 보내는 이유가 아니다. 늦어진 명령은 답하지 않으면 NPC 서버가 스스로 끝낸다.",
                nameof(reason));
        }

        return new GameEvent
        {
            Kind = GameEventKind.NpcActionFailed,
            Sequence = 0,
            OccurredAt = default,
            Npc = command.Npc,
            Correlation = command.Correlation,
            Code = (byte)reason,
            Instance = command.Instance,
        };
    }

    /// <summary>아직 가는 중이다. 위치만 알리고 명령은 끝나지 않는다.</summary>
    public static GameEvent Moving(in NpcCommand command, WorldPos position, float heading = 0) => new()
    {
        Kind = GameEventKind.NpcTransform,
        Sequence = 0,
        OccurredAt = default,
        Npc = command.Npc,
        Correlation = command.Correlation,
        Pos = position,
        Heading = heading,
        Instance = command.Instance,
    };

    /// <summary>
    /// 이 명령으로 소지품이 바뀌었다. 음수는 줄어든 것이다. <c>Interact</c> 는 이것을 낸 뒤
    /// <see cref="Succeeded"/> 로 끝내고, <c>InventoryChange</c> 는 이것이 곧 답이다.
    /// </summary>
    public static GameEvent ItemChanged(in NpcCommand command, ItemId item, int amount) => new()
    {
        Kind = GameEventKind.NpcInventoryChanged,
        Sequence = 0,
        OccurredAt = default,
        Npc = command.Npc,
        Correlation = command.Correlation,
        Item = item,
        Amount = amount,
        Instance = command.Instance,
    };
}
