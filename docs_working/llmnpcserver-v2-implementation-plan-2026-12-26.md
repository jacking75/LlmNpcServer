# LlmNpcServer v2 설계 및 구현 계획

- 작성일: **2026-12-26 (KST)**
- 대상 저장소: LlmNpcServer
- 검토 기준: v1.0.0 기본 브랜치의 `e395120ba9d4051a1aaf9ba704053e78859c3027`
- 문서 상태: **설계 제안 및 구현 계획**. 아래 v2 API, 명령, 기능, 목표 수치는 아직 구현·실측된 것이 아니다.
- 우선순위: **도입 난이도 감소 + 구조 이해 + 행동 예측 가능성 → 기존 기능의 호환성 보존 → 실제 게임 연동 → 영속적 가상 사회 확장 → 대규모 실증**.
- 보완: 2026-12-26, 사용자 관점의 쉬운 개념 구조 및 실행 전 예측·차이 분석을 v2 출시 필수 요건으로 격상했다. 이 문서의 할 일은 전부 계획이며 코드와 실제 기능 구현은 하지 않았다.
- 범위: 이 문서는 v1 소스나 출시된 인터페이스를 변경하지 않는다. 구현 시 먼저 관련 레퍼런스와 계약 테스트를 갱신한다.

---

## 1. 왜 v2가 필요한가

v1은 MMORPG 옆에서 NPC 행동을 결정하는 서버로서 좋은 기술적 기반을 갖췄다. 특히 LLM을 핫 루프에서 격리하고, 사전에 만든 행동 플랜을 재사용하며, 관심 영역과 인지 LOD로 작업량을 제한하고, 외부 LLM 장애 때도 폴백으로 동작하는 설계는 유지할 가치가 있다.

그러나 v1은 **사용자가 내부 아키텍처를 너무 많이 이해해야 도입할 수 있다.** 스튜디오와 CLI는 이미 있으나, 새로운 게임을 연결하려면 마스터데이터의 여러 파일, 파생물, 숫자 ID 및 플래그, 버킷, 플랜 스토어, 게임 서버의 이벤트·명령 와이어, 로스터 해시, LLM 티어, 포트와 실행 옵션을 함께 이해해야 한다. 좋은 기술 검증 구현체가 좋은 개발 도구라는 보장은 없다.

### v2의 핵심 제품 정의

> 소형 싱글플레이 게임부터 대규모 온라인 게임까지, 게임 개발자가 NPC의 직업·목표·관계·환경·가능한 행동을 기술하면 바로 실행하고, 관찰하고, 검증할 수 있는 AI NPC 및 영속적 세계 시뮬레이션 런타임. 성능이 중요한 게임에서는 기존 고성능 결정론적 코어를 활용하며, LLM을 모든 NPC의 매 틱 처리에 사용하지 않는다.

**이 프로젝트를 선택해야 하는 이유**는 단순한 LLM 호출/대화 프레임워크가 아니라 다음 결합에 있다.

1. 게임에 실제로 연동되는 명령·결과 계약과 게임 상태 권한.
2. NPC 수가 증가해도 모델 호출량과 시뮬레이션 비용을 통제하는 설계.
3. LLM 없는 실행·리플레이·폴백·상태 복구 및 테스트가 가능한 런타임.
4. 사용자가 복잡한 내부 구조를 모르더라도 `init → run → observe → integrate`로 시작할 수 있는 제품 경험.
5. AI 코딩 에이전트가 세계 생성부터 게임 반영·실제 행동·성능 검증까지 CLI만으로 끝낼 수 있는 자동화.
6. 장기적으로 NPC 개체의 행동에서 생산·소비·사회 관계·지역 사건·역사로 이어지는 **Living World**.

### v2의 최우선 사용자 경험: 이해하고 예측하고 통제한다

**v2는 기능이 더 많아지는 것만으로 성공하지 않는다.** 개발자가 런타임 코드를 읽지 않고도 다음 세 질문에 답할 수 있어야 한다.

1. **구조 파악:** 내가 바꿀 데이터와 시스템이 관리하는 파생 데이터는 무엇이며, 어디서 실행되고 누가 세계 상태를 확정하는가?
2. **사용:** 설정에 NPC·목표·행동·장소를 적은 다음 어떤 명령 또는 화면에서 실행하고, 어떻게 내 게임에서 상태 변화와 결과를 받는가?
3. **예측:** 실행 전에 어떤 조건에서 무엇을 하는지, 하루의 예상 흐름은 무엇인지, 입력과 상황을 바꾸면 어떤 결과가 달라지는지 알 수 있는가? 실행 후 예상과 달랐다면 어디서 왜 달라졌는가?

이 세 가지가 처음부터 쉽게 되는 것을 **M1~M3의 출시 차단 조건**으로 삼는다. 단일 명령이나 그래픽 대시보드만 추가하더라도 구조/행동 이해 시간이 개선되지 않으면 실패다. 기존 엔진 내부의 복잡성은 숨기는 데에서 멈추지 않고, 외부에 간단하고 일관적인 개념 모델과 검증 가능한 행동 계약을 제공한다.

### 개발 원칙

- **기존 v1을 새로 작성하지 않는다.** 작동하는 코어의 성능과 테스트를 보호한다.
- 어려운 아키텍처를 단순하게 *사용*하도록 만든다. 레이어 이름 변경이나 클래스 개수 감소 자체를 목표로 하지 않는다.
- **설명 가능하고 예측 가능한 행동을 기본값으로 한다.** 실제 게임 엔진이 판정하는 결과나 라이브 LLM의 응답을 정확히 예측할 수 있다고 과장하지 않는다. 명시된 입력·규칙·seed에서의 예상과 실제 실행을 구분하고, 예상이 빗나가면 검증된 원인 및 최초 분기점을 설명한다.
- 필수 경로에는 계정·API 키·Docker·클라우드·외부 DB가 필요 없어야 한다.
- 단일 프로세스, 단일 머신부터 시작한다. 분산화는 하나의 세계가 올바르게 움직이는 증거가 생긴 뒤 진행한다.
- 모든 새로운 기능은 `LLM none`에서 유효한 기본 행동과 안전한 폴백을 갖는다.
- 초기 v2는 기존 .NET 10 타깃과 MIT 경계를 유지한다. .NET 11 전환은 별도 성능·호환성 검토 후 결정하며, 설계 단순화와 런타임 업그레이드를 같은 작업으로 묶지 않는다.

## 2. v1 베이스라인과 v2에서 해결할 문제

| 관찰된 v1 구조/기능 | 개선할 문제 | v2의 결정 |
|---|---|---|
| `Npc.Runtime/NpcServerLoop.cs`: 10Hz, 이벤트 배수, 인지 스캔, 실행·스왑, 플러시 | 호스트의 조립과 연결 경로가 초심자에게 노출 | 공통 조립 루트를 추출하고 단순 SDK/CLI로 감싼다 |
| `NpcStore`: SoA, Hot/Warm/Cold; 인지 LOD, 재계획 큐 | 모든 사회 데이터를 핫 배열에 넣으면 비용과 복잡도가 증가 | v1 핫 상태 유지, 세계 시뮬레이션 상태와 희소 관계는 별도 |
| `Npc.Contracts`, `IGameServerLink`, `Npc.Wire/V1,V2`, `Npc.Gateway` | 사용자가 직접 오프셋·핸드셰이크·상관 ID·시퀀스를 구현 | SDK 내부에서 배치·인코딩·협상·결과 매핑을 자동화 |
| `Npc.MasterData`: JSON 여러 개, `npc init/validate/regen`, 40 action 상한, 고정 버킷/POI 의미 | 콘텐츠 확장 시 여러 파일과 제한을 직접 알아야 함 | 사람이 편집하는 간단한 월드 선언을 만들고 컴파일러가 기존 형식으로 변환 |
| `Npc.Planning`, `Npc.Llm`, 폴백·캐시·검증·티어 | 프리베이크·프롬프트 해시·비용 옵션의 학습 비용 | 프로파일과 준비 자동화. 고급 작업은 명시적으로 분리 |
| `Npc.Memory`: 관계/기억/평판, 읽기 전용 NPC 서버; 주로 플레이어 관계 컨텍스트 | NPC-NPC 사회, 여러 장소의 경제·조직·역사에 대한 권한/지속성 부족 | 세계 사실·사회 이벤트·관계·경제를 독립 도메인으로 추가 |
| `Npc.Sim`, testbed, Studio, dashboard, CLI/MCP | 데모·콘텐츠 편집·연동·운영 도구가 여러 실행 경로 | 공통 서비스, 단일 진입 명령, 실시간 편집/관찰, 자동 QA |
| `PoiTable`의 dense 거리 행렬 | 대규모 POI 수에서 O(P²)의 메모리/생성 시간 위험 | 작은 세계는 그대로 유지. 필요할 때 존별/희소 거리 인덱스 옵션을 계측 기반으로 도입 |

