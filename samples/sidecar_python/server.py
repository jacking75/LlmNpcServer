#!/usr/bin/env python3
"""게임서버를 띄운다. NPC 서버가 붙기를 기다리고, 끊기면 다시 기다린다."""

from __future__ import annotations

import argparse
import json
from pathlib import Path

from game import Game
from npc_sidecar import Bundle, Sidecar, TickPacer, secret_from_environment


def main() -> None:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--bundle", required=True, help="npc world export-link 이 만든 파일")
    parser.add_argument("--port", type=int, default=7010)
    parser.add_argument("--time-scale", type=int, default=60, help="NPC 서버의 --time-scale 과 같게")
    parser.add_argument("--state", type=Path, help="10초마다 여기에 저장하고, 있으면 이어서 시작한다")
    args = parser.parse_args()

    state = json.loads(args.state.read_text(encoding="utf-8")) if args.state and args.state.exists() else None
    with Sidecar(Bundle.load(args.bundle), time_scale=args.time_scale, port=args.port,
                 secret=secret_from_environment(), start_tick=state["tick"] if state else 0,
                 on_warning=lambda text: print("주의:", text, flush=True),
                 on_connected=lambda: print("NPC 서버 연결됨", flush=True),
                 on_disconnected=lambda: print("NPC 서버 끊김", flush=True)) as npc:
        game, pacer = Game(npc), TickPacer(npc.now)
        if state:
            game.load(state)
        print(f"{npc.port} 포트에서 NPC 서버를 기다린다", flush=True)
        while True:
            tick = pacer.wait()
            game.step(tick)
            if tick % 100 == 0:
                print(f"틱 {tick} · 답 못 한 명령 {npc.pending} · {game.counts}", flush=True)
                if args.state:
                    part = args.state.with_suffix(".part")     # 쓰다가 꺼져도 앞의 저장이 남는다
                    part.write_text(json.dumps(game.save()), encoding="utf-8")
                    part.replace(args.state)


if __name__ == "__main__":
    try:
        main()
    except KeyboardInterrupt:
        pass
