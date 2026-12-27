"""명령과 이벤트. 필드의 뜻은 docs/index.html#reference_link 에 있다."""

from __future__ import annotations

from dataclasses import dataclass, replace
from enum import IntEnum
from typing import NamedTuple


class Position(NamedTuple):
    x: float = 0.0
    y: float = 0.0
    z: float = 0.0


class CommandKind(IntEnum):
    SPAWN = 1
    DESPAWN = 2
    MOVE_TO = 3
    STOP = 4
    FACE_TO = 5
    PLAY_ANIMATION = 6
    SET_VISUAL_STATE = 7
    INTERACT = 8
    SPEAK = 9
    INVENTORY_CHANGE = 10
    COMBAT_ACTION = 11
    SET_AGGRO = 12


class EventKind(IntEnum):
    TICK_SYNC = 1
    GAME_TIME_CHANGED = 2
    NPC_SPAWNED = 3
    NPC_DESPAWNED = 4
    NPC_TRANSFORM = 5
    NPC_ARRIVED = 6
    NPC_ACTION_COMPLETED = 7
    NPC_ACTION_FAILED = 8
    NPC_VITALS_CHANGED = 9
    NPC_INVENTORY_CHANGED = 10
    PLAYER_PROXIMITY = 11
    PLAYER_INTERACTED = 12
    COMBAT_STARTED = 13
    COMBAT_ENDED = 14
    DAMAGE_TAKEN = 15
    ZONE_STATE_CHANGED = 16
    WEATHER_CHANGED = 17
    PLAYER_HOSTILITY = 18


class FailReason(IntEnum):
    NONE = 0
    UNREACHABLE = 1
    TIMEOUT = 2
    INTERRUPTED = 3
    PRECONDITION_FAILED = 4
    TARGET_GONE = 5
    INVENTORY_FULL = 6
    INSUFFICIENT_RESOURCE = 7
    DEAD = 8
    REJECTED = 9


class ProximityChange(IntEnum):
    ENTER = 0
    LEAVE = 1


class Hostility(IntEnum):
    NEUTRAL = 0
    HOSTILE = 1
    FRIENDLY = 2


@dataclass(frozen=True, slots=True)
class Command:
    """NPC 서버가 시킨 일 하나. 게임이 판정하고 ``reply`` 로 답한다."""

    kind: int
    npc: int
    correlation: int
    issued_at: int = 0
    priority: int = 0
    target_npc: int = 0
    target_player: int = 0
    target_poi: int = 0
    position: Position = Position()
    item: int = 0
    amount: int = 0
    animation: int = 0
    dialogue: int = 0
    archetype: int = 0
    zone: int = 0
    visual: int = 0
    flags: int = 0
    instance: int = 0
    faction: int = 0

    def with_correlation(self, correlation: int) -> "Command":
        return self if correlation == self.correlation else replace(self, correlation=correlation)


@dataclass(frozen=True, slots=True)
class Event:
    """세계에서 일어난 일 하나. 시퀀스는 SDK 가 붙이므로 여기 없다."""

    kind: int
    npc: int = 0
    correlation: int = 0
    occurred_at: int = 0
    position: Position = Position()
    heading: float = 0.0
    poi: int = 0
    zone: int = 0
    player: int = 0
    other_npc: int = 0
    item: int = 0
    amount: int = 0
    hp: int = 0
    stamina: int = 0
    code: int = 0
    instance: int = 0
    faction: int = 0


def success_of(kind: int, to_poi: bool) -> int:
    """그 명령의 성공 이벤트. 장소로 가는 이동만 도착이고, 따라가기·배회는 완료다."""
    if kind == CommandKind.MOVE_TO:
        return EventKind.NPC_ARRIVED if to_poi else EventKind.NPC_ACTION_COMPLETED
    return {
        CommandKind.SPAWN: EventKind.NPC_SPAWNED,
        CommandKind.DESPAWN: EventKind.NPC_DESPAWNED,
        CommandKind.INVENTORY_CHANGE: EventKind.NPC_INVENTORY_CHANGED,
    }.get(kind, EventKind.NPC_ACTION_COMPLETED)


def progress_of(kind: int) -> int | None:
    """명령을 끝내지 않는 진행 이벤트."""
    return {
        CommandKind.MOVE_TO: EventKind.NPC_TRANSFORM,
        CommandKind.INTERACT: EventKind.NPC_INVENTORY_CHANGED,
    }.get(kind)