**기존 검증 근거:** README의 5,000 NPC 10Hz 핫 틱 p99 0.291ms 및 틱당 할당 0B(2026-09-24 재측정), LLM 차단 회차 폴백 완주, 100 NPC 실험에서 캐시 적중률 98.14% 등이 있다. 이들은 해당 하드웨어/입력/프로파일에서 나온 v1 수치이지 v2, 다중 샤드, 실제 이용자나 수만 NPC 사회의 검증 결과가 아니다.

현재 v1 마스터데이터의 72개 고정 context bucket(6×4×3), 64bit 플래그와 숫자 코드, POI 역할 및 액션 상한과 관련된 제약을 v2 초기에는 유지한다. 임의로 제한을 없애거나 번호·비트를 재배치하지 않는다. 새 사회 도메인을 기존 플랜 조합 공간에 무제한으로 밀어 넣지 않는다.

## 3. 목표로 하는 사용자 경험

사용자가 알아야 하는 개념은 먼저 다섯 가지뿐이다.

- NPC: 누구, 무엇을 원하는가?
- 장소: 집·일터·상점·지역과 이동 가능 범위.
- 행동: NPC가 할 수 있는 일과 성공/실패 조건.
- 세계: 시간, 규칙, 자원, 사건.
- 게임 연결: 실제 결과는 누가 결정하는가?

### 3.1 빠른 체험 (CLI는 향후 설계)

```powershell
npc demo --preset village --no-llm
# 기본 세계를 샘플 데이터와 폴백으로 실행, 지도/상태 URL을 출력.

npc world init MyVillage --preset village
npc world validate MyVillage --json
npc world run MyVillage --profile local --no-llm
npc world inspect MyVillage --json
npc world test MyVillage --scenario day-cycle --seed 42 --no-llm --json
```

`npc demo`는 배포물을 푼 뒤 **한 번의 명령**으로 돌아야 한다. 로그인·API 키·별도 DB 없이 샘플 마을을 볼 수 있어야 한다. 최초 준비에 시간/비용이 드는 경우 명시적으로 알려준다. 이미 있는 `--loopback` 실행, v1 `npc init/validate` 및 기존 옵션을 유지하되 상위 명령인 `npc world`가 적절한 절차를 자동 호출한다.

### 3.2 내 게임 설정

사람과 코딩 에이전트가 하나의 선언 파일을 편집한다. 아래는 v2 **입력 형식 제안 예시**이며 현재 v1에서 읽을 수 없다.

```yaml
schemaVersion: 2
world:
  id: my-village
  seed: 42
  time:
    initialHour: 7
    scale: 60

regions:
  - id: village
    capacity: 200
    places:
      - { id: home_01, kind: home, x: 1, z: 2, capacity: 8 }
      - { id: smithy, kind: workplace, x: 10, z: 8, capacity: 4 }
      - { id: market, kind: market, x: 20, z: 5, capacity: 20 }
      - { id: farm, kind: field, x: 30, z: 8, capacity: 12 }

items:
  - { id: wood, stackLimit: 99 }
  - { id: iron_ore, stackLimit: 99 }
  - { id: wheat, stackLimit: 99 }
  - { id: bread, stackLimit: 99 }
  - { id: tool, stackLimit: 10 }
  - { id: coin, stackLimit: 10000 }

recipes:
  - { id: forge_tool, inputs: { iron_ore: 2, wood: 1 }, outputs: { tool: 1 }, gameMinutes: 30 }
  - { id: bake_bread, inputs: { wheat: 2 }, outputs: { bread: 1 }, gameMinutes: 15 }

professions:
  - id: blacksmith
    count: 2
    home: home_01
    workplace: smithy
    goals: [fulfill_orders, restock, rest]
    recipes: [forge_tool]
    allowedActions: [move, work, craft, trade, eat, rest]
    fallback: [go_home, rest]

  - id: farmer
    count: 4
    home: home_01
    workplace: farm
    goals: [produce_food, trade, rest]
    recipes: [bake_bread]
    allowedActions: [move, work, trade, eat, rest]
    fallback: [go_home, rest]

simulation:
  economy: true
  social: true
  history: true
  mode: standalone
llm:
  profile: none
```

위 샘플은 입력 형태를 설명하는 설계용 부분 예제다. 실제 완전한 독립 경제 fixture에는 초기 재고·통화, 채집/수확 자원의 공급원과 소비/폐기 경계, 가격 정책 및 내장 action 별칭이 선언되거나 등록된 village preset에서 제공되어야 한다. 누락된 규칙이 있다면 검증에서 실패해야 한다. action 이름은 사용자 친화 ID다. 이를 v1의 합법 action과 계획으로 매핑하는 명시적 내장 별칭 레지스트리가 필요하다. 사용자가 정의하지 않은 행동/아이템/장소, 호환 모드에 없는 사회 기능이나 모순은 검증을 실패시킨다. 자동으로 능력을 지어내거나 unknown action을 무시하지 않는다. `economy/social/history: true`인 독립 세계는 각각 M4·M5 구현 목표다. M1~M3에서 이 항목을 실행하면 미지원 이유를 명확히 진단해야 한다.

- `world.yaml` 또는 JSON 동등 입력 → **정규화된 WorldSpec** → 검증 → 안정된 ID 매핑 → v1 호환 아티팩트 및 v2 사회 정의 → 실행.
- 단순 사용자는 파일 추가·숫자 배정·마스터데이터 순서·플랜 캐시 해시를 몰라도 된다.
- 전문 사용자는 기존 v1 masterdata와 planstore를 그대로 쓸 수 있다.

### 3.3 개발자가 이해할 단일 개념 지도

새로운 프로젝트 구조를 보여주기 전에 아래 **한 장짜리 개념 지도**를 설명서·Studio 첫 화면·`npc world explain --overview`에서 동일하게 보여준다.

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

- **입력 원천:** `world.yaml`과 필요한 콘텐츠, 게임에서 발생한 검증된 이벤트. 개발자는 여기부터 본다.
- **엔진 결정:** 현재 상황을 읽어 허용된 행동 후보를 평가하고, 실행할 행동 또는 폴백을 결정한다.
- **실행 권한:** 실제 게임에서 이동, 전투, 재고와 결과는 게임 서버가 확정한다. 독립 시뮬레이션에서만 World가 그 권한을 가진다.
- **결과 확인:** 게임 상태/시간표/의사결정 설명/원인 이벤트/실패 이유를 같은 UI 및 CLI에서 볼 수 있다.
- **LLM:** 변동성이 큰 새로운 상황에서 제한된 제안을 하며 기존 규칙·검증·예산을 통과해야 한다. LLM을 꺼도 논리 구조와 설명 방법이 달라지지 않는다.

개념 지도에 내부 SoA, Wire, bucket 등 구현 용어는 기본으로 표시하지 않는다. 고급 보기에서 위 다섯 영역과 실제 모듈/파일의 대응표를 열 수 있다. 개발자용 최소 공개 구조는 **World Definition → NPC Runtime → Game Adapter → Observation/Preview**, 그리고 선택적 World Simulation/LLM이다. 각 경계의 입력·출력·소유자·동기/비동기 여부와 흔한 실패를 한 페이지 표에 명시하고, 예측과 실제 실행의 흐름도 제공한다.

### 3.4 실행 전 동작 예측과 시나리오 비교 (v2 필수)

v1의 `Npc.Narrative/DayForecast`, `PlacementForecast`, `ReactionForecast`, `npc forecast/timeline` 및 Studio `BehaviorPreview`는 좋은 출발점이다. 이를 재사용하되 정적 정의 분석과 실제 독립 실행을 명확히 구분한다.

| 보기 | 언제 쓰는가 | 근거 및 한계 |
|---|---|---|
| **정적 예상 (Forecast)** | 실행 전, 직업과 목표·일정·장소만 수정하면서 | 기존 Narrative의 규칙 분석으로 하루 시간표, 가능한 행동·전제조건·장소, 예상 실패/폴백 표시. 외부 실행 결과나 LLM의 답을 보장하지 않는다. |
| **실행 예측 (Preview)** | 특정 초기 상태·seed·사건 가정에서 어떻게 진행되는지 확인할 때 | 실제 production runtime을 격리된 임시 world로 실행(기본 no-LLM). 이미 저장한 결정의 경우 기록된 plan/decision을 사용. 실행한 시나리오만 확정적으로 보여준다. |
| **What-if 비교** | 시간·날씨·식량·지역 상태·경로 차단 등 조건을 바꿀 때 | 동일 seed·초기 state·world hash에서 입력 하나 또는 명시한 차이만 바꾼 두 Preview. 행동·경로·결과·자원·사건의 차이와 첫 분기점을 보여준다. |
| **실제 결과와 비교 (Compare/Explain)** | 게임이나 정상 시뮬레이션에서 예측과 달라졌을 때 | 가정/입력/관측 사건/재계획/명령 결과 및 버전의 차이를 연결해 원인을 제시. 원인 데이터가 없으면 '설명 불가'로 표시, LLM에게 이유를 지어내게 하지 않는다. |

