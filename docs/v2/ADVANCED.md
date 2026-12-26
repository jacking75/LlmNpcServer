# 고급 — 개념과 실제 모듈의 대응

처음 쓰는 데 필요 없는 문서다. 생성물을 직접 다루거나 엔진을 고칠 때 본다.

| 개념 지도의 칸 | 모듈 | 파일·형식 | 전문 |
|---|---|---|---|
| 세계 정의 | `Npc.WorldSpec` → `Npc.MasterData` | `world.json` → `.npc/generated/masterdata/*.json` | [마스터데이터 레퍼런스](../reference_masterdata.html) |
| 상황 읽기 | `Npc.Runtime` 의 `EventApplier` · `BucketTransition` | 월드 플래그 64비트, 컨텍스트 버킷 72개 | [용어집](../llm/GLOSSARY.md) |
| 행동 후보 판단 | `Npc.Core/Validation` (플랜을 만들 때) | 액션의 `requires` · `forbids` | 런타임은 틱마다 후보를 견주지 않는다. 미리 검증한 플랜을 실행한다 |
| 계획 선택 | `Npc.Planning` 의 `PlanStore` | `planstore/<sha8>/plans` · `pinned/` · 폴백 | [마스터데이터 §07 · §09](../reference_masterdata.html) |
| 명령·결과 | `Npc.Contracts` 의 `NpcCommand` · `GameEvent` | 인프로세스, 또는 `Npc.Wire` | [연동 계약](../reference_link.html) |
| LLM 제안 | `Npc.Llm`, `Npc.Host/Replan` | 프롬프트 프리픽스와 서픽스 | [프롬프트](../llm/PROMPTS.md) |
| 기록·설명·비교 | `Npc.Runtime` 의 결정 링, `Npc.WorldSpec/Runs` | `reports/<이름>/` | [설계 계약 §4 · §7](DESIGN.md) |
| 독립 세계 | `Npc.World` · `Npc.World.Storage` | `world.sim.json` · 저널과 스냅숏 | [설계 계약 §10](DESIGN.md) · [저장소](WORLD_STORAGE.md) |

## 선언으로 바꿀 수 없는 것

엔진이 이름으로 읽는 어휘는 빌드에 고정돼 있다. `npc explain core` 가 목록을 보여 준다: 코어 플래그 25개, 장소 역할 10개, 버킷 축(시간대 6 · 지역 상태 4 · 기후 3), 코어 액션 2개. 행동은 내장과 사용자 정의를 합쳐 40개, 상태는 코어를 포함해 64개가 한도다.

## 플랜과 프리베이크

새 세계에는 구워 둔 플랜이 없어서 직업마다 하나씩 있는 폴백 플랜으로 돈다. LLM 플랜을 쓰려면 프리베이크가 필요하고 **비용이 든다.** 절차는 [프리베이크와 검수](../llm/RECIPES/prebake-and-review.md)에 있다. 행동·직업·장소를 바꾸면 프롬프트 프리픽스가 달라져 그 세계의 플랜이 전부 무효가 된다. `npc world diff` 가 미리 알려 준다.

프롬프트의 예시는 그 세계의 직업별 폴백으로 만들어진다. 직업·행동·아이템의 이름은 늘 맞지만, 전부 평온한 아침의 하루라 밤이나 전쟁에서 달라지는 법은 가르치지 못한다. 구운 뒤에는 그런 상황의 플랜부터 검수한다.

## 숫자 세 개가 모두 "2" 다

제품 버전 v2, 와이어 프로토콜 v2, `world.json` 의 `schemaVersion: 2` 는 서로 다른 것이다. v2 제품은 와이어 v1 게임서버와도 붙는다.
