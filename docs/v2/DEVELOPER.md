# 게임에 붙이기

| 내 게임 | 쓰는 것 | 권한 |
|---|---|---|
| C#(.NET 10) 게임이고 NPC 가 같은 프로세스에서 돌아도 된다 | `Npc.Sdk` | 게임이 시각과 결과를 갖는다 |
| 게임서버가 따로 있다 (C++ · Python · C# …) | `Npc.Sdk.Sidecar` 또는 `sdk/` 의 언어별 SDK 와 `npc-server` | 게임서버가 시각과 결과를 갖는다 |
| 게임 없이 세계만 돌려 본다 | `npc world run` | 세계가 갖는다 |

세 경우 모두 지킬 것은 같다.

1. 명령을 받으면 **게임이 판정하고** 결과를 사건으로 돌려준다. 돌려주지 않으면 시간 초과로 실패 처리된다.
2. 사건을 먼저 넣고 틱을 나중에 알린다.
3. 명령은 사라질 수 있다고 가정한다. 엔진이 알아서 다음 행동으로 넘어간다.

## 같은 프로세스에서 — C#

별도 서버도 네트워크도 없다. 게임 루프가 틱을 밀고, 그 틱의 명령을 받아 게임 규칙으로 판정한다.

```csharp
await using NpcWorld world = await NpcWorld.OpenAsync("MyVillage", new WorldOptions { TimeScale = 60, InitialHour = 6 });
var commands = new NpcCommand[64];

// 게임 루프에서 0.1초마다
world.PublishTick(new Tick(++tick));                       // 돌아오면 이 틱의 명령이 나와 있다

while (world.TryReadCommands(commands, out int count))
{
    for (int i = 0; i < count; i++)
    {
        if (game.TryApply(in commands[i], out ActionFailReason reason))   // 되는지는 게임이 정한다
            world.ReportDone(in commands[i]);
        else
            world.ReportFailed(in commands[i], reason);
    }
}
```

`MyVillage` 는 `npc world build` 를 마친 세계 폴더다. `world.json` 을 고치고 빌드하지 않았으면 열리지 않고, 무엇을 할지 알려 준다.

| 할 일 | 부르는 것 |
|---|---|
| 걷기처럼 시간이 드는 일 | 바로 답하지 않는다. 진행 중으로 들고 있다가 끝난 틱에 `ReportDone` |
| 도중에 막힘 | `ReportPosition` 으로 지금 자리를 알린 다음 `ReportFailed` |
| 물건이 늘거나 줄어듦 | `ReportInventory`. 명령이 `InventoryChange` 면 `ReportDone(command, 실제로 바뀐 개수)` |
| 이름으로 번호 찾기 | `world.Catalog.Item("wheat")` · `Place` · `Npc`. 번호를 코드에 적지 않는다 |
| NPC 하나가 무엇을 하는지 | `world.Inspect(id)` |
| 잘 붙었는지 | `world.Diagnostics` 의 `Timeouts` 와 `CommandsLost` 가 0 |

- 기본은 **잠금 보조**(`TickMode.Lockstep`)다. `PublishTick` 이 그 틱의 결정을 기다리므로 같은 입력이면 같은 결과가 나온다.
- 프레임을 기다리게 할 수 없으면 `TickMode.FreeRun` 을 쓴다. 답이 한 틱 늦으므로 배속을 60 이하로 둔다. 600배속에서는 시간 초과가 게임 하루에 약 5만 건 났고 60배속에서는 0건이었다.
- 5,000 NPC 에서 SDK 가 게임 스레드에 쓰는 시간은 p99 0.219ms(잠금 보조, 600배속) · 0.030ms(자유 주행, 60배속)였다. [측정 조건](../reference_metrics.html)

그대로 돌아가는 예제는 [samples/embedded_game](../../samples/embedded_game/README.md) 이다. 옮길 때 볼 파일은 `NpcBridge.cs` 하나다.
배포 zip 의 `sdk/` 가 로컬 NuGet 피드이므로 저장소 없이 참조할 수 있다.

## 게임서버가 따로 있을 때 — C#

`npc-server` 가 게임서버에 붙는다. 게임서버는 `Npc.Sdk.Sidecar` 로 그 연결을 연다.

```csharp
await using NpcSidecar npc = NpcSidecar.Listen(new SidecarOptions { Bundle = WorldBundle.Load("bundle.json") });

// 게임 루프에서 0.1초마다
while (npc.TryReadCommands(buffer, out int count)) { /* 게임이 판정한다 */ }
npc.Submit(CommandReply.Succeeded(in command, position));
npc.PublishTick(tick);
```

번들과 NPC 서버의 설정은 한 번에 만든다. 따로 만들면 NPC 수나 배속이 어긋나 붙지 못한다.

```powershell
npc world export-link MyVillage                                   # .npc/link/ 에 두 파일
npc-server --config MyVillage/.npc/link/npc.settings.json         # 게임서버를 먼저 띄운다
npc world conformance MyVillage                                   # npc-server 대신 붙어 규약을 확인한다
```

- 게임서버는 `.npc/link/bundle.json` 을 읽고, 배속(`TimeScale`)은 `export-link` 가 알려 준 값으로 둔다.
- 주소·NPC 수·존을 바꾸려면 `export-link` 에 `--host` · `--port` · `--npcs` · `--zone` 을 준다. `conformance` 는 그 설정을 읽어 쓴다.
- `conformance` 의 "확인 못 함" 은 통과가 아니다. 그 상황(전투, 근접 등)이 일어나게 하고 다시 본다.
- 다른 기계에 두면 NPC 서버에 `--profile service` 를 더하고 양쪽 환경변수 `NPC_LINK_SECRET` 에 같은 값(hex 64자)을 넣는다.
  이 프로파일은 인증 없는 상대를 거절하고 TLS 로 붙는다. 게임서버에는 이 기계가 믿는 인증서가 있어야 한다.

### 게임에서 돌린 하루를 되짚는다

같은 설정에 기록 옵션 넷을 더해 돌리면, NPC 가 왜 그렇게 했는지 나중에 읽을 수 있다.

```powershell
npc-server --config MyVillage/.npc/link/npc.settings.json --link record --trace rec/link.jsonl --decisions rec/decisions.jsonl --report rec/summary.json
npc world import-run rec MyVillage                                # 멈춘 뒤에. rec/run.json 만 더한다
npc world explain rec --npc blacksmith_01
```

`explain` · `compare` 와 Studio 의 **견주기** 화면이 격리 회차와 똑같이 읽는다. 다른 점은 하나다 — 결과를 게임이 정했으므로 "가정" 이 아니라 사실이다.

실행되는 예제와 다른 기계에 둘 때의 설정은 [samples/sidecar_csharp](../../samples/sidecar_csharp/README.md) 에 있다.

## 게임서버가 따로 있을 때 — Python · C++

쓰는 순서는 같다. 명령을 읽고, 답하고, 틱을 알린다.

| 언어 | 읽기 | 답하기 | 틱 | 시작하는 곳 |
|---|---|---|---|---|
| Python 3.10+ | `npc.read_commands()` | `npc.submit(reply.succeeded(command, position))` | `npc.publish_tick(tick)` | [sdk/python](../../sdk/python/README.md) |
| C++17 | `npc.read_commands()` | `npc.submit(npc::reply::succeeded(command, position))` | `npc.publish_tick(tick)` | [sdk/cpp](../../sdk/cpp/README.md) |

근접·전투·거절·재시작을 전부 다루는 예제는 [samples/sidecar_python](../../samples/sidecar_python/README.md) 이다.
게임이 무엇을 정하고 NPC 서버가 무엇을 정하는지 표로 나눠 두었다.

두 SDK 는 스레드를 만들지 않는다. 소켓을 두 함수 안에서 돌보므로 **3초 넘게 부르지 않으면 끊긴다.** 무거운 일은 게임의 다른 스레드로 보낸다.
