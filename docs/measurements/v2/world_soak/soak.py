"""독립 세계를 이어 돌리며 일정 간격으로 잰다 (P03 · V2-906). 표준 라이브러리만 쓴다. Windows 전용이다(프로세스 메모리를 Win32 로 읽는다).

  python soak.py --server <Npc.Host.exe> --out <빈 폴더> --minutes 65

세계는 samples/worlds/market-town 에 먼 존의 등급을 켠 것이고, 농장 길과 관심 존이 게임 4일마다 바뀐다.
끝은 표준입력을 닫아 알린다. 서버는 그것을 종료 신호로 받는다. LLM 은 쓰지 않는다.
--again 은 같은 폴더를 이어서 한 번 더 돌린다. --max-speed 는 --days 만큼 최대 속도로 돌리고 스스로 끝난다.
"""
import argparse, csv, ctypes, json, os, pathlib, subprocess, sys, threading, time, urllib.request
from ctypes import wintypes as w

ROOT = pathlib.Path(__file__).resolve().parents[4] if len(pathlib.Path(__file__).resolve().parents) > 4 else pathlib.Path(".")
FIELDS = ("t_s tick game_day cpu_s working_set_mb peak_working_set_mb private_mb handles heap_mb gen0 npc_p50_ms npc_p99_ms npc_max_ms npc_over_20ms "
          "npc_bytes_per_tick replan_depth replan_p99 pending_commands commands_dropped event_backlogs event_gaps timeouts ticks_behind "
          "world_p50_ms world_p99_ms world_max_ms world_bytes_per_tick records undurable journal_mb world_snapshot_kb runtime_snapshot_kb "
          "snapshot_failures broken fault coins relations relations_fullest memories history hungry").split()


class Memory(ctypes.Structure):
    _fields_ = [("cb", w.DWORD), ("faults", w.DWORD)] + [(n, ctypes.c_size_t) for n in
                "peak_ws ws peak_paged paged peak_nonpaged nonpaged pagefile peak_pagefile private".split()]


def process_numbers(pid):
    k, p = ctypes.WinDLL("kernel32"), ctypes.WinDLL("psapi")
    k.OpenProcess.restype = w.HANDLE
    h = w.HANDLE(k.OpenProcess(0x1010, False, pid))
    m, n, times = Memory(), w.DWORD(), [w.FILETIME() for _ in range(4)]
    m.cb = ctypes.sizeof(m)
    p.GetProcessMemoryInfo(h, ctypes.byref(m), m.cb)
    k.GetProcessHandleCount(h, ctypes.byref(n))
    k.GetProcessTimes(h, *[ctypes.byref(t) for t in times])
    k.CloseHandle(h)
    cpu = sum((t.dwHighDateTime << 32) + t.dwLowDateTime for t in times[2:]) / 1e7
    return dict(cpu_s=round(cpu, 1), working_set_mb=round(m.ws / 2**20, 1),
                peak_working_set_mb=round(m.peak_ws / 2**20, 1), private_mb=round(m.private / 2**20, 1), handles=n.value)


def get(port, path):
    with urllib.request.urlopen(f"http://127.0.0.1:{port}{path}", timeout=20) as r:
        return json.load(r)


def write_world(root, path, scale, ticks):
    rules = json.loads((root / "samples/worlds/market-town/world.sim.json").read_text(encoding="utf-8"))
    rules["fidelity"] = {"focusZones": ["town_center"]}
    path.with_suffix(".sim.json").write_text(json.dumps(rules, ensure_ascii=False), encoding="utf-8")
    day = 864_000 // scale
    lines = [{"time_scale": scale}]
    for start in range(2 * day, ticks, 4 * day):
        lines.append({"at_tick": start, "world": "CloseRoute", "target": "farm_road", "until_tick": start + day})
        lines.append({"at_tick": start + day, "world": "FocusZone", "target": "riverside", "until_tick": start + 2 * day})
    path.with_suffix(".scenario.jsonl").write_text("".join(json.dumps(x) + "\n" for x in lines), encoding="utf-8")


def sizes(folder, pattern):
    return [f.stat().st_size for f in folder.glob(pattern)]


def sample(port, pid, state, people, started):
    m, s, v = get(port, "/metrics"), get(port, "/status"), get(port, "/world/status")
    e, h = get(port, "/world/economy"), get(port, "/world/history?limit=1")
    points = get(port, "/world/series")["points"]
    edges = [get(port, f"/world/residents/{n}") for n in people]
    t, r, link = m["tick"], m["replan"], m["link"]
    coin = next(g for g in e["goods"] if g["id"] == "coin")
    return dict(process_numbers(pid), t_s=round(time.monotonic() - started, 1), tick=s["tick"], game_day=s["gameDay"],
                heap_mb=round(t["managedHeapMb"], 2), gen0=t["gen0Collections"], npc_p50_ms=t["p50Ms"], npc_p99_ms=t["p99Ms"],
                npc_max_ms=t["maxMs"], npc_over_20ms=t["overruns"], npc_bytes_per_tick=t["bytesPerTick"],
                replan_depth=r["queueDepth"], replan_p99=r["queueDepthP99"], pending_commands=link["pendingCommands"],
                commands_dropped=link["commandsDropped"], event_backlogs=link["eventBacklogs"], event_gaps=link["eventGaps"],
                timeouts=s["timeoutsSynthesized"], ticks_behind=s["ticksBehind"], world_p50_ms=v["costP50Ms"], world_p99_ms=v["costP99Ms"],
                world_max_ms=v["costMaxMs"], world_bytes_per_tick=v["costBytesPerTick"], records=v["seq"],
                undurable=v["seq"] - v["durableSeq"], journal_mb=round(sum(sizes(state, "journal-*")) / 2**20, 3),
                world_snapshot_kb=round(max(sizes(state, "world-*"), default=0) / 1024, 1),
                runtime_snapshot_kb=round(max(sizes(state / "runtime", "*"), default=0) / 1024, 1),
                snapshot_failures=v["snapshotFailures"], broken=len(v["broken"]), fault=v["fault"] or "", coins=coin["held"],
                relations=sum(len(x["relations"]) for x in edges), relations_fullest=max(len(x["relations"]) for x in edges),
                memories=sum(len(x["memories"]) for x in edges), history=h["count"], hungry=points[-1]["hungry"] if points else 0)