#### 사용자가 직접 보는 예시

```text
NPC: 대장장이 #02   상태: 평시 / 07:00 / 재고 정상
시간        예상 행동       이유 / 필요한 조건
07:00~08:00 집→대장간       근무 목표 활성 · 대장간 개방/정원
08:00~12:00 도구 제작       재료 충분 · Craft 허용 · 작업 시간
12:00~13:00 식사            식량/피로에 따른 규칙
13:00~18:00 제작/판매       주문 및 재고 · 성공 시 다음 스텝
18:00 이후 귀가/휴식        근무 종료
※ 이 시간표는 예시의 가정과 규칙에 의한 예상이다. 실제 이동·혼잡·이벤트·LLM 결과에
   따라 달라질 수 있다. 표시 구간은 게임 논리 시간이다.
```

상황을 바꾼다: 대장간 재료 부족 또는 시장 폐쇄. 어떤 노드가 불가능해지고 어느 폴백/다른 공급처가 선택되는지 두 시간표를 나란히 보여준다. M1~M3에서는 기존 지식·사건·플랜으로 검증 가능한 범위(예: 이동/근무/귀가, 장소 폐쇄)를 사용한다. M4~M5에서 구현한 뒤에만 재고·경제·사회 전이 예측을 활성화한다.

#### 예정 CLI (모두 향후 구현 과제)

```powershell
npc world forecast MyVillage --npc blacksmith_02 --horizon 1d --json
npc world preview MyVillage --scenario normal-day --seed 42 --no-llm --out reports/normal-day
npc world preview MyVillage --scenario market-closed --seed 42 --no-llm --out reports/market-closed
npc world compare reports/normal-day reports/market-closed --json
npc world compare reports/normal-day reports/actual-run --json
npc world explain MyVillage --npc blacksmith_02 --decision <decision-id> --json
```

설명은 하나의 기준 계약으로 반환한다(사실/관찰과 엔진의 결정 사유에 기반). `decisionId`, `npcId`, `tick`, `worldHash`, `planVersion`, 현재 목적, 사용한 사실의 출처, 검토한 행동 후보(상한), 허용·거절 이유 코드, 선택된 행동 및 규칙/캐시/LLM/폴백 출처, 상관 ID, 결과 이벤트, 최초 분기점과 이유를 포함한다. 중요 정보는 사람용 문장과 기계용 JSON 둘 다 제공한다. 모델의 숨은 추론 원문을 요구하거나 내부 추론을 사실처럼 표시하지 않는다.

예측 결과는 기본값으로 **운영 세계에 무영향**이어야 한다. Preview는 원본과 분리된 임시 snapshot/seed/저장 경로, 외부 동작 차단 및 비용 0의 no-LLM 설정을 사용한다. 외부 실제 게임까지 똑같이 재현하려면 기록된 결과 이벤트 또는 실제 연동 테스트가 필요하다. LLM을 실제 호출하는 실험은 비용·변동성을 명시하고 opt-in으로만 허용한다. "확정/가정 기반/미지원/불명"을 구분하며, 통계적 근거 없이 임의의 신뢰도 퍼센트를 제공하지 않는다.

## 4. 아키텍처: 작은 공개 인터페이스, 기존 코어, 선택형 세계 시뮬레이션

```mermaid
flowchart TD
    U["사람 / AI 코딩 에이전트"] --> C["npc CLI / World Studio"]
    C --> W["WorldSpec Authoring + Compiler"]
    W --> P["Validated WorldPackage / version/hash"]
    G["실제 게임 서버·게임 코드"] --> S["Game SDK / Language adapters"]
    S <--> L["InProc 또는 기존 TCP Link"]
    P --> H["Npc.Hosting: 공통 조립 및 수명주기"]
    H --> R["기존 Npc.Runtime: 결정론적 핫 루프 · SoA"]
    L <--> R
    R --> Q["Bounded replan queue / handoff"]
    Q --> B["기존 PlanStore · 검증 · 폴백"]
    Q --> AI["LLM Worker: tier/budget/circuit breaker"]
    AI --> B
    H --> SW["선택형 World Simulation"]
    SW --> ST["World snapshot / event journal"]
    SW --> ECO["경제 · 사회 · 사건 · 역사"]
    ECO --> SW
    SW --> BR["권한 있는 이벤트/명령 어댑터"]
    BR <--> R
    ST --> V["Read model / dashboard / QA"]
    R --> V
```

### 4.1 프로젝트 경계

다음은 신규 이름 제안이다. 새 프로젝트는 기능과 의존 방향이 실제로 필요할 때 추가한다. 가벼운 모듈은 처음에 폴더로 배치할 수 있으며, 무조건 csproj를 늘리지는 않는다.

| 계층 | 기존 유지/변경 방향 | 책임 |
|---|---|---|
| `Npc.Contracts/Core/Planning/Runtime` | 유지 | 값 타입, 플랜, SoA, 실행·스케줄링·검증. LLM·DB·UI 직접 참조 금지 |
| `Npc.MasterData`, `Npc.Narrative` | 유지·재사용 | v1 데이터 검증·파생물 처리, 설명/예측 |
| `Npc.WorldSpec` (제안) | 추가 | 직관적 스키마, 파서, 정규화, ID lock, 컴파일/검증/차이 |
| `Npc.Hosting` (제안) | `Npc.Host`에서 공통 조립 코드 추출 | 인프로세스/서비스 양쪽의 동일 runtime 구성·수명주기. 독립 웹 호스트 UI와 분리 |
| `Npc.Sdk` (제안) | 추가 | 게임 개발자가 쓰는 작은 C# 공개 API, event/command adapter, ID 변환 |
| `Npc.Gateway/Wire` | 유지 | 기존 TCP, 배치·협상, 인증·재연결, 기록/재생. 제품 v2와 wire protocol v2는 다른 개념 |
| `Npc.Llm/Memory` | 유지·확장 경로 분리 | 모델 gateway·비용 상한·validation·재계획, cold memory read |
| `Npc.World` (제안) | 추가 | 독립 세계의 논리 시간·소유권·경제·사회·지역 사건·history. 기존 NPC runtime과 data adapter로만 연결 |
| `Npc.World.Storage` (제안) | 추가 | append journal, snapshot, 복구, read models; I/O는 핫 루프 밖 |
| `Npc.Host` / CLI / Studio | 유지·개선 | 동일 조립과 서비스를 이용. 엔진의 세 번째 구현을 만들지 않음 |

**실제 오브젝트 상태·물리·경로·인벤토리·전투 권한은 모드에 따라 한 곳에만 둔다.** 중요: v1의 `Npc.Runtime`에 `Npc.Llm` 또는 `Npc.Memory`의 의존 간선을 넣지 않는다. 새 세계 도메인과 runtime도 서로 직접 상태 배열을 수정하지 않는다.

### 4.2 세 가지 적용 모드

| 모드 | 사용자 대상 | 권한/시간 |
|---|---|---|
| Embedded | C# 소형·중소형 PC 게임, 툴 | 게임이 clock·실제 위치/행동 결과를 소유. 동일 프로세스에서 기존 event/command 경계 사용. DB·HTTP·LLM 필수 아님 |
| Sidecar | 온라인 게임, C++/Go/Rust/Python 등 이기종 서버 | 게임 서버가 최종 상태·tick을 소유. 별도 NPC 프로세스는 파생 인지·플랜, 비동기 명령; SDK/기존 TCP 사용 |
| Standalone Living World | 설계·경제 실험·오프라인 관찰 및 독립 시뮬레이션 | World가 세계 사실·경제·시간을 소유하며 검증된 simulation adapter가 액션 결과를 만든다. 실제 게임으로 export/연결할 때 권한을 명시적으로 전환 |

초기 Embedded는 인프로세스 `IGameServerLink` 어댑터로 같은 실행기를 사용하도록 한다. **`RunTick`만 직접 호출해서 이벤트 배수, 플러시, tick 경계, snapshot 규약을 건너뛰지 않는다.** SDK가 전송 버퍼를 교체하되 공통 루프 계약은 유지한다. C# 게임 엔진의 렌더 스레드나 물리 스레드를 장시간 블록하지 않는다.

### 4.3 SDK 공개 API 최소화

아래 코드는 **목표 사용법 의사코드**이며 현재 존재하는 API가 아니다. 중요한 결정은 호출 수, 계약, 오류 처리이며 이름은 구현 시 고정한다.

```csharp
// .NET 10, 예정 API
await using var npc = await NpcWorld.OpenAsync(
    "MyVillage/world.yaml",
    new WorldOptions { Mode = WorldMode.Embedded, Llm = LlmProfile.None },
    cancellationToken);

// 게임 루프의 한 프레임/고정 틱에서:
// 준비한 이벤트를 입력하고, 마지막에 권한 있는 게임 틱 동기화를 한 번 전달한다.
npc.SubmitEvents(eventBatch);      // 비동기 왕복·LLM 대기 없음
npc.PublishTick(gameTick);

// 수신된 명령을 게임 스레드/권한 있는 게임 서비스에서 실행
while (npc.TryReadCommands(commandBuffer, out int count))
{
    for (int i = 0; i < count; i++)
    {
        // 게임 서버가 경로, 결과, 재고, 판정을 결정한다.
        // 성공/실패/지연 결과는 반드시 명령의 correlation을 가진 GameEvent로 반환.
        gameAdapter.Execute(commandBuffer[i]);
    }
}

// 게임 스레드에서 관리 질의/DB/network를 기다리지 않는다.
// SDK는 진단용 읽기 질문을 독립 경로로 제공한다.
```

