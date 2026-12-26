# 빠른 시작 — 내 마을 만들기

배포 zip 하나면 된다. API 키, 데이터베이스, .NET SDK 가 필요 없고 LLM 을 부르지 않으므로 비용도 없다. 파일 하나(`world.json`)를 고치고, 예상을 보고, 돌려서 견준다.

아래의 `npc` 는 zip 을 푼 폴더의 `.\bin\cli\npc.exe` 다(Linux 는 `./bin/cli/npc`). 짧게 쓰려면 그 폴더에서 한 번 실행한다: `Set-Alias npc "$PWD\bin\cli\npc.exe"`

## 1. 본다

```powershell
npc demo
```

준비된 마을이 바로 돌고 지도 주소(`http://127.0.0.1:5080/dashboard`)가 나온다. 마을은 `npc-demo` 폴더에 남는다. 끝낼 때는 Ctrl+C 다.

## 2. 만든다

```powershell
npc world init MyVillage --preset village
npc world build MyVillage
```

```text
만들었다 - MyVillage\.npc\generated
  NPC 60 · 바뀐 파일 23 / 23 · 콘텐츠 해시 c2b4575e9058
  플랜: 고정 0 · 생성 0 · 폴백 5 - 하루는 `fallback` 대로 돈다
```

농부 24, 위병 12, 상인 10, 제빵사 8, 대장장이 6명이 사는 마을이다. 끝의 금액 줄은 나중에 LLM 을 켤 때의 어림값이다. 지금 드는 돈은 없다.

## 3. 돌리기 전에 예상한다

```powershell
npc world forecast MyVillage --npc blacksmith_01
```

| 시각 | 무엇을 | 어디서 |
|---|---|---|
| 07:00 | 대장간으로 걸어간다 (약 39초) | `smithy` |
| 07:00 | 편자를 6개 만든다 (약 270분) | `smithy` |
| 11:30 | 장터로 걸어간다 (약 27초) | `market` |
| 11:31 | 빵을 거래한다 (약 3분) | `market` |
| 11:34 | 먹는다 (약 2분) | `market` |
| 11:36 | 대장간으로 걸어간다 (약 27초) | `smithy` |
| 11:36 | 편자를 7개 만든다 (약 315분) | `smithy` |
| 16:51 | 집으로 걸어간다 (약 39초) | `house_01` |
| 16:52 | 쉰다 (약 60분) | `house_01` |
| 17:52 | 아침까지 잔다 | `house_01` |

규칙으로 셈한 예상이다. 무엇을 가정했고 어디서 틀릴 수 있는지가 출력 끝에 같이 나온다.

## 4. 돌리고, 상황을 바꿔 견준다

```powershell
npc world preview MyVillage --scenario normal-day --out reports/normal-day
npc world preview MyVillage --scenario market-closed --out reports/market-closed
npc world compare reports/normal-day reports/market-closed
```

```text
처음 갈라진 곳  246틱 · guard_01
  왼쪽    대응하는 기록이 없다
  오른쪽  NpcActionFailed · Unreachable · market · link.jsonl 838번째 줄
  원인    시나리오가 30틱부터 장소를 닫았다

영향  NPC 60명 중 60명의 하루가 달라졌다
  도착
    farmer · market  23 → 0
```

`preview` 는 격리해서 돌리므로 `MyVillage` 를 고치지 않는다. 한 사람이 왜 그랬는지는 이렇게 묻는다.

```powershell
npc world explain reports/market-closed --npc blacksmith_01 --against reports/normal-day
```

## 5. 고친다

`MyVillage/world.json` 을 편집기로 연다. 대장장이(`blacksmith`)의 `"count": 6` 을 `8` 로 바꾸고 확인한다.

```powershell
npc world validate MyVillage
```

```text
오류 W402 world.json:96 (/professions/1/workplace): 'smithy' 에 일할 자리가 6인데 blacksmith 8 로 8명이다.
    → 일터의 `capacity` 를 늘리거나, 일터를 더하거나, 직업의 `count` 를 줄인다. …
```

틀리면 줄 번호와 고치는 법이 나온다. 대장간(`smithy`)의 `"capacity": 6` 을 `8` 로 바꾸고, 고치기 전의 하루와 견준다.

```powershell
npc world build MyVillage
npc world preview MyVillage --scenario normal-day --out reports/eight-smiths
npc world compare reports/normal-day reports/eight-smiths
```

마을이 마음에 들면 지도를 띄워 본다: `npc world run MyVillage`

## 화면으로 하기

`npc-studio --world MyVillage` 를 띄우면 2~5 를 한곳에서 한다. 명령과 같은 답을 낸다. [Studio 설명서](../npc_studio_manual.html)

## 다음

| 하고 싶은 것 | 볼 것 |
|---|---|
| 전체 그림을 한 장으로 | [개념 지도](CONCEPTS.md) · `npc world explain --overview` |
| 진단 코드의 뜻 | [진단](DIAGNOSTICS.md) |
| 내 게임에 붙이기 | [게임에 붙이기](DEVELOPER.md) |

여기까지는 고급 기능이 필요 없다. LLM 플랜, 생성물, 독립 경제 같은 것은 [고급](ADVANCED.md)에 따로 있다.
