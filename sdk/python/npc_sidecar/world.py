"""게임이 낸 이벤트에서 읽어 낸 지금 상태. 다시 붙을 때 이것으로 상대를 맞춘다."""

from __future__ import annotations

from dataclasses import dataclass

from .bundle import Bundle
from .model import Event, EventKind as K, Hostility, Position, ProximityChange


@dataclass(slots=True)
class Actor:
    id: int
    alive: bool
    position: Position
    poi: int        # 지금 서 있는 장소. 길 위면 0 이다
    zone: int
    instance: int


class _Open:
    """켜졌다 꺼지는 상태 한 종류. 지금 켜진 것과 상대가 켜진 줄 아는 것을 따로 든다."""

    IN_FLIGHT = 50   # 끊긴 것을 알아채기까지의 틱. 그 사이에 보낸 "꺼짐" 은 안 닿았을 수 있다

    def __init__(self) -> None:
        self.open: dict[int, Event] = {}
        self._closed: dict[int, int] = {}
        self._peer_knows: set[int] = set()

    def set(self, event: Event, on: bool, tick: int) -> None:
        if on:
            self.open[event.npc] = event
            self._closed.pop(event.npc, None)
        elif self.open.pop(event.npc, None) is not None:
            self._closed[event.npc] = tick

    def end_session(self, peer_gone: bool, tick: int) -> None:
        if peer_gone:
            self._peer_knows.clear()
        else:
            self._peer_knows |= self.open.keys()
            self._peer_knows |= {npc for npc, at in self._closed.items() if tick - at <= self.IN_FLIGHT}
        self._closed.clear()

    def resync(self, kind: int, code: int) -> list[Event]:
        events = [Event(kind, npc, code=code) for npc in sorted(self._peer_knows - self.open.keys())]
        events += [_replace(self.open[npc]) for npc in sorted(self.open)]
        self._peer_knows.clear()
        self._closed.clear()
        return events


def _replace(event: Event) -> Event:
    return Event(event.kind, event.npc, player=event.player, other_npc=event.other_npc, amount=event.amount,
                 code=event.code, instance=event.instance, faction=event.faction)


class World:
    def __init__(self, bundle: Bundle):
        self._bundle = bundle
        self.actors = {n.id: Actor(n.id, True, n.spawn, n.home, n.zone, n.instance) for n in bundle.npcs}
        self._region = {z.id: z.region_state for z in bundle.zones.values()}
        self._climate = {z.id: z.climate for z in bundle.zones.values()}
        self._nearby, self._combat, self._hostile = _Open(), _Open(), _Open()

    def apply(self, event: Event, tick: int) -> str | None:
        """이벤트 하나를 반영한다. 규약을 어겼으면 그 이유를 준다."""
        kind = event.kind
        if kind in (K.ZONE_STATE_CHANGED, K.WEATHER_CHANGED):
            table = self._region if kind == K.ZONE_STATE_CHANGED else self._climate
            if event.zone not in table:
                return f"{K(kind).name}: 번들에 없는 존 {event.zone} 이다"
            table[event.zone] = event.code
            return None
        if kind == K.GAME_TIME_CHANGED:
            return None

        actor = self.actors.get(event.npc)
        if actor is None:
            if kind != K.NPC_SPAWNED or not self._bundle.dynamic_roster:
                return f"{K(kind).name}: 번들에 없는 NPC {event.npc} 이다. NPC 서버가 버린다"
            actor = self.actors[event.npc] = Actor(event.npc, False, Position(), 0, 0, 0)

        if kind == K.NPC_SPAWNED:
            actor.alive, actor.position, actor.instance = True, event.position, event.instance
            actor.poi = event.poi
            actor.zone = event.zone or self._zone_of(event.poi, actor.zone)
        elif kind == K.NPC_DESPAWNED:
            actor.alive = False
            for state in (self._nearby, self._combat, self._hostile):
                state.open.pop(event.npc, None)
        elif kind == K.NPC_TRANSFORM:
            # 장소를 떼지 않으면 다시 붙은 NPC 서버가 위치 대신 그 장소로 옮겨 놓는다.
            actor.position, actor.poi = event.position, 0
        elif kind == K.NPC_ARRIVED:
            actor.poi, actor.zone = event.poi, self._zone_of(event.poi, actor.zone)
            if event.position != Position():
                actor.position = event.position
            elif event.poi in self._bundle.pois:
                actor.position = self._bundle.pois[event.poi].position
        elif kind == K.PLAYER_PROXIMITY:
            self._nearby.set(event, event.code == ProximityChange.ENTER, tick)
            if event.code == ProximityChange.LEAVE:
                self._hostile.open.pop(event.npc, None)   # 떠나면 적대도 같이 내려간다
        elif kind == K.PLAYER_HOSTILITY:
            self._hostile.set(event, event.code == Hostility.HOSTILE, tick)
        elif kind in (K.COMBAT_STARTED, K.COMBAT_ENDED):
            self._combat.set(event, kind == K.COMBAT_STARTED, tick)
        return None

    def end_session(self, peer_gone: bool, tick: int) -> None:
        for state in (self._nearby, self._combat, self._hostile):
            state.end_session(peer_gone, tick)

    def resync(self) -> list[Event]:
        """새 세션의 첫 묶음 — 살아 있는 NPC 전원, 그다음 존 상태와 날씨. 순서가 규약이다."""
        events = [Event(K.NPC_SPAWNED, a.id, position=a.position, poi=a.poi, zone=a.zone, instance=a.instance)
                  for a in self.actors.values() if a.alive]
        events += [Event(K.ZONE_STATE_CHANGED, zone=z, code=c) for z, c in self._region.items()]
        events += [Event(K.WEATHER_CHANGED, zone=z, code=c) for z, c in self._climate.items()]
        return events

    def resync_open(self) -> list[Event]:
        """켜져 있는 상태와, 끊긴 사이에 꺼진 상태."""
        return (self._nearby.resync(K.PLAYER_PROXIMITY, ProximityChange.LEAVE)
                + self._combat.resync(K.COMBAT_ENDED, 0)
                + self._hostile.resync(K.PLAYER_HOSTILITY, Hostility.NEUTRAL))

    def _zone_of(self, poi: int, fallback: int) -> int:
        return self._bundle.pois[poi].zone if poi in self._bundle.pois else fallback