공개 SDK는 아키타입·POI·아이템의 이름과 강타입 ID 변환, spawn/update, tick sync, result event, batch buffer, dispose, 상태 이벤트, 연결 및 진단으로 구성한다. 내부 플랜이나 배열 인덱스를 직접 노출하지 않는다. 명령 실행 결과가 늦으면 다음 틱에서 처리하도록 한다. 상관 ID와 중복·갭은 내부 자동화하되 디버깅에서는 명확히 표시한다.

Sidecar SDK도 같은 개념을 사용한다. C# sample → Python 기존 sample을 교체/비교 → C++ SDK → Go/Rust 순서를 권장한다. **바이너리 링크 라이브러리부터 만들되 모든 언어 SDK의 동시 신규 개발은 MVP 조건으로 삼지 않는다.** SDK는 기존 golden wire vectors와 호환·conformance 테스트를 통과해야 한다.

### 4.4 상태의 권한과 일관성

v1에서 게임 서버는 이동/체력/인벤토리/전투 최종 결과를 소유한다. v2에서도 실제 게임 연동 시 원칙은 동일하다. Living World의 시뮬레이션 도메인을 게임 서버의 규칙과 중복으로 운용하지 않는다.

| 데이터 | Embedded / Sidecar | Standalone |
|---|---|---|
| 실제 이동·전투·인벤토리 | 게임 엔진/서버 | 독립 simulation adapter |
| 생성/소멸·tick | 게임 서버 | World clock |
| NPC 의도·플랜·인지 LOD | NPC runtime | NPC runtime |
| 경제·생산·재고·소유권 원장 | 게임 권한 서비스/계약된 단일 경제 소유자 | World economy |
| 관계·기억 사실 | 성공/실패의 권한 있는 이벤트 기록자 | World social store |
| 사건·역사 | 권한 있는 이벤트의 Projection | World journal/read model |
| LLM 출력 | 검증할 제안, 사실/상태를 직접 쓰지 않음 | 동일 |

연동 게임이 자체 경제를 소유한다면 World economy는 읽기 전용 projection으로 동작한다. 게임 쪽 재고와 World 원장이 동시에 쓰이는 구조 금지. 특정 도메인의 권한을 위임할 때는 명시적 단일 writer, 이전/복귀 조건, idempotency를 정의한다. 실제 서비스에서 인증/권한/재연결을 검증한다.

## 5. WorldSpec 컴파일러 및 간단한 도입 경험

### 5.1 파일과 스키마

```text
MyVillage/
  world.yaml                 # 단순 사용자/AI의 편집 원천 (JSON 동등 형식 지원)
  world.lock.json            # 이름 → stable 코드/비트/ID, 삭제된 ID tombstone
  world.schema.json          # 버전 고정된 실제 입력 스키마
  content/                   # 규모 확대 시 선택적 파일 분할 및 애셋 참조
  scenarios/                 # 사용자 검수와 재현 조건
  .npc/generated/            # 파생 v1 masterdata, plan manifest, bundles
  state/                     # 운영 상태, gitignore
  reports/                   # 검수/성능 리포트
```

- manifest는 schema/compiler/runtime/contract/prompt/plan 버전과 각 artifact hash를 담는다.
- 월드 정의는 사용자-facing 선언 하나로 시작하며 규모가 커지면 참조를 나눌 수 있다.
- ID는 이름 순으로 매번 새로 배정하지 않는다. 최초 확정한 ID를 lock에 보존하고 삭제는 tombstone을 남긴다. 같은 원천, lock, seed에서 동일한 생성물이 나와야 한다.
- 컴파일은 임시 디렉터리에서 전부 생성하고 기존 `MasterDataValidator`와 실제 loader를 통과한 뒤 atomic publish. 실패 시 실행 중 valid snapshot 유지.
- 변경 impact가 plan prefix hash에 영향을 주는지 먼저 알려준다. `world diff` → 실행 계획 → `world build` → 선택적 pre-bake 순서.
- `npc world import-v1`는 기존 masterdata/planstore를 복사/참조하는 호환 프로젝트를 만든다. v1 숫자 코드, 비트, 생성물 provenance를 보존한다. 원본을 덮어쓰지 않는다.
- v1 액션/플래그/버킷 한계를 초과하면 문제 위치·이유·지원 방법을 표준 진단으로 제공한다. 임의의 고정 enum 확장은 별도 계약 변경 및 migration이 필요하다.
- 간단한 선언을 생성하는 것과 실제 유효한 행동을 만드는 것은 다르다. 사용 불가능/갈 곳 없는 역할, POI 정원 초과, 고아 ID, 존재하지 않는 레시피, 비용 초과, fallback 교착을 시작 전에 확인.

### 5.2 CLI 명세 (계획)

| 명령 | 기능 | 완료 증거 |
|---|---|---|
| `npc demo --preset village --no-llm` | 자체 포함 데모 1-command | NPC 이동·일정, 웹 지도·최종 리포트 |
| `npc world init <dir>` | 개발 프로젝트 템플릿 | 다른 디렉터리에서 실행 가능 |
| `npc world validate <dir> --json` | 구조/의미/마스터 원천/제약 검증 | 명확한 오류 코드와 JSON 포인터, 수정 힌트 |
| `npc world build <dir>` | deterministic compiler | manifest + artifact hash + 잠금 |
| `npc world diff <dir> --json` | 영향 범위/플랜 invalidate | 기존 산출물 보존, 새 hash |
| `npc world run <dir> --profile local` | world/host 실행 | 실제 world tick, dashboard |
| `npc world export-link <dir>` | game SDK용 bundle | hash/role/ID lookup/contract |
| `npc world test <dir> --scenario <id> --json` | headless 도메인 시나리오 | 통과·실패·차단 조건의 별도 JSON |
| `npc world replay <file>` | 결정/사실/입력 리플레이 | hash + 최초 불일치 위치 |
| `npc world inspect <dir> --json` | 상태/비용/계획/이벤트 조회 | 게임 시각, 샤드, 외부 LLM 여부 |
| `npc world forecast <dir> --npc <id> --horizon 1d --json` | 정적 하루 예상 / 행동 조건 | 예상 시간표, 조건, 후보, 불확실성·폴백 |
| `npc world preview <dir> --scenario <id> --no-llm --json` | 실제 runtime의 격리된 실행 예측 | initial/input/state hash, 사건/결정/결과, 운영 상태 불변 |
| `npc world compare <expected> <actual> --json` | what-if 및 예상-실제 비교 | 조건 차이, 최초 분기와 영향, 알려지지 않은 원인 분리 |
| `npc world explain <npc-id>` | 왜 이 행동을 했는가 | 목표, 상황 입력, 선택·거절 이유, 실행 결과 |

기존 `npc init/validate/regen/plan/review/pin`, `npc-server doctor`, `--loopback/--link tcp` 등을 삭제하지 않는다. 새 명령은 같은 라이브러리 함수를 호출하는 사용성 계층이다. CLI/Studio/MCP에서 검사 논리를 중복하지 않는다.

## 6. Living World 모델

기존 v1의 공유 플랜 및 반복 일정에서 점진적으로 **장소·경제·관계·사건이 다음 의사결정에 영향을 주는 상태**를 추가한다. 개인의 텍스트 대화만 풍부하게 생성하는 것은 Living World의 구현 완료가 아니다.

### 6.1 NPC / 가족 / 조직 / 장소

- NPC 고정 정의(직업, traits, 허용 동작)와 런타임 상태(욕구, 현재 목적, 가용 리소스, 피로, 소속)를 분리한다.
- 욕구·우선순위는 제한된 정수/정규화 값으로 관리하며 목표 선정은 규칙/utility/기존 플랜을 먼저 사용한다. 모든 NPC에 복잡한 감정 모델을 강제하지 않는다.
- NPC-NPC 관계는 실제 상호작용한 대상 중심의 희소 edge. N명의 전체 NxN 관계 배열을 만들지 않는다. 기억은 유형, 상대 ID, 논리 tick, 중요도, 검증된 결과를 기록한다.
- 가족, 상점, 길드, 세력 등 집합은 필요한 경우 별도 entity과 역할/재고·정책을 가진다. 대표자와 행동 권한을 둔다.
- 지역은 인구/접근 가능 장소/생산력/날씨/위험 및 교역 연결을 갖고, 원거리 세계의 집계와 근거리 entity 사이 일관성을 유지한다.

