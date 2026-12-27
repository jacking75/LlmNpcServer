"""python -m unittest discover -s sdk/python/tests — 골든 바이트와 접속 규칙.

진짜 NPC 서버와의 확인은 samples/python_gs 의 README 에 있다. 여기서는 상대를 바이트로 흉내 낸다.
"""

import json
import pathlib
import socket
import struct
import sys
import unittest
from unittest import mock

ROOT = pathlib.Path(__file__).resolve().parents[3]
sys.path.insert(0, str(ROOT / "sdk" / "python"))

from npc_sidecar import Bundle, Command, CommandKind, Event, EventKind, Position, Sidecar, reply  # noqa: E402
from npc_sidecar import link, npc_wire as wire  # noqa: E402

VECTORS = ROOT / "docs" / "schema" / "wire" / "vectors_v2"


def vector(name: str) -> bytes:
    return bytes.fromhex("".join((VECTORS / f"{name}.hex").read_text(encoding="utf-8").split()))


def bundle(npcs: int = 2) -> Bundle:
    digest = "sha256:" + "11" * 32
    return Bundle({
        "bundle_version": 1, "contract": {"major": 1, "minor": 3}, "tick_rate_hz": 10,
        "hashes": {"structural": digest, "content": digest, "roster": digest},
        "roster": {"npc_count": npcs, "shard": 0, "zone_mask": 0, "dynamic": False, "npcs": [
            {"slot": i, "npc_id": 100 + i, "name": f"smith_{i + 1:02}", "archetype": 1, "zone": 1, "home_poi": 1,
             "work_poi": 2, "spawn": {"x": i, "y": 0, "z": 0}, "faction": 0, "instance": 0} for i in range(npcs)]},
        "zones": [{"code": 1, "id": "town", "default_region_state": 0, "default_climate": 0}],
        "pois": [{"code": c, "id": f"p{c}", "zone": 1, "type": "home", "pos": {"x": c, "y": 0, "z": 0}, "capacity": 1}
                 for c in (1, 2)],
        "archetypes": [{"code": 1, "id": "smith"}], "items": [], "recipes": [],
        "time": {"start_game_hour": 6, "time_of_day_hours": {"Day": [0, 12], "Night": [12, 24]}},
    })


class Peer:
    """NPC 서버 흉내. 받은 이벤트를 모으고 명령을 보낸다."""

    opened: list[socket.socket] = []

    def __init__(self, npc: Sidecar, ack_version: int = 2, secret: bytes = b""):
        self.npc = npc
        self.sock = socket.create_connection(("127.0.0.1", npc.port), timeout=5)
        Peer.opened.append(self.sock)
        self.buffer = bytearray()
        self.events: list[dict] = []
        self.sizes: list[int] = []
        self.npc._pump()
        kind, self.hello_version, payload = self.frame()
        self.first = kind
        if kind != wire.KIND_HELLO:
            return
        if ack_version == 1:
            self.send(wire.KIND_HELLO_ACK, 1, struct.pack(wire.HELLO_ACK_FORMAT, 1, 60, 2, *[0] * 8, 1, 0))
            return
        hello = struct.unpack(wire.HELLO_V2_FORMAT, payload)
        ack = (2, *hello[2:5], hello[6], hello[7], *hello[13:25], 0, 0, 0, 0, 1, 0, 0)
        tag = struct.unpack(">4Q", link.ack_auth(secret, ack, hello[25:27])) if secret else (0, 0, 0, 0)
        self.send(wire.KIND_HELLO_ACK, 2, struct.pack(wire.HELLO_ACK_V2_FORMAT, *ack[:18], *tag, *ack[22:]))

    def send(self, kind: int, version: int, payload: bytes) -> None:
        self.sock.sendall(wire.write_frame(kind, version, payload))

    def frame(self):
        while (found := wire.read_frame(self.buffer)) is None:
            part = self.sock.recv(65536)
            if not part:
                raise ConnectionError
            self.buffer += part
        kind, version, payload, rest = found
        self.buffer[:] = rest
        return kind, version, payload

    def step(self, ticks: int = 1) -> None:
        """틱을 밀고, 그 틱의 TICK_SYNC 가 올 때까지 읽는다."""
        for _ in range(ticks):
            self.npc.publish_tick(self.npc.now + 1)
            self.npc._pump()
            while self.npc.connected and not any(
                    e["Kind"] == EventKind.TICK_SYNC and e["OccurredAt"] == self.npc.now for e in self.events):
                kind, version, payload = self.frame()
                if kind == wire.KIND_EVENT_BATCH:
                    batch = wire.read_event_batch(payload, version)
                    self.sizes.append(len(batch))
                    self.events += batch

    def command(self, correlation: int, kind: int = CommandKind.MOVE_TO) -> Command:
        fields = dict.fromkeys(wire.COMMAND_V2_FIELDS, 0) | {
            "Npc": 100, "Correlation": correlation, "Kind": int(kind), "TargetPoi": 2}
        self.send(wire.KIND_COMMAND_BATCH, 2, wire.write_batch([fields], wire.COMMAND_V2_FORMAT, wire.COMMAND_V2_FIELDS))
        while not (got := self.npc.read_commands()):
            pass
        return got[0]

    def of(self, kind: int) -> list[dict]:
        return [e for e in self.events if e["Kind"] == kind]

    def drop(self) -> None:
        self.sock.close()
        while self.npc.connected:
            self.npc._pump()


