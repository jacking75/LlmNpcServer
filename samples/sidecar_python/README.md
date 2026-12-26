# 파이썬 게임서버 — 근접과 전투까지

`npc-server` 와 다른 언어로 쓴 게임서버가 NPC 를 나눠 맡는 예제다. [파이썬 SDK](../../sdk/python/README.md) 를 쓴다.
Python 3.10 이상이면 되고 설치할 것은 없다.

처음 붙여 본다면 82줄짜리 [mini_gs_sdk.py](../python_gs/README.md) 가 먼저다. 이 예제는 그다음 —
플레이어가 다가오고, 싸움이 나고, 게임이 명령을 거절하고, 서버가 꺼졌다 켜지는 경우다.

## 돌려 보기

저장소 루트에서, 터미널 두 개로 돌린다.

```powershell
dotnet run --project tools/Npc.Cli -- world export-link masterdata --npcs 100 --out artifacts/link
python samples/sidecar_python/server.py --bundle artifacts/link/bundle.json
```

```powershell
dotnet run -c Release --project src/Npc.Host -- --config artifacts/link/npc.settings.json --no-llm
```

지도는 <http://127.0.0.1:5080/dashboard> 에 뜬다. `server.py` 에 `--state save.json` 을 주면 10초마다 저장하고
다시 띄웠을 때 그 자리에서 이어 간다.

## 누가 무엇을 정하는가

| 정하는 것 | 주인 |
|---|---|
| 다음에 무엇을 할지, 언제 자고 일할지 | NPC 서버 |
| 위치, 도착 시각, 소지품 | 이 게임 (`game.py`) |
| 갈 수 있는 곳인지, 재료가 있는지, 하던 일이 끊겼는지 | 이 게임. 안 되면 이유와 함께 거절한다 |
| 플레이어가 곁에 왔는지, 적대적인지, 싸움의 시작과 끝 | 이 게임. 거리 규칙은 SDK 의 `ProximityTracker` 가 지킨다 |

## 판정하지 않는 것

실제 게임이라면 있어야 하지만 여기에는 없다.

- **길찾기.** 직선으로 걷는다. 벽과 지형이 없다.
- **장소의 정원과 여는 시간.** 막는 것은 시나리오가 잠근 장소뿐이다.
- **작업대.** 재료만 보고 시설은 보지 않는다.
- **전투 규칙.** 명중·방어·죽음이 없다. 정해진 때에 싸움을 시작하고 피해 5를 준다.
- **플레이어가 거는 대화와 거래**(`PlayerInteracted`), 존의 상태 변화, 확장 슬롯(`ExtA` · `ExtB`), 인스턴스.

## 확인

```powershell
dotnet build -c Release
python samples/sidecar_python/scenarios.py
```

실제 `npc-server` 를 띄우고 내리면서 다섯 가지를 본다. 3분 반쯤 걸린다.
마지막으로 돌린 기록은 [sidecar_python.json](../../docs/measurements/v2/sidecar_python.json) 이다.

| 이름 | 상황 | 맞아야 하는 것 |
|---|---|---|
| `normal` | 붙어서 30초 | 빈 번호·버린 명령·경고가 없고, 싸움이 행동을 바꾼다 |
| `timeout` | 명령 다섯에 하나를 10초 늦게 답한다 | NPC 서버가 시간 초과로 끝내고 그 NPC 가 다음 결정을 한다 |
| `reconnect` | NPC 서버를, 그다음 게임서버를 껐다 켠다 | 두 서버가 아는 위치가 같다 |
| `authority` | 게임이 장소를 잠그고 NPC 를 밀친다 | NPC 서버가 게임의 위치를 따르고, 잠긴 곳에 아무도 없다 |
| `contract` | 이 게임과 일부러 어긴 셋(`broken_server.py`)에 적합성 키트를 붙인다 | 이 게임은 전 항목 통과, 어긴 것은 어긴 항목만 불합격 |

게임서버만 다시 띄우면 NPC 서버의 `eventGaps` 가 한 번 오른다. 이벤트 번호가 새로 시작했다는 표시이고 상태는 재동기화로 맞춰진다.
