#!/usr/bin/env python3
"""이 게임을 진짜 npc-server 에 붙여 다섯 상황을 확인하고 기록을 남긴다.

    python samples/sidecar_python/scenarios.py --out docs/measurements/v2/sidecar_python.json

normal      붙고, 명령에 답하고, 근접과 전투를 알린다
timeout     답 일부를 잊거나 늦게 낸다. NPC 서버가 스스로 끝내고 다음 일로 넘어가야 한다
reconnect   NPC 서버를 껐다 켜고, 게임서버를 껐다 켠다
authority   게임이 거절하고 NPC 를 옮긴다. 두 서버가 아는 위치가 같아야 한다
contract    npc world conformance 로 규약을 확인한다. 이 게임은 합격하고, 일부러 어긴 셋은 어긴 항목만 불합격해야 한다

NPC 서버는 이 스크립트가 띄우고 이 스크립트가 끝낸다.
"""

from __future__ import annotations

import argparse
import json
import math
import os
import signal
import socket
import subprocess
import sys
import tempfile
import time
import urllib.request
from collections import Counter
from pathlib import Path

from game import Game, Rules
from npc_sidecar import Bundle, Position, Sidecar, TickPacer

ROOT = Path(__file__).resolve().parents[2]
HOST = ROOT / "src/Npc.Host/bin/Release/net10.0/Npc.Host.dll"
CLI = ROOT / "tools/Npc.Cli/bin/Release/net10.0/npc.dll"
NPCS, SCALE = 40, 60
WINDOWS = os.name == "nt"


def free_port() -> int:
    with socket.socket() as s:
        s.bind(("127.0.0.1", 0))
        return s.getsockname()[1]


class NpcServer:
    """npc-server 한 번. 끝내면 결정 기록과 요약을 읽는다."""

    def __init__(self, folder: Path, link_port: int, name: str):
        self.web = free_port()
        self.decisions, self.summary = folder / f"{name}.decisions.jsonl", folder / f"{name}.summary.json"
        self.log = open(folder / f"{name}.log", "w", encoding="utf-8")
        self.process = subprocess.Popen(
            ["dotnet", str(HOST), "--config", str(folder / "npc.settings.json"), "--gs-port", str(link_port),
             "--no-llm", "--port", str(self.web),
             "--snapshot-dir", str(folder / name), "--restore", "none",
             "--decisions", str(self.decisions), "--report", str(self.summary)],
            cwd=ROOT, stdout=self.log, stderr=subprocess.STDOUT,
            creationflags=subprocess.CREATE_NEW_PROCESS_GROUP if WINDOWS else 0)

    def get(self, path: str):
        with urllib.request.urlopen(f"http://127.0.0.1:{self.web}{path}", timeout=5) as answer:
            return json.load(answer)

    def positions(self) -> dict[int, tuple[float, float]]:
        """NPC 서버가 아는 위치. 번호는 게임이 쓰는 그 번호다."""
        world = self.get("/world/npcs")
        return {npc: (x, z) for npc, x, z in zip(world["id"], world["x"], world["z"])}

    def stop(self) -> None:
        """끝내라고 알리고 기다린다. 안 끝나면 이 프로세스만 종료시킨다."""
        if self.process.poll() is None:
            self.process.send_signal(signal.CTRL_BREAK_EVENT if WINDOWS else signal.SIGTERM)
            try:
                self.process.wait(20)
            except subprocess.TimeoutExpired:
                self.process.kill()
                self.process.wait()
        self.log.close()

    def rows(self) -> list[dict]:
        return [json.loads(line) for line in self.decisions.read_text(encoding="utf-8").splitlines() if line]


class Run:
    """시나리오 하나. 게임을 돌리면서 확인한 것을 적는다."""

    def __init__(self, name: str, bundle: Bundle, folder: Path, rules: Rules = Rules()):
        self.name, self.bundle, self.folder, self.rules = name, bundle, folder, rules
        self.port = free_port()
        self.checks: list[dict] = []
        self.numbers: dict = {}
        self.servers: list[NpcServer] = []
        self.warnings: list[str] = []
        self.open_game()

    def open_game(self, state: dict | None = None) -> None:
        self.npc = Sidecar(self.bundle, time_scale=SCALE, port=self.port,
                           start_tick=state["tick"] if state else 0, on_warning=self.warnings.append)
        self.game, self.pacer = Game(self.npc, self.rules), TickPacer(self.npc.now)
        if state:
            self.game.load(state)

    def start(self) -> NpcServer:
        self.servers.append(NpcServer(self.folder, self.port, f"{self.name}{len(self.servers)}"))
        return self.servers[-1]

    def play(self, seconds: float, until=lambda: False) -> None:
        end = time.monotonic() + seconds
        while time.monotonic() < end and not until():
            self.game.step(self.pacer.wait())

    def connect(self) -> NpcServer:
        server = self.start()
        session = self.npc.stats.session
        self.play(40, lambda: self.npc.connected and self.npc.stats.session > session)
        return server

    def check(self, what: str, ok: bool, seen) -> None:
        self.checks.append({"check": what, "ok": bool(ok), "seen": seen})

    def close(self) -> dict:
        self.npc.close()
        for server in self.servers:
            server.stop()
        return {"scenario": self.name, "ok": all(c["ok"] for c in self.checks), "checks": self.checks,
                "game": dict(sorted(self.game.counts.items())), **self.numbers}


