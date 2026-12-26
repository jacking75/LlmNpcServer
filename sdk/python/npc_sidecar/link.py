"""게임서버가 여는 NPC 연결. 스레드를 만들지 않는다 — 소켓은 틱마다 논블로킹으로 돌본다."""

from __future__ import annotations

import hmac
import ipaddress
import os
import secrets
import socket
import ssl
import struct
import time
from collections import deque
from dataclasses import dataclass, replace
from hashlib import sha256

from . import npc_wire as wire
from .bundle import Bundle
from .model import Command, CommandKind, Event, EventKind, Position, progress_of, success_of
from .world import Actor, World

SECRET_VARIABLE = "NPC_LINK_SECRET"
MAX_EVENTS_PER_FRAME = 256
RESYNC_ALIGNMENT = 5          # 근접 판정 주기. 이 경계에서 다시 맞추면 다음 판정과 겹치지 않는다
MAX_TICK_FILL = 600
MAX_OUTBOUND = 8 << 20        # 이만큼 밀리면 상대가 못 따라오는 것이다
MAX_HANDSHAKES = 8
HOLD_SECONDS = 4.0            # 상대가 말없이 사라졌다가 다시 붙을 때, 옛 접속이 끊긴 것을 알아챌 때까지 기다린다

FEATURE_AUTH = 1 << 0
FEATURES = (1 << 1) | (1 << 2) | (1 << 4) | (1 << 5)   # 전역 번호 · 확장 슬롯 · 적대 · 세션 epoch
FEATURE_DYNAMIC_ROSTER = 1 << 3
FEATURE_EXT_SLOTS = 1 << 2

BYE_SHUTDOWN, BYE_PROTOCOL, BYE_REJECTED, BYE_TIMEOUT = range(4)

REJECTS = {
    1: "와이어 버전이 맞지 않거나 NPC 서버가 아닌 상대다(ProtocolVersion)",
    2: "세계가 다르다(MasterDataMismatch). NPC 서버가 읽는 폴더에서 번들을 다시 뽑는다: npc export link-bundle",
    3: "NPC 목록이 다르다(RosterMismatch). 번들을 뽑을 때의 --npcs · --zone · --shard · --dynamic-roster 를 NPC 서버와 같게 한다",
    4: "배속이 다르다(TimeScaleMismatch). time_scale 과 NPC 서버의 --time-scale 을 같게 한다",
    5: "계약 주 버전이 다르다(ContractMismatch). SDK 와 NPC 서버의 버전을 맞춘다",
    6: f"인증이 맞지 않는다(AuthFailed). 양쪽의 {SECRET_VARIABLE} 가 같은지, 한쪽만 켜지 않았는지 본다",
    7: "맡은 샤드가 다르다(ShardMismatch). 번들의 --shard 와 NPC 서버의 --shard 를 같게 한다",
}


def secret_from_environment() -> bytes:
    """환경변수 ``NPC_LINK_SECRET`` 의 hex 64자를 읽는다. 없으면 빈 바이트다."""
    text = os.environ.get(SECRET_VARIABLE, "").strip()
    try:
        secret = bytes.fromhex(text)
    except ValueError:
        secret = b"?"
    if text and len(secret) != 32:
        raise ValueError(f"{SECRET_VARIABLE} 는 hex 64자여야 한다")
    return secret


@dataclass
class Stats:
    """링크의 누계. 운영 화면과 로그가 읽는다."""

    session: int = 0
    protocol_version: int = 0
    events_sent: int = 0
    frames_sent: int = 0
    events_offline: int = 0
    commands_received: int = 0
    commands_stale: int = 0
    replies_discarded: int = 0
    connections_rejected: int = 0
    handshakes_failed: int = 0
    warnings: int = 0
    last_reject: int = 0


def hello_auth(secret: bytes, hello: tuple) -> bytes:
    """``Hello`` 의 태그. 필드를 빅엔디언으로 이어 붙인 것에 HMAC-SHA256 을 건다."""
    return hmac.new(secret, struct.pack(">2I2HQ3Iq2HQI", *hello[:13]) + struct.pack(">14Q", *hello[13:27]), sha256).digest()


def ack_auth(secret: bytes, ack: tuple, nonce: tuple[int, int]) -> bytes:
    """``HelloAck`` 의 태그. 우리가 보낸 논스가 들어가므로 옛 답을 다시 쓸 수 없다."""
    fields = struct.pack(">I2HQ2I2B", *ack[:6], ack[22], ack[23])
    return hmac.new(secret, fields + struct.pack(">12Q2Q", *ack[6:18], *nonce), sha256).digest()