class GoldenBytes(unittest.TestCase):
    def test_events_encode_to_the_golden_bytes(self):
        golden = vector("event_batch_v2")
        again = bytearray(golden[:4])
        for f in wire.read_event_batch(golden):
            event = Event(f["Kind"], f["Npc"], f["Correlation"], f["OccurredAt"],
                          Position(f["PosX"], f["PosY"], f["PosZ"]), f["Heading"], f["Poi"], f["Zone"], f["Player"],
                          f["OtherNpc"], f["Item"], f["Amount"], f["Hp"], f["Stamina"], f["Code"], f["Instance"], f["Faction"])
            row = bytearray(link._encode(event, f["Sequence"], f["OccurredAt"], 2))
            struct.pack_into("<2I", row, 52, f["ExtA"], f["ExtB"])   # SDK 는 등록되지 않은 확장 칸을 0 으로 보낸다
            again += row
        self.assertEqual(golden, bytes(again))

    def test_reference_codec_is_the_same_file(self):
        self.assertEqual((ROOT / "docs/schema/wire/reference/npc_wire.py").read_bytes().replace(b"\r\n", b"\n"),
                         pathlib.Path(wire.__file__).read_bytes().replace(b"\r\n", b"\n"))


class LinkRules(unittest.TestCase):
    def setUp(self):
        self.warnings: list[str] = []
        self.addCleanup(lambda: [sock.close() for sock in Peer.opened])

    def listen(self, npcs: int = 2, **options) -> Sidecar:
        npc = Sidecar(bundle(npcs), port=0, on_warning=self.warnings.append, **options)
        self.addCleanup(npc.close)
        return npc

    def test_resync_is_spawns_then_zones_in_frames_of_256(self):
        for protocol in (1, 2):
            with self.subTest(protocol=protocol):
                npc = self.listen(300, max_protocol=protocol)
                peer = Peer(npc, protocol)
                peer.step(5)
                kinds = [e["Kind"] for e in peer.events]
                self.assertEqual([EventKind.NPC_SPAWNED] * 300 + [EventKind.ZONE_STATE_CHANGED, EventKind.WEATHER_CHANGED],
                                 kinds[:302])
                self.assertLessEqual(max(peer.sizes), 256)
                sequences = [e["Sequence"] for e in peer.events]
                self.assertEqual(list(range(sequences[0], sequences[0] + len(sequences))), sequences)

    def test_reconnect_sends_what_changed_while_away(self):
        npc = self.listen()
        peer = Peer(npc)
        peer.step(5)
        npc.submit(Event(EventKind.PLAYER_PROXIMITY, 100, player=7, amount=10, code=0))
        peer.step()
        peer.drop()
        npc.submit(Event(EventKind.NPC_TRANSFORM, 100, position=Position(12, 0, 34)))
        npc.submit(Event(EventKind.PLAYER_PROXIMITY, 100, player=7, amount=900, code=1))
        npc.submit(Event(EventKind.NPC_DESPAWNED, 101))
        again = Peer(npc)
        again.step(5)
        self.assertEqual([(100, 12.0, 34.0, 0)],   # 길 위의 NPC 에 장소를 실으면 NPC 서버가 그 장소로 옮긴다
                         [(e["Npc"], e["PosX"], e["PosZ"], e["Poi"]) for e in again.of(EventKind.NPC_SPAWNED)])
        self.assertEqual([1], [e["Code"] for e in again.of(EventKind.PLAYER_PROXIMITY)])
        self.assertGreater(again.events[0]["Sequence"], peer.events[-1]["Sequence"])

    def test_late_reply_does_not_finish_the_new_command(self):
        npc = self.listen()
        peer = Peer(npc)
        peer.step(5)
        old = peer.command(1)
        peer.drop()
        again = Peer(npc)
        again.step(5)
        fresh = again.command(1, CommandKind.INTERACT)
        npc.submit(reply.succeeded(old, Position(2, 0, 0)))
        again.step()
        self.assertEqual([], [e for e in again.events if e["Correlation"]])
        npc.submit(reply.succeeded(fresh, Position(3, 0, 4)))
        again.step()
        self.assertEqual([2.0, 3.0], [e["PosX"] for e in again.of(EventKind.NPC_TRANSFORM)])
        self.assertEqual([(EventKind.NPC_ACTION_COMPLETED, 1)],
                         [(e["Kind"], e["Correlation"]) for e in again.events if e["Correlation"]])
        self.assertEqual(0, npc.pending)

    def test_second_server_is_turned_away(self):
        npc = self.listen()
        peer = Peer(npc)
        peer.step(5)
        with mock.patch.object(link, "HOLD_SECONDS", -1.0):
            self.assertEqual(wire.KIND_BYE, Peer(npc).first)
        self.assertTrue(npc.connected)

    def test_secret_rejects_a_wrong_tag_and_a_downgraded_ack(self):
        for name, options, joined in (
                ("same", {"secret": b"k" * 32}, True), ("other", {"secret": b"x" * 32}, False), ("v1", {"ack_version": 1}, False)):
            with self.subTest(name):
                npc = self.listen(secret=b"k" * 32)
                peer = Peer(npc, **options)
                while not npc.stats.session and not npc.stats.last_reject:
                    npc._pump()
                self.assertEqual((joined, 0 if joined else 6), (npc.stats.session == 1, npc.stats.last_reject))
                peer.sock.close()

    def test_open_address_needs_a_secret(self):
        with self.assertRaisesRegex(ValueError, link.SECRET_VARIABLE):
            Sidecar(bundle(), host="0.0.0.0", port=0)


if __name__ == "__main__":
    unittest.main()