def drift(run: Run, server: NpcServer) -> float:
    """가만히 있는 NPC 의 위치가 두 서버에서 얼마나 다른가(m)."""
    run.play(1.5)                                          # 조회 화면의 스냅숏이 1초 묵는다
    seen = server.positions()
    still = [a for a in run.npc.spawned() if a.id not in run.game.tasks]
    return max((math.hypot(seen[a.id][0] - a.position.x, seen[a.id][1] - a.position.z) for a in still), default=0.0)


def normal(run: Run) -> None:
    server = run.connect()
    run.play(30)
    link = server.get("/metrics")["link"]
    run.numbers["link"] = link
    same = set(server.positions()) == {a.id for a in run.npc.spawned()}
    run.check("두 서버가 같은 NPC 를 안다", same, f"{NPCS}명")
    run.check("이벤트 번호에 빈 곳이 없다", link["eventGaps"] == 0, link["eventGaps"])
    run.check("버린 명령이 없다", link["commandsDropped"] == 0, link["commandsDropped"])
    run.check("명령이 성공한다", run.game.counts.get("성공", 0) > NPCS, run.game.counts.get("성공", 0))
    run.check("SDK 경고가 없다", not run.warnings, run.warnings)
    run.npc.close()
    server.stop()
    causes = Counter(r.get("event") for r in server.rows() if r.get("kind") == "Interrupt")
    run.check("근접과 전투가 행동을 바꾼다", causes["CombatStarted"] > 0 or causes["DamageTaken"] > 0, dict(causes))


def timeout(run: Run) -> None:
    server = run.connect()
    run.play(45)
    link = server.get("/metrics")["link"]
    run.check("이벤트 번호에 빈 곳이 없다", link["eventGaps"] == 0, link["eventGaps"])
    run.npc.close()
    server.stop()
    rows = server.rows()
    timeouts = [r for r in rows if r.get("kind") == "StepTimeout"]
    after = {r["npc"] for r in timeouts}
    moved_on = {r["npc"] for r in rows if r.get("kind") in ("FailPolicy", "PlanSwap")
                for t in timeouts if t["npc"] == r["npc"] and t["tick"] <= r["tick"] and r["id"] > t["id"]}
    run.numbers["silent"] = run.game.counts.get("답하지 않음", 0)
    run.check("답이 없으면 NPC 서버가 시간 초과로 끝낸다", len(timeouts) > 0, len(timeouts))
    run.check("시간 초과를 겪은 NPC 가 다음 결정을 한다", after and moved_on == after, f"{len(moved_on)}/{len(after)}명")


def reconnect(run: Run) -> None:
    first = run.connect()
    run.play(8)
    first.stop()                                           # NPC 서버만 껐다 켠다
    run.play(2)
    run.check("끊긴 것을 안다", not run.npc.connected, run.npc.connected)
    second = run.connect()
    run.play(8)
    link = second.get("/metrics")["link"]
    run.check("다시 뜬 NPC 서버가 이어받는다", run.npc.connected and link["eventGaps"] == 0, link["eventGaps"])
    gap = drift(run, second)
    run.check("위치가 같다 (NPC 서버 재시작 뒤)", gap < 0.5, round(gap, 3))

    state = json.loads(json.dumps(run.game.save()))        # 게임서버만 껐다 켠다
    run.npc.close()
    before = {a[0]: a[1:] for a in state["npcs"]}
    time.sleep(1)
    run.open_game(state)
    run.play(30, lambda: run.npc.connected)
    kept = max(math.dist(before[a.id], a.position) for a in run.npc.spawned())
    run.check("저장한 자리에서 이어 간다", run.npc.connected and kept < 0.5, round(kept, 3))
    run.play(8)
    gap = drift(run, second)
    run.check("위치가 같다 (게임서버 재시작 뒤)", gap < 0.5, round(gap, 3))
    run.numbers["eventGapsAfterGameRestart"] = second.get("/metrics")["link"]["eventGaps"]


