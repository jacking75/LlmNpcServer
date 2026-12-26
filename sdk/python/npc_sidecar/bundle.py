"""연동 번들. ``npc export link-bundle`` 이 만든 JSON 이다. 해시와 번호를 다시 계산하지 않는다."""

from __future__ import annotations

import json
from dataclasses import dataclass
from pathlib import Path

from .model import Position


class BundleError(ValueError):
    """번들이 아니거나 이 SDK 가 모르는 형식이다."""


@dataclass(frozen=True, slots=True)
class Npc:
    id: int
    name: str
    archetype: int
    zone: int
    home: int
    workplace: int
    spawn: Position
    faction: int
    instance: int


@dataclass(frozen=True, slots=True)
class Poi:
    id: int
    name: str
    zone: int
    type: str
    position: Position
    capacity: int


@dataclass(frozen=True, slots=True)
class Zone:
    id: int
    name: str
    region_state: int
    climate: int


@dataclass(frozen=True, slots=True)
class Recipe:
    item: int
    seconds: int
    inputs: tuple[tuple[int, int], ...]
    outputs: tuple[tuple[int, int], ...]


def _position(value: dict) -> Position:
    return Position(value["x"], value["y"], value["z"])


def _words(text: str) -> tuple[int, ...]:
    """SHA-256 을 와이어가 싣는 64비트 네 단어로 가른다."""
    value = text.removeprefix("sha256:")
    if len(value) != 64:
        raise BundleError("번들의 해시가 SHA-256 hex 64자가 아니다")
    return tuple(int(value[i:i + 16], 16) for i in range(0, 64, 16))


class Bundle:
    """NPC 목록과 이름 ↔ 번호 표, 핸드셰이크에 실을 해시."""

    VERSION = 1

    def __init__(self, root: dict):
        try:
            if root["bundle_version"] != self.VERSION:
                raise BundleError(f"번들 형식 {root['bundle_version']} 을 모른다. 이 SDK 는 {self.VERSION} 을 읽는다")
            self.contract = (root["contract"]["major"], root["contract"]["minor"])
            self.tick_rate: int = root["tick_rate_hz"]
            hashes, roster, clock = root["hashes"], root["roster"], root["time"]
            self.structural = _words(hashes["structural"])
            self.content = _words(hashes["content"])
            self.roster_hash = _words(hashes["roster"])
            self.shard: int = roster["shard"]
            self.zone_mask: int = roster["zone_mask"]
            self.dynamic_roster: bool = roster["dynamic"]
            self.start_game_hour: int = clock["start_game_hour"]
            self._hours = [tuple(span) for span in clock["time_of_day_hours"].values()]
            self.npcs = tuple(
                Npc(n["npc_id"], n.get("name", ""), n["archetype"], n["zone"], n["home_poi"], n["work_poi"],
                    _position(n["spawn"]), n["faction"], n["instance"])
                for n in roster["npcs"])
            self.pois = {p["code"]: Poi(p["code"], p["id"], p["zone"], p["type"], _position(p["pos"]), p["capacity"])
                         for p in root["pois"]}
            self.zones = {z["code"]: Zone(z["code"], z["id"], z["default_region_state"], z["default_climate"])
                          for z in root["zones"]}
            self.items = {i["code"]: i["id"] for i in root["items"]}
            self.archetypes = {a["code"]: a["id"] for a in root["archetypes"]}
            self.recipes = {
                r["item"]: Recipe(
                    r["item"], r["duration_s"],
                    tuple((s["item"], s["count"]) for s in r["inputs"]),
                    tuple((s["item"], s["count"]) for s in r["outputs"]))
                for r in root["recipes"] if r["item"]}
        except (KeyError, TypeError) as error:
            raise BundleError(f"연동 번들로 읽을 수 없다. npc export link-bundle 이 만든 파일인지 본다: {error}") from error
        self._codes = {
            "npc": {n.name: n.id for n in self.npcs if n.name},
            "poi": {p.name: p.id for p in self.pois.values()},
            "zone": {z.name: z.id for z in self.zones.values()},
            "item": {name: code for code, name in self.items.items()},
            "archetype": {name: code for code, name in self.archetypes.items()},
        }

    @classmethod
    def load(cls, path: str | Path) -> "Bundle":
        try:
            return cls(json.loads(Path(path).read_text(encoding="utf-8")))
        except json.JSONDecodeError as error:
            raise BundleError(f"{path} 이 JSON 이 아니다: {error}") from error

    def code(self, table: str, name: str) -> int:
        """이름으로 번호를 찾는다. ``table`` 은 npc · poi · zone · item · archetype 이다."""
        codes = self._codes[table]
        if name not in codes:
            raise KeyError(f"번들에 {table} '{name}' 이 없다. 있는 것의 예: {', '.join(sorted(codes)[:5])}")
        return codes[name]

    def minute_of_day(self, tick: int, time_scale: int) -> int:
        """그 틱의 게임 시각(하루의 몇 분째)."""
        return (self.start_game_hour * 3600 + tick * time_scale // self.tick_rate) // 60 % 1440

    def time_of_day(self, minute: int) -> int:
        """하루의 그 분이 어느 시간대인가. GAME_TIME_CHANGED 의 code 다."""
        hour = minute // 60
        for code, (start, end) in enumerate(self._hours):
            if (start <= hour < end) if start <= end else (hour >= start or hour < end):
                return code
        raise BundleError(f"번들의 시간대 표에 {hour}시가 없다")
