"""게임서버를 npc-server 에 잇는 SDK. 표준 라이브러리만 쓴다.

    from npc_sidecar import Bundle, Sidecar, reply

    npc = Sidecar(Bundle.load("bundle.json"), time_scale=60)

    # 게임 루프, 0.1초마다
    for command in npc.read_commands():
        ...                                    # 게임이 판정한다
        npc.submit(reply.succeeded(command, position))
    npc.publish_tick(tick)                     # 사건을 다 넣은 뒤 마지막에
"""

from . import reply
from .bundle import Bundle, BundleError, Npc, Poi, Recipe, Zone
from .link import SECRET_VARIABLE, Sidecar, Stats, secret_from_environment
from .model import (
    Command, CommandKind, Event, EventKind, FailReason, Hostility, Position, ProximityChange,
)
from .proximity import ProximityTracker
from .pacer import TickPacer

__all__ = [
    "Bundle", "BundleError", "Command", "CommandKind", "Event", "EventKind", "FailReason",
    "Hostility", "Npc", "Poi", "Position", "ProximityChange", "ProximityTracker", "Recipe",
    "SECRET_VARIABLE", "Sidecar", "Stats", "TickPacer", "Zone", "reply", "secret_from_environment",
]