### 6.2 경제 (첫 번째 실제 Living World 기능)

M4에서 먼저 다음 좁은 경제를 구현한다. 물건은 생산되어 입고되고, NPC가 필요로 하며, 거래를 통해 자원이 이동한다.

| 기능 | 규칙 |
|---|---|
| 생산/소비 | 레시피 입력 자원, 생산 시간, 재고·설비 용량, 출력. 입력 차감/출력 추가를 하나의 원장 트랜잭션으로 기록 |
| 시장 | 주문·가격·거래 제한, 재고와 수요에 따른 bounded 가격 규칙(예: 이동 평균, 반응 상한). 가격은 deterministic 정책, LLM이 임의 가격/코인을 만들지 않음 |
| 재고/소유권 | 수량·가격·통화는 정수 단위 혹은 명시 고정소수점. 음수·복제·중복 처리 금지 |
| 이동/수송 | 실제 게임에서는 path/도착 이벤트가 성립할 때만 입고. 독립 모드에서는 이동 소요 및 capacity를 시뮬레이션 |
| 결제 | 거래 요청/예약/확정/실패 상태, operation ID, 원자적 자원 변화. timeout 또는 재시도해도 중복 결제 방지 |
| 충격 사건 | 공급 감소, 길 폐쇄, 새로운 수요, 생산 중단. 상태 변화로 행동이 바뀌는 것을 증명 |

**핵심 데모:** 농부가 빵 재료를 생산하고 상점에 공급한다. 품절 때 상인은 가격/구매 요청을 조정하며, NPC는 다른 판매처나 대체 식량/일정을 찾는다. 교역로를 닫으면 공급 감소와 재고/가격이 변하고, 다시 열면 정책에 따른 회복이 일어난다. LLM 없이도 입력 변화에 의해 실제 결과가 달라지고 전체 자원 수지가 설명 가능해야 한다.

### 6.3 사회 및 세계 사건

M5에서 관계와 세계 사건을 경제 위에 얹는다.

- 거래 성공/실패, 도움, 약속 이행, 갈등 등 **검증된 사건**이 NPC-NPC 우호도와 reputation에 영향을 준다. 관계 변화가 다음 행동의 파트너 선택 등에 반영된다.
- NPC의 기억은 무한한 자유 텍스트 transcript가 아니다. 최근 핵심 사건 N개와 중요도·만료·요약. 읽기 컨텍스트의 크기는 상한이 있다. 기록자 권한을 단일화하고, 오래된 정보는 사실적 요약을 유지하거나 보존 정책에 따라 제거한다.
- LLM이 중요한 사건을 요약하거나 의사결정 방향을 제안할 수 있다. 제안은 구조화되어 실제 규칙에 대한 검증을 거친다. 세계 역사에 기록되는 것은 **실제 발생한 사실**과 검증된 결과이며 생성한 문장은 필요하면 별도 표시한다.
- 일자별 역사 타임라인은 어떤 이벤트가 원인인지 연결(원인 ID/관련 NPC/장소/전후 상태).
- NPC나 조직의 숫자 증가, 이주 등은 단계적으로 추가하며 모든 결과는 ID·tick·authority·cause가 기록된 데이터로 재현 가능해야 한다.

### 6.4 인구/거리별 시뮬레이션 및 LLM 예산

기존 `CognitionScheduler`, `LodUpdater` 및 관심 영역 개념을 확장하되 인지 LOD와 사회 시뮬레이션 fidelity는 서로 다른 지표다. 실제 게임 서버가 플레이어 거리와 이동 권한을 제공하는 Embedded/Sidecar와 독립 모드의 가상 관심 카메라를 구분한다.

| 수준 | 조건 예시 | 처리 |
|---|---|---|
| L0 Active | 플레이어 근접/상호작용/중요 사건 | 기존 runtime 10Hz 처리, 실제 이동·상호작용, 규칙 및 필요시 고품질 모델의 비동기 재계획 |
| L1 Local | 동일/인접 존, 보이지 않지만 중요한 상태 | 기존 계획 유지, 낮은 빈도의 필요 변화 검사, cache/경량 모델 제한 |
| L2 Remote | 먼 존 · 일반 사건 | 일정·간단한 이동 및 지역 경제를 논리 초/분 단위 집계, 개체별 LLM 없음 |
| L3 Dormant/Aggregate | 비활성 지역 | 예약된 사건/지역 집계로 진행. 접근 시 정확한 개인 상태로 materialize, 필요하면 catch-up |

주파수의 구체적 숫자는 실제 측정과 목표 게임에 따라 조정한다. 예시로 L1 1~2Hz 인지, L2 게임 시간 1~5분 이벤트, L3 게임 시간 15~60분 집계. **v1 틱 주파수와 LOD 전환을 일괄 변경하지 말고 새 도메인에 적용한 뒤 성능/동작을 비교한다.**

- 활성화/비활성화 시 재고와 자원·인구·생산량의 합이 보존되어야 한다. 새 NPC의 구체 상태는 stable ID/seed/ledger를 사용한다. 끄고 다시 켜도 재고·코인·이벤트가 복제되지 않는다.
- AOI/zone, 업무/사건 구독으로 지역성 보장. 매 틱 모든 NPC×모든 NPC, 모든 POI 대조 금지.
- 공통 유사 상황은 기존 플랜 캐시를 쓰고 중요도·새로운 상황·목표 실패·예산에 따라 재계획을 선정한다. 각 LLM worker는 queue length, deadline, 최대 in-flight/토큰/일일 비용, 중복 요청을 제어한다.
- budget exhaustion = 명확한 강등/기본 행동. 모델 호출 한도는 *특정 예산 내에서* 계측한다. 무제한으로 수만 NPC에게 요청하지 않는다.
- 추론 결과에는 world version/tick·NPC ID·기존 계획/목표 버전·request ID 등이 필요하다. 늦게 완료된 결과는 재검증 또는 폐기하며 항상 스텝 경계에서만 적용한다.

## 7. 영속화, 재생, 운영

### 7.1 논리 시간과 사실 기록

- `WorldTick` 또는 existing `Tick`에서 파생된 명시적인 논리 시간만 사용한다. 벽시계는 호스트 스케줄러/계측 전용.
- v1의 단일 writer 정렬을 유지한다. World 동작은 tick 경계에서 권한 있는 사건 순으로 진행하고 변경된 사실을 event journal에 기록한다.
- 규칙 기반 standalone 실행은 동일 world version, seed, 초기 state, 입력 사건, **확정된 LLM 결정 기록**이 있으면 재생 결과 state hash가 동일해야 한다. 라이브 LLM을 다시 호출해 동일 결과를 요구하지 않는다.
- TCP 라이브 환경은 네트워크 도착 시점에 따라 다를 수 있다. v1과 동일하게 도착 순서를 기록하여 record/replay를 수행하고 미기록 라이브 실행 두 번의 결정론을 주장하지 않는다.

### 7.2 저장 모델

초기에는 단일 머신용 지속 저장과 in-memory 모드를 제공한다. SQLite WAL 기반 예시 또는 파일 append journal+atomic snapshot을 비교 평가해 하나를 기본 구현으로 선정하되, API 경계부터 만들고 DB 프레임워크를 먼저 강제하지 않는다. V1 snapshot을 보존하고 v2 world state를 별도 버전으로 둔다.

- 이벤트: world ID, shard ID, epoch, logical tick, seq, actor, operation/correlation ID, type, payload version, cause, resulting facts.
- 경제 동작은 하나의 트랜잭션에서 원장 변화와 outbox 기록. 소비와 수신 확인은 idempotent key, 재시도 정책 명시.
- snapshot은 일관된 tick boundary와 journal high-watermark를 저장; 복구는 snapshot + 뒤의 이벤트 재생. 부분/깨진 파일이나 다른 world hash를 검출.
- hot loop에서 DB·파일 I/O 호출 금지. 준비된 배치 및 bounded writer/storage worker 사용. 단, 손실 불가 원장은 영속 확인 후 확정하고 queue가 찼다면 안전하게 진행을 늦추거나 거절한다. durable 확인 전 성공을 보고하지 않는다.
- 운영자는 저장/복구/리플레이, 상태 질의, 장애 원인과 처리량을 진단한다. 중복 이벤트/메시지 유실/스토리지 실패/오래된 인증/스키마 mismatch fault injection 포함.
- 기본은 실행 중 논리 시간이 흐르는 것. 프로세스가 중단된 동안의 catch-up은 옵션으로 제한 범위를 갖고, 매 tick 무한 재생이 아니라 명시적인 예약 효과/집계로 처리. 시스템 시계 변경에 따라 돈이 늘지 않도록 한다.

### 7.3 보안/LLM

v1의 구조화 prompt, player input 격리, 검증, 비용 hard cap, native core no LLM 원칙을 유지한다. 저장된 자유 텍스트나 외부 문서를 prompt에 넣더라도 도구 명령을 따르게 하지 않으며 AI 제안의 권한은 읽기/제안으로 제한. 데이터 접근/삭제, user memory TTL, 감사·비밀 관리, 서버 관리자 인증을 별도 검증한다. dotLLM은 GPLv3 별도 프로세스 경계를 유지하며 v2 embedded에 직접 참조하지 않는다.

