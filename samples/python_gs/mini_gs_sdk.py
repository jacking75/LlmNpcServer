#!/usr/bin/env python3
"""mini_gs.py 와 같은 게임을 파이썬 SDK 로 쓴 것. 와이어·해시·시퀀스·재동기화가 사라지고 규칙만 남는다."""

from __future__ import annotations

import argparse
import heapq
import itertools
import math
import sys
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parents[2] / "sdk" / "python"))
from npc_sidecar import (  # noqa: E402
    Bundle, Command, CommandKind, FailReason, Sidecar, TickPacer, reply, secret_from_environment,
)


class MiniWorld:
    def __init__(self, npc: Sidecar):
        self.npc = npc
        self.pending: list = []
        self.order = itertools.count()

    def after(self, game_seconds: float, tick: int, *events) -> None:
        """게임 시간이 그만큼 지난 뒤에 사건을 낸다."""
        ticks = max(1, round(game_seconds * 10 / self.npc.time_scale))
        heapq.heappush(self.pending, (tick + ticks, next(self.order), events))

    def handle(self, command: Command, tick: int) -> None:
        bundle = self.npc.bundle
        here = self.npc.position_of(command.npc) if self.npc.is_spawned(command.npc) else (0, 0, 0)
        if command.kind == CommandKind.MOVE_TO and command.target_poi:
            target = bundle.pois.get(command.target_poi)
            if target is None:
                self.npc.submit(reply.failed(command, FailReason.UNREACHABLE))
                return
            pace = 0.36 if command.flags == 1 else 0.6
            self.after(math.dist(here, target.position) * pace, tick, reply.succeeded(command, target.position))
        elif command.kind == CommandKind.INTERACT:
            count = max(1, command.amount)
            recipe = bundle.recipes.get(command.item)
            events = [reply.item_changed(command, command.item, count)] if command.item else []
            self.after((recipe.seconds if recipe else 300) * count, tick, *events, reply.succeeded(command))
        else:
            self.after(0, tick, reply.succeeded(command, here))

    def step(self, tick: int) -> None:
        for command in self.npc.read_commands():
            self.handle(command, tick)
        while self.pending and self.pending[0][0] <= tick:
            for event in heapq.heappop(self.pending)[2]:
                self.npc.submit(event)
        self.npc.publish_tick(tick)


def main() -> None:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--bundle", required=True)
    parser.add_argument("--port", type=int, default=7010)
    parser.add_argument("--time-scale", type=int, default=60)
    parser.add_argument("--wire", type=int, choices=(1, 2), default=2)
    args = parser.parse_args()

    with Sidecar(Bundle.load(args.bundle), time_scale=args.time_scale, port=args.port, max_protocol=args.wire,
                 secret=secret_from_environment(),
                 on_warning=lambda text: print("주의:", text, flush=True),
                 on_connected=lambda: print("NPC 서버 연결됨", flush=True),
                 on_disconnected=lambda: print("NPC 서버 끊김", flush=True)) as npc:
        world, pacer = MiniWorld(npc), TickPacer()
        print(f"{npc.port} 포트에서 NPC 서버를 기다린다", flush=True)
        while True:
            world.step(pacer.wait())
            if npc.now % 100 == 0:
                print(f"틱 {npc.now} · 남은 명령 {npc.pending} · {npc.stats}", flush=True)


if __name__ == "__main__":
    try:
        main()
    except KeyboardInterrupt:
        pass