class _Session:
    """접속 하나. 핸드셰이크가 끝나면 ``number`` 가 붙는다."""

    def __init__(self, sock: socket.socket):
        self.sock = sock
        self.arrived = time.monotonic()
        self.deadline = self.arrived + 5
        self.tls_done = not isinstance(sock, ssl.SSLSocket)
        self.greeted = False
        self.number = 0
        self.version = 0
        self.ext_slots = False
        self.nonce = (0, 0)
        self.inbound = bytearray()
        self.outbound = bytearray()
        self.last_received = time.monotonic()
        self.next_beat = 0.0
        self.open = True
        self.peer_bye: int | None = None

    def handshake_tls(self) -> None:
        try:
            self.sock.do_handshake()
            self.tls_done = True
        except (ssl.SSLWantReadError, ssl.SSLWantWriteError):
            pass

    def receive(self) -> None:
        while True:
            try:
                part = self.sock.recv(65536)
            except (BlockingIOError, ssl.SSLWantReadError, ssl.SSLWantWriteError):
                return
            if not part:
                raise ConnectionError("상대가 연결을 닫았다")
            self.inbound += part
            self.last_received = time.monotonic()

    def flush(self) -> None:
        while self.outbound:
            try:
                sent = self.sock.send(self.outbound)
            except (BlockingIOError, ssl.SSLWantReadError, ssl.SSLWantWriteError):
                return
            del self.outbound[:sent]

    def frames(self):
        while (frame := wire.read_frame(self.inbound)) is not None:
            kind, version, payload, rest = frame
            self.inbound[:] = rest
            yield kind, version, payload

    def close(self, bye: int | None) -> None:
        if not self.open:
            return
        self.open = False
        try:
            if bye is not None and self.tls_done:
                self.outbound += wire.write_frame(wire.KIND_BYE, 1, struct.pack(wire.BYE_FORMAT, bye))
                self.flush()
        except OSError:
            pass   # 상대가 먼저 끊었다. 알리는 것은 최선 노력이다
        finally:
            self.sock.close()