## 8. World Studio와 AI 에이전트 사용성

기존 Npc.Studio 및 dashboard의 시작·직업·NPC·지역·검증·고급 화면을 버리지 않고 목적 중심으로 재구성한다.

| 기본 화면 | 사용자의 질문과 답 |
|---|---|
| 시작 | 기존 preset, 새 월드, 기존 v1 import, 한 장짜리 개념 지도, 실행/보기 |
| 행동 예측 (실행 전) | 오늘의 예상 시간표, 선택 가능/불가능 행동, 조건, 폴백. 예상 근거와 한계 확인 |
| What-if / 비교 | 서로 다른 시나리오 나란히 실행, 조건 1개 변경, 시간표·행동·사건 및 최초 분기와 원인 비교 |
| 세계 지도 | 지역, 장소 종류, NPC, 경로/현재 목적과 상태, AOI/fidelity |
| NPC | 이름, 직업, 목표, 허용 행동, 상태, 관계, 기억, 예정 활동, 마지막 선택 이유. 후보와 거절 사유, 결과 이벤트 및 실제-예상 차이 |
| 경제 | 자원 재고, 생산/소비 합계, 주문·가격, 공급망, 결제 성공/실패, 이상 상태 |
| 사회/역사 | 실제 상호작용, 관계 그래프(희소), 일자별 중요 사건, 원인 연결 |
| 시뮬레이션 | 시작/정지/배속/1일 진행, seed 고정, 사건 주입, 비교 리플레이 |
| 진단 | 사람에게 쉬운 오류 설명과 JSON, 원천 위치, LLM 비용/폴백/queue, p95/p99, 장애 여부 |
| 고급 | v1 마스터·버킷/프리베이크·ID·와이어 설정(기본 화면에서 숨김) |

화면에서 저장 시 실제 검증/컴파일/원자 반영을 호출한다. UI가 배경에서 별도의 원천 데이터를 생성하거나 런타임 상태를 직접 덮어쓰지 않는다. 대량 NPC는 지도 cluster/zone 집계, 페이징, 제한된 live subscription을 사용해 관측 기능 때문에 시뮬레이션이 느려지지 않도록 한다.

AI 에이전트가 더 잘 사용하도록 다음을 요구한다.

1. 하나의 짧은 `AGENTS.md` / 작업 스킬에서 `world init/validate/build/test/explain` 순서를 안내한다. 상세 설명은 링크로 분리.
2. 현재 스키마, 지원 개념 및 오류 코드/수정 힌트가 machine-readable. 예제 payload/CLI 출력은 golden fixture와 drift 검증.
3. 플랜, 세계 데이터, 실제 게임 행동을 각각 검증한다. 설정 변경 전 `forecast`와 `preview`로 기대 결과를 명시하고, 변경 후 `compare`의 관찰 근거·첫 분기점을 읽어 예상이 맞는지 확인한다. 운영 상태에 쓰지 않는 격리된 재현 실험을 기본으로 한다. `build success`, 빈 실행 또는 스크린샷만으로 행동 구현 완료를 선언하는 것을 금지.
4. 기본 CLI는 비대화형으로 동작하며 `--json`, 종료 코드, manifest, 로그 경로, 시나리오 결과를 제공. LLM/MCP 없이도 모든 기능이 가능. MCP는 선택적 도구 표면이며 권한/쓰기 옵션을 명시.
5. 에이전트가 기존 세계를 전부 다시 만들지 않고 안정 ID를 지키며 수정 범위와 비용/재생성 영향을 확인한 뒤 워크스페이스 copy를 테스트하고 승인된 변경만 반영.

## 9. 성능과 성공 기준 (목표, 미측정)

### 9.1 도입성 검증이 최우선

| 구분 | 목표/측정 |
|---|---|
| U01 | 깨끗한 Windows/Linux 배포 폴더에서 첫 NPC 동작과 지도까지 1개 명령. 설치 완료 후 5분 이내 목표; 추가 도구/API 키 불필요 |
| U02 | 단순 세계 생성은 1개 사용자 선언 입력과 안정 ID lock. `validate/build/run` 3개 명령으로 60 NPC 첫 회차 실행; 수동 파생물·숫자 편집 0회 |
| U03 | 기존 소스는 모르는 C# 개발자 혹은 새 코딩 에이전트가 sample을 보고 문서 1장/API로 1개 실제 게임 액션 연동. 기존 방식과 시간·수동 단계·오류 재시도 횟수 비교 |
| U04 | 잘못된 역할/ID/POI를 넣으면 문제 위치+구체적 수정 힌트로 실패, 자동 복구 후 이전 유효 상태 유지. LLM 미연결에서도 실제 상태 확인 |
| U05 | `npc world test`가 정상 시나리오와 고의로 결과가 틀린 negative control을 판별. 무실행/비어 있는 결과가 통과하지 않음 |
| U06 | **구조 이해 시험:** 저장소 처음 보는 개발자도 개념 지도/Quickstart만으로 어떤 파일을 수정하는지, 누가 clock·실제 상태를 소유하는지, 언제 LLM을 호출하는지, 어디서 결과와 오류를 보는지 설명한다. 10분 이내 목표, 내부 소스 탐색 불필요. |
| U07 | **실행 전 위임 가능성:** NPC 하루의 대표 행동·선택 조건·불가 행동·fallback을 예상 시간표에서 설명하고, 선택한 조건 변화의 방향을 실행 전에 예측하는 시간을 v1 대비 측정한다. |
| U08 | **가설 검증:** 두 Preview에서 seed/초기 state 및 하나의 변경 조건을 고정, 실제 실행 결과에서 최초 분기·실패/성공 이유를 찾는다. same-input deterministic replay hash 일치, negative control 불일치, 원인 없는 실패는 미설명으로 처리. |
| U09 | **안전성:** Preview/Compare는 원본 설정/state/ledger/실제 외부 서버에 변경을 일으키지 않으며 기본 LLM 비용 0. 운영 데이터가 바뀌는 시나리오는 별도 검증된 sandbox로 실행. |

U01~U04, U06~U07은 동일 초기 상태에서 기존 v1 사용법과 v2 사용법 비교. 각 경로 최소 3회 측정하고 숙련도, 준비 상태, LLM 사용 여부를 기록한다. 목표를 만족하지 못하면 더 많은 기능보다 진입 경로 개선을 우선한다.

### 9.2 런타임·품질·비용 검증 목표

| 검증 | 목표 |
|---|---|
| P01 | 5,000 NPC v1 호환 부하를 같은 입력, 릴리즈 빌드, 동일 하드웨어/계측/비LLM 조건으로 재측정. v1 p99 대비 허용 회귀 <=10%를 우선 목표로 하되 20ms tick budget 초과 0, allocation baseline/bytes per tick 보호 |
| P02 | 단계적 1천 → 5천 → 1만 → 5만 NPC. active/remote/dormant 분포(예: 활성 1천), 이벤트 밀도와 실제 행동 수를 명시할 것. 단일 머신 50,000 지속 주민은 **설계 목표**, 모두 full-fidelity가 아님 |
| P03 | standalone 단일 shard 다시간(우선 1시간, 장기 24시간 목표)에서 시간/재고/인구/통화·관계 cap invariants, bounded queue, 메모리 안정성. 지원/검증 환경과 snapshot I/O 별도 보고 |
| P04 | LLM 결과 없이 100% 진행, T1/T2 분리, capped budget. 비용·요청/초·토큰·캐시·fallback·decision latency의 실측. 오류/지연/중복/늦은 응답은 게임 핫루프를 기다리게 하지 않음 |
| P05 | 같은 standalone seed+기록 입력/결정으로 replay hash 일치; 부정 대조군(변경 input/event) 불일치; crash/restore 재생 |
| P06 | 공급 중단 시 production/price/alternative choice가 인과적으로 변화하고 회복할 것; 다른 권한 서비스가 재고를 중복 수정할 수 없어야 함 |
| P07 | user-controlled 게임에서 이동/아이템 상태가 실제로 변화하고 불가 행동은 실패 이벤트와 폴백이 발생. 빌드+창 열림만으로 통과 아님 |
| P08 | 2개 이상 존/샤드 이전에서 소유권 이동, epoch, 중복 전송·복구·순서 역전·중단·이동 재시도 시험. 실제 별도 프로세스/노드 측정 없이 분산 확장 성공 선언 금지 |

성능 예시 값은 초기 gate 설계용이다. 대상 5,000 NPC의 **인지 틱 처리 시간**과 50,000 주민의 **다수 집계 세계 업데이트 시간/메모리/I/O**는 동일한 척도로 합치지 않는다. 산출물에 하드웨어, commit, world manifest, seed, 실행 옵션, active/fidelity 분포, 실제 clock와 workload, raw metrics 및 미검증을 기록한다. v1의 숫자를 새 설계의 실제 수치로 복사하지 않는다.

