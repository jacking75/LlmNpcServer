#!/usr/bin/env python3
"""일부러 규약을 어기는 게임서버. 적합성 키트가 실제로 잡는지 보는 대조군이다. 게임에 쓰지 않는다.

    python broken_server.py --bundle bundle.json --break proximity

proximity   경계에 선 NPC 를 켰다 껐다 한다 (C4)
combat      전투가 시작됐다고 알리지 않고 피해를 준다 (C5)
answers     명령마다 다른 답의 종류를 지키지 않고 전부 같은 것으로 답한다 (C6)
"""

from __future__ import annotations

import argparse

from game import RAIDER, Game
from npc_sidecar import Bundle, Event, EventKind, Sidecar, TickPacer  # game 이 SDK 경로를 연다


class Broken(Game):
    def __init__(self, npc: Sidecar, how: str):
        super().__init__(npc)
        self.how = how

    def players(self, tick: int) -> None:
        victim = self.bundle.npcs[0].id
        if self.how == "proximity" and tick % 5 == 0:
            self.npc.submit(Event(EventKind.PLAYER_PROXIMITY, victim, player=RAIDER, amount=205, code=tick // 5 % 2))
        elif self.how == "combat" and tick % 20 == 0:
            self.npc.submit(Event(EventKind.DAMAGE_TAKEN, victim, player=RAIDER, amount=5))

    def finish(self, event: Event) -> None:
        if self.how == "answers":
            event = Event(EventKind.NPC_INVENTORY_CHANGED, event.npc, event.correlation)
        super().finish(event)


def main() -> None:
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--bundle", required=True)
    parser.add_argument("--port", type=int, default=7010)
    parser.add_argument("--time-scale", type=int, default=60)
    parser.add_argument("--break", dest="how", choices=("proximity", "combat", "answers"), required=True)
    args = parser.parse_args()
    with Sidecar(Bundle.load(args.bundle), time_scale=args.time_scale, port=args.port) as npc:
        game, pacer = Broken(npc, args.how), TickPacer()
        print(f"{npc.port} 포트에서 기다린다. 어기는 것: {args.how}", flush=True)
        while True:
            game.step(pacer.wait())


if __name__ == "__main__":
    try:
        main()
    except KeyboardInterrupt:
        pass
