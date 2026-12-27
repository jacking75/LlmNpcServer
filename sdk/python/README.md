# npc-sidecar — 파이썬 SDK

파이썬 게임서버를 `npc-server` 에 잇는다. Python 3.10 이상, 표준 라이브러리만 쓴다.

```python
from npc_sidecar import Bundle, FailReason, CommandKind, Sidecar, TickPacer, reply

bundle = Bundle.load("bundle.json")
npc, pacer = Sidecar(bundle, time_scale=60, on_warning=print), TickPacer()

while True:
    tick = pacer.wait()                                  # 0.1초마다
    for command in npc.read_commands():
        if command.kind == CommandKind.MOVE_TO and command.target_poi:
            npc.submit(reply.succeeded(command, bundle.pois[command.target_poi].position))
        else:
            npc.submit(reply.failed(command, FailReason.REJECTED))
    npc.publish_tick(tick)                               # 사건을 다 넣은 뒤 마지막에
```

설치하지 않고 `sdk/python` 을 `PYTHONPATH` 에 넣어도 되고, `pip install ./sdk/python` 으로 넣어도 된다.
번들은 `npc world export-link <세계 폴더>` 가 만든다. NPC 서버의 설정도 같이 만들어 NPC 수·존·배속이 어긋나지 않는다.

근접·전투·거절·재시작까지 다루는 예제는 [samples/sidecar_python](../../samples/sidecar_python/README.md) 이다.

## 지킬 것

- 읽은 명령에는 **전부 답한다.** 오래 걸리는 일은 명령을 들고 있다가 끝났을 때 답한다. `npc.pending` 이 계속 늘면 빠뜨린 것이다.
- 답은 `reply` 로 만든다. 명령마다 맞는 사건 종류가 다르고 그것을 여기가 안다.
- 한 스레드에서만 쓴다. `read_commands` 나 `publish_tick` 을 3초 넘게 부르지 않으면 끊긴다.
- `on_warning` 을 꼭 연결한다. 붙지 못한 이유와 고칠 곳이 거기로 온다.

NPC 서버가 껐다 켜지면 SDK 가 지금 상태를 다시 맞춘다. 게임이 할 일은 없다.

## 있는 것

| 이름 | 하는 일 |
|---|---|
| `Bundle` | NPC·존·장소·생산법의 번호, 이름, 위치 |
| `Sidecar` | 연결. `position_of` · `is_spawned` 로 지금 상태를 준다 |
| `ProximityTracker` | 플레이어가 200m 안에 오고 220m 밖으로 나가는 것을 재서 알린다 |
| `TickPacer` | 0.1초마다 틱을 센다. 밀리면 밀린 만큼 이어서 준다 |

## 다른 기계에 둘 때

`host` 를 바꾸면 비밀이 있어야 열린다. 양쪽에 환경변수 `NPC_LINK_SECRET`(hex 64자)를 같은 값으로 넣고
`secret=secret_from_environment()` 를 준다. NPC 서버에는 `--require-link-auth` 를 준다.
망을 믿을 수 없으면 `tls=` 에 서버용 `ssl.SSLContext` 를 준다.

## 시험

```powershell
python -m unittest discover -s sdk/python/tests
```

`npc_sidecar/npc_wire.py` 는 `docs/schema/wire/reference/npc_wire.py` 의 사본이다. 원본을 고치고 복사한다.
