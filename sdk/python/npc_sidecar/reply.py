"""명령에 대한 답을 만든다. 어느 이벤트로 답해야 하는지는 여기가 안다."""

from __future__ import annotations

from .model import Command, Event, EventKind, FailReason, Position, success_of


def succeeded(command: Command, position: Position = Position()) -> Event:
    """끝났다. 이동이면 끝난 뒤의 위치를 반드시 준다."""
    kind = success_of(command.kind, command.target_poi != 0)
    return Event(
        kind, command.npc, command.correlation, position=Position(*position),
        poi=command.target_poi if kind == EventKind.NPC_ARRIVED else 0,
        zone=command.zone if kind == EventKind.NPC_SPAWNED else 0,
        item=command.item, amount=command.amount, instance=command.instance)


def failed(command: Command, reason: FailReason) -> Event:
    """안 됐다. 시간 초과는 NPC 서버가 스스로 붙이는 이유라 쓰지 않는다."""
    if reason in (FailReason.NONE, FailReason.TIMEOUT):
        raise ValueError(f"{FailReason(reason).name} 은 게임서버가 보내는 이유가 아니다. 답하지 않으면 NPC 서버가 스스로 끝낸다")
    return Event(EventKind.NPC_ACTION_FAILED, command.npc, command.correlation,
                 code=int(reason), instance=command.instance)


def moving(command: Command, position: Position, heading: float = 0.0) -> Event:
    """아직 가는 중이다. 위치만 알리고 명령은 끝나지 않는다."""
    return Event(EventKind.NPC_TRANSFORM, command.npc, command.correlation,
                 position=Position(*position), heading=heading, instance=command.instance)


def item_changed(command: Command, item: int, amount: int) -> Event:
    """이 명령으로 소지품이 바뀌었다. INTERACT 는 이것을 낸 뒤 ``succeeded`` 로 끝낸다."""
    return Event(EventKind.NPC_INVENTORY_CHANGED, command.npc, command.correlation,
                 item=item, amount=amount, instance=command.instance)