class Sidecar:
    """따로 떠 있는 ``npc-server --link tcp`` 가 여기에 붙는다. 한 스레드에서만 쓴다.

    핸드셰이크·버전 협상·인증·시퀀스·상관 번호·프레임 나누기·하트비트·재접속을 맡는다.
    다시 붙으면 NPC 와 존의 지금 상태를 알아서 다시 보낸다.
    ``read_commands`` 나 ``publish_tick`` 을 3초 넘게 부르지 않으면 상대가 끊긴 것으로 본다.
    """

    def __init__(self, bundle: Bundle, *, time_scale: int = 60, host: str = "127.0.0.1", port: int = 7010,
                 max_protocol: int = 2, secret: bytes = b"", tls: ssl.SSLContext | None = None,
                 start_tick: int = 0, on_warning=None, on_connected=None, on_disconnected=None):
        """듣기 시작한다. NPC 서버가 아직 없어도 된다.

        :param time_scale: 게임 시간의 배속. NPC 서버의 ``--time-scale`` 과 같아야 붙는다.
        :param host: 듣는 주소. 기본은 같은 기계에서만 붙는다. 밖으로 열려면 ``secret`` 이 있어야 한다.
        :param port: 0 이면 빈 포트를 고르고 ``Sidecar.port`` 에 알려 준다.
        :param secret: 상호 인증 비밀 32바이트. ``secret_from_environment()`` 로 읽는다.
        :param tls: 서버용 ``ssl.SSLContext``. ``verify_mode=CERT_REQUIRED`` 면 mTLS 다.
        :param start_tick: 게임서버를 다시 띄울 때 저장해 둔 틱. NPC 서버의 시계는 되감기지 않는다.
        """
        if time_scale < 1 or start_tick < 0 or max_protocol not in (1, 2):
            raise ValueError("time_scale 은 1 이상, start_tick 은 0 이상, max_protocol 은 1 또는 2 다")
        if secret and len(secret) != 32:
            raise ValueError("secret 은 32바이트다")
        if secret and max_protocol < 2:
            raise ValueError("와이어 v1 에는 인증이 없다. secret 을 쓰려면 max_protocol 을 2 로 둔다")
        if not secret and not _is_loopback(host):
            raise ValueError(f"{host} 로 열려면 링크 비밀이 있어야 한다. 비밀 없이 열면 포트에 닿는 누구나 NPC 를 조종한다. "
                             f"환경변수 {SECRET_VARIABLE} 를 양쪽에 같은 값으로 넣고 secret_from_environment() 로 읽는다")
        self.bundle = bundle
        self.time_scale = time_scale
        self.stats = Stats()
        self.now = start_tick
        self.resynced_at = start_tick - RESYNC_ALIGNMENT   # 켜져 있던 근접을 다시 알린 틱
        self._max_protocol = max_protocol
        self._secret = secret
        self._tls = tls
        self._on_warning = on_warning or (lambda text: None)
        self._on_connected = on_connected or (lambda: None)
        self._on_disconnected = on_disconnected or (lambda: None)
        self._world = World(bundle)
        # 다시 떠도 시퀀스가 뒤로 가지 않게 시각에서 시작한다. NPC 서버는 본 번호 이하를 중복으로 버린다.
        self._epoch = int(time.time())
        self._sequence = self._epoch * 1_000_000
        self._time_of_day = bundle.time_of_day(bundle.minute_of_day(start_tick, time_scale))
        self._active: _Session | None = None
        self._ready: _Session | None = None
        self._joining: list[_Session] = []
        self._staged: list[Event] = []
        self._commands: deque[Command] = deque()
        self._pending: dict[int, tuple[int, int, int, bool]] = {}
        self._alias = 0x8000_0000
        self._listener = socket.create_server((host, port), backlog=8)
        self._listener.setblocking(False)
        self.port: int = self._listener.getsockname()[1]

    # ------------------------------------------------------------ 게임이 부르는 것

    @property
    def connected(self) -> bool:
        return self._active is not None and self._active.open

    @property
    def pending(self) -> int:
        """읽었지만 아직 답하지 않은 명령 수. 계속 늘면 답을 빠뜨리는 명령이 있다."""
        return len(self._pending)

    def actors(self) -> list[Actor]:
        """사라진 것까지 전부. 순서는 바뀌지 않고 뒤에만 붙는다."""
        return list(self._world.actors.values())

    def spawned(self) -> list[Actor]:
        """세계에 있는 NPC 와 게임이 마지막으로 알린 위치."""
        return [a for a in self._world.actors.values() if a.alive]

    def position_of(self, npc: int) -> Position:
        return self._world.actors[npc].position

    def is_spawned(self, npc: int) -> bool:
        actor = self._world.actors.get(npc)
        return actor is not None and actor.alive

    def read_commands(self) -> list[Command]:
        """받은 명령을 전부 꺼낸다. 명령마다 결과를 돌려준다."""
        self._pump()
        if self._active is None:
            return []   # 새 세션의 명령은 재동기화를 보낸 뒤에 준다
        commands = [self._track(c) for c in self._commands]
        self._commands.clear()
        return commands

    def submit(self, event: Event) -> None:
        """사건 하나를 넣는다. 다음 ``publish_tick`` 이 한꺼번에 보낸다."""
        if event.kind == EventKind.TICK_SYNC:
            raise ValueError("TICK_SYNC 는 직접 넣지 않는다. publish_tick 을 부른다")
        if (event.kind == EventKind.NPC_ACTION_COMPLETED and event.position != Position()
                and self.is_spawned(event.npc) and event.position != self.position_of(event.npc)):
            # 완료 이벤트의 위치는 NPC 서버가 읽지 않는다. 장소가 아닌 곳으로 걸어간 결과를 따로 알린다.
            self.submit(Event(EventKind.NPC_TRANSFORM, event.npc, position=event.position, instance=event.instance))
        staged: Event | None = event
        if event.correlation:
            staged = self._resolve(event)
        if problem := self._world.apply(event, self.now):
            self._warn(problem)
        if staged is None:
            return
        if self._active is None:
            self.stats.events_offline += 1
        else:
            self._staged.append(staged)

    def publish_tick(self, tick: int) -> None:
        """틱 하나를 알린다. 0.1초마다 한 번, 그 틱의 사건을 전부 넣은 뒤에 부른다."""
        if tick <= self.now:
            raise ValueError(f"틱이 되감겼다: {self.now} 다음에 {tick}. NPC 서버의 시계는 뒤로 가지 않는다")
        time_of_day = self.bundle.time_of_day(self.bundle.minute_of_day(tick, self.time_scale))
        if self._active is not None:
            if tick - self.now > MAX_TICK_FILL:
                self._warn(f"틱이 {self.now} 에서 {tick} 로 건너뛰었다. 0.1초마다 하나씩 알린다")
            # TICK_SYNC 는 매 틱 나가는 것이 규약이다. 게임이 거른 틱을 메운다.
            batch = [Event(EventKind.TICK_SYNC, occurred_at=t)
                     for t in range(max(self.now + 1, tick - MAX_TICK_FILL), tick)]
            batch += self._staged
            if time_of_day != self._time_of_day:
                batch.append(Event(EventKind.GAME_TIME_CHANGED, code=time_of_day))
            batch.append(Event(EventKind.TICK_SYNC, occurred_at=tick))
            self._send(batch, tick)
        self._staged.clear()
        self._time_of_day = time_of_day
        self.now = tick
        self._pump()
        if self._active is None and self._ready is not None and tick % RESYNC_ALIGNMENT == 0:
            self._activate(tick)

    def close(self) -> None:
        """끝낸다고 알리고 닫는다."""
        for session in [*self._joining, self._ready, self._active]:
            if session is not None:
                session.close(BYE_SHUTDOWN)
        self._joining, self._ready, self._active = [], None, None
        self._listener.close()

    def __enter__(self) -> "Sidecar":
        return self

    def __exit__(self, *_) -> None:
        self.close()

    # ------------------------------------------------------------ 세션

    def _activate(self, tick: int) -> None:
        self._active, self._ready = self._ready, None
        self.resynced_at = tick
        self._send(self._world.resync(), tick)
        # 켜져 있던 상태는 나눠 보낸다. 한 프레임에 몰면 "모아 두었다 쏟는다" 로 읽힌다.
        still = self._world.resync_open()
        size = max(31, len(still) // 16 + 1)
        for start in range(0, len(still), size):
            self._send(still[start:start + size], tick)
        self._send([Event(EventKind.TICK_SYNC, occurred_at=tick)], tick)
        if self._active is not None:
            self._on_connected()

    def _send(self, events: list[Event], tick: int) -> None:
        session = self._active
        if session is None:
            return
        version = 2 if session.ext_slots else 1
        for start in range(0, len(events), MAX_EVENTS_PER_FRAME):
            batch = events[start:start + MAX_EVENTS_PER_FRAME]
            payload = bytearray(struct.pack("<i", len(batch)))
            for event in batch:
                self._sequence += 1
                payload += _encode(event, self._sequence, event.occurred_at or tick, version)
            session.outbound += wire.write_frame(wire.KIND_EVENT_BATCH, version, bytes(payload))
            self.stats.events_sent += len(batch)
            self.stats.frames_sent += 1
        if len(session.outbound) > MAX_OUTBOUND:
            # 사건은 하나도 빠뜨리지 않거나, 못 하면 처음부터 다시 맞춘다.
            self._warn("NPC 서버가 못 따라온다. 연결을 끊고 다시 맞춘다")
            session.close(BYE_TIMEOUT)
            self._end(session)

    def _end(self, session: _Session) -> None:
        self.stats.commands_stale += len(self._commands)   # 뒤늦은 명령은 NPC 를 과거로 되돌린다
        self._commands.clear()
        if session is self._active:
            self._active = None
            self._staged.clear()
            self._world.end_session(session.peer_bye == BYE_SHUTDOWN, self.now)
            self._on_disconnected()
        if session is self._ready:
            self._ready = None

    def _pump(self) -> None:
        # 옛 접속이 끊긴 것을 먼저 안다. 순서가 바뀌면 다시 붙으러 온 상대를 둘째로 보고 돌려보낸다.
        for session in (self._ready, self._active):
            if session is not None:
                self._guard(session, self._serve)
                if not session.open:
                    self._end(session)
        self._accept()
        for session in list(self._joining):
            if session.open:
                self._guard(session, self._join)
            if not session.open:
                self._joining.remove(session)

    def _guard(self, session: _Session, step) -> None:
        try:
            step(session)
        except (OSError, ValueError, struct.error) as error:   # ssl.SSLError 는 OSError 다
            broken = isinstance(error, (ValueError, struct.error))
            session.close(BYE_PROTOCOL if broken else None)
            if not session.number:
                self.stats.handshakes_failed += 1
                self._warn(f"접속이 핸드셰이크 전에 끊겼다: {error}")

    def _accept(self) -> None:
        while True:
            try:
                sock, _ = self._listener.accept()
            except OSError:
                return   # 기다리는 상대가 없다(BlockingIOError)거나 받는 도중에 끊었다
            try:
                sock.setblocking(False)
                sock.setsockopt(socket.IPPROTO_TCP, socket.TCP_NODELAY, 1)
                if self._tls is not None:
                    sock = self._tls.wrap_socket(sock, server_side=True, do_handshake_on_connect=False)
            except OSError:
                sock.close()
                continue
            session = _Session(sock)
            self._joining.append(session)
            if len(self._joining) > MAX_HANDSHAKES:
                self._turn_away(session)

    def _turn_away(self, session: _Session) -> None:
        self.stats.connections_rejected += 1
        session.close(BYE_REJECTED)

    def _join(self, session: _Session) -> None:
        now = time.monotonic()
        if self._active is not None or self._ready is not None:
            if now > session.arrived + HOLD_SECONDS:
                self._turn_away(session)   # 둘이 붙으면 같은 NPC 를 둘이 조종한다
            session.deadline = now + 5
            return
        if now > session.deadline:
            raise ConnectionError("핸드셰이크 제한 시간을 넘었다")
        if not session.tls_done:
            session.handshake_tls()
            if not session.tls_done:
                return
        if not session.greeted:
            session.outbound += self._hello(session)
            session.greeted = True
        session.flush()
        session.receive()
        for kind, version, payload in session.frames():
            reject = self._judge(session, version, payload) if kind == wire.KIND_HELLO_ACK else 1
            if reject:
                self.stats.last_reject = reject
                self.stats.handshakes_failed += 1
                self._warn(f"NPC 서버가 붙지 못했다 — {REJECTS.get(reject, reject)}")
                session.close(BYE_REJECTED)
                return
            self.stats.session += 1
            self.stats.last_reject = 0
            self.stats.protocol_version = session.version
            session.number = self.stats.session
            session.last_received = time.monotonic()
            self._joining.remove(session)
            self._ready = session
            break

    def _serve(self, session: _Session) -> None:
        now = time.monotonic()
        if now >= session.next_beat:
            session.outbound += wire.write_frame(
                wire.KIND_HEARTBEAT, 1, struct.pack(wire.HEARTBEAT_FORMAT, self.now, self._sequence))
            session.next_beat = now + 1
        session.flush()
        try:
            session.receive()
        finally:
            for kind, version, payload in session.frames():
                if kind == wire.KIND_COMMAND_BATCH:
                    for item in wire.read_command_batch(payload, version) or []:
                        self.stats.commands_received += 1
                        self._commands.append(_command(item))
                elif kind == wire.KIND_BYE:
                    session.peer_bye = payload[0] if payload else BYE_PROTOCOL
                    session.close(None)
        if now - session.last_received > 3:
            session.close(BYE_TIMEOUT)

    # ------------------------------------------------------------ 핸드셰이크

    def _hello(self, session: _Session) -> bytes:
        b = self.bundle
        if self._max_protocol < 2:
            return wire.write_frame(wire.KIND_HELLO, 1, struct.pack(
                wire.HELLO_FORMAT, 1, b.tick_rate, self.time_scale, len(b.npcs), self.now, *b.content, *b.roster_hash))
        features = FEATURES | (FEATURE_AUTH if self._secret else 0) | (
            FEATURE_DYNAMIC_ROSTER if b.dynamic_roster else 0)
        if self._secret:
            session.nonce = (secrets.randbits(64), secrets.randbits(64))
        # 인증을 켰으면 인증이 없는 v1 로 내려가지 않는다.
        hello = (2, 2 if self._secret else 1, *b.contract, features, b.tick_rate, self.time_scale, len(b.npcs),
                 self.now, b.minute_of_day(self.now, self.time_scale), b.shard, b.zone_mask, self._epoch,
                 *b.structural, *b.content, *b.roster_hash, *session.nonce)
        tag = struct.unpack(">4Q", hello_auth(self._secret, hello)) if self._secret else (0, 0, 0, 0)
        return wire.write_frame(wire.KIND_HELLO, 2, struct.pack(wire.HELLO_V2_FORMAT, *hello, *tag))

    def _judge(self, session: _Session, version: int, payload: bytes) -> int:
        """HelloAck 를 판정한다. 0 이면 받아들인 것이다."""
        if version >= 2:
            ack = struct.unpack(wire.HELLO_ACK_V2_FORMAT, payload)
            if ack[22] != 1:
                return ack[23] or 1
            if self._secret and not hmac.compare_digest(
                    ack_auth(self._secret, ack, session.nonce), struct.pack(">4Q", *ack[18:22])):
                return 6
            session.version, session.ext_slots = ack[0], bool(ack[3] & FEATURE_EXT_SLOTS)
            if ack[24]:
                self._warn("NPC 서버가 다른 내용의 세계를 읽고 있다. 번호는 같아서 붙었다. 번들을 다시 뽑아 맞춘다")
            return 0
        ack = struct.unpack(wire.HELLO_ACK_FORMAT, payload)
        if ack[-2] != 1:
            return ack[-1] or 1
        if self._secret:
            return 6   # v1 답에는 태그가 없다. 받아 주면 "v1 인 척" 하는 상대가 인증을 건너뛴다
        session.version = 1
        return 0

    # ------------------------------------------------------------ 상관 번호

    def _track(self, command: Command) -> Command:
        """NPC 서버가 다시 뜨면 번호가 1부터 다시 나온다. 지난 세션의 것과 겹칠 때만 바꿔 준다."""
        if not command.correlation:
            return command
        token, session = command.correlation, self.stats.session
        while token in self._pending and self._pending[token][1] != session:
            token = self._alias
            self._alias += 1
        self._pending[token] = (command.correlation, session, command.kind, command.target_poi != 0)
        if len(self._pending) > max(16384, 4 * len(self.bundle.npcs)):
            del self._pending[next(iter(self._pending))]   # 끝내 답하지 않은 것. NPC 서버는 이미 넘어갔다
        return command.with_correlation(token)

    def _resolve(self, event: Event) -> Event | None:
        """답의 번호를 되돌린다. 받을 명령이 사라졌으면 세계의 사실만 남긴다."""
        pending = self._pending.get(event.correlation)
        if pending is not None:
            number, session, kind, to_poi = pending
            if event.kind != progress_of(kind):
                del self._pending[event.correlation]
                if event.kind not in (EventKind.NPC_ACTION_FAILED, success_of(kind, to_poi)):
                    self._warn(f"{_name(CommandKind, kind)} 명령에 {_name(EventKind, event.kind)} 로 답했다. "
                               "reply.succeeded 가 맞는 종류를 고른다")
            if session == self.stats.session and self._active is not None:
                return event if number == event.correlation else replace(event, correlation=number)
        self.stats.replies_discarded += 1
        if event.kind == EventKind.NPC_ARRIVED and event.position != Position():
            return Event(EventKind.NPC_TRANSFORM, event.npc, position=event.position, instance=event.instance)
        if event.kind in (EventKind.NPC_TRANSFORM, EventKind.NPC_SPAWNED, EventKind.NPC_DESPAWNED):
            return replace(event, correlation=0)
        return None

    def _warn(self, text: str) -> None:
        self.stats.warnings += 1
        self._on_warning(text)


def _name(kinds, value: int) -> str:
    return kinds(value).name if value in kinds._value2member_map_ else str(value)


def _is_loopback(host: str) -> bool:
    if host == "localhost":
        return True
    try:
        return ipaddress.ip_address(host).is_loopback
    except ValueError:
        return False


def _command(f: dict) -> Command:
    return Command(
        f["Kind"], f["Npc"], f["Correlation"], f["IssuedAt"], f["Priority"], f["TargetNpc"], f["TargetPlayer"],
        f["TargetPoi"], Position(f["PosX"], f["PosY"], f["PosZ"]), f["Item"], f["Amount"], f["Animation"],
        f["Dialogue"], f["Archetype"], f["Zone"], f["Visual"], f["Flags"], f.get("Instance", 0), f.get("Faction", 0))


def _encode(e: Event, sequence: int, tick: int, version: int) -> bytes:
    head = (sequence, tick, e.npc, e.other_npc, e.player, e.amount, e.correlation, *e.position, e.heading)
    if version >= 2:
        return struct.pack(wire.EVENT_V2_FORMAT, *head, 0, 0, 0, e.poi, e.zone, e.item, e.instance, e.faction,
                           e.hp, e.stamina, e.kind, e.code)
    return struct.pack(wire.EVENT_V1_FORMAT, *head, e.poi, e.zone, e.item, e.hp, e.stamina, e.kind, e.code)
