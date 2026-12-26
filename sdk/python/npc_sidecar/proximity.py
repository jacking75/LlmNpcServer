"""플레이어가 NPC 곁에 왔는지 재서 알린다. 거리 규칙은 연동 규약이 정한 것이다."""

from __future__ import annotations

import math

from .link import Sidecar
from .model import Event, EventKind, Hostility, Position, ProximityChange


class ProximityTracker:
    """NPC 마다 0.5초에 한 번, 다섯 틱에 나눠 잰다. 200m 안이면 켜고 220m 밖이면 끈다. NPC 하나에 가장 가까운 플레이어 한 명만 알린다."""

    PERIOD = 5
    ENTER = 200.0
    LEAVE = 220.0

    def __init__(self, npc: Sidecar):
        self._npc = npc
        self._players: dict[int, tuple[Position, bool, int, int]] = {}
        self._observed: dict[int, tuple[int, bool]] = {}

    def set_player(self, player: int, position: Position, hostile: bool = False,
                   faction: int = 0, instance: int = 0) -> None:
        """플레이어의 자리를 알린다. 적대 판정은 게임이 한다."""
        self._players[player] = (Position(*position), hostile, faction, instance)

    def remove_player(self, player: int) -> None:
        self._players.pop(player, None)

    def update(self, tick: int) -> None:
        """재서 바뀐 것만 넣는다. ``publish_tick`` 앞에서 틱마다 부른다."""
        if tick - self._npc.resynced_at < self.PERIOD:
            return   # 재동기화가 근접을 방금 다시 알렸다. 같은 NPC 에 두 건이 몰리지 않게 한 주기를 비운다
        for actor in self._npc.actors()[tick % self.PERIOD::self.PERIOD]:
            if actor.alive:
                self._measure(actor)
            else:
                self._observed.pop(actor.id, None)   # 다시 태어나면 처음부터 잰다

    def _measure(self, actor) -> None:
        nearest, who = math.inf, 0
        for player, (position, _, _, instance) in self._players.items():
            if instance == actor.instance and (d := math.dist(position, actor.position)) < nearest:
                nearest, who = d, player
        before = self._observed.get(actor.id)
        now = nearest < self.LEAVE if before else nearest <= self.ENTER
        if now != (before is not None):
            self._npc.submit(Event(
                EventKind.PLAYER_PROXIMITY, actor.id, player=who if now else before[0],
                amount=int(nearest) if math.isfinite(nearest) else 0x7FFFFFFF,
                code=ProximityChange.ENTER if now else ProximityChange.LEAVE, instance=actor.instance))
        if not now:
            self._observed.pop(actor.id, None)
            return
        _, hostile, faction, _ = self._players[who]
        if hostile != (before is not None and before[1]):
            self._npc.submit(Event(
                EventKind.PLAYER_HOSTILITY, actor.id, player=who if hostile else before[0], faction=faction,
                code=Hostility.HOSTILE if hostile else Hostility.NEUTRAL, instance=actor.instance))
        self._observed[actor.id] = (who, hostile)