def authority(run: Run) -> None:
    server = run.connect()
    run.play(20)
    shut = {poi.name for poi in run.bundle.pois.values() if poi.id in run.rules.closed}
    pushed = [a.id for a in run.npc.spawned()][:5]
    for npc in pushed:                                     # 밀쳐졌다. NPC 서버가 시킨 일이 아니다
        here = run.game.where(npc)
        run.game.push(npc, Position(here.x + 7, here.y, here.z - 4))
    gap = drift(run, server)
    run.check("게임이 옮긴 위치를 NPC 서버가 따른다", gap < 0.5, round(gap, 3))
    run.play(10)
    inside = [a.id for a in run.npc.spawned() if a.poi in run.rules.closed and a.position == run.bundle.pois[a.poi].position
              and a.position != next(n.spawn for n in run.bundle.npcs if n.id == a.id)]
    run.check("닫힌 곳에 들어간 NPC 가 없다", not inside, inside)
    run.npc.close()
    server.stop()
    rows = server.rows()
    refused = [r for r in rows if r.get("kind") == "StepFailed" and r.get("reason") == "Unreachable"]
    run.numbers["closed"] = sorted(shut)
    run.check("거절한 이유가 그대로 전해진다", len(refused) > 0, len(refused))


def contract(folder: Path) -> dict:
    """같은 게임과 일부러 어긴 셋을 한꺼번에 띄워 적합성을 본다."""
    expected = {None: [], "proximity": ["C4.proximity"], "combat": ["C5.combat"], "answers": ["C6.response"]}
    servers, judges = [], {}
    try:
        for how in expected:
            port = free_port()
            script = ["server.py"] if how is None else ["broken_server.py", "--break", how]
            servers.append(subprocess.Popen(
                [sys.executable, str(Path(__file__).with_name(script[0])), *script[1:], "--bundle",
                 str(folder / "bundle.json"), "--time-scale", str(SCALE), "--port", str(port)], stdout=subprocess.DEVNULL))
            judges[how] = subprocess.Popen(
                ["dotnet", str(CLI), "world", "conformance", "masterdata", "--config", str(folder / "npc.settings.json"),
                 "--port", str(port), "--out", str(folder / f"contract_{how}"), "--json"],
                cwd=ROOT, stdout=subprocess.PIPE, stderr=subprocess.DEVNULL)
        verdicts = {how: json.loads(judge.communicate(timeout=90)[0]) for how, judge in judges.items()}
    finally:
        for process in [*judges.values(), *servers]:
            process.kill()
            process.wait()
    checks = []
    for how, wrong in expected.items():
        got = {c["id"]: c["verdict"] for c in verdicts[how].get("checks", [])}
        failed = [c for c, verdict in got.items() if verdict == "fail"]
        checks.append({
            "check": "이 게임은 규약을 지킨다" if how is None else f"어긴 게임을 잡는다 ({how})",
            "ok": bool(got) and failed == wrong and verdicts[how]["ok"] == (not wrong)
                  and (how is not None or "notchecked" not in got.values()),
            "seen": got})
    return {"scenario": "contract", "ok": all(c["ok"] for c in checks), "checks": checks}


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--out", type=Path)
    parser.add_argument("only", nargs="*", help="normal · timeout · reconnect · authority · contract")
    args = parser.parse_args()
    for needed in (HOST, CLI):
        if not needed.exists():
            print(f"{needed} 이 없다. 먼저 dotnet build -c Release 를 한다", file=sys.stderr)
            return 2

    with tempfile.TemporaryDirectory(prefix="sidecar_python_") as temp:
        folder = Path(temp)
        subprocess.run(["dotnet", str(CLI), "world", "export-link", "masterdata", "--npcs", str(NPCS),
                        "--time-scale", str(SCALE), "--out", str(folder)], cwd=ROOT, check=True, stdout=subprocess.DEVNULL)
        bundle = Bundle.load(folder / "bundle.json")
        works = Counter(n.workplace for n in bundle.npcs if n.workplace)
        rules = {
            "timeout": Rules(silent_every=5, late_ticks=100),
            "authority": Rules(closed=frozenset(poi for poi, _ in works.most_common(6))),
        }
        results = []
        for scenario in (normal, timeout, reconnect, authority, contract):
            name = scenario.__name__
            if args.only and name not in args.only:
                continue
            if scenario is contract:
                result = contract(folder)
            else:
                run = Run(name, bundle, folder, rules.get(name, Rules()))
                try:
                    scenario(run)
                finally:
                    result = run.close()
            results.append(result)
            print(f"{'합격  ' if result['ok'] else '불합격'} {name}")
            for c in result["checks"]:
                print(f"   {'o' if c['ok'] else 'X'} {c['check']}: {c['seen']}", flush=True)

    ok = all(r["ok"] for r in results)
    if args.out:
        record = {"schema": "sidecar-python-scenarios/1", "npcs": NPCS, "timeScale": SCALE, "ok": ok, "scenarios": results}
        args.out.parent.mkdir(parents=True, exist_ok=True)
        args.out.write_text(json.dumps(record, ensure_ascii=False, indent=2) + "\n", encoding="utf-8", newline="\n")
        print(f"기록: {args.out}")
    return 0 if ok else 1


if __name__ == "__main__":
    sys.exit(main())