## 10. 단계별 구현 계획

모든 항목은 **미착수 설계 과제**다. 사용자 승인 없이 체크 완료로 표시하지 않는다. 단계 간 의존성은 M0 → M1 → M2 → M3 → M4 → M5 → M6. World 도메인은 MVP 사용성이 안정된 뒤 도입한다.

### M0 — 베이스라인과 새 계약 준비 (P0)

- [ ] V2-001: v1.0.0 계약·masterdata·성능·사용 흐름의 pinned baseline 확보. 새로운 측정 결과와 역사적 CSV를 구분하는 report manifest 정의.
- [ ] V2-002: `docs/reference_link.html`, `reference_masterdata.html`, `reference_metrics.html` 및 `CLAUDE.md`의 실제 제약 검토. v2 설계 승인 후 관련 레퍼런스에 새 인터페이스의 intended contract 추가. 현재 문서가 구현된 것처럼 바꾸지 않는다.
- [ ] V2-003: 런타임 경계·테스트 분류 및 임시 호환성 회귀 테스트 정리. wire golden, fallback, allocation, replay 그대로 유지.
- [ ] V2-004: v2 target API·사용성/성능 gate 정의. 테스트용 외부 LLM 호출은 opt-in, 기본 비용 0.

**Gate:** 기존 기본 테스트/무료 smoke 통과, v1 행동·와이어 변경 없음. 실제 비교 기준 기록.

### M1 — 단순 CLI + WorldSpec, 지켜야 할 기존 기능 (P0)

- [ ] V2-101: `npc demo` 한 명령, self-contained packages에서 no-LLM 기본 데모.
- [ ] V2-102: WorldSpec의 versioned JSON schema 및 사용자 YAML parser, normalize, 기본 preset village. 단일 원천과 안정 ID lock.
- [ ] V2-103: 기존 masterdata compiler mapping → 기존 validator/loader/derived generation/폴백 manifest. 임시 출력, atomic commit, unsupported feature/제약 오류.
- [ ] V2-104: `world init/validate/build/run/diff/inspect`와 JSON/exit code, 기존 v1 CLI 호환.
- [ ] V2-105: 기존 v1 세계 import/compare, 재생성 반복 및 원본 파일 보존.
- [ ] V2-106: 초심자 Quickstart 및 3회 사용성 A/B. 입문 화면의 '고급 기능' 분리.
- [ ] V2-107: 1장 개념 모델·데이터 소유권·실행 흐름, 입문/개발자/고급 문서 분리, `explain --overview`와 구조 이해 시험 U06.
- [ ] V2-108: 기존 `Npc.Narrative`의 forecast/placement/reaction 및 `BehaviorPreview` 재사용. 정적 시간표, 행동 후보·전제조건·폴백, 사용자에게 알려진 가정/한계와 JSON 표시.
- [ ] V2-109: no-LLM 격리 Preview 및 What-if 시나리오 실행. 같은 초기 state/seed에서 normal day vs POI 폐쇄/경로 불가 조건, 실제 runtime 결과, 안전한 임시 저장 경로.
- [ ] V2-110: 예상-실제 결과 Compare·결정 설명 계약, 원인/결과 이벤트 및 첫 분기점, 설명 불가 상태. 예측·검수 U07~U09의 정상/negative control과 무영향 검증.

**Gate:** 깨끗한 배포에서 1-command 데모, 새 60 NPC 세계를 실행, valid~invalid 대조, 변환 해시/ID 안정. **내부 코드를 읽지 않고 구조·예상 하루를 설명하고, 상황 변경 후 실제 Preview 결과와 비교해 이유를 찾아야 한다(U06~U09).** 불확실한 예상은 명시하고 Preview의 원본 무영향 검증. 기존 v1 회귀 없음.

### M2 — 공통 호스트와 Embedded SDK (P0)

- [ ] V2-201: Host의 조립을 `Npc.Hosting` 공통 코드로 추출. 기존 service와 inproc adapter 동일한 코어 사용.
- [ ] V2-202: C# 공개 SDK API의 batch/tick/command/result/IDs/lifecycle/진단 구현. network/web/DB를 불필요하게 참조하지 않음.
- [ ] V2-203: 10~100 NPC 실제 게임 샘플 (단순 top-down world, 물건 획득·이동·성공/실패 결과). LLM 없이 시작.
- [ ] V2-204: game-engine integration contract tests: tick sync, ID mapping, pause/resume, 중단/종료, stale response/timeout, event duplicate, actual game state.
- [ ] V2-205: 5,000 NPC baseline parity, 실제 범위의 샘플 비교. 타깃 게임에서 SDK의 게임 루프 비용과 allocations 분리.

**Gate:** 작은 게임에 별도 서버 없이 연동. command와 result가 실제 게임 권한 상태에 대응. 5,000 v1 호환 성능 재측정. 내부 재작성 금지.

### M3 — Sidecar SDK + 도구 통합 (P0/P1)

- [ ] V2-301: game developer-facing client SDK, 기존 TCP wire V1/V2 인식 및 협상. 충돌 없는 correlation/seq/재전송, 배치, auth, 상태 추적.
- [ ] V2-302: C# SDK + Python 샘플/참조 codec golden 비교; 다음으로 C++ SDK. Go/Rust binding은 독립 과제로 둔다.
- [ ] V2-303: `world export-link`, conformance를 간편 실행하는 명령과 정상/위반 샘플. localhost/서비스 배포 프로파일.
- [ ] V2-304: Studio 기본 흐름 통합, CLI/MCP 같은 코어, 5개 기본 화면: 시작/지도/NPC/플레이/진단. 선택적 LLM profile과 비용·fallback 노출.
- [ ] V2-305: 실제 이기종 game-server 샘플 및 roster, 가까운 이벤트, 정상/timeout/reconnect/state 권한 검증.
- [ ] V2-306: Studio 기본 흐름에 개념 지도·예측 시간표·What-if 양쪽 비교 및 실제 기록의 이유 설명 화면. SDK 게임 결과 또는 기록된 이벤트 연결, 외부 판정의 불확실성 구분. CLI와 동일 검증/설명 코어.

**Gate:** 게임 서버는 위치·결과 권한을 유지하며 SDK만으로 도입; 원래 v1 conformance 테스트와 상위 SDK 테스트 통과. 구조·사용·예측의 대표 경로를 Studio/CLI 둘 다 검증하고 U01~U09 미통과 항목을 해소. **M3이 v2의 첫 사용성 중심 출시 후보**이며 Living World가 완성되기 전에도 유용해야 한다.

### M4 — Standalone World, 경제, 영속성 (P1)

- [ ] V2-401: World clock, 단일 authoritative state, Simulation adapter와 scheduler. Embedded/Sidecar는 기존 authority 유지.
- [ ] V2-402: epoch, stable entity IDs, event journal/outbox, snapshot, recovery, replay. in-memory와 단일 머신 durable adapter. unclean exit/partial write/duplicate fault tests.
- [ ] V2-403: 제한된 생산·소비·레시피·재고·거래·가격 정책 및 시장 ledger; NPC는 계획을 제출하고 성공/실패 이벤트를 받음.
- [ ] V2-404: no-LLM 100~1,000 NPC 마을 demo와 공급 중단/복구 scenario, 재고 수지·원장 invariant 테스트.
- [ ] V2-405: World Studio 경제·이벤트 이력·가상 시간 제어. 비교 시나리오 A/B와 headless acceptance. 기존 Forecast/Preview/Compare에 경제 가정·재고/거래 원장·가격과 공급 쇼크의 변화 근거 추가.
- [ ] V2-406: 기존 10Hz NPC runtime과 별도 경제 업데이트 비용 측정. world state 벽시계/LLM 의존 금지.

**Gate:** 독립 세계에서 플레이어가 없어도 거래/생산/소비/시간이 지속되고 재시작 뒤 중복 없이 복구. 여러 상황의 인과 관계를 게임 화면과 데이터에서 확인 가능. 실패/차단 대조군 필수.

### M5 — 사회, 기억, 사건, 계층형 재계획 (P1)

- [ ] V2-501: NPC-NPC 상호작용, sparse relation, 사건 기반 기억 및 faction reputation의 권한·TTL/삭제·bounded store.
- [ ] V2-502: 개체 goal, 욕구와 우선순위, 교환·부족·관계가 행동 결정을 바꾸는 규칙. 원인과 결정 보고서.
- [ ] V2-503: 중요 사건 타임라인, snapshot/read projection, 기억/사회 상태가 replay되는지 확인.
- [ ] V2-504: 4단 fidelity mapping, 활성/비활성 전환에서 인구/통화/재고 conservation, 장거리 사건·스케줄 집계. 필요한 경우 인지 스케줄/POI 거리 구조의 계측 기반 개선.
- [ ] V2-505: 기존 LLM 검증/캐시/폴백을 활용한 제한적인 고중요도 decision 제안. 단일 budget, request/version rejection, overrun/LLM 장애 대조.
- [ ] V2-506: World Studio 사회/역사, 1천/5천/1만 주민 비교. UI/질의 비용 제한. 사회·기억의 사건/관계 변화와 선택 이유를 preview/diff/explain에 추가하고 LLM 응답의 비결정성·미확정 결과를 표시.

