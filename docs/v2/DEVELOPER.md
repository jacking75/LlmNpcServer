# 게임에 붙이기

> 상태: **초안.** SDK 를 구현하는 중이다. 코드는 실제로 빌드되는 샘플에서 옮긴 뒤 초안 표시를 뗀다.

| 내 게임 | 쓰는 것 | 권한 |
|---|---|---|
| C#(.NET 10) 게임이고 NPC 가 같은 프로세스에서 돌아도 된다 | `Npc.Sdk` | 게임이 시각과 결과를 갖는다 |
| 게임서버가 따로 있다 (C++ · Python · C# …) | `Npc.Sdk.Sidecar` 또는 `sdk/` 의 언어별 SDK 와 `npc-server` | 게임서버가 시각과 결과를 갖는다 |
| 게임 없이 세계만 돌려 본다 | `npc world run` | 세계가 갖는다 |

세 경우 모두 지킬 것은 같다.

1. 명령을 받으면 **게임이 판정하고** 결과를 사건으로 돌려준다. 돌려주지 않으면 시간 초과로 실패 처리된다.
2. 사건을 먼저 넣고 틱을 나중에 알린다.
3. 명령은 사라질 수 있다고 가정한다. 엔진이 알아서 다음 행동으로 넘어간다.

## 게임서버가 따로 있을 때 — C#

`npc-server` 가 게임서버에 붙는다. 게임서버는 `Npc.Sdk.Sidecar` 로 그 연결을 연다.

```csharp
await using NpcSidecar npc = NpcSidecar.Listen(new SidecarOptions { Bundle = WorldBundle.Load("bundle.json") });

// 게임 루프에서 0.1초마다
while (npc.TryReadCommands(buffer, out int count)) { /* 게임이 판정한다 */ }
npc.Submit(CommandReply.Succeeded(in command, position));
npc.PublishTick(tick);
```

번들은 `npc export link-bundle` 이 만든다. 배속(`TimeScale`)은 NPC 서버의 `--time-scale` 과 같게 둔다.
실행되는 예제와 다른 기계에 둘 때의 설정은 [samples/sidecar_csharp](../../samples/sidecar_csharp/README.md) 에 있다.

## 게임서버가 따로 있을 때 — Python · C++

쓰는 순서는 같다. 명령을 읽고, 답하고, 틱을 알린다.

| 언어 | 읽기 | 답하기 | 틱 | 시작하는 곳 |
|---|---|---|---|---|
| Python 3.10+ | `npc.read_commands()` | `npc.submit(reply.succeeded(command, position))` | `npc.publish_tick(tick)` | [sdk/python](../../sdk/python/README.md) |
| C++17 | `npc.read_commands()` | `npc.submit(npc::reply::succeeded(command, position))` | `npc.publish_tick(tick)` | [sdk/cpp](../../sdk/cpp/README.md) |

두 SDK 는 스레드를 만들지 않는다. 소켓을 두 함수 안에서 돌보므로 **3초 넘게 부르지 않으면 끊긴다.** 무거운 일은 게임의 다른 스레드로 보낸다.
