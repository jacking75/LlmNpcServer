# 개념 지도

알아야 할 것은 다섯 가지다. **NPC**(누구이고 무엇을 원하는가), **장소**, **행동**(무엇을 할 수 있고 언제 실패하는가), **세계**(시간·규칙·자원·사건), **게임 연결**(실제 결과를 누가 정하는가).

```text
 [내가 정의하는 세계]       [엔진]               [실제 게임]
 NPC · 장소 · 행동   ──▶   상황 읽기
 목표 · 규칙               행동 후보 판단
 사건 · 시간                계획 선택   ──명령──▶ 실제 이동/상호작용
                                ▲      ◀─결과──  성공/실패, 권한 상태
                                │
                     LLM은 필요한 경우에만 제안
                                │
                       기록 · 설명 · 예상 비교
```

## 네 가지 질문

| 질문 | 답 |
|---|---|
| 어떤 파일을 고치는가 | `world.json` 하나다. `.npc/generated/` 는 빌드가 만든 것이라 고쳐도 다음 빌드에서 사라진다. `world.lock.json` 은 이름의 번호를 붙잡아 두는 파일이라 고치지 않고 커밋한다 |
| 시계와 실제 상태는 누가 갖는가 | 게임에 붙이면 **게임**이 갖는다. 이동·체력·소지품·전투의 결과는 게임이 정하고 엔진은 결과를 듣는다. 독립 시뮬레이션에서만 세계(World)가 그 권한을 갖는다 |
| LLM 은 언제 부르는가 | 기본은 부르지 않는다. 켜도 틱 안에서는 부르지 않고, 새로운 상황에서 계획을 **제안**받을 때만 쓴다. 제안은 검증과 예산을 통과해야 쓰이고, 실패하면 미리 정한 기본 행동으로 돈다 |
| 결과와 오류는 어디서 보는가 | 실행 전에는 `npc world validate` 와 `forecast`, 실행 뒤에는 `reports/<이름>/` 과 `npc world explain` · `compare`. Studio 는 같은 답을 화면으로 보여 준다 |

## 경계마다 무엇이 오가는가

| 경계 | 들어가는 것 | 나오는 것 | 주인 | 기다리는가 | 흔한 실패 |
|---|---|---|---|---|---|
| 세계 정의 | `world.json` | 검증된 생성물과 manifest | 나 | 빌드가 끝날 때까지 | 없는 장소·아이템을 가리킨다. 위치와 고치는 법이 같이 나온다 |
| NPC 엔진 | 게임이 보낸 사건, 시각 | 명령 | 엔진 | 틱(0.1초)마다 정해진 순서로 | 조건이 안 맞아 계획의 한 단계가 실패한다. 기본 행동으로 넘어간다 |
| 게임 어댑터 | 명령 | 성공·실패 결과 | 게임 | 명령은 보내고 기다리지 않는다. 결과는 사건으로 돌아온다 | 결과를 안 돌려주면 시간 초과로 실패 처리된다 |
| 관찰·예측 | 기록된 사건과 결정 | 시간표, 비교, 이유 | 읽기 전용 | 실행과 따로 돈다 | 기록이 없는 원인은 "설명 불가" 로 나온다. 지어내지 않는다 |
| LLM (선택) | 구조화된 상황 | 계획 제안 | 엔진이 채택·거절 | 틱 밖에서 따로 | 지연·예산 초과·검증 실패. 기존 계획을 계속 쓴다 |
| 독립 세계 (선택) | 명령 | 생산·거래·관계의 결과 | 세계 | 틱 경계에서 | 자원이 모자라 거래가 거절된다 |

## 예상과 실제

실행 전 시간표는 **규칙에서 계산한 예상**이다. 실제 이동·혼잡·사건에 따라 달라질 수 있다. 화면과 출력은 네 가지를 구분한다.

- `confirmed` — 기록에서 확인했다
- `assumed` — 적어 둔 가정 아래의 예상이다
- `unsupported` — 아직 지원하지 않는다
- `unknown` — 원인 기록이 없다

## 하루를 끝까지 보는 순서

```powershell
npc world init MyVillage --preset village
npc world validate MyVillage
npc world build MyVillage
npc world forecast MyVillage --npc blacksmith_01
npc world preview MyVillage --scenario normal-day --out reports/normal-day
npc world preview MyVillage --scenario market-closed --out reports/market-closed
npc world compare reports/normal-day reports/market-closed
```

## 물건이 정말로 떨어지는 세계

기본 마을에서 빵은 떨어지지 않는다. 재고와 값이 있는 세계는 따로 켠다. 켠 본보기와, 밀밭이 사흘 쉬면 제빵사의 하루가 어떻게 되는지 묻는 시나리오가 같이 온다.

```powershell
npc world init MyMarket --preset village-economy
npc world build MyMarket
npc world test MyMarket
```

규칙은 `world.json` 의 `economy` 한 곳에 있다. 처음 재고와 돈, 물건이 나는 자리, 값은 내가 정한다. 빠뜨리면 빌드가 그 자리를 짚는다. 전문은 [설계 계약 §10](DESIGN.md)에 있다.

다음 문서: [빠른 시작](QUICKSTART.md) · [게임에 붙이기](DEVELOPER.md) · [고급: 내부 대응표](ADVANCED.md)