**Gate:** 같은 입력과 seed, 기록 결정으로 동일 역사·상태. 공급/사회 사건이 미래 행동에 영향을 주며 no-LLM에서도 유효. 유료 LLM은 가치/비용 차이를 별도 수치화.

### M6 — 대규모 실증 및 선택적 분산화 (P2)

- [ ] V2-601: 단일 프로세스 1만/5만 주민 계획된 active/fidelity 분포와 실제 데이터 규모, queue/backlog/GC/snapshot/LLM 비용 측정.
- [ ] V2-602: zone partition 및 소유권 handoff, shard epoch/watermark, idempotent transfers, split-brain 방지. 지역 내 행위와 교역/이동의 일관성 규칙.
- [ ] V2-603: 프로세스 간 writer 충돌·재연결·지연/순서 역전·장애 복구 fault suite. 동일 머신 복수 프로세스와 실제 다중 머신을 별도로 보고.
- [ ] V2-604: 단일 50,000 목표/별도 노드의 확장, 장기 soak, peak AOI/재계획 storm/저장 장애 실측. 목표 미달 원인과 제한 기록.
- [ ] V2-605: 확장 가능한 WorldPackage, 배포/운영/보안/비용·제약 문서. 성능 수치의 비교 가능한 artifact 유지.

**Gate:** 규모 확대를 실측하고 제약을 공개. MMO 상용 지원 또는 도시·재난 시뮬레이션의 정확성을 실측 없이 주장하지 않는다.

## 11. 테스트 하네스와 회귀 방지 규칙

구현 착수 시 각 작업은 **테스트, 최소 실행 경로, 문서, 검증 산출물**을 함께 완료한다. v1의 테스트 규정을 우선.

```powershell
# 현재 실제 v1의 기본 검사
dotnet build -c Release
dotnet test "--filter Category!=Golden&Category!=Gate&Category!=Load"
dotnet run -c Release --project src/Npc.Host -- --loopback --npcs 500 --time-scale 600 --days 1 --no-llm

# 향후 v2 (M1 이후)
npc world validate MyVillage --json
npc world test MyVillage --scenario day-cycle --seed 42 --no-llm --json
npc world test MyVillage --scenario blocked-route --seed 42 --no-llm --json
npc world replay reports/day-cycle/events.jsonl
```

부하/Golden(LLM 비용 발생 가능)은 기본 CI와 분리. 실제 측정 결과를 사용자가 보존하고 있는 기존 baseline/CSV에 덮어쓰지 말고 버전으로 별도 회차를 기록한다. 실패를 숨기는 무효 테스트나 큰 timeout으로 성능 회귀를 통과시키지 않는다.

| 시나리오 | 성공 조건 | Negative control |
|---|---|---|
| 일상 | NPC가 집→일터→생산/근무→식사/귀가하며 실제 event 기록 | POI closed/동선 불가 시 fallback |
| 예측·비교 | 정적 예상과 별도 격리 Preview, 동일 seed/초기 상태 비교, 정상/폐쇄 조건에서 첫 분기와 결과 원인 | 의도적으로 장소 폐쇄/명령 실패/다른 world 버전/누락 기록 주입. 정확한 예측으로 잘못 표시하거나 미측정 원인을 지어내면 실패 |
| 이해·사용성 | 소스 코드를 모르는 사용자가 파일→행동→명령/결과→원인 모델을 설명하고 새로운 조건을 시험 | 문서만 따라 했는데 동작/결과 없는 사례, 운영 상태가 바뀌는 Preview, 고급 개념을 읽어야 첫 성공이 가능한 경우 실패 |
| 게임 연동 | command를 게임이 실행, result event로 플랜 진행 | 잘못된 correlation/중복/유실, 게임 실패 |
| 공급 쇼크 | 재고·가격·구매 행동의 지정된 방향 변화 | 거래/수송 차단 시 송금·재고 이동 없음 |
| 관계 | 성공 상호작용 뒤 관계/선택의 합법 변화 | 미발생 이벤트, 중복 replay, 위조 입력은 무효 |
| 영속성 | 의도적 crash/restore 후 원장/세계 해시와 불변량 | 잘못된 snapshot hash/중간 journal/truncated |
| LOD | 먼 지역 집계→활성화 시 state consistency | 마을 왕복 전환 반복에도 추가 생성·복제 없음 |
| LLM | deadline/모델 실패·요청 상한에도 world 진행 | 비검증 출력·stale decision·초과 budget 거절 |

## 12. 도입 및 배포 전략

- `v1` 태그/배포물과 기존 API/문서는 유지한다. v2 기능 플래그/프로파일은 opt-in. 먼저 docs와 tests, 호환성 계층으로 시작.
- 신규 v2 프로젝트는 simple world template 기본. 기존 사용자는 `legacy` 모드 또는 `import-v1`로 도입; 원본 데이터/스냅샷 변경 없이 migration preview와 비교 리포트 제공.
- v2 서비스는 기존 Host 옵션·환경변수·보안 규칙을 보존. 새 기본 설정과 고급 설정을 분리. 기본 개발 모드는 loopback only, 원격 access 및 키 설정은 명시.
- 배포 파일에 SDK/Native host CLI/최소 세계·라이브러리·문서를 실제 포함. Windows·Linux clean smoke; macOS는 기존처럼 별도 실행 측정 전까지 지원 확정 금지.
- v2 Stable 판단은 M3 호환/실제 사용성·성능 Gate 통과가 조건이다. M4~M6의 Living World 기능은 단계별 experimental 상태/지원 범위 표기. AI 모델과 서비스 연동은 각 사용자 승인과 비용/라이선스 정책을 따름.
- 상용 도입, 법무, 미측정 하드웨어 및 샤딩 항목은 완료된 테스트가 아니라 미검증 리스트에 유지.

## 13. 구현자가 먼저 해야 할 일

첫 작업은 사회 시뮬레이션을 만드는 것이 아니다. **기존 서버로 새 게임/world를 시작하는 가장 작은 성공 경로를 만들고, v1과 비교할 수 있게 하는 것이다.**

1. M0에서 기준과 인터페이스 계약 고정.
2. M1에서 `npc demo`와 WorldSpec, compiler, validation에 더해 개념 지도, 실행 전 시간표·격리 Preview·Compare를 구현한다. 실제로 새로운 세계가 움직이는지와 그 동작을 이해할 수 있는지를 함께 검증.
3. M2에서 같은 코어로 소형 게임에 inproc 연동.
4. M3에서 이기종 sidecar 도입과 Studio를 간소화.
5. M4~M5에서 기존 NPC 엔진 위에 권한이 분리된 영속 경제·사회 엔진을 구축.
6. M6에서 계층 fidelity와 분산을 실측해 확장성 목표를 검증.

최종적으로 사용자가 "어떤 세계를 만들 것인지"를 설명할 수 있으면 엔진이 복잡한 플랜·마스터데이터·통신·운영의 대부분을 처리하는 제품이어야 한다.

## 14. 검토한 v1 근거

- [README.md](../README.md) — 실제 v1 측정 수치와 Quickstart
- [QUICKSTART.md](../QUICKSTART.md) — 배포 진입 경로
- [CLAUDE.md](../CLAUDE.md) — hot loop/결정론/와이어/데이터/LLM 및 의존 규칙
- [CODEMAP.md](../CODEMAP.md) — 파일/기능/검사 경로
- [도입 가이드](../docs/ADOPTION.md), [연동](../docs/reference_link.html), [마스터데이터](../docs/reference_masterdata.html), [실측·한계](../docs/reference_metrics.html)
- [NpcServerLoop](../src/Npc.Runtime/NpcServerLoop.cs), [NpcStore](../src/Npc.Runtime/NpcStore.cs), [IGameServerLink](../src/Npc.Contracts/IGameServerLink.cs)
- [NpcCommand](../src/Npc.Contracts/NpcCommand.cs), [GameEvent](../src/Npc.Contracts/GameEvent.cs), [MemoryStore](../src/Npc.Memory/IMemoryStore.cs)
- [MasterDataSet](../src/Npc.MasterData/MasterDataSet.cs), [actions.json](../masterdata/actions.json), [archetypes.json](../masterdata/archetypes.json)
- [Python 연동 샘플](../samples/python_gs/README.md), [LLM 연결 및 에이전트](../docs/llm/README.md)
- [기준 커밋](https://github.com/jacking75/LlmNpcServer/tree/e395120ba9d4051a1aaf9ba704053e78859c3027)

이 문서는 위 실제 코드/문서에서 확인된 v1 사실과 v2 신규 제안을 구분한다. 코드·API·테스트·문서의 같은 버전에서 확인된 증거만 완료로 기록한다.