def main():
    a = argparse.ArgumentParser()
    a.add_argument("--server", required=True); a.add_argument("--out", required=True); a.add_argument("--root", default=str(ROOT))
    a.add_argument("--minutes", type=float, default=65); a.add_argument("--every", type=float, default=30)
    a.add_argument("--npcs", type=int, default=1000); a.add_argument("--scale", type=int, default=1200)
    a.add_argument("--port", type=int, default=15090); a.add_argument("--name", default="run")
    a.add_argument("--again", action="store_true"); a.add_argument("--max-speed", action="store_true"); a.add_argument("--days", type=int, default=0)
    o = a.parse_args()
    root, out = pathlib.Path(o.root).resolve(), pathlib.Path(o.out).resolve()
    state, world = out / "state", out / "world"
    if not o.again:
        out.mkdir(parents=True, exist_ok=True)
        if state.exists():
            sys.exit(f"{state} 가 이미 있다. 빈 폴더를 준다")
        write_world(root, world, o.scale, 24 * 3600 * 10)
    town = root / "samples/worlds/market-town"
    arguments = ["--loopback", "--no-llm", "--seed", "42", "--npcs", str(o.npcs), "--time-scale", str(o.scale), "--days", str(o.days),
                 "--port", str(o.port), "--masterdata", str(town / "masterdata"), "--planstore", str(town / "planstore"),
                 "--world", str(world.with_suffix(".sim.json")), "--world-state", str(state), "--scenario", str(world.with_suffix(".scenario.jsonl")),
                 "--world-report", str(out / f"{o.name}.world.json"), "--report", str(out / f"{o.name}.summary.json")]
    if o.max_speed:
        arguments += ["--max-speed", "--no-dashboard"]
    env = {k: v for k, v in os.environ.items() if not k.upper().startswith("NPC_")} | {"NPCSERVER_SUPERVISED": "1"}
    log = open(out / f"{o.name}.log", "w", encoding="utf-8")
    launched = time.monotonic()
    server = subprocess.Popen([o.server, *arguments], stdin=subprocess.PIPE, stdout=subprocess.PIPE, stderr=subprocess.STDOUT,
                              env=env, encoding="utf-8", errors="replace", cwd=out)
    (out / f"{o.name}.pid").write_text(str(server.pid))
    drain = threading.Thread(target=lambda: [log.write(x) for x in server.stdout if not x.startswith("@progress")], daemon=True)
    drain.start()
    if o.max_speed:
        code = server.wait()
    else:
        while True:
            try:
                get(o.port, "/status"); break
            except OSError:
                if server.poll() is not None:
                    drain.join(5); log.close(); sys.exit(f"서버가 뜨지 못했다: {server.returncode}")
                time.sleep(0.1)
        started = time.monotonic()
        print("뜨는 데 걸린 초", round(started - launched, 1), "· 그때까지의 최대 작업 집합 MB", process_numbers(server.pid)["peak_working_set_mb"], flush=True)
        ids = [n["id"] for n in json.loads((town / "masterdata/npc_instances.json").read_text(encoding="utf-8"))["npcs"][: o.npcs]]
        people = ids[:: max(1, len(ids) // 20)][:20]
        failed = 0
        with open(out / f"{o.name}.csv", "w", newline="", encoding="utf-8") as f:
            table = csv.DictWriter(f, FIELDS); table.writeheader()
            due = started
            while time.monotonic() - started < o.minutes * 60 and server.poll() is None:
                time.sleep(max(0, due - time.monotonic())); due += o.every
                try:
                    table.writerow(sample(o.port, server.pid, state, people, started)); f.flush()
                except (OSError, KeyError, TypeError, StopIteration) as e:  # 한 번 못 잰 것은 빈 줄이 아니라 셈으로 남긴다
                    failed += 1; print("못 쟀다:", repr(e), flush=True)
        early = server.poll() is not None
        server.stdin.close()
        code = server.wait(timeout=120)
        print("못 잰 횟수", failed, "· 먼저 끝났나", early)
    drain.join(10); log.close()
    print("exit", code)


if __name__ == "__main__":
    sys.stdout.reconfigure(encoding="utf-8")
    main()
