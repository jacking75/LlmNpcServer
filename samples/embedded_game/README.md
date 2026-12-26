# 게임 안에서 NPC 돌리기

별도 서버 없이, 게임 프로세스 안에서 NPC 가 움직이는 가장 작은 예제입니다. LLM 도 네트워크도 쓰지 않습니다.

```powershell
dotnet run -c Release --project samples/embedded_game               # 지도와 소식을 보며 하루
dotnet run -c Release --project samples/embedded_game -- --headless # 요약만. 어긋나면 종료 코드 1
```

마을과 밭 사이에 강이 있고 다리가 하나 있습니다. 농부는 밭에서 밀을 거둬 시장에 팔고, 시장은 그 밀로 만든 빵을 주민에게 팝니다. 12시에 다리가 끊기고 15시에 이어집니다. 다리가 끊기거나 물건이 떨어지면 게임이 요청을 거절하고, NPC 는 하던 계획을 버리고 직업의 기본 행동으로 돌아갑니다.

## 자기 게임에 붙이기

볼 파일은 `NpcBridge.cs` 하나입니다. 게임 루프가 매 틱 셋을 합니다.

1. 게임에서 끝난 일을 알린다 — `ReportDone`, `ReportFailed`, `ReportInventory`
2. 틱을 알린다 — `PublishTick`. 1초가 10틱입니다. 돌아오면 이 틱의 명령이 나와 있습니다
3. 명령을 읽어 게임 규칙으로 판정한다 — `TryReadCommands`

| 명령 | 게임이 할 일 | 끝났을 때 |
|---|---|---|
| `MoveTo` | 길을 찾아 걷는다. `TargetPoi` 가 없으면 근처를 어슬렁거린다 | `ReportDone`, 못 가면 `ReportFailed(Unreachable)` |
| `Interact` | `Item` 을 `Amount` 개 캐거나 만든다. 걸리는 시간은 게임이 정한다 | `ReportInventory` 다음 `ReportDone` |
| `InventoryChange` | `Item` 을 주고받는다 | `ReportDone(command, 실제로 바뀐 개수)` |
| 나머지 | 자세 · 말 · 몸짓을 보여 준다 | 바로 `ReportDone`. 얼마나 그러고 있을지는 NPC 쪽이 안다 |

규칙 세 가지만 지키면 됩니다.

- **명령은 요청입니다.** 게임 상태를 바꾸는 것은 게임뿐입니다. 안 되면 이유와 함께 거절합니다.
- **답은 빠뜨리지 않습니다.** 답이 없으면 NPC 는 시간 초과로 실패할 때까지 기다립니다. 새 명령이 오면 옛 명령에는 답하지 않아도 됩니다.
- **번호를 코드에 적지 않습니다.** `world.Catalog.Item("wheat")` 처럼 이름으로 찾습니다.

잘 붙었는지는 `world.Diagnostics` 로 봅니다. `Timeouts` 와 `CommandsLost` 가 0 이어야 합니다. NPC 하나가 무엇을 하는지는 `world.Inspect(id)` 가 말해 줍니다.

## 자기 프로젝트에서 참조하기

배포 zip 에는 SDK 패키지가 `sdk/` 에 들어 있습니다. zip 을 푼 자리에서 이 샘플은 그대로 빌드됩니다. 자기 프로젝트에는 셋을 옮깁니다.

1. `sdk/` 폴더
2. 이 폴더의 `NuGet.config` — `sdk/` 를 가리키는 경로를 자기 자리에 맞게 고칩니다
3. `<PackageReference Include="Npc.Sdk" Version="2.0.0-rc.1" />`

.NET 10 SDK 면 인터넷 없이 빌드됩니다. 취약성 자료를 못 받았다는 경고(NU1900)는 나옵니다. 더 새 SDK 는 .NET 10 참조 팩을 nuget.org 에서 한 번 받습니다.

`NuGet.config` 는 zip 에만 있습니다. 저장소에서는 샘플이 소스를 바로 참조합니다.

## 세계

`world/masterdata` 는 `samples/worlds/minimal` 을 빌드할 때 복사한 것이고, `world/planstore/pinned` 의 계획 둘이 이 예제가 더한 전부입니다. 자기 세계를 쓰려면 `NpcWorld.OpenAsync` 에 그 폴더를 줍니다.
