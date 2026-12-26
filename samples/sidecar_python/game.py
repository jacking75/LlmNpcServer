"""게임서버가 하는 판정. 위치·소지품·전투의 주인은 여기다. NPC 서버는 결과를 통보받는다."""

from __future__ import annotations

import math
import sys
from dataclasses import dataclass, field
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parents[2] / "sdk" / "python"))
from npc_sidecar import (  # noqa: E402
    Command, CommandKind, Event, EventKind, FailReason, Position, ProximityTracker, Sidecar, reply,
)

WALKER, RAIDER = 1, 2          # 구경하는 플레이어와 시비를 거는 플레이어
WALK, RUN = 0.6, 0.36          # 1m 가는 데 걸리는 게임 초


@dataclass
class Rules:
    """시나리오가 바꾸는 것."""

    closed: frozenset[int] = frozenset()   # 문이 잠긴 장소. 거기로 가라는 명령은 거절한다
    silent_every: int = 0                  # n 번째 명령마다 답을 잊는다
    late_ticks: int = 0                    # 잊은 답을 이만큼 뒤에 낸다. 0 이면 영영 안 낸다


@dataclass
class Task:
    """시간이 걸리는 일 하나."""

    command: Command
    begun: int
    ends: int
    origin: Position
    target: Position


@dataclass
class Game:
    npc: Sidecar
    rules: Rules = field(default_factory=Rules)
    items: dict[tuple[int, int], int] = field(default_factory=dict)
    counts: dict[str, int] = field(default_factory=dict)

    def __post_init__(self):
        self.tasks: dict[int, Task] = {}
        self.late: list[tuple[int, Command]] = []
        self.near = ProximityTracker(self.npc)
        self.bundle = self.npc.bundle
        self.fight: tuple[int, int] | None = None   # (npc, 끝나는 틱)
        self.fighters: dict[int, int] = {}
        self.seen = 0

    # ------------------------------------------------------------ 저장

    def save(self) -> dict:
        """게임을 다시 띄울 때 필요한 것. 연결이나 시퀀스는 SDK 의 일이라 없다."""
        return {
            "tick": self.npc.now,
            "npcs": [[a.id, *a.position] for a in self.npc.spawned()],
            "items": [[npc, item, count] for (npc, item), count in self.items.items() if count],
        }

    def load(self, state: dict) -> None:
        """``Sidecar(start_tick=state["tick"])`` 로 연 뒤에 부른다."""
        for npc, *position in state["npcs"]:
            self.npc.submit(Event(EventKind.NPC_TRANSFORM, npc, position=Position(*position)))
        self.items = {(npc, item): count for npc, item, count in state["items"]}

    # ------------------------------------------------------------ 한 틱

    def step(self, tick: int) -> None:
        for command in self.npc.read_commands():
            self.seen += 1
            if self.rules.silent_every and self.seen % self.rules.silent_every == 0:
                self.count("답하지 않음")
                if self.rules.late_ticks:
                    self.late.append((tick + self.rules.late_ticks, command))
                continue
            self.judge(command, tick)
        for due, command in [x for x in self.late if x[0] <= tick]:
            self.late.remove((due, command))
            self.finish(reply.succeeded(command, self.where(command.npc)))
        for npc, task in list(self.tasks.items()):
            self.advance(npc, task, tick)
        self.players(tick)
        self.near.update(tick)
        self.npc.publish_tick(tick)          # 이 틱의 사건을 다 넣은 뒤 마지막에

    # ------------------------------------------------------------ 명령

    def judge(self, c: Command, tick: int) -> None:
        """시킨 일을 해도 되는지 게임이 정한다."""
        if not self.npc.is_spawned(c.npc) and c.kind != CommandKind.SPAWN:
            return self.refuse(c, FailReason.TARGET_GONE)
        if c.kind in (CommandKind.MOVE_TO, CommandKind.INTERACT, CommandKind.STOP):
            if old := self.tasks.pop(c.npc, None):   # 하던 일은 새 일에 밀린다
                self.refuse(old.command, FailReason.INTERRUPTED)

        here = self.where(c.npc)
        if c.kind == CommandKind.MOVE_TO:
            target = self.destination(c)
            if target is None or c.target_poi in self.rules.closed:
                return self.refuse(c, FailReason.UNREACHABLE)
            self.begin(c, tick, math.dist(here, target) * (RUN if c.flags == 1 else WALK), target)
        elif c.kind == CommandKind.INTERACT:
            recipe = self.bundle.recipes.get(c.item)
            if recipe and not all(self.has(c.npc, item, n * self.batches(c)) for item, n in recipe.inputs):
                return self.refuse(c, FailReason.INSUFFICIENT_RESOURCE)
            self.begin(c, tick, (recipe.seconds if recipe else 300) * self.batches(c), here)
        elif c.kind == CommandKind.INVENTORY_CHANGE:
            if not self.change(c.npc, c.item, c.amount):
                return self.refuse(c, FailReason.INSUFFICIENT_RESOURCE)
            self.finish(reply.succeeded(c, here))
        elif c.kind == CommandKind.COMBAT_ACTION:
            if self.fight is None or self.fight[0] != c.npc:
                return self.refuse(c, FailReason.TARGET_GONE)
            self.finish(reply.succeeded(c, here))
        else:                                        # 몸짓·말·바라보기는 곧바로 끝난다
            self.finish(reply.succeeded(c, here))

    def destination(self, c: Command) -> Position | None:
        if c.target_poi:
            poi = self.bundle.pois.get(c.target_poi)
            return poi.position if poi else None
        if c.target_npc:
            return self.where(c.target_npc) if self.npc.is_spawned(c.target_npc) else None
        return c.position

    def begin(self, c: Command, tick: int, game_seconds: float, target: Position) -> None:
        ticks = max(1, round(game_seconds * 10 / self.npc.time_scale))
        self.tasks[c.npc] = Task(c, tick, tick + ticks, self.where(c.npc), target)

    def advance(self, npc: int, task: Task, tick: int) -> None:
        c = task.command
        if tick >= task.ends:
            del self.tasks[npc]
            if c.kind == CommandKind.INTERACT:
                self.produce(c)
            self.finish(reply.succeeded(c, task.target))
        elif c.kind == CommandKind.MOVE_TO and (tick - task.begun) % 10 == 0:
            done = (tick - task.begun) / (task.ends - task.begun)
            at = Position(*(a + (b - a) * done for a, b in zip(task.origin, task.target)))
            self.npc.submit(reply.moving(c, at))

    def produce(self, c: Command) -> None:
        if not c.item:
            return
        recipe = self.bundle.recipes.get(c.item)
        made = [(i, -n) for i, n in recipe.inputs] + list(recipe.outputs) if recipe else [(c.item, 1)]
        for item, n in made:
            if self.change(c.npc, item, n * self.batches(c)):
                self.npc.submit(reply.item_changed(c, item, n * self.batches(c)))

    def finish(self, event: Event) -> None:
        self.count("성공")
        self.npc.submit(event)

    def refuse(self, c: Command, reason: FailReason) -> None:
        self.count(f"거절 {reason.name}")
        self.npc.submit(reply.failed(c, reason))

    # ------------------------------------------------------------ 소지품

    @staticmethod
    def batches(c: Command) -> int:
        return max(1, c.amount)

    def has(self, npc: int, item: int, amount: int) -> bool:
        return self.items.get((npc, item), 0) >= amount

    def change(self, npc: int, item: int, amount: int) -> bool:
        if not self.has(npc, item, -amount):
            return False
        self.items[npc, item] = self.items.get((npc, item), 0) + amount
        return True

    # ------------------------------------------------------------ 플레이어와 전투

    def players(self, tick: int) -> None:
        """한 명은 마을을 오가고, 한 명은 20초마다 아무나 붙잡고 3초 동안 싸운다."""
        start = next(iter(self.bundle.pois.values())).position
        lap = tick % 400
        self.near.set_player(WALKER, Position(start.x + (lap if lap < 200 else 400 - lap) * 3, start.y, start.z))

        if self.fight is None and tick % 200 == 90:
            alive = [a.id for a in self.npc.spawned()]
            if alive:
                victim = alive[tick // 200 % len(alive)]
                self.fight = (victim, tick + 40)
                self.near.set_player(RAIDER, self.where(victim), hostile=True)
        elif self.fight is not None:
            victim, ends = self.fight
            if tick == ends - 30:                    # 1초 뒤에 때린다. 다가온 것이 먼저 전해진다
                self.npc.submit(Event(EventKind.COMBAT_STARTED, victim, player=RAIDER))
            elif tick >= ends:
                self.npc.submit(Event(EventKind.COMBAT_ENDED, victim, player=RAIDER))
                self.near.remove_player(RAIDER)
                self.fight = None
            elif tick % 10 == 0:
                self.npc.submit(Event(EventKind.DAMAGE_TAKEN, victim, player=RAIDER, amount=5))

    def push(self, npc: int, to: Position) -> None:
        """게임이 NPC 를 옮긴다. 하던 일은 끊기고, NPC 서버는 따라온다."""
        if old := self.tasks.pop(npc, None):
            self.refuse(old.command, FailReason.INTERRUPTED)
        self.npc.submit(Event(EventKind.NPC_TRANSFORM, npc, position=to))

    # ------------------------------------------------------------

    def where(self, npc: int) -> Position:
        return self.npc.position_of(npc) if self.npc.is_spawned(npc) else Position()

    def count(self, what: str) -> None:
        self.counts[what] = self.counts.get(what, 0) + 1
