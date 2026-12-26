# LlmNpcServer v2 설계 및 구현 계획

- 작성일: **2026-12-26 (KST)**
- 대상 저장소: LlmNpcServer
- 검토 기준: v1.0.0 기본 브랜치의 `e395120ba9d4051a1aaf9ba704053e78859c3027`
- 문서 상태: **M0~M5 와 V2-601 · 602 · 603 · 605 를 구현했다 (2026-12-27, `main` 푸시).** 무엇이 끝났고 무엇이 미실시인지는 아래 태스크 목록의 체크가 말한다. 본문의 설계와 목표 수치는 계획 때의 것이고, 구현된 형식은 `docs/v2/DESIGN.md`, 잰 값은 `docs/reference_metrics.html` §15 를 따른다.
- 우선순위: **도입 난이도 감소 + 구조 이해 + 행동 예측 가능성 → 기존 기능의 호환성 보존 → 실제 게임 연동 → 영속적 가상 사회 확장 → 대규모 실증**.
- 보완: 2026-12-26, 사용자 관점의 쉬운 개념 구조 및 실행 전 예측·차이 분석을 v2 출시 필수 요건으로 격상했다. 이 문서의 할 일은 전부 계획이며 코드와 실제 기능 구현은 하지 않았다.
- 보충(2차): 2026-12-26, v1 코드·도구와 대조해 빠진 부분을 채웠다. **태스크 목록을 문서 상단으로 올리고** 순서·의존, 수용 기준 추적표, 결정 표를 붙였다. 본문에는 이미 있는 v1 자산(§2.1), 빌드에 묶인 코어 어휘(§2.2), 설명 계약의 v1 근거(§3.4), 의존 규칙·실행 주체(§4.5·§4.6), WorldSpec→v1 대응과 잠금·진단·시나리오 형식(§5.3~§5.6), 세계 상태가 결정에 닿는 통로(§6.5), 위험·범위 밖(§14·§15)을 더했다. 새로 넣은 절과 태스크에는 **(보충)** 을 붙였다. 여전히 전부 계획이며 구현·실측은 없다.
- 결정 반영: 2026-12-26, 사용자 결정 D1~D8 · D10 · D11 을 [결정 기록](#decisions)에 확정으로 적고 본문을 맞췄다. 원천 형식은 JSON 하나(`world.json`), 플래그는 2단(코어 고정 + 세계 정의), 사용자 정의 액션은 M1 부터 받는다. 이에 따라 태스크 V2-114 · V2-115 와 수용 기준 U10 을 더했다. 남은 결정은 D9 · D12 다.
- 착수: 2026-12-26, 구현을 시작했다. D12 를 “추가하지 않음” 으로 확정했다. 오래 걸리는 회차와 사람이 확인해야 하는 일은 **후순위 태스크 V2-9xx** 로 갈라 목록 끝에 두었다. 공유하는 파일 형식과 이름은 [docs/v2/DESIGN.md](../docs/v2/DESIGN.md), 회귀 판정은 [docs/v2/COMPAT.md](../docs/v2/COMPAT.md) 에 고정했다.
- 범위: 이 문서는 v1 소스나 출시된 인터페이스를 변경하지 않는다. 구현 시 먼저 관련 레퍼런스와 계약 테스트를 갱신한다.

---

<a id="tasks"></a>

## 태스크 목록

> **작업 규칙.** 체크 상태의 원천은 **이 목록 하나**다. 태스크를 끝낼 때마다 즉시 `- [x]` 로 바꾸고 완료 일시(KST)와 근거(테스트·산출물 경로)를 그 줄에 덧붙인다. 몰아서 체크하지 않고, 사용자 승인 없이 완료로 표시하지 않는다. 태스크별 산출물 위치·재사용할 v1 자산·완료 증거는 [§10 태스크 상세](#task-detail)에 있고 거기에는 체크박스를 두지 않는다. 커밋은 AGENTS.md 의 "변경 하나 = 커밋 하나", "문서와 어긋나면 같은 커밋에서 레퍼런스도 고친다"를 따른다.
>
> `[x]` 는 구현하고 확인한 것, `[ ]` 는 **미실시이거나 일부만 한 것**이다. 단계 간 의존은 M0 → M1 → M2 → M3 → M4 → M5 → M6 이고, World 도메인(M4~)은 M3 까지의 사용성이 안정된 뒤 도입한다. **(보충)** 은 2차 보충에서 새로 넣은 태스크다. 본문이나 수용 기준이 요구하는데 담당 태스크가 없던 것들이며 근거는 [추적표](#trace)에 있다.

**M0 — 베이스라인과 새 계약 준비 (P0)** · [상세](#m0)

- [x] V2-001: v1.0.0 계약·masterdata·성능·사용 흐름의 pinned baseline 확보. 새로운 측정 결과와 역사적 CSV를 구분하는 report manifest 정의. — **완료 2026-12-26 14:11 KST** · `docs/measurements/v2/baseline.json` (해시 · 5,000 NPC 5회 · 1,810 테스트). 사용성의 사람 쪽 회차는 V2-901
- [x] V2-002: `docs/reference_link.html`, `reference_masterdata.html`, `reference_metrics.html` 및 `AGENTS.md`의 실제 제약 검토. v2 설계 승인 후 관련 레퍼런스에 새 인터페이스의 intended contract 추가. 현재 문서가 구현된 것처럼 바꾸지 않는다. — **완료 2026-12-26 14:11 KST** · 레퍼런스 3종의 v2 절, AGENTS.md §3, `ArchitectureTests` 승인 그래프. 사람 승인은 V2-902
- [x] V2-003: 런타임 경계·테스트 분류 및 임시 호환성 회귀 테스트 정리. wire golden, fallback, allocation, replay 그대로 유지. — **완료 2026-12-26 14:11 KST** · `docs/v2/COMPAT.md`
- [x] V2-004: v2 target API·사용성/성능 gate 정의. 테스트용 외부 LLM 호출은 opt-in, 기본 비용 0. — **완료 2026-12-26 14:11 KST** · `docs/v2/DESIGN.md` §8 · §9, `docs/measurements/v2/usability.csv` 양식. 사람 승인은 V2-902

**Gate:** 기존 기본 테스트/무료 smoke 통과, v1 행동·와이어 변경 없음. 실제 비교 기준 기록. [결정 기록](#decisions)의 확정 사항이 레퍼런스에 반영됨.

**M1 — 단순 CLI + WorldSpec, 지켜야 할 기존 기능 (P0)** · [상세](#m1)

- [x] V2-101: `npc demo` 한 명령, self-contained packages에서 no-LLM 기본 데모. — **완료 2026-12-26 17:55 KST** · `tools/Npc.Cli/World/DemoVerb.cs` · `DemoVerbTests`(빈 폴더에서 60명, 고친 뒤 다시 부르면 덮지 않고 56명). win-x64 자체 포함 실행 파일로 `PATH` 에 dotnet 이 없고 API 키가 없는 상태에서 `npc demo` 한 명령을 실제로 돌렸다: 5.3초 만에 `/dashboard` 200, `--days 1 --max-speed` 는 14,400틱 · 타임아웃 0 · 판정 정상 · 종료 코드 0. 확인에 쓴 폴더는 앞서 `publish.ps1` 로 만든 배포 폴더에 새로 만든 `npc` · `npc-server` 를 바꿔 넣은 것이다. 미실시: Linux 와 SDK 가 없는 다른 Windows(V2-903), 사람의 사용성 측정(V2-901)
- [x] V2-102: WorldSpec의 versioned JSON schema 및 normalize, 기본 preset village. 단일 원천과 안정 ID lock. (결정 D1: 원천은 JSON 하나다. 원문의 '사용자 YAML parser' 는 만들지 않는다. 스키마는 세계가 정의하는 상태·액션 절을 포함한다 — D2 · D11) — **완료 2026-12-26 14:39 KST** · `src/Npc.WorldSpec/Spec/`(구조 규칙 하나에서 검사와 `docs/schema/world.schema.json` 이 나온다) · `src/Npc.WorldSpec/Locking/`(잠금 · `npc world rename`) · `samples/worlds/village/world.json` · `tests/Npc.Tests/WorldSpec/{WorldSpecReader,WorldLock}Tests.cs`. 번호 구멍 확인 결과는 §5.4. 생성물의 바이트 동일은 V2-103 의 시험이 건다
- [x] V2-103: 기존 masterdata compiler mapping → 기존 validator/loader/derived generation/폴백 manifest. 임시 출력, atomic commit, unsupported feature/제약 오류. (보충: 내장 별칭 레지스트리와 파생물 생성기의 라이브러리화를 포함한다 — §2.2·§5.3) — **완료 2026-12-26 15:04 KST** · `src/Npc.WorldSpec/Compile/` · 생성기 `src/Npc.MasterData/Authoring/{NpcInstance,PoiDistance}Generator.cs`(커밋된 파일과 바이트 동일 — `Generators_ReproduceTheCommittedFiles`) · `tests/Npc.Tests/WorldSpec/WorldCompilerTests.cs`(재현·번호 보존·실패한 빌드의 보존·되돌리기·틀린 선언 34종) · 임시 폴더에서 `npc.exe` 만으로 빌드한 60 NPC 세계를 서버로 하루 돌려 명령 660건, 타임아웃 0
- [x] V2-104: `world init/validate/build/run/diff/inspect`와 JSON/exit code, 기존 v1 CLI 호환. — **완료 2026-12-26 15:25 KST** · `tools/Npc.Cli/World/{InitVerb,BuildVerbs,RunVerb,InspectVerb,DiffVerb}.cs` · `tests/Npc.Tests/WorldSpec/WorldVerbTests.cs`(실제 서버를 띄워 init→build→run→inspect, diff 의 번호 밀림·플랜 무효) · 새 폴더에서 `npc.exe` 로 하루 14,400틱·명령 720건·타임아웃 0 · `npc` 를 강제 종료해도 서버가 남지 않음 · 시작 시각 옵션 `--start-hour` · 기존 `npc` 명령 테스트 무변경
- [x] V2-105: 기존 v1 세계 import/compare, 재생성 반복 및 원본 파일 보존. — **완료 2026-12-26 15:36 KST** · `src/Npc.WorldSpec/Compile/ImportedWorld.cs` · `tools/Npc.Cli/World/ImportVerb.cs` · `tests/Npc.Tests/WorldSpec/ImportedWorldTests.cs`(저장소 `masterdata/` 를 가져와 두 번 빌드해도 콘텐츠 해시·구조 해시·프리픽스 SHA 가 원본과 같음, 원본 무변화, 고정 플랜 보존, 틀린 원본은 아무것도 만들지 않음) · 가져온 세계를 서버로 돌려 프리픽스 75a41c7f · 버킷 261(고정 19) 적재
- [x] V2-106: 초심자 Quickstart 및 3회 사용성 A/B. 입문 화면의 '고급 기능' 분리. — **완료 2026-12-26 19:27 KST** · `docs/v2/QUICKSTART.md` 의 명령을 전부 실제로 돌려 그 출력으로 채웠다(본다 → 만든다 → 예상한다 → 견준다 → 고친다). 고급 기능은 `ADVANCED.md` 로 나눴고 입문 안내는 링크만 둔다. 안내를 따라가다 막힌 셋을 고쳤다: 세계를 고치면 앞 회차와 견줄 수 없던 것, 예상이 선언의 장소 이름을 쓰지 않던 것, 한 틱도 안 돈 회차가 "정상" 이던 것. 미실시: 사용성 A/B 3회(V2-901)
- [x] V2-107: 1장 개념 모델·데이터 소유권·실행 흐름, 입문/개발자/고급 문서 분리, `explain --overview`와 구조 이해 시험 U06. — **완료 2026-12-26 18:27 KST** · 개념 지도 한 장(`docs/v2/CONCEPTS.md`)을 `npc world explain --overview` 와 Studio `/concepts` 가 같은 글자로 낸다. 문서는 입문(QUICKSTART) · 개발자(DEVELOPER) · 고급(ADVANCED)으로 나눴다. 지도가 시키는 명령이 실제로 있는지 `ConceptMapTests` 가 본다. U06 의 사람 회차는 V2-901
- [x] V2-108: 기존 `Npc.Narrative`의 forecast/placement/reaction 및 `BehaviorPreview` 재사용. 정적 시간표, 행동 후보·전제조건·폴백, 사용자에게 알려진 가정/한계와 JSON 표시. — **완료 2026-12-26 18:12 KST** · `npc world forecast`(`tools/Npc.Cli/World/ForecastVerb.cs`, 형식은 DESIGN §6 의 `npc.world.forecast/1`). 셈은 `Npc.Narrative` 것을 그대로 부른다. `ForecastVerbTests`: village 에서 `npc forecast` 와 같은 시간표 · 이름과 번호가 같은 답 · 시간표/반응/거주마다 가정과 한계 · 농부의 용기를 올리면 위협 앞에서 달아나지 않는다 · 모르는 것 4건은 종료 코드 2. 예상이 `initialHour` 를 읽지 않아 회차와 시작 시각이 어긋나던 것을 고쳤고 CLI · Studio · 실제 회차의 시작 시각을 견준다(8시 · 20시). 8시에 시작하는 마을을 실제로 돌려 농부 · 대장장이 · 위병의 가는 곳 순서가 예상과 같고 시각 차이가 5분 안임을 확인했다. 미실시: 사람이 조건 변화의 방향을 미리 맞히는 시험(U07 의 사람 쪽, V2-901)
- [x] V2-109: no-LLM 격리 Preview 및 What-if 시나리오 실행. 같은 초기 state/seed에서 normal day vs POI 폐쇄/경로 불가 조건, 실제 runtime 결과, 안전한 임시 저장 경로. — **완료 2026-12-26 15:52 KST** · `1603324` 로 합류. 회차 전후 세계 · 플랜 스토어 · 상태 폴더의 해시가 같고, 같은 시드 두 번의 결과 해시가 같고, 시장을 닫으면 달라진다(`WorldRunTests`). LLM 호출 0. 플랜 스토어는 사본을 준다 — 서버가 프리픽스 전문을 원본에 남기는 것을 해시 시험이 잡았다
- [x] V2-110: 예상-실제 결과 Compare·결정 설명 계약, 원인/결과 이벤트 및 첫 분기점, 설명 불가 상태. 예측·검수 U07~U09의 정상/negative control과 무영향 검증. — **완료 2026-12-26 16:06 KST** · 결정 기록은 `efbd2dd`(`--decisions`, 켜도 bytesPerTick 0). `npc world compare` · `npc world explain --npc` 의 필드는 `tests/golden/world/{explain,compare}.json` 이 고정하고 계획 §3.4 의 필드가 전부 있다. 마을 세계(60명)에서 평범한 날과 시장 폐쇄를 실제 프로세스로 돌려 견주면 첫 분기(246틱 guard_01, 시장행 이동의 Unreachable)를 시장을 닫은 줄로 설명한다 — 기록 두 개를 따로 훑어 같은 줄임을 확인했다. 시드 · 서버 · 세계가 다르거나 근거가 기록에 없으면 원인은 unknown(`RunComparisonTests`)
- [x] V2-111 (보충): 시나리오 형식 확장(기대·게임 대역 지시)과 `world test`·`world replay`. 기대가 0건이거나 아무것도 실행하지 않은 회차는 실패, negative control 은 "틀려야 통과". U05 의 담당이다 (§5.6). — **완료 2026-12-26 15:52 KST** · `e1908bf` · `1603324` 로 합류. 형식은 DESIGN §11, 읽는 코드는 `Npc.MasterData.Scenarios.ScenarioScript` 한 벌이고 기존 `scenarios/*.jsonl` 의 리플레이 해시가 그대로다. 내장 시나리오 6개(normal-day · market-closed · route-blocked 와 각각의 대조군)가 마을 세계(60명)와 `samples/worlds/minimal` 에서 전부 통과. 기대 0건 · 틱 0 · 명령 0 · 판정할 수 없는 기대는 실패(`WorldRunTests`). `world replay` 는 기록의 명령 하나를 고치면 그 순번을 짚는다
- [x] V2-112 (보충): WorldSpec 진단 코드 체계, `--json` 출력 봉투, 종료 코드 규약과 golden fixture 드리프트 테스트. 기존 `FixHints` 와 한 체계로 잇는다 (§5.5). — **완료 2026-12-26 14:24 KST** · `src/Npc.WorldSpec/Diagnostics/` · `docs/v2/DIAGNOSTICS.md`(생성물) · `tests/Npc.Tests/WorldSpec/DiagnosticCatalogTests.cs` · `tests/golden/world/envelope.json`. 코드 구간에 W6xx(실행·산출물)를 더했다
- [x] V2-113 (보충): 에이전트 팩(`docs/llm/` SKILL·RECIPES, `AGENTS.md` 포인터)에 world 워크플로 추가, `tests/agent-bench` 과제로 측정 (§8). — **완료 2026-12-26 18:27 KST** · 레시피 `build-world` 와 SKILL · CONTEXT · AGENTS 포인터, 벤치 과제 11~13. 채점기가 안 푼 답 · 맞는 답 · 틀린 답을 가르는 것을 확인했고 `agent-bench.ps1 -SelfTest` 13종 전부 실패(정상). 풀지 않아도 통과하던 01 · 05 를 고쳤다. 에이전트 회차 3회는 V2-911
- [x] V2-114 (보충 · 결정 D2): 2단 플래그. 코어 플래그 25개는 빌드 고정으로 두고, 나머지는 세계의 `world_flags.json` 에서 실행 시 읽는다. 예제 마을의 콘텐츠 해시·프리픽스 SHA·리플레이가 변경 전과 같아야 한다 (§2.2). — **완료 2026-12-26 14:32 KST** · `WorldDefinedFlagTests` · `CoreVocabularyTests` · 콘텐츠·구조 해시와 리플레이 day·siege 동일 · 플래그를 바꾼 60 NPC 세계가 재빌드 없이 기동 · 5,000 NPC 회차 bytes/tick 0
- [x] V2-115 (보충 · 결정 D11): 사용자 정의 액션. 세계 선언의 액션 정의를 `actions.json` 으로 컴파일한다. 40개 상한, 코어 액션 이름 보존, 게임 대역과 4단 검증이 새 액션을 데이터만으로 처리하는지 확인 (§5.3). — **완료 2026-12-26 16:30 KST** · tests/Npc.Tests/WorldSpec/CustomActionTests.cs (명령 6종 루프백 실행 · 폴백 4단 검증 · few-shot · W411), WorldCompilerTests 의 W302·W205·W406. win-x64 배포 zip 을 풀어 dotnet 없는 PATH 에서 상태 1·액션 2 를 더한 세계를 이틀 실행: 새 액션의 명령 16+16건, 타임아웃 0. 미실시: Linux 배포(V2-903), LLM 을 켠 플랜 생성 통과율(유료)

**Gate:** 깨끗한 배포에서 1-command 데모, 새 60 NPC 세계를 실행, valid~invalid 대조, 변환 해시/ID 안정. **내부 코드를 읽지 않고 구조·예상 하루를 설명하고, 상황 변경 후 실제 Preview 결과와 비교해 이유를 찾아야 한다(U06~U09).** 불확실한 예상은 명시하고 Preview의 원본 무영향 검증. (보충) 사용자 정의 상태·액션이 엔진 재빌드 없이 돈다(U10). 기존 v1 회귀 없음.

**M2 — 공통 호스트와 Embedded SDK (P0)** · [상세](#m2)

- [x] V2-201: Host의 조립을 `Npc.Hosting` 공통 코드로 추출. 기존 service와 inproc adapter 동일한 코어 사용. — **완료 2026-12-26 14:48 KST** · `src/Npc.Hosting` 로 로스터·플랜 적재·런타임 한 벌·인프로세스 세션을 옮김. 리플레이 day·siege 동일, v1 실행 파일과 500 NPC 하루 출력 동일(시간 수치 제외), 호스트 테스트 무변경 통과. LLM 배선은 `Npc.Host` 에, 인프로세스 링크는 `Npc.Gateway` 에 남김
- [x] V2-202: C# 공개 SDK API의 batch/tick/command/result/IDs/lifecycle/진단 구현. network/web/DB를 불필요하게 참조하지 않음. — **완료 2026-12-26 15:21 KST** · `src/Npc.Sdk` — 열기·이벤트·틱·명령·답·이름표·진단·닫기. 인프로세스 세션이 `NpcServerLoop` 와 루프백 링크를 그대로 쓴다. 복원 결과에 LLM·웹·DB 가 없음을 `SdkDependencyTests` 로 확인, 리플레이 day·siege 동일
- [x] V2-203: 10~100 NPC 실제 게임 샘플 (단순 top-down world, 물건 획득·이동·성공/실패 결과). LLM 없이 시작. — **완료 2026-12-26 15:31 KST** · `samples/embedded_game` — 강과 다리, 유한한 밭과 시장이 있는 격자 마을. LLM 없이 10·20·30·40·60 NPC 사흘씩 통과(시간 초과 0 · 잃은 명령 0 · 물건과 돈의 장부 일치). 다리가 끊기면 `Unreachable` → 기본 행동 전환을 다리가 있는 대조군과 함께 테스트로 확인
- [x] V2-204: game-engine integration contract tests: tick sync, ID mapping, pause/resume, 중단/종료, stale response/timeout, event duplicate, actual game state. — **완료 2026-12-26 15:51 KST** · tests/Npc.Tests/Sdk/IntegrationContractTests.cs 10건. 틱 되감김·건너뜀, 남의 번호로 답하기, 일시정지 뒤 이어하기·시계 건너뛰기, 요청이 남은 채 종료, 저장한 틱에서 재개, 무응답·늦은 답·두 번 답하기의 정상·위반 쌍. CommandResponseCheck 를 인프로세스 관찰에 그대로 써서 답하는 게임은 Pass, 침묵하는 게임은 Fail. 실제 게임 상태는 EmbeddedGameTests 의 다리 열림·끊김 쌍
- [x] V2-205: 5,000 NPC baseline parity, 실제 범위의 샘플 비교. 타깃 게임에서 SDK의 게임 루프 비용과 allocations 분리. — **완료 2026-12-26 17:05 KST** · v1 실행 파일과 번갈아 12쌍(높은 우선순위·성능 코어 고정): 틱 p99 중앙값 1.448→1.391ms(비 0.961), 오버런 회차 9/12 동일, bytes/tick 0. 조치 없이 10쌍은 비 0.974. SDK 게임 루프: 5,000 NPC 600배속 잠금 보조 프레임 p99 0.219ms, 60배속 자유 주행 0.030ms, 게임 스레드 할당 프레임당 0. 원자료 docs/measurements/v2/tick5000.csv · embedded_tick.csv · embedded_tick_contended.csv, 판정 reference_metrics §15. 2026-12-26 21시에 최신 코드(V2-912 포함)로 36쌍을 다시 재서 0.701→0.695ms(비 0.991), 예열이 지난 틱은 0.344→0.265ms. **P01 의 "20ms 초과 0" 은 미달** — 첫 틱이 넘는 회차가 있고 v1 실행 파일도 같다. 미실시: 전량 매트릭스(V2-905)
- [x] V2-206 (보충): `Npc.Sdk` 를 zip 동봉과 로컬 피드용 nupkg 로 배포하고(D7) 공개 API 표면 드리프트 테스트를 둔다. 배포 zip 에 SDK·샘플 게임 포함. — **완료 2026-12-26 16:14 KST** · tools/pack-sdk.ps1 이 로컬 피드(15개 nupkg)를 만들고 publish.ps1 이 zip 의 sdk/ · samples/embedded_game/ 로 넣는다. 저장소 밖에 푼 win-x64 zip 에서 빈 패키지 캐시로 샘플 빌드 경고 0, 실행 종료 코드 0. .NET 10.0.403 은 nuget.org 를 막은 상태로도 빌드·실행. 표면은 tests/Npc.Tests/Sdk/PublicApi.txt 로 고정. 미실시: 표면의 사람 승인(V2-902), linux-x64 zip 에서의 확인(V2-903)

**Gate:** 작은 게임에 별도 서버 없이 연동. command와 result가 실제 게임 권한 상태에 대응. 5,000 v1 호환 성능 재측정. 내부 재작성 금지.

**M3 — Sidecar SDK + 도구 통합 (P0/P1)** · [상세](#m3)

- [x] V2-301: game developer-facing client SDK, 기존 TCP wire V1/V2 인식 및 협상. 충돌 없는 correlation/seq/재전송, 배치, auth, 상태 추적. — **완료 2026-12-26 14:44 KST** · src/Npc.Sdk.Sidecar · samples/sidecar_csharp · tests/Npc.Tests/Sidecar/SidecarSdkTests.cs — 와이어 v1·v2 로 적합성 C1·C3~C7 통과(CLI 회차는 C2 도 통과, C5 는 전투가 없어 미판정), 진짜 Npc.Host 재접속·인증·mTLS
- [x] V2-302: C# SDK + Python 샘플/참조 codec golden 비교; 다음으로 C++ SDK. Go/Rust binding은 독립 과제로 둔다. — **완료 2026-12-26 15:10 KST** · sdk/python(단위 시험 8건: 골든 벡터·v1/v2 재동기화·재접속·인증)·sdk/cpp(tests/golden.cpp)·samples/python_gs/mini_gs_sdk.py. 두 언어 모두 실제 Npc.Host 재시작(eventGaps 0)과 적합성 키트 v1·v2 합격(전투 C5 와 파이썬 예제의 근접 C4 는 미판정). 사본 드리프트는 WireReferenceTests.SdkCodec_IsACopyOfTheReference. C++ 은 clang 22(zig c++)로만 확인. 미실시: MSVC·g++·CMake 빌드(V2-904)
- [x] V2-303: `world export-link`, conformance를 간편 실행하는 명령과 정상/위반 샘플. localhost/서비스 배포 프로파일. — **완료 2026-12-26 15:50 KST** · `npc world export-link` · `npc world conformance` (`tools/Npc.Cli/World/LinkVerbs.cs`). 정상 샘플 합격(Python 7/7 · C++ 은 전투 미판정 1건을 따로 표기) · 전투를 알리지 않고 때리는 샘플은 W662 로 불합격 · 못 붙음은 W661. 두 파일이 서로 맞는지와 합격/위반 판정은 `LinkVerbTests` 가 지킨다. localhost 와 `--profile service`(인증 · TLS 요구). 미실시: 신뢰된 인증서로 TLS 를 켠 연결(인증서가 필요하다)
- [x] V2-304: Studio 기본 흐름 통합, CLI/MCP 같은 코어, 5개 기본 화면: 시작/지도/NPC/플레이/진단. 선택적 LLM profile과 비용·fallback 노출. — **완료 2026-12-26 16:50 KST** · `Npc.Studio --world <폴더>` 로 빈 폴더 → 만들기 → 선언 수정(틀린 이름은 W201 과 줄로 거절, 맞으면 달라지는 것을 먼저 표시) → 플레이 → 지도·NPC 의 지금 → 진단 → 멈춤을 헤드리스 브라우저로 끝까지 확인. 터미널에서 띄운 서버와 밖에서 한 build 도 따라간다. v1 폴더 모드와 v1 가져오기 확인. MCP world 툴 7개와 `--allow-write` 의 `world_build` 는 실제 stdio 프로세스로 호출. CLI·Studio·MCP 의 답이 같은지는 `WorldSurfacesTests`. `world_forecast` 는 V2-108 뒤에 V2-306 에서 더한다. 사람 검수는 V2-910
- [x] V2-305: 실제 이기종 game-server 샘플 및 roster, 가까운 이벤트, 정상/timeout/reconnect/state 권한 검증. — **완료 2026-12-26 16:02 KST** · `samples/sidecar_python`. 실제 npc-server 로 정상 · 시간 초과(34건, 24/24명이 다음 결정) · 재접속(NPC 서버와 게임서버를 각각 재시작, 위치 차 0.0 m) · 권한(밀친 위치를 따름, 잠근 곳에 0명) · 규약(이 게임 7/7 통과, 어긴 대조군 셋은 어긴 항목만 불합격) 전부 합격. 기록 `docs/measurements/v2/sidecar_python.json`. 판정하지 않는 것은 README 에 적었다
- [x] V2-306: Studio 기본 흐름에 개념 지도·예측 시간표·What-if 양쪽 비교 및 실제 기록의 이유 설명 화면. SDK 게임 결과 또는 기록된 이벤트 연결, 외부 판정의 불확실성 구분. CLI와 동일 검증/설명 코어. — **완료 2026-12-26 17:32 KST** · Studio 견주기(`/runs`)에서 시나리오 하나만 바꿔 두 번 돌리면 처음 갈라진 곳·원인 줄·직업별 차이·NPC 한 명의 두 하루가 나란히 나온다. 결정 16건에서 화면과 `npc world explain --json` 의 원인·사실·대상·확실성이 같다(헤드리스 브라우저, `Studio_SaysWhatExplainSays`). 대역이 답한 결과와 하루 미리보기는 "가정 기반", C# 예제 게임에 붙여 돌린 기록은 `npc world import-run` 으로 들여 "기록에서 확인". 개념 지도는 시작 화면과 `/concepts` 가 `CONCEPTS.md` 원문을 읽는다. 앞뒤 세계 폴더 해시 동일 · LLM 0회. U08·U09 는 usability.csv 에 성공, U06·U07 은 사람 시험이 남아 미판정(V2-901). 미실시: MCP `world_forecast` 는 `npc world forecast`(V2-108) 뒤에 한 줄로 더한다
- [x] V2-307 (보충): v2 출시 후보 패키징. 배포 zip·`QUICKSTART.md`·README·`docs/ADOPTION.md`·옵션 표 갱신, v1 → v2 이행 안내, Windows·Linux 깨끗한 머신 smoke (§12). — **완료 2026-12-26 19:27 KST** · win-x64 zip 을 저장소 밖 빈 폴더에 풀어 dotnet 없는 PATH · API 키 없음에서 확인: `npc demo` 지도 3.9초, 세계 만들기 → 빌드 → 두 회차 → 비교 → 설명 → `world test` 통과, 세계를 고친 뒤 고치기 전 회차와 비교, Studio 7개 화면. 결과 해시가 저장소 빌드와 같다. zip 의 C# 샘플 둘은 SDK 패키지로 빌드되고, 사이드카 샘플은 zip 의 서버와 와이어 v2 로 이어졌다. `publish.ps1` 은 .NET SDK 10.0.403 과 11.0.100 에서 한 번씩 성공했다. 버전은 2.0.0-rc.1. 확인하다 고친 것: Studio 가 다른 폴더에서 뜨면 스타일과 스크립트가 비어 나가던 v1 결함, v2 로 만든 세계가 v1 서버에서 돈다고 적었던 이행 안내. 미실시: Linux 와 SDK 가 아예 없는 기계(V2-903)

**Gate:** 게임 서버는 위치·결과 권한을 유지하며 SDK만으로 도입; 원래 v1 conformance 테스트와 상위 SDK 테스트 통과. 구조·사용·예측의 대표 경로를 Studio/CLI 둘 다 검증하고 U01~U10 미통과 항목을 해소. **M3이 v2의 첫 사용성 중심 출시 후보**이며 Living World가 완성되기 전에도 유용해야 한다.

**M4 — Standalone World, 경제, 영속성 (P1)** · [상세](#m4)

- [x] V2-401: World clock, 단일 authoritative state, Simulation adapter와 scheduler. Embedded/Sidecar는 기존 authority 유지. — **완료 2026-12-26 15:30 KST** · src/Npc.World · src/Npc.Host/World · tests/Npc.Tests/World/WorldScenarioTests.cs(siege·blackout 이 세계를 끼운 채 통과) · WorldLedgerTests.cs
- [x] V2-402: epoch, stable entity IDs, event journal/outbox, snapshot, recovery, replay. in-memory와 단일 머신 durable adapter. unclean exit/partial write/duplicate fault tests. — **완료 2026-12-26 15:30 KST** · src/Npc.World.Storage · docs/v2/WORLD_STORAGE.md · docs/measurements/v2/world_storage.csv · tests/Npc.Tests/World/WorldStorageTests.cs · WorldHostTests.cs(실제 프로세스 강제 종료 포함). 미실시: 전원 차단, SQLite 실측
- [x] V2-403: 제한된 생산·소비·레시피·재고·거래·가격 정책 및 시장 ledger; NPC는 계획을 제출하고 성공/실패 이벤트를 받음. — **완료 2026-12-26 16:27 KST** · docs/reference_link.html §14 · docs/v2/DESIGN.md §10.3 · src/Npc.World/WorldEngine.Trade.cs · tests/Npc.Tests/World/WorldTradeTests.cs
- [x] V2-404: no-LLM 100~1,000 NPC 마을 demo와 공급 중단/복구 scenario, 재고 수지·원장 invariant 테스트. — **완료 2026-12-26 16:27 KST** · samples/worlds/market-town/scenarios · tests/Npc.Tests/World/WorldSupplyTests.cs. NPC 40~1,000명에서 시나리오와 대조군이 통과했다
- [x] V2-405: World Studio 경제·이벤트 이력·가상 시간 제어. 비교 시나리오 A/B와 headless acceptance. 기존 Forecast/Preview/Compare에 경제 가정·재고/거래 원장·가격과 공급 쇼크의 변화 근거 추가. — **완료 2026-12-26 18:55 KST** · Studio 경제 화면(/economy) · 이벤트 이력 · 세계의 시간 · 두 회차의 경제 비교 · tests/Npc.Tests/World/EconomyRunTests.cs(화면의 수 = 보고서의 수) · tests/Npc.Tests/Studio/LiveWorldTests.cs · 실제 브라우저로 사흘을 민 화면과 npc world preview --days 3 의 보고서가 같은 해시 · 같은 수치. 사람 검수는 V2-910
- [x] V2-406: 기존 10Hz NPC runtime과 별도 경제 업데이트 비용 측정. world state 벽시계/LLM 의존 금지. — **완료 2026-12-26 18:17 KST** · docs/measurements/v2/world_cost.csv · tests/Npc.Tests/World/WorldCostLoadTests.cs · docs/reference_metrics.html §15

**Gate:** 독립 세계에서 플레이어가 없어도 거래/생산/소비/시간이 지속되고 재시작 뒤 중복 없이 복구. 여러 상황의 인과 관계를 게임 화면과 데이터에서 확인 가능. 실패/차단 대조군 필수.

**M5 — 사회, 기억, 사건, 계층형 재계획 (P1)** · [상세](#m5)

- [x] V2-501: NPC-NPC 상호작용, sparse relation, 사건 기반 기억 및 faction reputation의 권한·TTL/삭제·bounded store. — **완료 2026-12-26 18:21 KST** · src/Npc.World/WorldState.Social.cs · src/Npc.Host/World/StandaloneWorld.Social.cs · tests/Npc.Tests/World/WorldSocialTests.cs · docs/v2/DESIGN.md §10.9
- [x] V2-502: 개체 goal, 욕구와 우선순위, 교환·부족·관계가 행동 결정을 바꾸는 규칙. 원인과 결정 보고서. — **완료 2026-12-26 18:23 KST** · src/Npc.World/WorldEngine.Social.cs · src/Npc.Host/World/StandaloneWorld.History.cs · tests/Npc.Tests/World/WorldSocialTests.cs · WorldSupplyTests.cs · docs/v2/DESIGN.md §10.9
- [x] V2-503: 중요 사건 타임라인, snapshot/read projection, 기억/사회 상태가 replay되는지 확인. — **완료 2026-12-26 18:23 KST** · src/Npc.Host/World/StandaloneWorld.History.cs · tests/Npc.Tests/World/WorldHistoryTests.cs · docs/v2/DESIGN.md §10.8
- [x] V2-504: 4단 fidelity mapping, 활성/비활성 전환에서 인구/통화/재고 conservation, 장거리 사건·스케줄 집계. 필요한 경우 인지 스케줄/POI 거리 구조의 계측 기반 개선. — **완료 2026-12-26 17:41 KST** · src/Npc.World/WorldEngine.Fidelity.cs · docs/v2/DESIGN.md §10.10 · tests/Npc.Tests/World/WorldFidelityTests.cs (왕복 보존 · 실제 런타임 왕복 · 대조군). POI 거리 구조는 계측에서 문제가 없어 손대지 않았다
- [x] V2-505: 기존 LLM 검증/캐시/폴백을 활용한 제한적인 고중요도 decision 제안. 단일 budget, request/version rejection, overrun/LLM 장애 대조. — **완료 2026-12-26 18:49 KST** · src/Npc.World/WorldEngine.Decisions.cs · src/Npc.Host/World/DecisionReplanSource.cs · tests/Npc.Tests/World/WorldProposalTests.cs · docs/v2/DESIGN.md §10.13 · 유료 모델 미실시(V2-907)
- [x] V2-506: World Studio 사회/역사, 1천/5천/1만 주민 비교. UI/질의 비용 제한. 사회·기억의 사건/관계 변화와 선택 이유를 preview/diff/explain에 추가하고 LLM 응답의 비결정성·미확정 결과를 표시. — **완료 2026-12-26 20:09 KST** · Studio `/society`(관계 60쌍 · 날짜별 사건과 원장의 근거 · 기억 · 한 사람당 규모 비교) · `compare` 의 `society`, `explain` 의 `choice` · `answer` · `reproducible`, `preview` 의 사회 요약 · 서로 다른 질의 합쳐 1초 4건 상한(`LiveWorldTests`, 1만 명에 화면 11개로 확인) · `docs/measurements/v2/society_scale.csv` · `society_questions.csv`(1천/5천/1만) · 화면의 사람 검수는 V2-910, 실제 모델의 답은 미실시(V2-907)

**Gate:** 같은 입력과 seed, 기록 결정으로 동일 역사·상태. 공급/사회 사건이 미래 행동에 영향을 주며 no-LLM에서도 유효. 유료 LLM은 가치/비용 차이를 별도 수치화.

**M6 — 대규모 실증 및 선택적 분산화 (P2)** · [상세](#m6)

- [x] V2-601: 단일 프로세스 1만/5만 주민 계획된 active/fidelity 분포와 실제 데이터 규모, queue/backlog/GC/snapshot/LLM 비용 측정. — **완료 2026-12-26 19:59 KST** · docs/measurements/v2/world_scale/ 네 회차 · tests/Npc.Tests/World/WorldScaleLoadTests.cs · docs/reference_metrics.html P02. 1만·5만을 등급을 두고, 전원 스폰으로 한 번씩, 10Hz 72초(1200배속 게임 하루). 5만·등급(스폰 2,000/원격 8,000/집계 40,000) NPC 틱 p99 6.2ms · 세계 갱신 p99 22.9ms, 5만·전원 스폰 13.1ms · 56.6ms. 원장 규칙 전부 섬, 유실 0. 남은 것: 20ms 를 넘긴 틱이 세 회차에 1~3건, 5만·전원 스폰의 세계 갱신 최대 255.9ms 가 틱 간격을 넘음. 미실시: 1천·5천 단계, LLM 을 켠 비용, 지속 회차, 낮은 배속
- [x] V2-602: zone partition 및 소유권 handoff, shard epoch/watermark, idempotent transfers, split-brain 방지. 지역 내 행위와 교역/이동의 일관성 규칙. — **완료 2026-12-26 19:05 KST** · `WorldShardTests`(샤드 2·3개를 씨앗 8개로, 임의의 때에 죽이고 편지를 잃고·겹치고·뒤집어도 존·주민·통화·재고가 한 곳에만 있다. 규칙을 하나씩 뺀 대조군 3종은 잡힌다). 표본 마을 1,000명을 프로세스 둘로 하루 남짓 돌린 저널 감사에서 어긋남 0. 계약·와이어·의존 표는 그대로다. 미실시: 게임서버(TCP)에 붙인 샤드 사이의 존 핸드오프는 계약 변경이 필요해 만들지 않았다. 건넌 주민의 플랜 진행 위치는 따라가지 않는다(`docs/measurements/v2/world_shards.json`)
- [x] V2-603: 프로세스 간 writer 충돌·재연결·지연/순서 역전·장애 복구 fault suite. 동일 머신 복수 프로세스와 실제 다중 머신을 별도로 보고. — **완료 2026-12-26 19:05 KST** · `ShardFaultTests`(같은 기계의 진짜 프로세스 둘 — 이전 중 강제 종료 4회와 복구, 지연·중복·역전·유실하는 망, 같은 폴더와 폴더 사본의 두 소유자). 부하를 준 반복 15회차 30건 통과. 미실시: 실제 다중 머신(V2-908)
- [ ] V2-604: 단일 50,000 목표/별도 노드의 확장, 장기 soak, peak AOI/재계획 storm/저장 장애 실측. 목표 미달 원인과 제한 기록. — **하지 않음 (2026-12-26 사용자 지시: 진행 중이 아닌 M6 는 하지 않는다).** 통과로 세지 않는다
- [x] V2-605: 확장 가능한 WorldPackage, 배포/운영/보안/비용·제약 문서. 성능 수치의 비교 가능한 artifact 유지. — **완료 2026-12-26 20:22 KST** · `docs/v2/OPERATIONS.md`(배포 · 저장 · 규모 · 프로세스 분할 · 비용 · 모르는 것), `docs/security/threat_model.md` §9, 묶음의 형식은 `DESIGN.md` §3.1 과 `npc world pack` · `unpack`. 말한 숫자마다 원자료와 다시 재는 법을 표로 잇는다(`docs/measurements/v2/`). 쓰다가 드러난 일일 상한 누출(v1.0.0 부터 있던 결함)은 8fff590 에서 고쳤다. 미실시: 외부 보안 검토 · 침투 시험 · 법무 검토, 다른 기계(V2-908), 유료 실측(V2-907)

**Gate:** 규모 확대를 실측하고 제약을 공개. MMO 상용 지원 또는 도시·재난 시뮬레이션의 정확성을 실측 없이 주장하지 않는다.

**후순위 — 오래 걸리거나 사람이 확인해야 하는 것**

위 태스크에서 갈라낸 것이다. 원래 태스크는 이 부분을 빼고 완료로 센다. **하지 않은 것을 통과로 적지 않는다** — 여기 남아 있으면 미실시다.

- [ ] V2-901 (V2-001 · V2-106 · V2-107 에서 분리 · 사람 + 새 에이전트 세션): U01~U04 · U06~U07 의 v1/v2 사용성 비교 각 3회. v1 쪽은 v2 를 본 적 없는 사람이 태그 v1.0.0 으로 잰다. 기록은 `docs/measurements/v2/usability.csv`.
- [ ] V2-902 (V2-002 · V2-004 · V2-206 에서 분리 · 사람): 레퍼런스의 v2 절, 게이트 표, 공개 API 표면의 검토와 승인.
- [ ] V2-903 (V2-307 에서 분리 · 다른 기계): Linux 깨끗한 머신과 SDK 없는 Windows 에서 U01 재현.
- [ ] V2-904 (V2-302 에서 분리 · 도구 필요): 이 기계에 없는 C++ 컴파일러(MSVC · g++)로 C++ SDK 빌드와 실행 확인. — **MSVC 는 확인 (2026-12-26).** 이 기계에 VS 2022 Build Tools 가 있었다. `/W4 /WX` 에서 헤더의 `getenv` 경고(C4996)로 빌드가 깨지던 것을 고쳤고, 골든 벡터 · 적합성 키트(전투는 확인 못 함) · 실제 서버 재시작을 통과했다. **g++ 와 CMake 빌드는 미실시**
- [ ] V2-905 (V2-205 에서 분리 · 20분 이상): 전량 부하 매트릭스 재측정. — **부분 (2026-12-27).** 145셀 가운데 엔진을 부르지 않는 55셀을 `66e13c0` 으로 돌렸고 49셀이 완주했다. 1배속 6셀은 하네스의 셀당 5분에 걸려 **완주하지 못했다**. 티어 t1 · all 의 90셀은 **미실시**다(기본 엔진이 유료이고 떠 있는 로컬 모델이 없다). 틱 p99 최악 1.302ms(스캔 상한을 푼 셀), 1배속을 뺀 셀에서 20ms 를 넘긴 틱 0. 같은 날 v1 과 견준 40셀은 하는 일이 같다. 묶음별 p99 의 비는 0.929~1.024 인데, 600배속은 두 회차에서 1.138 이 나온 뒤 세 회차를 더해 0.987 이 된 것이라 회귀가 없다는 근거로 쓰지 않는다. 1배속 7셀은 다른 부하와 겹친 채 잰 값이다. 원자료 docs/measurements/v2/load_matrix.csv · load_matrix_v1.csv, 판정 reference_metrics §15
- [ ] V2-906 (V2-404 · V2-406 에서 분리 · 1시간/24시간): 독립 세계 장시간 soak (P03). — **1시간은 했다 (2026-12-26).** 진짜 서버로 65분 · 게임 54일. 규칙이 서고 메모리와 줄은 늘지 않았다. 저널을 따라 다시 띄우는 메모리가 늘고 파일 하나가 2 GB 를 넘으면 뜨지 않는 것을 찾아 고쳤다. **24시간은 미실시.** 원자료는 `docs/measurements/v2/world_soak/`.
- [x] V2-907 (V2-505 에서 분리 · 비용 발생 · D9): 유료 LLM 실측. 예산을 먼저 정한다. — **완료 2026-12-27 01:56 KST** · `claude-haiku-5-5` 로 총 $2.04 (승인 상한 $10). 60명 마을의 플랜 360건 굽기 352건 통과 $0.80, 60명을 켬/끔으로 돌린 네 회차 540번 호출 $1.21. **켜서 뚜렷이 나아진 것은 없다.** 세계가 청한 결정은 38건 중 20건 채택. 원자료 docs/measurements/v2/real_model.csv · claude_bake.jsonl, 판정 reference_metrics §15. 재지 않음: 다른 모델, 60명을 넘는 회차, 플랜이 사람에게 그럴듯한가
- [ ] V2-908 (V2-603 에서 분리 · 장비 필요): 실제 다중 머신의 소유권 이전과 장애 시험 (P08). — **하지 않음 (2026-12-26 사용자 지시: 진행 중이 아닌 M6 는 하지 않는다).** 통과로 세지 않는다 **미실시** — 같은 기계의 프로세스 둘로 한 결과는 V2-603 에 있고 여기에 섞지 않는다.
- [ ] V2-909 (V2-604 에서 분리 · 장시간): 50,000 장기 soak, peak AOI, 재계획 storm, 저장 장애의 시간 단위 회차. — **하지 않음 (2026-12-26 사용자 지시: 진행 중이 아닌 M6 는 하지 않는다).** 통과로 세지 않는다
- [ ] V2-910 (V2-304 · V2-306 · V2-405 · V2-506 에서 분리 · 사람): Studio 화면의 사람 검수.
- [ ] V2-911 (V2-113 에서 분리 · 새 에이전트 세션): world 과제의 agent-bench 회차 3회 이상.
- [x] V2-912 (V2-110 의 측정에서 나옴 · 사용자 승인 2026-12-26): 실패가 이어지는 NPC 의 재시도 간격을 늘린다. 막힌 장소로 가는 이동을 거의 매 틱 다시 내서 500명 세계의 시장 폐쇄 하루에 실패가 76,830건이었다(v1.0.0 도 같다). 실패가 없는 회차의 명령은 그대로여야 하고, 실패가 섞인 옛 기록의 재생이 달라지는 것은 받아들인다. — **완료 2026-12-26 20:43 KST** · 500명·시장 폐쇄 하루의 실패 76,830 → 9,605, 전부 거절하는 하루 273,443 → 20,567(고치기 전 기록은 v1 실행 파일과 바이트까지 같음). 평범한 하루는 v1 과 바이트까지 같고 day·siege 리플레이 일치. RetryPaceTests(고치기 전 코드에서 고리 네 경우 실패 확인), npc world explain 과 /npc/{id} 는 실제 회차로 확인. 5,000 NPC p99 0.780 → 0.710ms(v1 과 12쌍), 틱 할당 0. 원자료 docs/measurements/v2/retry_pace.csv. **미실시** — 실제 게임서버에 붙인 회차

### 순서와 의존

마일스톤 사이는 직렬이다. 아래는 마일스톤 **안**에서 순서를 정하는 간선만 적는다.

| 태스크 | 먼저 끝나야 하는 것 | 이유 |
|---|---|---|
| V2-002 | — | [결정 기록](#decisions)의 확정 사항을 레퍼런스에 옮겨 적는 일이다. 결정은 이미 났다 |
| V2-114 | — (M1 의 첫 엔진 작업) | 세계가 정의한 플래그를 로더가 받아야 컴파일 결과가 기동한다 |
| V2-103 | V2-102 · V2-112 · V2-114 | 정규화된 WorldSpec 을 입력으로 받고, 실패는 진단 코드로 내고, 세계 정의 플래그가 든 생성물이 로더를 통과해야 한다 |
| V2-115 | V2-103 · V2-114 | 액션 정의는 컴파일러 위에 얹히고, 액션의 전제·효과가 세계 정의 플래그를 가리킨다 |
| V2-104 | V2-103 · V2-112 | 명령은 컴파일러·검증의 껍질이다. `run` 은 `npc-server` 를 띄운다 (D4) |
| V2-101 | V2-103 · V2-104 | 최종형은 preset village 를 `world run` 경로로 돌린다. 그 전에는 v1 경로(`samples/worlds/minimal` + `--loopback --no-llm`)로 뼈대만 만든다 |
| V2-105 | V2-103 | import 결과가 같은 컴파일·검증 경로를 지나야 비교가 된다 |
| V2-108 | V2-103 | `Npc.Narrative` 예측은 컴파일된 `MasterDataSet` 을 읽는다. v1 masterdata 를 상대로는 먼저 시작할 수 있다 |
| V2-111 | V2-104 | `world test`·`replay` 가 `world run` 의 격리 실행 위에 선다 |
| V2-109 | V2-111 | Preview·What-if 는 시나리오 형식과 격리 실행기를 쓴다 |
| V2-110 | V2-109 · V2-112 | 비교 대상이 Preview 산출물이고, 이유는 진단·결정 코드로 적는다 |
| V2-113 | V2-104 · V2-111 · V2-112 | 에이전트 절차가 가리킬 명령과 오류 코드가 있어야 한다 |
| V2-107 | 초안은 M1 시작과 함께, 확정은 V2-110 뒤 | 개념 지도는 먼저 쓰고, 명령·화면 이름은 구현 뒤에 고정한다 |
| V2-106 | M1 의 나머지 전부 | 사용성 A/B 는 완성된 경로를 잰다 |
| V2-202 | V2-201 | SDK 가 공통 조립을 감싼다 |
| V2-203 · V2-204 | V2-202 | 샘플 게임과 계약 테스트가 공개 API 를 쓴다 |
| V2-205 | V2-201 | 추출 전후에 같은 부하를 견준다 |
| V2-206 | V2-204 | 표면은 계약 테스트를 통과한 뒤에 고정한다 |
| V2-302 | V2-301 | 언어별 SDK 가 같은 클라이언트 개념을 따른다 |
| V2-305 | V2-302 · V2-303 | 이기종 샘플이 SDK 와 번들·적합성 명령을 쓴다 |
| V2-306 | V2-304 · V2-110 | 화면이 CLI 와 같은 설명 코어를 부른다 |
| V2-307 | M3 의 나머지 전부 | 출시 후보는 마지막에 묶는다 |
| V2-402 | V2-401 · 저장소 비교 평가 (D8) | 저널·스냅샷은 권한 있는 단일 상태 위에 선다 |
| V2-403 | V2-402 | 원장 변화와 outbox 가 한 트랜잭션이어야 한다 |
| V2-404 · V2-405 · V2-406 | V2-403 | 경제가 있어야 데모·화면·비용 측정이 된다 |
| V2-502 | V2-501 | 관계·기억이 있어야 그것이 결정을 바꾼다 |
| V2-504 | V2-403 · V2-501 | 보존할 양(재고·통화·관계)이 있어야 전환 불변식을 건다 |
| V2-505 | V2-502 · D9 | 제안이 끼어들 결정 지점과 예산이 정해져야 한다 |
| V2-602 | V2-601 | 단일 프로세스의 한계를 잰 뒤에 쪼갠다 |
| V2-603 · V2-604 | V2-602 | 소유권 이전이 있어야 그 장애를 시험한다 |

**M1 세션 묶음 제안** — A: V2-112 → V2-114 → V2-102 → V2-103 → V2-115 → V2-104 → V2-105 (WorldSpec 줄기) · B: V2-107 초안 → V2-108 (v1 masterdata 로 먼저) · C: V2-111 → V2-109 → V2-110 (A 의 V2-104 뒤) · D: V2-101 → V2-113 → V2-106 (마감)

<a id="trace"></a>

### 수용 기준 ↔ 태스크 추적표 (보충)

§9 의 기준마다 담당 태스크와 판정 시점을 적었다. 담당이 없던 기준이 (보충) 태스크의 출처다.

| 기준 | 담당 태스크 | 판정 Gate |
|---|---|---|
| U01 한 명령 데모 | V2-101 | M1 |
| U02 선언 하나 + 3개 명령 | V2-102 · V2-103 · V2-104 | M1 |
| U03 문서 1장으로 액션 연동 | V2-202 · V2-203, 에이전트 쪽은 V2-113 | M2 |
| U04 위치 + 수정 힌트로 실패 | V2-103 · V2-112 | M1 |
| U05 `world test` 와 negative control | V2-111 — 담당이 없었다 | M1 |
| U06 구조 이해 | V2-107 | M1 |
| U07 실행 전 예측 | V2-108 | M1 |
| U08 가설 검증 | V2-109 · V2-110 · V2-111 | M1 |
| U09 Preview 무영향 | V2-109 · V2-110 | M1 |
| U10 사용자 정의 상태·액션 (보충) | V2-114 · V2-115 | M1 |
| P01 5,000 NPC 호환 부하 | V2-205, 이후 마일스톤마다 재측정 | M2 |
| P02 단계적 규모 | V2-506 (1천/5천/1만) · V2-601 (1만/5만) | M5 · M6 |
| P03 standalone 다시간 불변식 | V2-404 · V2-406 | M4 |
| P04 LLM 없이 100% 진행·예산 상한 | V2-505 | M5 |
| P05 리플레이 해시 일치 | V2-111 (런타임) · V2-402 (World) · V2-503 (사회) | M1 · M4 · M5 |
| P06 공급 중단의 인과 | V2-403 · V2-404 | M4 |
| P07 실제 게임 상태 변화 | V2-203 · V2-204 | M2 |
| P08 존/샤드 소유권 이전 | V2-602 · V2-603 | M6 |

출시 후보 패키징(§12)과 에이전트 사용성(§8 의 다섯 요구)도 담당이 없어서 V2-307 · V2-113 을 넣었다. SDK 의 공개 표면 고정은 §4.3 의 "이름은 구현 시 고정한다" 를 받는 V2-206 이다.

<a id="decisions"></a>

### 결정 기록 (보충)

2026-12-26 에 사용자가 정했다. 근거는 본문의 해당 절에 있다. **확정된 결정을 바꾸려면 이 표부터 고친다.** D9 는 2026-12-27 에 정해져 남은 결정은 없다.

| # | 결정 | 확정 내용 | 따라오는 것 |
|---|---|---|---|
| D1 | WorldSpec 원천 형식 | **JSON 하나** (`world.json`). YAML 입력은 만들지 않는다. 사용성 시험(U06)에서 JSON 이 걸림돌로 확인되면 그때 다시 정한다 | 새 NuGet 의존이 없다. 서식 보존 편집기 `JsonSurgeon` 과 스키마 생성기를 그대로 쓴다. 본문 예시를 JSON 으로 바꿨다 |
| D2 | 사용자 정의 월드 플래그 | **2단 플래그.** 엔진이 이름으로 읽는 코어 플래그 25개는 빌드 고정으로 두고, 나머지는 세계가 정의해 실행 시 읽는다. 사용자가 "크게 바뀌어도 계획의 목표에 가장 알맞은 쪽" 으로 위임했고, 그 판단의 근거는 §2.2 에 적었다 | V2-114 · U10. 틱 루프의 플래그 배열과 계약·와이어는 바뀌지 않는다 |
| D3 | 신규 프로젝트 의존 규칙 | **§4.5 를 제안대로 승인** | V2-002 에서 AGENTS.md §3 과 `ArchitectureTests` 의 사양 맵에 먼저 적는다 |
| D4 | `world run·preview·test` 의 실행 주체 | **`npc` 와 Studio 가 `npc-server` 프로세스를 띄운다** | 의존 간선을 더하지 않는다. 배포 zip 안 두 실행 파일의 상대 위치가 계약이 된다 (§4.6) |
| D5 | 결정 기록 수집 방식 | **틱 루프가 고정 크기 구조체 링에 적고 호스트가 밖에서 비운다** | 할당 0 을 `TickAllocationTests` 와 `bytesPerTick` 으로 확인한다. 예산을 넘으면 사후 재구성으로 물러나고 그때 다시 묻는다 (§3.4) |
| D6 | Embedded 틱 구동 | **잠금 보조가 기본**(게임이 틱 커밋을 기다린다), 자유 주행은 선택 | 기본 경로는 루프백과 같은 등급의 결정론을 갖는다 (§4.6) |
| D7 | `Npc.Sdk` 배포 형태 | **zip 동봉 + 로컬 피드용 nupkg** | nuget.org 공개 게시는 이 결정에 들어 있지 않다. 게시하려면 따로 묻는다 |
| D8 | World 저장소 기본 구현 | **파일 append 저널 + 원자 스냅샷을 먼저 가정하고, §7.2 의 비교 평가 뒤에 확정** | 평가에서 가정이 깨지면 V2-402 착수 전에 다시 묻는다 |
| D9 | 유료 LLM 실측 예산 | **확정** (2026-12-27) — Claude API, 총 10달러를 넘지 않는다 | V2-907. 그 전까지의 모든 회차는 비용 0 이었다 |
| D10 | 사용성 시험 주체 | **새 코딩 에이전트 세션 + 사람 1명 이상** | 에이전트는 `tests/agent-bench` 방식으로 반복 측정한다. 이 저장소를 모르는 사람을 M0 의 v1 쪽 측정 전에 구해야 한다 |
| D11 | 사용자 정의 액션 | **M1 부터 세계 선언에서 받는다** (내장 액션과 합쳐 40개 상한) | V2-115 · U10. 게임 대역과 4단 검증이 새 액션을 데이터만으로 처리하는지는 아직 확인하지 못했다. V2-115 가 그것부터 확인한다 |
| D12 | 게임이 세계 정의 플래그를 직접 올리고 내리는 이벤트 | **추가하지 않는다** (2026-12-26 사용자 결정) | 계약과 와이어를 그대로 둔다. 세계 정의 상태는 아이템과 장소로만 선다 (§5.3 · §6.5). 필요해지면 새 태스크로 연다 |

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

### 2.1 이미 있는 v1 자산 — 다시 만들지 않는다 (보충)

v2 가 "새로 만든다" 고 적은 것의 상당수는 v1 에 이미 있다. 아래 자산을 다시 구현하면 같은 일을 하는 코드가 두 벌이 되고, 둘이 다른 답을 내기 시작한다. v2 명령은 **이것들을 부르는 껍질**로 만든다.

| v2 가 필요로 하는 것 | v1 에 이미 있는 것 | v2 에서 남은 일 |
|---|---|---|
| 새 세계 만들기 | `npc init <dir> --template minimal` — `samples/worlds/minimal` 을 복사하고 검증한다 (존 2 · POI 12 · 아키타입 3 · 아이템 8 · NPC 60) | 템플릿의 원천을 WorldSpec 으로 바꾸고 preset village 를 더한다 |
| 검증과 수정 힌트 | `MasterDataValidator` · `Validation/FixHints.cs` · `validate --format json` · `npc hints` | WorldSpec 수준 진단을 같은 힌트 체계에 얹는다 (§5.5) |
| 영향 범위 | `npc diff` · `Authoring/ImpactAnalyzer` (`PlanStoreValidator` 와 같은 판정) | WorldSpec 변경을 생성물 변경으로 이어 보여 준다 |
| 안정 번호 | `Authoring/CodeAllocator` (`npc next-code`) · 재배치 거절 | 배정 결과를 `world.lock.json` 이 보존한다 (§5.4) |
| 서식 보존 편집 | `Authoring/JsonSurgeon` — 무변경 편집은 바이트 동일 | Studio·에이전트의 원천 편집에 쓴다 (D1) |
| 파생물 신선도 | `derived.lock.json` · `Authoring/DerivedArtifacts` · `npc regen --check` | 생성기를 라이브러리로 옮긴다 (§2.2) |
| 스키마 발행 | `npc schema` → `docs/schema/*.schema.json` (`Schema/SchemaCatalog`) | `world.schema.json` 을 같은 생성기로 낸다 |
| 정적 예상 | `DayForecast` · `PlacementForecast` · `ReactionForecast` · `npc forecast` · `npc timeline` · `BehaviorPreview.razor` | 가정·한계 표기와 JSON 계약 (V2-108) |
| 정의 설명 | `ArchetypeCard` · `PlanExplain` · `InterruptExplain` · `InstanceCard` · `npc card` · `npc explain` | `world explain` 이 같은 함수를 부른다 |
| 격리 실행 | `npc-server --loopback --no-llm --seed N --max-speed` · `Npc.Sim` (이동·상호작용·욕구) | 임시 폴더와 보고서 배선 (V2-109) |
| 시나리오 주입 | `scenarios/*.jsonl` + `ScenarioRunner` (`at_tick` 이벤트·킬스위치) · `--scenario` | 기대와 게임 대역 지시를 더한다 (§5.6) |
| 기록·재생 | `RecordingGameServerLink` · `ReplayGameServerLink` · `--link record\|replay --trace` · `Determinism/ReplayTests` | 최초 불일치 위치 보고 (V2-111) |
| NPC 관찰 | `/dashboard` 지도 · `NpcTraceEndpoint` · `QueryEndpoints` (`/npcs` · `/npc/{id}/context` · SSE) | 결정 설명 항목을 더한다 (§3.4) |
| 연동 번들 | `npc export link-bundle` — 계약 해시·로스터·POI·명령별 응답 규약 | `world export-link` 는 껍질이다 |
| 적합성 | `tools/Npc.Conformance` C1~C7 · `samples/python_gs` | SDK 가 통과해야 할 기준이다 |
| 이기종 코덱 | `docs/wire/` 오프셋 표 · 골든 벡터 · `npc_wire.h` · `npc_wire.py` | C++ SDK 의 출발점이다 |
| 실행 중 반영 | `Reload/ReloadService` (트랜잭션 교체) · `--watch` | Studio 저장 → 원자 반영에 쓴다 |
| 저장·복구 | `Persistence/SnapshotFile` (CRC) · `SnapshotWriter` · `SnapshotRestorer` · `--restore auto` | World 상태는 별도 버전으로 둔다 (§7.2) |
| 정적 샤딩 | `ShardTable` (V15) · `deploy/shards.json` · `--shard N` | M6 은 이 위에 소유권 이전을 더한다 |
| 환경 진단 | `npc-server doctor` | world 폴더를 알아보게 한다 |
| 에이전트 표면 | `tools/Npc.Mcp` · `docs/llm/` (SKILL · RECIPES 11종) · `tests/agent-bench` | world 워크플로를 더한다 (V2-113) |
| 배포 | `tools/publish.ps1` — 자체 포함 zip (§12) | SDK · preset · 샘플 게임을 더한다 |

### 2.2 빌드에 묶인 코어 어휘와 2단 플래그 (보충 · 결정 D2)

"사용자는 숫자 배정과 마스터데이터 순서를 몰라도 된다" 는 약속에는 경계가 있다. v1 엔진은 일부 어휘를 **이름으로 직접 읽고**, 월드 플래그는 **통째로 빌드에 구워져 있다.** 이 경계를 숨기면 사용자는 검증을 통과한 선언이 왜 동작하지 않는지 알 수 없다.

**지금 v1 이 묶여 있는 것**

- **월드 플래그 전부가 빌드와 일치해야 한다.** `world_flags.json` 에서 MSBuild 태스크(`WorldFlagsGenerator`)가 `WorldFlags` enum 을 만들고, 로더는 `CoreVocabulary.RequireBuiltWorldFlags` 로 폴더의 파일이 빌드에 쓰인 것과 같은지 먼저 본다. 이름 하나, bit 하나만 달라도 다른 파일을 읽기 전에 기동이 실패한다. 자체 포함 배포 zip 을 쓰는 사람은 플래그를 더할 수 없다.
- **엔진이 이름으로 읽는 어휘가 고정돼 있다** (`src/Npc.MasterData/CoreVocabulary.cs`, `npc explain core`). 플래그 25개, POI 역할 10개(`$home` · `$workplace` · `$market` · `$tavern` · `$temple` · `$gate` · `$nearest_field` · `$nearest_safe` · `$nearest_shelter` · `$patrol_route`), 버킷 축(시간대 6 · 지역 상태 4 · 기후 3), 코어 액션 2개(`MoveTo` · `Gather`).
- **파생물 생성기는 SDK 가 있어야 돈다.** `npc_instances.json` 과 `poi_distances.bin` 은 `dotnet run tools/gen_*.cs` 스크립트가 만든다. `npc regen` 은 무엇을 돌려야 하는지 알려 줄 뿐 직접 만들지 않는다.

**결정 D2 — 플래그를 둘로 가른다**

예제 마을의 플래그는 43개다. 그중 엔진 코드가 이름으로 읽는 것은 25개뿐이고(등록되지 않은 `WorldFlags.X` 참조는 `CoreVocabularyTests` 가 막는다), 나머지 18개(`HasFood` · `HasCoin` · `IsHungry` · `ShopOpen` …)는 액션·아이템·장소 정의에서 **데이터로만** 쓰인다. 그런데도 43개 전부가 빌드에 묶여 있다. 이 묶임을 코어 25개로 줄인다.

| | 코어 플래그 (25개) | 세계 정의 플래그 (나머지) |
|---|---|---|
| 누가 정하는가 | 엔진. 이름과 bit 가 빌드에 고정된다 | 세계. `world.json` 의 `states` → 그 세계의 `world_flags.json` |
| 바꾸려면 | 엔진을 다시 빌드한다 (범위 밖) | 선언을 고치고 `world build` 를 돌린다 |
| 엔진이 아는 것 | 이름으로 읽는다 (`AtHome` · `OnDuty` · `InCombat` …) | bit 로만 다룬다. 전제·효과 마스크의 한 자리일 뿐이다 |
| 한도 | 25개 고정 | 64 − 25 = **39개.** 넘으면 진단으로 실패한다. preset village 를 바탕으로 한 세계는 preset 이 이미 18개를 쓰므로 새로 더할 수 있는 것은 21개다 |
| 번호 안정 | 빌드가 보장한다 | `world.lock.json` 이 bit 를 붙잡는다 (§5.4) |

이쪽을 고른 이유는 계획의 목표다.

- `Npc.Sdk` 를 DLL 로 받는 Embedded 게임(M2)은 엔진을 다시 빌드할 수 없다. 플래그가 전부 빌드에 묶여 있으면 그 게임은 자기 상태를 하나도 만들 수 없고, "내 게임을 기술하면 바로 실행" 은 마을 preset 의 이름 바꾸기에 그친다.
- 스키마를 한 번만 설계한다. 고정 어휘로 M1 을 내고 나중에 열면 `schemaVersion` 을 올리고 이행 도구를 만들어야 한다.
- M4 · M5 가 세계 상태를 NPC 결정에 싣는 가장 넓은 통로가 플래그다 (§6.5).

**바뀌는 것과 바뀌지 않는 것** (V2-114)

- 바뀌지 않는다: 틱 루프의 플래그 배열(`NpcStore.Flags` 는 64비트 enum 배열 그대로다), `Npc.Contracts` · `Npc.Wire`, 64비트 한도, bit 를 재배치하지 않는다는 규칙.
- 바뀐다: 이름 ↔ bit 변환이 정적 표(`WorldFlagTable`)에서 **세계마다 읽은 표**로 간다. 로더의 플래그 파싱(`MasterDataLoader` · `ItemTable` · `ActionCatalog`), 검증기(`CoherenceValidator` · `PlanRepair`), 설명·예측(`Npc.Narrative`), 프롬프트(`CatalogRenderer` · `PlanRequestSuffix`), 구조 해시(`StructuralHash` 는 지금 enum 을 순회한다), 게임 대역, 호스트 API, CLI, Studio — 정적 표를 쓰는 파일이 20여 개다. `Npc.Core` 는 `Npc.MasterData` 를 참조하지 못하므로 표의 타입은 `Npc.Core` 에 두고 값을 주입한다.
- 로더의 일치 검사는 "전부 같아야 한다" 에서 "**코어 25개의 이름과 bit 가 빌드와 같고, 세계 정의 플래그가 코어 bit 와 겹치지 않는다**" 로 바뀐다.
- `Npc.Runtime` 에서 바뀌는 것은 한 곳이다. NPC 가 장소에 도착하면 런타임은 장소 계열 플래그를 내리고 그 장소의 `grants` 를 올린다. 내리는 마스크 `EventApplier.LocationFlags` 가 지금은 코어 8개의 상수라서, 장소가 세운 세계 정의 상태는 다른 장소로 옮겨도 내려가지 않는다. 기동 시 한 번 계산하는 마스크로 바꾼다. 틱 안의 할당은 생기지 않는다.
- 호환의 증거: 예제 마을의 `ContentHash` · 프리픽스 SHA · 리플레이 해시가 변경 전과 같다. 같아야 데모 플랜 팩과 고정 플랜이 그대로 유효하다. 다르면 이 작업은 실패한 것이다.
- 같은 커밋에서 고칠 문서: `docs/reference_masterdata.html` 의 플래그 절, AGENTS.md §2.4, `samples/worlds/minimal/README.md`, `docs/ADOPTION.md` 의 "빌드와 일치해야 한다" 문장.

**여전히 남는 선**

1. 코어 플래그 25개, POI 역할 10종, 버킷 축, 코어 액션 2개는 빌드 고정이다. 장소 `kind` 는 내장 역할로 풀리는 것만 받고, 풀리지 않으면 무시하지 않고 진단으로 실패시킨다 (§5.5).
2. 세계 정의 플래그를 **세우는 길**은 둘뿐이다 — 아이템의 `grants`(인벤토리 변경 이벤트)와 장소의 `grants`(도착 이벤트). 액션의 `grants` 는 런타임이 적용하지 않는다 (§5.3). 게임이 임의의 플래그를 직접 올리고 내리는 이벤트는 없다 (D12).
3. `world build` 는 파생물을 **프로세스 안에서** 만들어야 한다. 그렇지 않으면 U02 의 "수동 파생물 편집 0회" 가 SDK 없는 배포에서 성립하지 않는다. 생성기 로직을 라이브러리로 옮기고, 스크립트와 **바이트 동일한 결과**를 내는지 시험한다 (V2-103).
4. 예제의 `kind: "field"` 같은 값이 무엇으로 풀리는지는 별칭 레지스트리가 정하고, `npc world explain --overview` 가 그 표를 보여 준다 (§5.3).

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

```json
{
  "schemaVersion": 2,
  "world": {
    "id": "my-village",
    "seed": 42,
    "time": { "initialHour": 7, "scale": 60 }
  },
  "regions": [
    {
      "id": "village",
      "capacity": 200,
      "places": [
        { "id": "home_01", "kind": "home", "x": 1, "z": 2, "capacity": 8 },
        { "id": "smithy", "kind": "workplace", "x": 10, "z": 8, "capacity": 4 },
        { "id": "market", "kind": "market", "x": 20, "z": 5, "capacity": 20 },
        { "id": "farm", "kind": "field", "x": 30, "z": 8, "capacity": 12 }
      ]
    }
  ],
  "states": [
    { "id": "HasOrder", "desc": "받아 둔 주문이 있다" }
  ],
  "items": [
    { "id": "wood", "stackLimit": 99 },
    { "id": "iron_ore", "stackLimit": 99 },
    { "id": "wheat", "stackLimit": 99 },
    { "id": "bread", "stackLimit": 99 },
    { "id": "tool", "stackLimit": 10 },
    { "id": "coin", "stackLimit": 10000 },
    { "id": "order_slip", "stackLimit": 5, "grants": ["HasOrder"] }
  ],
  "recipes": [
    { "id": "forge_tool", "inputs": { "iron_ore": 2, "wood": 1 }, "outputs": { "tool": 1 }, "gameMinutes": 30 },
    { "id": "bake_bread", "inputs": { "wheat": 2 }, "outputs": { "bread": 1 }, "gameMinutes": 15 }
  ],
  "actions": [
    {
      "id": "take_order",
      "desc": "시장에서 주문서를 받는다",
      "requires": ["AtMarket"],
      "grants": ["HasOrder"],
      "command": "Interact",
      "target": "$market",
      "gameMinutes": 5
    }
  ],
  "professions": [
    {
      "id": "blacksmith",
      "count": 2,
      "home": "home_01",
      "workplace": "smithy",
      "goals": ["fulfill_orders", "restock", "rest"],
      "recipes": ["forge_tool"],
      "allowedActions": ["move", "work", "craft", "trade", "eat", "rest", "take_order"],
      "fallback": ["go_home", "rest"]
    },
    {
      "id": "farmer",
      "count": 4,
      "home": "home_01",
      "workplace": "farm",
      "goals": ["produce_food", "trade", "rest"],
      "recipes": ["bake_bread"],
      "allowedActions": ["move", "work", "trade", "eat", "rest"],
      "fallback": ["go_home", "rest"]
    }
  ],
  "simulation": { "economy": true, "social": true, "history": true, "mode": "standalone" },
  "llm": { "profile": "none" }
}
```

(결정 반영) 원문의 예시는 YAML 이었다. 원천 형식을 JSON 하나로 정했으므로(D1) 같은 내용을 JSON 으로 옮겼고, 결정 D2 · D11 에 따라 세계가 정의하는 상태와 액션 한 쌍(`states` · `actions`)을 더했다. `HasOrder` 를 실제로 세우는 것은 `order_slip` 아이템의 `grants` 다. 액션의 `grants` 는 검증기가 플랜을 따져 볼 때 쓰는 기대일 뿐이라, 뒷받침하는 아이템이나 장소가 없는 상태는 빌드에서 실패한다 (§5.3).

위 샘플은 입력 형태를 설명하는 설계용 부분 예제다. 실제 완전한 독립 경제 fixture에는 초기 재고·통화, 채집/수확 자원의 공급원과 소비/폐기 경계, 가격 정책 및 내장 action 별칭이 선언되거나 등록된 village preset에서 제공되어야 한다. 누락된 규칙이 있다면 검증에서 실패해야 한다. action 이름은 사용자 친화 ID다. 이를 v1의 합법 action과 계획으로 매핑하는 명시적 내장 별칭 레지스트리가 필요하다. 사용자가 정의하지 않은 행동/아이템/장소, 호환 모드에 없는 사회 기능이나 모순은 검증을 실패시킨다. 자동으로 능력을 지어내거나 unknown action을 무시하지 않는다. `economy/social/history: true`인 독립 세계는 각각 M4·M5 구현 목표다. M1~M3에서 이 항목을 실행하면 미지원 이유를 명확히 진단해야 한다.

- `world.json` → **정규화된 WorldSpec** → 검증 → 안정된 ID 매핑 → v1 호환 아티팩트 및 v2 사회 정의 → 실행.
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

- **입력 원천:** `world.json`과 필요한 콘텐츠, 게임에서 발생한 검증된 이벤트. 개발자는 여기부터 본다.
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
npc world explain MyVillage --overview          # 개념 지도와 별칭 표 (§3.3 · §5.3)
```

`explain` 의 인자는 위 형태로 통일한다: 첫 위치 인자는 항상 world 폴더이고 NPC 는 `--npc` 로 준다. `--decision` 을 빼면 그 NPC 의 가장 최근 결정을 설명한다.

설명은 하나의 기준 계약으로 반환한다(사실/관찰과 엔진의 결정 사유에 기반). `decisionId`, `npcId`, `tick`, `worldHash`, `planVersion`, 현재 목적, 사용한 사실의 출처, 검토한 행동 후보(상한), 허용·거절 이유 코드, 선택된 행동 및 규칙/캐시/LLM/폴백 출처, 상관 ID, 결과 이벤트, 최초 분기점과 이유를 포함한다. 중요 정보는 사람용 문장과 기계용 JSON 둘 다 제공한다. 모델의 숨은 추론 원문을 요구하거나 내부 추론을 사실처럼 표시하지 않는다.

#### 설명 계약의 형태와 v1 근거 (보충)

아래는 **제안 형태**다. 필드 이름과 코드는 V2-110 에서 고정하고 golden fixture 로 드리프트를 잡는다.

```json
{
  "schema": "npc.world.explain/1",
  "decisionId": "d-000123",
  "npcId": "blacksmith_02",
  "tick": 4210,
  "worldHash": "…",
  "planVersion": "…",
  "kind": "PlanSwap",
  "goal": "fulfill_orders",
  "facts": [
    { "fact": "RegionState=Alert", "source": "event", "sequence": 88121 }
  ],
  "candidates": [
    { "action": "Craft", "allowed": false, "reason": "PRECONDITION_UNMET:HasRawMaterial", "basis": "definition" }
  ],
  "chosen": { "action": "MoveTo", "target": "$market", "origin": "fallback" },
  "correlation": 55102,
  "result": { "event": "NpcActionFailed", "reason": "Unreachable", "tick": 4380 },
  "divergence": { "against": "preview:normal-day", "firstTick": 4210, "cause": "ZoneStateChanged" },
  "certainty": "confirmed"
}
```

`certainty` 는 `confirmed`(기록에서 확인) · `assumed`(가정 기반) · `unsupported`(미지원) · `unknown`(불명) 넷 중 하나다. 퍼센트를 쓰지 않는다.

이 계약의 항목이 v1 에서 **실제로 어디서 결정되는지**는 다음과 같다. 흔적이 없는 줄이 V2-110 이 새로 남겨야 하는 것이다.

| 설명 항목 | v1 에서 결정이 일어나는 곳 | 지금 남는 흔적 |
|---|---|---|
| 어떤 플랜을 쓰는가 | `PlanStore.Resolve` — 버킷에서 고정·생성·인접 재사용·폴백 중 하나. 절대 null 이 아니다 | `NpcTraceEndpoint` 의 `PlanKind` · `PlanBucket` · `PlanAgeTicks` |
| 언제 갈아타는가 | `BucketTransition`(시간대·존 상태·기후) · `PlanSwapper`(스텝 경계) | 확인한 범위(`NpcTraceEndpoint`)에서는 스왑 원인이 따로 남지 않는다 |
| 즉시 반응 | `InterruptMatcher` — 규칙, 에지 트리거 | `PendingUrgency`. 규칙별 일치·불일치는 `ReactionForecast.Explain` 이 계산한다 |
| 스텝 실패·타임아웃 | `PlanExecutor`(타임아웃 합성) · `EventApplier`(`FailStep`) | `ActionFailReason` · 최근 사건 8건 링 |
| 재계획 요청 | `CognitionScheduler.Scan` → `ReplanQueue` | 큐 지표뿐이다 |
| LLM 제안의 채택·거절 | `TieredPlanCompiler` → 4단 검증 → `ReplanHandoff` | 거절분은 실패 코드와 함께 `planstore/rejected/` |
| 행동 후보의 허용·거절 | **런타임에는 없다.** 플랜은 미리 컴파일되고, 후보 판정은 검증기 3단(전제조건 시뮬)과 `Npc.Narrative` 카드가 정의에서 계산한다 | `PlanExplain` · `ArchetypeCard` 의 ✗ |

마지막 줄이 중요하다. v1 런타임은 틱마다 행동 후보를 평가하지 않으므로 `candidates` 는 **정의에서 계산한 것**이고, 예시의 `"basis": "definition"` 이 그 표시다. 런타임이 실제로 견준 것처럼 적으면 거짓 설명이 된다.

결정 기록은 틱 루프 규칙(할당 0, `await`·`lock` 금지) 안에서 남겨야 한다. 확정한 방식(D5)은 **고정 크기 구조체 링**에 종류·NPC·틱·플랜·원인 코드·상관 ID 를 적고 호스트가 루프 밖에서 비우는 것이다. `/metrics` 의 `bytesPerTick` 이 0 으로 남는지가 유지 조건이고, 넘으면 링크 기록에서 사후 재구성하는 쪽으로 물러난다. 재계획 워커는 틱 루프 밖이므로 LLM 채택·거절 사유는 제약 없이 남길 수 있다.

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
    "MyVillage/world.json",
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

### 4.5 신규 프로젝트 의존 규칙 (보충 · 승인, D3)

AGENTS.md §3 의 의존 규칙은 `tests/Npc.Tests/Architecture/ArchitectureTests.cs` 의 사양 맵이 강제한다. 새 프로젝트는 csproj 를 만들기 **전에** 그 맵과 AGENTS.md §3 에 먼저 적는다. 아래 규칙을 승인받았다 (D3).

```
Npc.WorldSpec     ←  Core, MasterData                    잎. Host·Runtime 이 참조하지 않는다
Npc.Hosting       ←  Contracts, Core, MasterData, Planning, Runtime, Gateway
Npc.Host          ←  Npc.Hosting, Llm, Memory, Sim (+ ASP.NET Core)
Npc.Sdk           ←  Contracts, Npc.Hosting              게임이 참조하는 유일한 패키지
Npc.World         ←  Contracts, Core, MasterData         Npc.Sim 과 같은 자리 — 링크의 게임서버 쪽
Npc.World.Storage ←  Npc.World                           파일·DB I/O 는 여기에만
tools/Npc.Cli     ←  (기존) + Npc.WorldSpec
```

지켜야 할 것과 그 이유는 다음과 같다.

- **`Npc.WorldSpec` 은 `Npc.MasterData/Authoring/` 과 같은 성격의 잎이다.** 서버 기동 경로는 컴파일된 v1 형식만 읽는다. 기동에 선언 파서가 끼면 "선언은 통과했는데 서버는 다른 것을 읽는다" 가 생길 자리가 는다.
- **`Npc.Hosting` 본체에 `Npc.Llm` 을 넣지 않는다.** Embedded 게임이 `Npc.Sdk` 하나를 참조했을 때 LLM 패키지(`Microsoft.Extensions.AI` · `OpenAI`)가 따라오면 "LLM 없이도 된다" 는 약속이 의존성에서 깨진다. LLM 배선(`Npc.Host/Replan/`)은 `Npc.Host` 에 남기거나 선택 패키지로 가른다. 어느 쪽인지는 V2-201 에서 정한다.
- **`Npc.World` 는 링크의 게임서버 쪽에 선다.** `Npc.Sim` 이 지금 서 있는 자리다. World 는 `NpcCommand` 를 받아 판정하고 `GameEvent` 로 답한다. 이렇게 두면 N1~N8 이 그대로 유지되고 `Npc.Runtime` 과 `Npc.World` 가 서로를 참조하지 않는다. 본문의 "runtime 과 world 는 서로의 상태 배열을 직접 수정하지 않는다" 가 의존 규칙으로 강제된다.
- **기존 금지 간선은 그대로다.** `Npc.Runtime` 은 `Npc.Llm` · `Npc.Memory` · `Npc.Wire` 를 참조하지 않고, 여기에 `Npc.World` · `Npc.WorldSpec` 이 더해진다.
- **남은 질문 둘.** 인프로세스 링크(`LoopbackGameServerLink`)가 `Npc.Gateway` 에 있어 Embedded 가 `Npc.Wire`(MemoryPack)를 끌고 온다 — 링크를 어디에 둘지 V2-201 에서 정한다. `Npc.Studio` 는 지금 Host·Runtime 참조가 금지라 Preview 를 직접 돌릴 수 없다 — §4.6 의 실행 주체 결정을 따른다.

### 4.6 실행 주체와 Embedded 틱 구동 (보충)

**누가 `world run` 을 돌리는가 (D4).** 지금 `tools/Npc.Cli` 는 `Contracts · Core · MasterData · Narrative · Planning · Sim` 만 참조한다. `Npc.Runtime` 도 `Npc.Host` 도 모른다. 따라서 `npc world run · preview · test` 는 CLI 안에서 틱 루프를 돌릴 수 없다. 길은 둘이다.

| 길 | 내용 | 대가 |
|---|---|---|
| ① 프로세스 경계 | `npc` 가 `npc-server` 를 인자와 함께 띄우고 기록과 요약을 읽는다. 쓸 옵션은 이미 있다 — `--masterdata <생성물>` · `--planstore` · `--snapshot-dir`(격리할 때는 임시 폴더) · `--no-llm` · `--seed N` · `--max-speed` · `--link record --trace <파일>`. 실제 조합은 V2-104 에서 돌려 보고 고정한다 | 배포 zip 에 두 실행 파일이 같이 있어야 한다 (지금도 `bin/host` · `bin/cli` 로 같이 있다). 프로세스 기동 시간이 붙는다 |
| ② 간선 추가 | `Npc.Cli → Npc.Hosting` | `Npc.Mcp → Npc.Cli` 간선을 타고 MCP 서버까지 런타임이 들어온다. CLI 의 "로직을 두지 않는다" 원칙이 흐려진다 |

①로 확정했다 (D4). `Npc.Hosting` 이 생긴 뒤에 바꿀 이유가 나오면 그때 다시 묻는다. Studio 도 같은 규칙을 따른다.

**Embedded 에서 틱은 누가 미는가 (D6).** v1 루프는 스스로 틱을 세지 않는다. 게임 쪽이 `TickSync` 이벤트를 보내야 `GameClock` 이 한 틱을 진행하고, 루프는 이벤트 배수 → 틱 실행 → `FlushAsync` 순으로 돈다. 루프백 경로의 리플레이 일치는 게임 대역이 `TicksCommitted`(플러시가 끝난 틱)에 맞춰 다음 틱을 내기 때문에 성립한다. SDK 의 `PublishTick(gameTick)` 은 인프로세스 링크에 `TickSync` 를 넣는 일이고, `SubmitEvents` 는 반드시 그 앞에 온다.

| 방식 | 게임 루프에서 보이는 것 | 결정론 |
|---|---|---|
| ① 잠금 보조 | `PublishTick` 뒤 그 틱의 커밋을 기다렸다가 명령을 읽는다. 명령은 같은 프레임에 나온다 | 루프백과 같은 등급. 같은 입력이면 같은 명령 |
| ② 자유 주행 | 기다리지 않는다. 명령은 다음 프레임 이후에 도착한다 | TCP 와 같은 등급. 기록·재생으로만 재현한다 |

기본은 ①이고 ②는 선택이다 (D6). ①의 대기 시간은 NPC 수와 게임의 프레임 예산에 달렸다. v1 의 5,000 NPC 틱 p99 0.291 ms 는 그 하드웨어·입력에서의 값이고 Embedded 게임 안에서의 값이 아니다. V2-205 가 샘플 게임 안에서 다시 잰다.

## 5. WorldSpec 컴파일러 및 간단한 도입 경험

### 5.1 파일과 스키마

```text
MyVillage/
  world.json                 # 단순 사용자/AI의 편집 원천 (결정 D1: JSON 하나)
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

| 명령 | 기능 | 완료 증거 | 태스크 |
|---|---|---|---|
| `npc demo --preset village --no-llm` | 자체 포함 데모 1-command | NPC 이동·일정, 웹 지도·최종 리포트 | V2-101 |
| `npc world init <dir>` | 개발 프로젝트 템플릿 | 다른 디렉터리에서 실행 가능 | V2-104 |
| `npc world validate <dir> --json` | 구조/의미/마스터 원천/제약 검증 | 명확한 오류 코드와 JSON 포인터, 수정 힌트 | V2-104 · V2-112 |
| `npc world build <dir>` | deterministic compiler | manifest + artifact hash + 잠금 | V2-103 · V2-104 |
| `npc world diff <dir> --json` | 영향 범위/플랜 invalidate | 기존 산출물 보존, 새 hash | V2-104 |
| `npc world run <dir> --profile local` | world/host 실행 | 실제 world tick, dashboard | V2-104 |
| `npc world import-v1 <masterdata> <dir>` | 기존 v1 세계를 호환 프로젝트로 | 원본 무변경, code·bit 보존, 비교 리포트 | V2-105 |
| `npc world export-link <dir>` | game SDK용 bundle | hash/role/ID lookup/contract | V2-303 |
| `npc world test <dir> --scenario <id> --json` | headless 도메인 시나리오 | 통과·실패·차단 조건의 별도 JSON | V2-111 |
| `npc world replay <file>` | 결정/사실/입력 리플레이 | hash + 최초 불일치 위치 | V2-111 |
| `npc world inspect <dir> --json` | 상태/비용/계획/이벤트 조회 | 게임 시각, 샤드, 외부 LLM 여부 | V2-104 |
| `npc world forecast <dir> --npc <id> --horizon 1d --json` | 정적 하루 예상 / 행동 조건 | 예상 시간표, 조건, 후보, 불확실성·폴백 | V2-108 |
| `npc world preview <dir> --scenario <id> --no-llm --json` | 실제 runtime의 격리된 실행 예측 | initial/input/state hash, 사건/결정/결과, 운영 상태 불변 | V2-109 |
| `npc world compare <expected> <actual> --json` | what-if 및 예상-실제 비교 | 조건 차이, 최초 분기와 영향, 알려지지 않은 원인 분리 | V2-110 |
| `npc world explain <dir> --npc <id> [--decision <id>]` | 왜 이 행동을 했는가 | 목표, 상황 입력, 선택·거절 이유, 실행 결과 | V2-110 |
| `npc world explain <dir> --overview` | 개념 지도와 별칭 표 | 문서·Studio 첫 화면과 같은 내용 | V2-107 |

기존 `npc init/validate/regen/plan/review/pin`, `npc-server doctor`, `--loopback/--link tcp` 등을 삭제하지 않는다. 새 명령은 같은 라이브러리 함수를 호출하는 사용성 계층이다. CLI/Studio/MCP에서 검사 논리를 중복하지 않는다.

### 5.3 WorldSpec → v1 마스터데이터 대응 (보충)

컴파일러가 무엇을 무엇으로 바꾸는지, 그리고 어디서 v1 의 선에 걸리는지다. 오른쪽 열의 제약을 넘는 선언은 조용히 깎지 않고 진단으로 실패시킨다.

| WorldSpec 항목 | 생성되는 v1 파일·필드 | 제약 · 검증 |
|---|---|---|
| `world.seed` | `npc_instances.json` 의 `seed`, 격리 실행의 `--seed` | 같은 원천·잠금·seed 면 같은 생성물 |
| `world.time` | 실행 인자(`--time-scale`)와 시작 시각 | 시간대 경계는 `context_buckets.json` 의 6구간으로 고정이다 |
| `regions[]` | `zones.json` (`id` · `code` · `adjacent` · `capacity`) | 인접은 대칭이고 그래프는 연결이어야 한다 (V11). 인접은 선언(`regions[].adjacent`)에서 받는다 — 좌표로 유도하면 장소 하나를 옮겼을 때 길이 저절로 생기거나 없어진다. 한쪽에만 적어도 양쪽에 적용한다 |
| `regions[].places[]` | `pois.json` (`type` · `subtype` · `pos` · `capacity` · `open_hours` · `grants`) → `poi_distances.bin` | `kind` 는 별칭 레지스트리로만 풀린다. POI 역할 10종과 위치 계열 코어 플래그는 고정이다 (§2.2). 장소가 세계 정의 상태를 세울 수는 있다. 정원은 V10 |
| `states[]` (결정 D2) | 그 세계 `world_flags.json` 의 세계 정의 플래그 | 코어 25개와 이름·bit 가 겹치면 실패. 한도 39개. **아이템이나 장소가 세우지 않는 상태는 실행에서 서지 않으므로** 빌드에서 실패시킨다 |
| `items[]` | `items.json` 의 `items` (`code` · `category` · `grants` · `stack`) | `grants` 는 코어 플래그나 세계가 정의한 상태를 가리킨다. 없는 이름은 참조 오류다 |
| `recipes[]` | `items.json` 의 `recipes` (`workplace_type` · `inputs` · `outputs` · `duration_s`) | `gameMinutes` 는 `duration_s` 로 환산한다. 입력·출력 아이템이 있어야 한다 |
| `actions[]` (결정 D11) | `actions.json` (`requires` · `forbids` · `grants` · `clears` · `duration` · `emits` · `completes_on` · `fails_on`) | 내장 액션과 합쳐 40개 상한. 내보내는 명령은 기존 `NpcCommandKind` 12종 가운데 여섯(`MoveTo` · `Interact` · `InventoryChange` · `SetVisualState` · `PlayAnimation` · `Speak`)이다. 대상 NPC 가 필요한 것과 엔진이 쓰는 것은 뺐다. 새 명령 종류는 계약 변경이라 범위 밖이다. `MoveTo` · `Gather` 는 엔진이 이름으로 찾으므로 지우거나 바꿀 수 없다 |
| `professions[]` | `archetypes.json` (`allowed_actions` · `home_poi_type` · `workplace_poi_type` · `primary_recipes` · `default_goals` · `initial_inventory` · `fallback_plan` · `population_weight`) | `count` 에서 `population_weight` 를 역산한다 (합 1.0 — V5). 버킷 수는 직업 수 × 72 다 |
| `professions[].allowedActions` | `allowed_actions` | 내장 액션(현재 37개)의 별칭이거나 `actions[]` 에서 정의한 액션. 합쳐서 40개 상한이다 |
| `professions[].fallback` | `fallback_plans.json` (직업당 1개) | v1 폴백은 전부 순환(`loop: true`)이고 실패 스텝을 건너뛴다. 교착·도달 불가를 빌드에서 본다 |
| `professions[].count` · `home` · `workplace` | `npc_instances.json` (생성물), 개체별 차이는 `npc_overrides.json` | 손으로 고치지 않는다. 생성기가 만든다 |
| 근무 시간 (예제에 없음) | `archetypes.json` 의 `duty_hours` | 경비·순찰 계열 액션을 허용하는 직업은 필수다 (V12). 예제 스키마에 항목을 더해야 한다 |
| 선언하지 않는 것 | `world_flags.json` 의 코어 플래그 · `context_buckets.json` · `interrupts.json` · `prompt/` · `dialogue_lines.json` · `localization/` · `factions.json` | preset 이 제공한다. 코어 플래그와 버킷 축은 빌드 고정이고, 인터럽트는 규칙이며 LLM 이 만들지 않는다 |
| `simulation.*` | v1 대응 없음 | M4 · M5 전에는 "미지원" 진단으로 실패한다 |
| `llm.profile` | 실행 인자(`--tier` · `--no-llm`)와 `appsettings.Llm.json` | `none` 이 기본이다 |

**상태는 선언만으로 서지 않는다 (결정 D2 · D11 의 귀결).** 확인한 범위에서 `Npc.Runtime` 에는 액션의 `grants` · `clears` 를 NPC 플래그에 적용하는 코드가 없다. 그 값은 검증기가 플랜을 따져 볼 때 쓰는 **기대**이고, 실행 중의 플래그는 게임이 보낸 이벤트에서만 바뀐다 — 인벤토리 변경이 아이템의 `grants` 를 다시 계산하고, 도착이 장소의 `grants` 를 올린다. 그래서 세계가 정의한 상태마다 그것을 세우는 아이템이나 장소가 하나는 있어야 한다. 없으면 플랜은 검증을 통과하는데 실행에서는 전제조건이 영영 성립하지 않아 재계획만 반복된다. 컴파일러는 이것을 빌드에서 막는다. 예제 마을의 `ShopOpen` · `MarketOpen` · `PathBlocked` · `ResourceDepleted` 가 지금 그 모양이다 — `world_flags.json` 에 정의만 있고 `masterdata/` 의 다른 어느 파일도 가리키지 않는다.

같은 이유로 **한 상태를 아이템과 장소가 함께 세울 수 없다.** 인벤토리 변경은 아이템이 세우는 플래그 전부를 내렸다가 가진 것에서 다시 계산하고, 도착은 장소 계열 플래그를 갈아 끼운다 (`EventApplier`). 둘이 같은 bit 를 맡으면 서로의 값을 지운다. 컴파일러는 이것도 빌드에서 막는다.

**새 세계의 첫 실행은 폴백 플랜만으로 돈다.** 플랜 스토어는 프리픽스 SHA 별 폴더로 갈리고, 액션·아키타입·POI·존을 바꾸면 그 해시가 바뀐다. 세계가 다르면 해시가 다르므로 예제 마을의 데모 플랜 팩은 새 세계에 맞지 않는다. `PlanStore.Resolve` 가 폴백을 주므로 회차는 완주하지만, **U02 의 "60 NPC 첫 회차" 에서 보이는 하루는 폴백의 하루다.** 그래서 두 가지를 정한다.

- preset 의 폴백 플랜을 "그 직업의 평범한 하루" 로 읽히게 쓴다. 첫인상을 정하는 것은 LLM 플랜이 아니라 이것이다.
- `world build` 는 플랜 상태(고정 n건 · 생성 n건 · 폴백 n건)와 프리베이크 버킷 수를 보고한다. 비용 추정은 `docs/ADOPTION.md` 의 방식(버킷당 실측 단가 외삽)과 같은 경고를 달고 낸다 — 세계마다 달라지며 보장이 아니다.

### 5.4 `world.lock.json` 의 형태 (보충 · 제안)

```json
{
  "lockVersion": 1,
  "worldId": "my-village",
  "preset": { "id": "village", "version": 1 },
  "regions": { "village": 1 },
  "places": { "home_01": 1, "smithy": 2, "market": 3, "farm": 4 },
  "items": { "wood": 1, "iron_ore": 2, "wheat": 3, "bread": 4, "tool": 5, "coin": 6 },
  "professions": { "blacksmith": 0, "farmer": 1 },
  "states": { "HasOrder": 22 },
  "actions": { "take_order": 38 },
  "tombstones": { "items": { "old_item": 7 } }
}
```

- 한 번 준 번호는 회수하지 않는다. 삭제는 `tombstones` 로 옮기고 그 번호는 다시 쓰지 않는다.
- **이름 변경은 삭제 + 추가로 읽지 않는다.** 그렇게 읽으면 번호가 바뀌어 플랜이 통째로 무효가 된다. 이름 변경은 명시적 명령으로만 하고 잠금의 키만 바꾼다.
- 시각을 적지 않는다. `derived.lock.json` 과 같은 이유다 — 같은 입력이면 같은 파일이어야 diff 로 검토할 수 있다.
- 직업 번호는 0 부터, 나머지는 1 부터다. v1 의 버킷 키 인덱스가 직업 번호를 0 기준으로 쓴다.
- 상태의 bit 는 코어 25개와 preset 이 쓰는 자리를 피해 예약 구간부터 채운다 (`CodeAllocator` 의 지금 규칙이다). 코어 플래그는 잠금에 적지 않는다 — 빌드가 정한다. 액션 번호는 내장 액션 뒤에 붙는다.
- **번호에 구멍이 났을 때 (V2-102 에서 최소 세계로 돌려 본 결과).**
  - 직업: 받지 못한다. 직업 0·1·2 에서 1 을 빼면 로더가 `PlanTable` 에서 `IndexOutOfRangeException` 으로 죽는다. 폴백 표와 버킷 키 공간이 직업 **수**로 크기를 잡기 때문이다. 그래서 지운 직업은 **인구 0 의 비활성 항목으로 생성물에 남긴다.** 버킷 72개가 자리만 차지한다.
  - 장소: 통과하지만 **조용히 틀린다.** 12곳에서 7번을 빼면 검증은 통과하는데 거리표의 첨자가 "code − 1" 이라 8번부터 한 칸씩 어긋나고 12번은 어디서든 무한대가 된다. 거리표의 크기를 장소 수가 아니라 **가장 큰 번호**로 잡게 고친다 (V2-103). 번호가 이어져 있으면 결과가 지금과 바이트까지 같다.
  - 아이템·구역: 받는다. 배열을 가장 큰 번호로 잡는다. 행동도 같다 — `ActionCatalog.MaxCode`.
- 잠금은 커밋 대상이다. 잃으면 번호가 다시 배정되고 고정 플랜(`planstore/pinned/`)이 어긋난다.

### 5.5 진단 코드와 기계 출력 규약 (보충 · 제안)

v1 에는 이미 세 가지 규약이 있다. 마스터데이터 위반은 `V0`~`V13` 코드(기동 경로의 V14 · V15 포함)와 `FixHints` 의 수정 힌트를 갖고, 플랜 검증 실패는 `V3.PRECONDITION_UNMET` 같은 단계별 코드를 갖고, `npc` 의 종료 코드는 0(성공) · 1(검사 실패) · 2(인자 오류)다. `--json` 은 지원하는 명령만 받는다. WorldSpec 진단은 이 위에 얹는다.

| 구간 | 뜻 | 예 |
|---|---|---|
| `W1xx` | 구문·스키마 | 필수 항목 누락, 형식 오류 |
| `W2xx` | 참조 | 없는 장소·아이템·레시피를 가리킨다 |
| `W3xx` | v1 의 선 | 액션 40개·상태 39개 상한 초과, 내장 역할로 풀리지 않는 `kind` (§2.2) |
| `W4xx` | 의미 | 갈 곳 없는 직업, 장소 정원 초과, 폴백 교착, 아무것도 세우지 않는 상태 |
| `W5xx` | 미지원 기능 | M4 · M5 전의 `economy` · `social` · `history` |
| `W9xx` | 컴파일러 결함 | 선언은 통과했는데 생성물이 v1 검증에 실패했다. 사용자 잘못이 아니라는 표시다 |

- 진단 한 건은 `code` · `severity` · `pointer`(원천 파일의 JSON Pointer) · `message` · `hint` · `related`(위임한 v1 코드, 예: `V10`)를 갖는다.
- `--json` 일 때 표준출력에는 봉투 하나만 나온다: `{ "schema": "npc.world.validate/1", "ok": false, "diagnostics": [...] }`. 사람용 문장과 로그는 표준오류로 간다.
- 종료 코드는 v1 의 0 · 1 · 2 를 그대로 쓴다. 새 값을 만들지 않는다.
- 코드 사전 문서는 `npc hints --out` 처럼 **생성**한다. 손으로 쓰면 코드와 어긋난다.
- `W9xx` 가 나면 그것은 버그 보고 대상이다. 사용자에게 선언을 고치라고 하지 않는다.

### 5.6 시나리오 형식 (보충 · 제안)

v1 시나리오는 jsonl 이고 한 줄이 한 번의 주입이다. `{"at_tick": 100, "event": "ZoneStateChanged", "zone": "town_center", "code": "Alert"}` 처럼 존 이벤트를 넣거나 킬스위치로 LLM 티어를 끊는다. **기대값은 파일에 없다** — 판정은 `tests/Npc.Tests/Scenarios/` 의 xunit 테스트가 코드로 한다. 그래서 사용자와 에이전트는 시나리오를 쓸 수는 있어도 합격 여부를 선언할 수는 없다.

v2 는 줄 형식을 유지하고 두 종류를 더한다.

```jsonl
{"at_tick": 100, "event": "ZoneStateChanged", "zone": "village", "code": "Alert"}
{"at_tick": 300, "sim": "ClosePlace", "place": "market", "until_tick": 900}
{"expect": "NpcAt", "npc": "blacksmith_02", "place": "smithy", "by_tick": 700}
{"expect_not": "CommandTo", "place": "market", "from_tick": 300, "to_tick": 900}
```

- **게임 대역 지시(`sim`)** 는 `Npc.Sim` 이 특정 조건에서 `NpcActionFailed(Unreachable)` 같은 실패로 답하게 한다. M1 의 What-if(장소 폐쇄·경로 불가)가 이것으로 만들어진다. **계약과 와이어는 바뀌지 않는다** — 바뀌는 것은 게임서버 대역의 동작과 시나리오 파서뿐이다.
- `sim` 지시는 루프백·standalone 전용이다. Embedded · Sidecar 에서는 그 조건을 게임이 만들므로, `sim` 줄이 든 시나리오를 실제 게임 연결에 쓰면 진단으로 막는다.
- **기대(`expect` · `expect_not`)** 가 있어야 `world test` 가 판정한다. 기대가 0건인 시나리오와, 틱이 한 번도 돌지 않은 회차는 **실패**다 (U05). 아무것도 안 했는데 통과하는 채점기를 막는 장치다.
- negative control 은 파일 머리에 `{"control": "negative"}` 로 표시하고 "기대가 깨져야 통과" 로 센다. 정상 시나리오와 짝으로 두어 채점기가 실제로 잡는지를 본다.
- 지시와 기대의 이름은 V2-111 에서 고정한다. 위 이름은 예시다.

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

### 6.5 세계 상태가 NPC 결정에 닿는 통로 (보충)

§6.2~§6.3 은 "재고·가격·관계가 다음 행동을 바꾼다" 고 적지만, 그 상태가 **어떤 길로** NPC 런타임에 들어오는지는 정하지 않았다. `Npc.World` 가 링크의 게임서버 쪽에 서면(§4.5) 길은 v1 이 이미 가진 것들뿐이고, 각각 폭이 정해져 있다.

| 통로 | v1 의 기제 | 실을 수 있는 것 | 한계 |
|---|---|---|---|
| 인벤토리 → 플래그 | `NpcInventoryChanged` → 아이템 `grants` 를 OR 해 플래그 재계산 | 재료·식량의 있고 없음 | 플래그는 64개 한도이고 있고 없음만 싣는다 (§2.2). 수량·가격은 못 싣는다 |
| 존 상태·기후 → 버킷 | `ZoneStateChanged` · `WeatherChanged` → 버킷 전환 → 플랜 묶음 교체 | 지역 단위의 큰 국면 (평시·경계·전쟁·재난) | 4 × 3 값뿐이다. "품절" 을 지역 상태에 얹으면 기존 뜻과 섞인다 |
| 명령 결과 | `NpcActionFailed` 와 사유(`InsufficientResource` · `Unreachable` · `Rejected` …) → 스텝 실패 처리·재계획 | 거래 불성립, 폐쇄, 품절 | 실패한 **뒤에** 반응한다. 미리 피하지 못한다 |
| 인터럽트 | 플래그·이벤트 조건의 규칙, 즉시 반응 | 위협, 긴급 사건 | 규칙이며 LLM 이 만들지 않는다. 플래그 어휘에 묶인다 |
| 재계획 컨텍스트 | 워커가 요청 서픽스에 싣는 값 (틱 루프 밖) | 관계 밴드 같은 소형 enum | 서픽스 300 토큰 상한. LLM 을 쓸 때만 닿는다 |
| 정의 | POI `open_hours` · 정원 · 레시피 | 정적 조건 | 실행 중에 바뀌지 않는다 |

여기서 세 가지가 나온다.

- **M4 의 핵심 데모(§6.2)는 앞의 세 통로만으로 설계한다.** 빵이 떨어지면 식량 플래그가 내려가고, 사러 간 명령이 실패하고, 실패가 다른 공급처로의 재시도나 폴백을 부른다. 이 범위는 계약 변경 없이 된다.
- **있고 없음으로 줄일 수 있는 세계 상태는 세계 정의 플래그로 싣는다 (결정 D2).** "식량이 떨어졌다", "주문이 있다" 같은 것이다. 단 플래그를 세우는 길은 아이템과 장소 둘뿐이다 (§5.3). "시장이 닫혔다", "길이 막혔다" 처럼 아이템도 장소도 아닌 상태를 게임이 직접 올리고 내리려면 **이벤트가 하나 더 필요하다.** 새 `GameEventKind` 를 뒤에 붙이거나 `ExtA` · `ExtB` 에 의미를 등록하는 것이고, 어느 쪽이든 계약 변경이라 `docs/reference_link.html` 에 먼저 적어야 한다. 이것이 D12 다.
- **가격 신호, 거래 상대 선택, 관계에 따른 선호는 플래그로 못 싣는다.** 양과 대상이 필요하기 때문이다. 후보는 틱 루프 밖의 "세계 사실 → 재계획 컨텍스트" 읽기 경로(`IMemoryReader` 와 같은 모양)다. V2-403 과 V2-502 가 착수 전에 정하고 레퍼런스에 먼저 적는다. 정하지 않고 구현을 시작하면 "원장은 바뀌는데 NPC 는 모른다" 가 된다.

## 7. 영속화, 재생, 운영

### 7.1 논리 시간과 사실 기록

- `WorldTick` 또는 existing `Tick`에서 파생된 명시적인 논리 시간만 사용한다. 벽시계는 호스트 스케줄러/계측 전용.
- v1의 단일 writer 정렬을 유지한다. World 동작은 tick 경계에서 권한 있는 사건 순으로 진행하고 변경된 사실을 event journal에 기록한다.
- 규칙 기반 standalone 실행은 동일 world version, seed, 초기 state, 입력 사건, **확정된 LLM 결정 기록**이 있으면 재생 결과 state hash가 동일해야 한다. 라이브 LLM을 다시 호출해 동일 결과를 요구하지 않는다.
- TCP 라이브 환경은 네트워크 도착 시점에 따라 다를 수 있다. v1과 동일하게 도착 순서를 기록하여 record/replay를 수행하고 미기록 라이브 실행 두 번의 결정론을 주장하지 않는다.

### 7.2 저장 모델

초기에는 단일 머신용 지속 저장과 in-memory 모드를 제공한다. SQLite WAL 기반 예시 또는 파일 append journal+atomic snapshot을 비교 평가해 하나를 기본 구현으로 선정하되, API 경계부터 만들고 DB 프레임워크를 먼저 강제하지 않는다. V1 snapshot을 보존하고 v2 world state를 별도 버전으로 둔다.

(보충) v1 스냅샷은 **NPC 런타임 상태**를 담는다 — `Persistence/SnapshotFile`(형식·CRC), `SnapshotWriter`(주기 쓰기), `SnapshotRestorer`(복원 조건 판정)이고 틱 끝에서만 복사한다. World 상태는 이것과 **다른 파일, 다른 버전**으로 두되 두 스냅샷이 같은 틱 경계를 가리켜야 한다. 한쪽만 복원되면 NPC 는 빵을 들고 있는데 원장에는 없는 상태가 된다. 복원은 둘의 틱이 일치할 때만 하고, 어긋나면 둘 다 버리고 저널에서 다시 세운다. 이 짝 맞춤이 V2-402 의 첫 번째 fault 테스트다.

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

(보충) 위 표의 화면 10개와 V2-304 의 "5개 기본 화면" 이 어긋나 보이므로 화면별 도입 시점을 고정한다. V2-304 의 "플레이" 는 표의 "시뮬레이션" 이다.

| 화면 | 들어오는 시점 | 태스크 | 관련 v1 화면 파일 (`tools/Npc.Studio/Components/`) |
|---|---|---|---|
| 시작 | M3 | V2-304 | `Pages/Home.razor` |
| 세계 지도 | M3 | V2-304 | `Pages/Map.razor` · `Shared/ZoneMap.razor` |
| NPC | M3 | V2-304, 이유 설명은 V2-306 | `Pages/Npcs.razor` |
| 시뮬레이션 | M3 | V2-304 | `Pages/Live.razor` |
| 진단 | M3 | V2-304 | `Pages/Issues.razor` · `Shared/LintList.razor` |
| 행동 예측 | M3 | V2-306 | `Shared/BehaviorPreview.razor` · `Shared/DayTimeline.razor` |
| What-if / 비교 | M3 | V2-306 | 없음 — 새로 만든다 |
| 고급 | M3 | V2-304 (기존 화면을 옮기기만 한다) | `Pages/Actions.razor` · `Interrupts.razor` · `Files.razor` |
| 경제 | M4 | V2-405 | 없음 |
| 사회/역사 | M5 | V2-506 | 없음 |

Studio 는 지금 `Npc.Host` · `Npc.Runtime` 을 참조하지 못한다 (AGENTS.md §3). 그러므로 "시뮬레이션" 과 "What-if" 화면은 틱 루프를 직접 돌리지 않고, CLI 와 같은 실행 주체(D4)를 통해 돌린 결과를 읽는다. 그리고 Studio 는 지금 `masterdata/` 의 JSON 을 직접 고친다. WorldSpec 프로젝트에서는 그 파일들이 **생성물**이 되므로 편집 대상을 원천 선언으로 바꿔야 한다. 두 곳을 다 고칠 수 있게 두면 원천이 둘이 된다 (§14).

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
| U10 | (보충 · 결정 D2 · D11) **내 게임의 상태와 행동:** 자체 포함 배포(SDK 없음)에서 선언에 상태 1개와 그것을 요구하거나 세우는 액션 1개를 더하고, 엔진을 다시 빌드하지 않고 실행해 그 액션의 명령이 실제로 나가는 것을 본다. 수동 번호 편집 0회. 상한 초과와 세워지지 않는 상태는 위치와 힌트가 있는 오류로 실패한다. |

U01~U04, U06~U07은 동일 초기 상태에서 기존 v1 사용법과 v2 사용법 비교. 각 경로 최소 3회 측정하고 숙련도, 준비 상태, LLM 사용 여부를 기록한다. 목표를 만족하지 못하면 더 많은 기능보다 진입 경로 개선을 우선한다.

(보충) **측정 기록 양식.** 사용성 수치는 기억으로 적지 않는다. 회차마다 한 줄을 `docs/measurements/` 의 csv 에 남기고(`agent_bench.csv` 와 같은 방식), 판정과 요약은 `docs/reference_metrics.html` 에 적는다. 한 줄의 열은 다음과 같다: 기준 ID(U01…) · 경로(v1 / v2) · 회차 · 주체(사람 / 에이전트, 숙련도) · 시작 상태(깨끗한 배포 / 클론) · 소요 시간 · 수동 단계 수 · 오류 후 재시도 수 · LLM 사용 여부 · 커밋 · 성공 여부 · 비고. **v1 쪽 회차는 M0 에서 먼저 잰다** (V2-001). v2 가 나온 뒤에 v1 을 재면 익숙해진 사람이 재게 되어 비교가 기운다. 표본이 3회 안팎이므로 결과는 방향을 보는 지표로만 쓰고 "몇 배 빨라졌다" 같은 문장으로 옮기지 않는다.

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

<a id="task-detail"></a>

## 10. 태스크 상세

체크박스는 [문서 상단의 태스크 목록](#tasks)에만 있다. 여기에는 태스크마다 **무엇을 어디에 만들고, v1 의 무엇을 다시 쓰며, 무엇이 완료의 증거인지**를 적는다. 모든 항목은 미착수 설계 과제이고 경로와 이름은 제안이다. 구현자는 착수 전에 AGENTS.md §4 의 확인 순서(작업별 파일 표 → 같은 이름의 테스트 → 레퍼런스)를 따른다. 단계 간 의존은 M0 → M1 → M2 → M3 → M4 → M5 → M6 이고, 단계 안의 순서와 각 단계의 **Gate** 는 [상단 목록](#tasks)에 있다 — 두 곳에 적으면 어긋난다.

<a id="m0"></a>

### M0 — 베이스라인과 새 계약 준비 (P0)

코드를 바꾸지 않는다. 비교 기준과 계약을 먼저 고정한다.

| 태스크 | 산출물 · 위치 | 재사용 · 주의 | 완료 증거 |
|---|---|---|---|
| V2-001 | 기준 회차 manifest(커밋 · 하드웨어 · 명령 · seed)와 v1 사용 흐름 기록 — `docs/measurements/` | 성능 기준선은 `perf_baseline.csv` 와 `npc perf --check` 가 이미 쥐고 있다. `Category=Load` 는 `W10_load.csv` 를 덮어쓰므로 v2 회차는 다른 파일에 쓴다. 사용성 시험의 사람 쪽 주체를 이때 구한다 (D10) | 기준 원자료 커밋. 기존 CSV 에 `git diff` 없음. U01~U04 · U06~U07 의 v1 쪽 3회 기록 (§9.1) |
| V2-002 | 세 레퍼런스 HTML 과 AGENTS.md §3 에 "v2 예정 (미구현)" 절, §4.5 의 의존 규칙 | 결정 기록의 확정 사항을 반영한다. 현재형 문장은 지금 도는 것에만 쓴다 | 사용자 승인. 문서 드리프트 테스트(`tests/Npc.Tests/Docs/`) 통과 |
| V2-003 | "v1 호환의 증거가 되는 테스트" 목록 | 새로 만들기 전에 있는 것을 센다 — `Contracts` · `Wire` · `Determinism` · `FaultInjection` 카테고리와 `TickAllocationTests`. 건수를 늘리는 것이 목적이 아니다 (AGENTS.md §5.1) | CI 기본 필터 통과. 이 목록이 이후 Gate 의 "v1 회귀 없음" 의 정의가 된다 |
| V2-004 | 공개 API 초안(§4.3), 게이트 표(§9), 측정 기록 양식(§9.1) 확정 | LLM 을 부르는 시험은 opt-in 이고 기본 비용은 0 이다 | 사용자 승인 |

<a id="m1"></a>

### M1 — 단순 CLI + WorldSpec, 지켜야 할 기존 기능 (P0)

새 세계를 선언 하나로 만들어 돌리고, 돌리기 전에 예상하고, 돌린 뒤에 이유를 찾는다. `Npc.Contracts` · `Npc.Wire` 에는 diff 가 없어야 하고, `Npc.Runtime` · `Npc.Planning` 의 diff 는 V2-110 의 결정 기록과 V2-114 의 플래그 표 주입뿐이어야 한다.

| 태스크 | 산출물 · 위치 | 재사용 · 주의 | 완료 증거 |
|---|---|---|---|
| V2-101 | `npc demo` — `tools/Npc.Cli` 의 껍질과 preset village | v1 의 한 줄 실행(`npc-server --loopback --npcs 100 --time-scale 600 --days 1 --no-llm`)과 `/dashboard` 지도가 이미 있다. 데모는 그것을 찾기 쉽게 감싸고 URL 과 종료 판정을 말해 준다 | 깨끗한 배포 폴더에서 한 명령으로 지도까지 (U01). API 키와 SDK 없이 |
| V2-102 | `src/Npc.WorldSpec/`(파서 · 정규화 · 잠금), `world.schema.json`, preset village | 원천은 JSON 하나다 (D1). 스키마에 `states` · `actions` 절을 둔다 (D2 · D11). 스키마는 `Schema/SchemaCatalog` 의 생성 방식을 따르고 번호 배정은 `CodeAllocator` 를 쓴다. 직업 번호의 구멍 문제를 먼저 확인한다 (§5.4) | 같은 원천 · 잠금 · seed 에서 생성물이 바이트 동일. 항목 추가 · 삭제 · 이름 변경 뒤에도 기존 번호 불변 |
| V2-103 | 컴파일러(WorldSpec → v1 형식), 별칭 레지스트리, 파생물 생성 라이브러리 | 생성물은 기존 `MasterDataValidator` 와 로더를 **그대로** 통과해야 한다. 생성 라이브러리는 `tools/gen_*.cs` 와 바이트 동일한 결과를 내고 `derived.lock.json` 을 같이 갱신한다. 별칭은 `CoreVocabulary` · `actions.json` 과 드리프트 테스트로 묶는다 | 임시 폴더에 전부 만든 뒤 원자 반영. 실패하면 이전 유효 생성물 유지. 미지원 · 상한 초과가 `W3xx` · `W5xx` 로 실패 (U04) |
| V2-104 | `npc world init · validate · build · run · diff · inspect` | `init` 은 `npc init`, `diff` 는 `npc diff` 와 `ImpactAnalyzer`, `inspect` 는 `QueryEndpoints` 의 껍질이다. `run` 은 D4 에 따라 `npc-server` 를 띄운다. 기존 명령은 지우지 않는다 | 명령마다 `--json` 과 종료 코드 0 · 1 · 2. 기존 `npc` 명령의 CLI 테스트가 무변경으로 통과 |
| V2-105 | `npc world import-v1` | 원본을 복사하거나 참조만 한다. `code` · `bit` · 프리픽스 SHA · `planstore/pinned/` 를 보존한다 | 저장소 `masterdata/` 를 가져와 다시 빌드했을 때 `ContentHash` 와 프리픽스 SHA 가 원본과 같다. 원본에 `git diff` 없음 |
| V2-106 | Quickstart 문서와 A/B 기록 | §9.1 의 양식. v1 쪽 회차는 V2-001 것을 쓴다. 주체는 새 코딩 에이전트 세션과 사람 1명 이상이다 (D10) | U01 · U02 · U04 기록 3회 이상. 미달 항목은 다음 기능보다 먼저 고친다 |
| V2-107 | 개념 지도 1장, 문서 3단(입문 · 개발자 · 고급), `explain --overview` | 화면 낱말은 `LexiconUi` 를 따른다 (화면은 "직업", 코드는 `archetype`). 문서 · Studio · CLI 가 같은 원문을 읽게 한다 | U06 기록. 세 표면의 개념 지도가 같은지 드리프트 테스트 |
| V2-108 | `npc world forecast` 와 JSON 계약 | `DayForecast` · `PlacementForecast` · `ReactionForecast` 를 고치지 않고 부른다. 새 계산을 만들면 `npc forecast` · Studio 와 답이 갈린다 | 예상마다 가정과 한계 표기. 같은 세계에서 `npc forecast` 와 같은 시간표 (U07) |
| V2-109 | `npc world preview` — 임시 폴더와 보고서(`reports/<이름>/`) | 원본 세계 · 상태 · 플랜 스토어는 읽기만 한다. 실행은 루프백 + no-LLM + 고정 seed. LLM 을 부르는 Preview 는 opt-in | 실행 전후 원본 폴더 해시 동일 (U09). 같은 seed 두 번의 결과 해시 동일 |
| V2-110 | `npc world compare · explain`, 설명 계약(§3.4), 결정 기록(D5) | 결정 지점은 §3.4 의 표를 따른다. 틱 루프를 건드리면 부하 테스트로 p99 와 `bytesPerTick` = 0 을 다시 본다 | 정상 · 폐쇄 두 Preview 의 첫 분기점 보고 (U08). 원인 기록이 없으면 "설명 불가". negative control 통과 |
| V2-111 | 시나리오 파서 확장, `npc world test · replay`, `Npc.Sim` 의 대역 지시 | `ScenarioRunner` 와 기록 · 재생 링크 위에 얹는다. 기존 `scenarios/*.jsonl` 은 그대로 읽혀야 한다 | 기대 0건 · 무실행 회차가 실패. negative control 이 "틀려야 통과". 리플레이 불일치 시 최초 위치 보고 (U05 · P05) |
| V2-112 | 진단 코드 사전, `--json` 봉투, golden fixture | `FixHints` 와 한 체계로 잇는다. 사전 문서는 생성물이다 | 모든 `W` 코드에 힌트가 있다 (`FixHintTests` 와 같은 강제). 봉투 형태 드리프트 테스트 |
| V2-113 | `docs/llm/` 의 world 절차(SKILL · RECIPES), `AGENTS.md` 포인터, agent-bench 과제 | `tests/agent-bench` 의 채점기 자체 시험(`-SelfTest`) 방식을 따른다. MCP 툴 추가는 V2-304 에서 한다 | world 과제의 agent-bench 기록. `LlmPackTests` 통과 |
| V2-114 | 2단 플래그 — 세계별 플래그 표(타입은 `Npc.Core`, 값은 로더가 채운다)와 완화된 빌드 일치 검사 | 정적 `WorldFlagTable` 을 쓰는 20여 개 파일을 세계별 표로 옮긴다 (§2.2). `StructuralHash` 는 enum 순회 대신 표를 읽되 예제 마을에서 같은 문자열을 내야 한다. `EventApplier.LocationFlags` 를 기동 시 계산하는 마스크로 바꾼다. 틱 안에서 새로 할당하지 않는다 | 예제 마을의 `ContentHash` · 프리픽스 SHA · 리플레이 해시가 변경 전과 동일. 코어의 이름·bit 가 다르거나 겹치면 기동 실패. 플래그를 바꾼 세계가 재빌드 없이 기동하고 설명·예측에 그 이름이 나온다. 부하에서 p99 와 `bytesPerTick` 유지 |
| V2-115 | 사용자 정의 액션 — `actions[]` → `actions.json` 컴파일 | 게임 대역이 이름으로 찾는 액션은 `MoveTo` · `Gather` 둘뿐이다 (`CoreVocabulary.Actions`). 나머지가 정말 데이터만으로 도는지 4단 검증(드라이런 포함)과 루프백 실행으로 먼저 확인한다. 내보내는 명령은 기존 12종 안에서 고른다. 프롬프트 프리픽스가 액션 카탈로그에서 나오므로 few-shot 예시와 어긋나지 않는지 본다 | 배포 zip 의 실행 파일로, 선언에 상태 1개와 액션 1개를 더한 세계가 재빌드 없이 돌고 그 액션의 명령이 실제로 나간다 (U10). 상한 초과와 없는 상태 참조가 진단으로 실패 |

<a id="m2"></a>

### M2 — 공통 호스트와 Embedded SDK (P0)

같은 코어를 게임 프로세스 안에서 돌린다. 틱 루프를 새로 쓰지 않는다.

| 태스크 | 산출물 · 위치 | 재사용 · 주의 | 완료 증거 |
|---|---|---|---|
| V2-201 | `src/Npc.Hosting/` — 조립과 수명주기 | 지금 조립은 `src/Npc.Host/Program.cs` 한 파일(2,206줄)에 모여 있다. 한 번에 옮기지 않고 조립 단위로 나눠 옮기며 단계마다 리플레이 일치와 부하 수치를 본다. `ArchitectureTests` 의 사양 맵을 먼저 고친다. LLM 배선과 인프로세스 링크의 자리를 정한다 (§4.5) | 추출 전후 `ReplayTests` 일치, 호스트 옵션 테스트가 무변경으로 통과, `npc-server` 동작 동일 |
| V2-202 | `src/Npc.Sdk/` — §4.3 의 공개 API | 인프로세스 링크로 `IGameServerLink` 계약을 그대로 쓴다. `RunTick` 직접 호출 금지. 틱 구동은 D6 | LLM · 웹 · DB 패키지가 SDK 의 의존 그래프에 없다 (테스트로 확인) |
| V2-203 | 샘플 게임 — `samples/` 아래 | 게임이 이동 · 획득 · 성공/실패를 판정한다. 테스트 프로젝트가 Windows 전용 타깃을 참조하지 않게 한다 (`Npc.TestClient` 의 전례) | 명령이 게임 상태를 실제로 바꾸고, 불가 행동이 실패 이벤트와 폴백으로 이어진다 (P07) |
| V2-204 | 연동 계약 테스트 | `tools/Npc.Conformance` 의 검사(`Checks/*.cs`)는 순수 함수다. 인프로세스 관찰에도 쓸 수 있는지 먼저 본다. 고의 위반 대조군을 둔다 | tick sync · 중복 이벤트 · 낡은 응답 · 타임아웃 · 일시정지/재개 각각의 정상 · 위반 쌍 |
| V2-205 | 부하 재측정 기록 | 같은 입력 · 릴리즈 빌드 · 같은 하드웨어. v1 의 `W10_load.csv` 를 덮어쓰지 않는다 | P01. 추출과 SDK 경유 전후의 p99 와 `bytesPerTick`, 게임 루프 쪽 비용을 갈라 보고 |
| V2-206 | SDK 패키지, 공개 API 표면 스냅숏 | 표면이 바뀌면 테스트가 깨지고 사람이 승인해야 넘어간다. 계약 ↔ 와이어 DTO 드리프트 테스트와 같은 성격이다 | 배포 zip 을 푼 폴더에서 샘플 게임이 빌드되고 실행된다 |

<a id="m3"></a>

### M3 — Sidecar SDK + 도구 통합 (P0/P1)

이기종 게임서버가 오프셋 표를 읽지 않고 붙는다. 여기까지가 v2 의 첫 출시 후보다.

| 태스크 | 산출물 · 위치 | 재사용 · 주의 | 완료 증거 |
|---|---|---|---|
| V2-301 | 게임서버 쪽 클라이언트 SDK (C#) | 지금 `TcpGameServerLink` 는 NPC 서버 쪽 구현이다. 게임서버 쪽 예시는 `testbed/Npc.TestGameServer/Link/LinkSession.cs` 와 `samples/python_gs` 다. `Npc.Wire/V1/` 은 동결이다 | `Npc.Conformance` C1~C7 통과. v1 · v2 와이어 협상 양쪽 |
| V2-302 | Python · C++ SDK | `docs/wire/` 의 오프셋 표 · 골든 벡터 · 참조 코덱(`npc_wire.py` · `npc_wire.h`)이 출발점이다. 표는 생성물이라 손으로 고치지 않는다 | 골든 벡터 바이트 일치. `WireReferenceTests` 와 같은 대조 |
| V2-303 | `npc world export-link`, 적합성 간편 실행 | `npc export link-bundle` 과 `Npc.Conformance` 의 껍질이다. 미판정을 통과로 세지 않는다 | 정상 샘플 통과, 위반 샘플 실패, 미판정은 사유와 함께 따로 표기 |
| V2-304 | Studio 기본 흐름 (§8 표의 M3 화면), MCP 의 world 툴 | `StudioWorkspace` 의 저장 규칙(임시 복사본 검증 → 원자 반영, 디스크 변경 · 재배치 거절)을 유지한다. MCP 툴은 `Npc.Cli` 의 같은 함수를 부르고, 쓰기 툴은 `--allow-write` 없이는 목록에 뜨지 않는다 | CLI · Studio · MCP 가 같은 입력에 같은 답 (대표 경로 테스트) |
| V2-305 | 이기종 게임서버 샘플 | `samples/python_gs` 는 근접 · 전투 판정이 없어 C4 · C5 가 미판정이다. 샘플이 어디까지 판정하는지 적는다 | 정상 · 타임아웃 · 재접속 · 권한 시나리오 기록 |
| V2-306 | 개념 지도 · 예측 · What-if · 이유 설명 화면 | CLI 와 같은 코어를 부른다. 외부 판정이 낀 결과는 "가정 기반" 으로 구분한다 | 같은 결정에 대해 Studio 와 CLI 의 설명이 같다. U06~U09 를 Studio 경로로도 기록 |
| V2-307 | 배포 zip, `QUICKSTART.md`, README, `docs/ADOPTION.md`, 옵션 표, 이행 안내 | `tools/publish.ps1` 을 고친다. README 에는 드리프트 테스트(`ReadmeTests`)가 걸려 있다. macOS 는 실행 검증 전까지 지원으로 쓰지 않는다 | Windows · Linux 깨끗한 머신에서 SDK 없이 U01 재현 |

<a id="m4"></a>

### M4 — Standalone World, 경제, 영속성 (P1)

플레이어가 없어도 물건이 만들어지고 팔리고 소비되는 세계. 권한은 World 하나가 갖는다.

| 태스크 | 산출물 · 위치 | 재사용 · 주의 | 완료 증거 |
|---|---|---|---|
| V2-401 | `src/Npc.World/` — 시계, 권한 상태, 시뮬레이션 어댑터 | `Npc.Sim` 이 서 있는 자리(링크의 게임서버 쪽)에 선다 (§4.5). `Npc.Sim` 을 확장할지 대체할지 먼저 정한다 — 둘 다 두면 게임서버 대역이 둘이 된다 | 기존 루프백 시나리오(`tests/Npc.Tests/Scenarios/`)가 새 어댑터에서도 통과 |
| V2-402 | `src/Npc.World.Storage/` — 저널 · outbox · 스냅숏 · 복구 | D8. v1 스냅숏과 틱을 맞춘다 (§7.2). 시각은 틱만 적는다 | 강제 종료 · 부분 쓰기 · 중복 주입 뒤에도 상태 해시와 불변식 유지 (P05) |
| V2-403 | 생산 · 소비 · 거래 · 가격 · 원장 | 결정 통로를 먼저 정하고 레퍼런스에 적는다 (§6.5). 수량과 통화는 정수, 가격은 결정론 규칙이다 | 원장 불변식(음수 · 복제 · 중복 결제 없음) 테스트. 거래를 막으면 자원이 움직이지 않는다 (P06) |
| V2-404 | 마을 데모와 공급 중단 · 복구 시나리오 | `simulation.economy: true` fixture. 기대는 §5.6 형식으로 적는다 | 공급 중단 → 재고 · 가격 · 행동의 지정된 방향 변화 → 복구. 대조군 포함 (P03 · P06) |
| V2-405 | 경제 화면, 가상 시간 제어, Forecast/Preview/Compare 의 경제 근거 | 화면은 읽기 모델만 본다. 관측이 시뮬레이션을 늦추지 않게 한다 | headless acceptance 와 화면이 같은 수치를 보인다 |
| V2-406 | 경제 갱신 비용 측정 | NPC 틱 비용과 **따로** 보고한다 (§9.2) | 경제를 켜도 10Hz 틱 p99 와 `bytesPerTick` 유지 |

<a id="m5"></a>

### M5 — 사회, 기억, 사건, 계층형 재계획 (P1)

검증된 사건이 관계와 기억을 만들고, 그것이 다음 선택을 바꾼다.

| 태스크 | 산출물 · 위치 | 재사용 · 주의 | 완료 증거 |
|---|---|---|---|
| V2-501 | NPC-NPC 관계 · 기억 · 평판 저장 | `Npc.Memory` 의 규칙을 잇는다 — NPC 서버는 읽기만 하고 쓰기 주체는 하나다. 삭제는 `ForgetPlayerAsync` 처럼 관련 기록을 전부 지운다 | 상한 · TTL · 삭제 테스트. 미발생 이벤트나 중복 재생으로 관계가 바뀌지 않는다 |
| V2-502 | 목표 · 욕구 · 우선순위 규칙, 결정 보고서 | 통로는 §6.5. 반응 속도가 필요한 판정은 규칙으로 짠다 (AGENTS.md §8) | no-LLM 에서 관계 · 부족이 선택을 바꾸는 시나리오와 대조군 |
| V2-503 | 사건 타임라인, 읽기 프로젝션 | 역사에 적는 것은 발생한 사실뿐이다. 생성 문장은 따로 표시한다 | 같은 seed 와 기록에서 같은 역사 (P05) |
| V2-504 | 4단 fidelity, 전환 보존, 집계 | `CognitionScheduler` · `LodUpdater` 의 인지 LOD 와 **다른 축**이다. v1 의 틱과 LOD 를 일괄 변경하지 않는다. `PoiTable` 의 거리 구조는 계측에서 문제가 확인될 때만 손댄다 | 활성 ↔ 비활성 왕복을 반복해도 인구 · 통화 · 재고의 합 불변 |
| V2-505 | 고중요도 결정의 LLM 제안 | `TieredPlanCompiler` · 4단 검증 · `ReplanBudget` · `BillingGuard` 를 그대로 쓴다. 재시도는 1회, 캡을 우회하지 않는다. 비용은 D9 | LLM 차단 · 지연 · 예산 초과에서도 진행 (P04). 낡은 제안의 거절 기록 |
| V2-506 | 사회 · 역사 화면, 1천/5천/1만 비교 | 질의와 구독 비용에 상한을 둔다 | P02 의 앞 구간 기록 |

<a id="m6"></a>

### M6 — 대규모 실증 및 선택적 분산화 (P2)

한 프로세스의 한계를 먼저 재고, 그 뒤에 쪼갠다.

| 태스크 | 산출물 · 위치 | 재사용 · 주의 | 완료 증거 |
|---|---|---|---|
| V2-601 | 단일 프로세스 1만/5만 측정 | active · fidelity 분포와 이벤트 밀도를 명시한다. 5,000 NPC 인지 틱과 같은 척도로 합치지 않는다 (§9.2) | 원자료와 조건 기록. 목표에 못 미치면 원인을 적는다 |
| V2-602 | 존 분할과 소유권 이전 | v1 의 정적 샤딩(`ShardTable` · `deploy/shards.json` · `--shard`) 위에 더한다. README 는 샤딩 2단계를 미완으로 적고 있다 | 이전 도중 중복 · 유실 없음 (불변식 테스트) |
| V2-603 | 프로세스 간 fault suite | 같은 머신의 복수 프로세스와 실제 다중 머신을 따로 보고한다 | P08 |
| V2-604 | 50,000 목표, 장기 soak | 실측 없이 성공을 선언하지 않는다 | 원자료, 미달 원인과 제한 |
| V2-605 | WorldPackage, 운영 · 보안 · 비용 문서 | `docs/security/` 의 "미실시" 표시를 지우지 않는다 | 문서와 측정 artifact 의 대응 |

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

(보충) **새 테스트를 어디에 두고 무엇을 쓰지 않는가.** v2 테스트도 AGENTS.md §5 의 카테고리와 §5.1 의 판단 기준("이 테스트를 지우면 어떤 현실적인 결함을 놓치는가")을 따른다.

| 무엇 | 카테고리 | 지키는 것 |
|---|---|---|
| 컴파일러 결정론, 잠금의 번호 안정, 생성물이 v1 검증·로더를 통과 | (없음) — 항상 돈다 | 불변식. 같은 입력이면 같은 바이트 |
| 2단 플래그 전후로 예제 마을의 `ContentHash` · 프리픽스 SHA 가 같다, 코어 플래그의 이름·bit 가 빌드와 같다 | (없음) — 항상 돈다 | 불변식. 깨지면 데모 플랜 팩과 고정 플랜이 통째로 무효가 된다 |
| 별칭 레지스트리 ↔ `CoreVocabulary` · `actions.json`, 진단 사전 ↔ 코드, `--json` 봉투, SDK 공개 표면, 개념 지도의 세 표면 | (없음) — 항상 돈다 | 드리프트. 손으로 둘 이상 유지하는 것 |
| `world test` 채점기와 negative control | (없음) — 항상 돈다 | 검사기의 자체 시험. 아무것도 못 잡는 채점기를 잡는다 |
| Preview·리플레이 해시 일치 | `Determinism` | 리플레이 일치. 루프백 경로에서만 주장한다 |
| Embedded · Sidecar 계약 | `Contracts` · `Wire` · `TestBed` | N1~N8 이 SDK 를 거쳐도 유지되는가 |
| 저널·스냅숏 fault | `FaultInjection` | 강제 종료·부분 쓰기·중복 |
| 사용성 기록(U01~U09), 규모 측정 | `Gate` | 산출물이 없으면 **실패**한다. 없는 것을 통과로 세지 않는다 |
| 1만/5만 부하 | `Load` | 기존 `W10_load.csv` 를 덮어쓰지 않도록 출력 경로를 가른다 |

쓰지 않는 것도 정한다. preset 의 NPC 수나 장소 수를 상수로 단언하지 않는다 (콘텐츠를 더할 때마다 깨지고, 깨져도 결함이 아니다). 컴파일러의 변환을 테스트가 다시 계산해 견주지 않는다 (둘이 같이 틀리면 통과한다 — 대신 생성물이 v1 검증기를 통과하는지와 `import-v1` 왕복이 원본과 같은지를 본다). `Task.Delay` 에 기대는 시간 의존 테스트를 SDK 계약 테스트에 넣지 않는다 (틱을 직접 민다).

## 12. 도입 및 배포 전략

- `v1` 태그/배포물과 기존 API/문서는 유지한다. v2 기능 플래그/프로파일은 opt-in. 먼저 docs와 tests, 호환성 계층으로 시작.
- 신규 v2 프로젝트는 simple world template 기본. 기존 사용자는 `legacy` 모드 또는 `import-v1`로 도입; 원본 데이터/스냅샷 변경 없이 migration preview와 비교 리포트 제공.
- v2 서비스는 기존 Host 옵션·환경변수·보안 규칙을 보존. 새 기본 설정과 고급 설정을 분리. 기본 개발 모드는 loopback only, 원격 access 및 키 설정은 명시.
- 배포 파일에 SDK/Native host CLI/최소 세계·라이브러리·문서를 실제 포함. Windows·Linux clean smoke; macOS는 기존처럼 별도 실행 측정 전까지 지원 확정 금지.
- v2 Stable 판단은 M3 호환/실제 사용성·성능 Gate 통과가 조건이다. M4~M6의 Living World 기능은 단계별 experimental 상태/지원 범위 표기. AI 모델과 서비스 연동은 각 사용자 승인과 비용/라이선스 정책을 따름.
- 상용 도입, 법무, 미측정 하드웨어 및 샤딩 항목은 완료된 테스트가 아니라 미검증 리스트에 유지.

(보충) **배포물이 지금 무엇을 담고 있고 v2 가 무엇을 더하는가.** v1 의 자체 포함 zip 은 `tools/publish.ps1 -Rid win-x64|linux-x64|osx-arm64` 가 만든다 (V2-307 이 이 스크립트를 고친다).

| 지금 zip 에 든 것 | v2 가 더하는 것 |
|---|---|
| `bin/host`(`npc-server`) · `bin/cli`(`npc`) · `bin/studio` · `bin/conformance` · `bin/test-game-server` | `npc world` · `npc demo` 는 `bin/cli` 안에 들어간다. `npc` 가 `npc-server` 를 띄우므로(D4) 두 실행 파일의 상대 위치가 계약이 된다 |
| `masterdata/` (예제 마을) · `samples/worlds/` (최소 템플릿) · `scenarios/` | preset village 의 WorldSpec 원천과 잠금, `world.schema.json`, 기대가 든 시나리오 |
| `planstore/` 의 고정 플랜과 데모 플랜 팩 | preset 용 플랜은 따로 구워야 한다. 굽지 않으면 preset 은 폴백으로 돈다 (§5.3) — 비용이 드는 결정이다 |
| `samples/python_gs` · `appsettings.Llm.json` · `LICENSE` · `QUICKSTART.md` | `Npc.Sdk`(D7), 샘플 게임, 이행 안내 |

배포 버전은 `src/Directory.Build.props` 의 `VersionPrefix`(지금 1.0.0)가 정한다. v2 출시 후보의 버전 표기와, 제품 버전 v2 · 와이어 프로토콜 v2 · WorldSpec `schemaVersion: 2` 가 **서로 다른 숫자**라는 설명을 이행 안내 첫머리에 둔다. 셋이 같은 "v2" 로 읽히면 "v2 서버에는 v2 와이어가 필수인가" 같은 오해가 생긴다 (필수가 아니다 — v1 와이어는 동결된 채 계속 지원한다).

## 13. 구현자가 먼저 해야 할 일

첫 작업은 사회 시뮬레이션을 만드는 것이 아니다. **기존 서버로 새 게임/world를 시작하는 가장 작은 성공 경로를 만들고, v1과 비교할 수 있게 하는 것이다.**

1. M0에서 기준과 인터페이스 계약 고정.
2. M1에서 `npc demo`와 WorldSpec, compiler, validation에 더해 개념 지도, 실행 전 시간표·격리 Preview·Compare를 구현한다. 실제로 새로운 세계가 움직이는지와 그 동작을 이해할 수 있는지를 함께 검증.
3. M2에서 같은 코어로 소형 게임에 inproc 연동.
4. M3에서 이기종 sidecar 도입과 Studio를 간소화.
5. M4~M5에서 기존 NPC 엔진 위에 권한이 분리된 영속 경제·사회 엔진을 구축.
6. M6에서 계층 fidelity와 분산을 실측해 확장성 목표를 검증.

최종적으로 사용자가 "어떤 세계를 만들 것인지"를 설명할 수 있으면 엔진이 복잡한 플랜·마스터데이터·통신·운영의 대부분을 처리하는 제품이어야 한다.

## 14. 위험과 대응 (보충)

계획이 틀어질 만한 자리와, 틀어지고 있음을 일찍 알아챌 신호다.

| 위험 | 왜 현실적인가 | 대응 | 조기 신호 |
|---|---|---|---|
| 단순한 선언이 코어 어휘에서 샌다 | 코어 플래그·POI 역할·버킷 축은 여전히 빌드 고정이다 (§2.2) | 풀리지 않는 선언은 진단으로 실패시킨다. 한계를 개념 지도에 적는다 | 사용자가 `world.json` 대신 생성된 masterdata 를 열어 고치기 시작한다 |
| 2단 플래그가 플랜 해시를 흔든다 | 이름 ↔ bit 변환이 20여 개 파일에 퍼져 있고 구조 해시가 enum 을 순회한다 (V2-114) | 예제 마을의 `ContentHash` · 프리픽스 SHA · 리플레이 동일을 완료 조건으로 건다 | 데모 플랜 팩이 미적중으로 돌아 캐시 적중률이 떨어진다 |
| 선언한 상태가 실행에서 서지 않는다 | 런타임은 액션의 `grants` 를 적용하지 않는다. 플래그는 아이템·장소 이벤트로만 선다 (§5.3) | 세우는 아이템·장소가 없는 상태를 빌드에서 막는다. 직접 세우는 이벤트는 D12 에서 정한다 | 검증은 통과하는데 같은 NPC 가 재계획 큐에 계속 올라온다 |
| 사용자 정의 액션이 프롬프트와 어긋난다 | 프리픽스가 액션 카탈로그에서 나오는데 few-shot 이 preset 의 직업·액션으로 쓰여 있었다 (V2-115) | no-LLM 경로를 먼저 완성한다. few-shot 은 컴파일러가 그 세계의 폴백으로 만든다. 전부 평온한 아침이라 다른 상황의 플랜을 먼저 검수하게 안내한다 (`docs/v2/ADVANCED.md`) | 새 세계의 플랜 생성 통과율이 예제 마을보다 크게 낮다 |
| 새 세계의 첫 하루가 밋밋하다 | 새 세계는 플랜이 없어 폴백만 돈다 (§5.3) | preset 폴백의 품질에 투자한다. `world build` 가 플랜 상태를 말해 준다 | U01 · U02 는 통과하는데 "NPC 가 하는 일이 없다" 는 반응 |
| 원천이 둘이 된다 | Studio 는 지금 masterdata JSON 을 직접 고치고, WorldSpec 에서는 그 파일이 생성물이다 | 프로젝트마다 원천은 하나다 — WorldSpec 프로젝트는 선언, `import-v1` 프로젝트는 masterdata. 생성물 폴더는 읽기 전용으로 연다 | 빌드할 때마다 손편집이 사라진다는 보고 |
| 조립 추출이 회귀를 만든다 | 조립이 한 파일 2,206줄에 모여 있다 (V2-201) | 단위별로 옮기고 단계마다 리플레이 일치와 부하를 본다 | `ReplayTests` 불일치, 기동 순서에 의존하는 테스트의 간헐 실패 |
| 결정 기록이 틱 예산을 먹는다 | 틱 루프는 할당 0 이 계약이다 | 고정 크기 구조체 링, 아니면 사후 재구성 (D5) | `bytesPerTick` 이 0 이 아니게 된다 |
| 예측이 약속으로 읽힌다 | 정적 예상과 실제 실행은 다르다 | 네 단계 표기(확정 · 가정 기반 · 미지원 · 불명), 퍼센트 금지 | "예측과 다르다" 는 버그 보고가 설명 가능한 분기인데도 들어온다 |
| 경제 상태가 NPC 에 닿지 않는다 | v1 통로의 폭이 좁다 (§6.5) | V2-403 착수 전에 통로를 정하고 레퍼런스에 적는다 | 원장은 변하는데 NPC 행동은 변하지 않는 데모 |
| 권한이 둘이 된다 | 게임의 재고와 World 원장이 같은 것을 쓴다 | 도메인마다 단일 writer, 나머지는 읽기 전용 프로젝션 (§4.4) | 재시작 뒤 수량 불일치 |
| M4~M6 이 M1~M3 을 잠식한다 | Living World 가 더 눈에 띈다 | M3 이 출시 후보다. World 도메인은 그 Gate 뒤에 연다 | M1 Gate 전에 `Npc.World` 폴더가 생긴다 |
| SDK 언어가 퍼진다 | 언어마다 코덱·테스트·문서가 따로 든다 | C# → Python 비교 → C++ 순서. Go · Rust 는 독립 과제 | 골든 벡터 대조 없이 새 언어 샘플이 올라온다 |
| 사용성 수치를 과신한다 | 표본이 3회, 주체가 한둘이다 | 방향 지표로만 쓴다 (§9.1) | 문서에 "N배 빨라졌다" 가 등장한다 |
| 테스트가 이자가 된다 | 새 표면마다 테스트를 붙이면 건수만 는다 | 드리프트 · 불변식 · 검사기 자체 시험 중심 (§11) | preset 을 고칠 때마다 깨지는 개수 단언 |

## 15. 범위 밖 (보충)

본문 여기저기에 흩어진 "하지 않는다" 를 한 곳에 모았다. 이 목록의 것을 하려면 계획을 먼저 고친다.

- v1 런타임의 재작성, 틱 주파수와 LOD 전환의 일괄 변경.
- `code` · `bit` 의 재배치, v1 와이어 DTO(`Npc.Wire/V1/`) 변경, 버킷 축과 POI 역할의 임의 확장.
- 코어 플래그 25개의 변경, 64비트를 넘는 플래그, 40개를 넘는 액션, **새 명령 종류(`NpcCommandKind`)의 추가.** 세계가 정의하는 상태와 액션은 범위 **안**이다 (결정 D2 · D11).
- YAML 입력 (결정 D1).
- 게임서버의 권한 인수 — 경로 탐색, 충돌, 전투 판정, 적대 판정.
- 라이브 LLM 호출의 결정론 주장, 소켓 경로의 리플레이 일치 주장.
- 모든 언어 SDK 의 동시 개발, macOS 지원 확정.
- .NET 11 전환, dotLLM 의 인프로세스 임베딩.
- 실측 없는 규모·상용 지원 주장, 근거 없는 신뢰도 퍼센트.
- 연동 게임이 자체 경제를 가질 때의 World 경제 **쓰기**. 그 경우는 읽기 전용 프로젝션만 다루고, 프로젝션 모드의 구현 시점은 M4 Gate 뒤에 정한다.

## 16. 검토한 v1 근거

- [README.md](../README.md) — 실제 v1 측정 수치와 Quickstart
- [QUICKSTART.md](../QUICKSTART.md) — 배포 진입 경로
- [AGENTS.md](../AGENTS.md) — hot loop/결정론/와이어/데이터/LLM 및 의존 규칙
- [압축 컨텍스트](../docs/llm/CONTEXT.md) — 작업별 파일 표
- [도입 가이드](../docs/ADOPTION.md), [연동](../docs/reference_link.html), [마스터데이터](../docs/reference_masterdata.html), [실측·한계](../docs/reference_metrics.html)
- [NpcServerLoop](../src/Npc.Runtime/NpcServerLoop.cs), [NpcStore](../src/Npc.Runtime/NpcStore.cs), [IGameServerLink](../src/Npc.Contracts/IGameServerLink.cs)
- [NpcCommand](../src/Npc.Contracts/NpcCommand.cs), [GameEvent](../src/Npc.Contracts/GameEvent.cs), [MemoryStore](../src/Npc.Memory/IMemoryStore.cs)
- [MasterDataSet](../src/Npc.MasterData/MasterDataSet.cs), [actions.json](../masterdata/actions.json), [archetypes.json](../masterdata/archetypes.json)
- [Python 연동 샘플](../samples/python_gs/README.md), [LLM 연결 및 에이전트](../docs/llm/README.md)
- [기준 커밋](https://github.com/jacking75/LlmNpcServer/tree/e395120ba9d4051a1aaf9ba704053e78859c3027)

2차 보충에서 추가로 대조한 것 (작업 트리 `406c09c` 기준):

- [CoreVocabulary](../src/Npc.MasterData/CoreVocabulary.cs) — 빌드에 묶인 플래그·POI 역할·버킷 축·코어 액션 (§2.2)
- [npc CLI 진입점](../tools/Npc.Cli/Program.cs), [InitCommand](../tools/Npc.Cli/InitCommand.cs), [최소 월드 템플릿](../samples/worlds/minimal/README.md) — 기존 명령·종료 코드·템플릿 (§2.1 · §5.5)
- [ScenarioRunner](../src/Npc.Sim/ScenarioRunner.cs), [공성 시나리오](../scenarios/siege.jsonl) — 시나리오 줄 형식 (§5.6)
- [NpcTraceEndpoint](../src/Npc.Host/Api/NpcTraceEndpoint.cs), [GameEvent](../src/Npc.Contracts/GameEvent.cs) — 지금 남는 결정 흔적과 결정 통로 (§3.4 · §6.5)
- [ArchitectureTests](../tests/Npc.Tests/Architecture/ArchitectureTests.cs) — 의존 규칙의 강제 지점 (§4.5)
- [호스트 조립](../src/Npc.Host/Program.cs), [호스트 옵션 표](../docs/host_options.md) — 추출 대상의 크기와 격리 실행 인자 (§4.6 · V2-201)
- [publish.ps1](../tools/publish.ps1), [중앙 패키지 버전](../src/Directory.Packages.props) — 배포물 구성과 현재 외부 의존 (§12 · D1 · D8)
- 도입성 보강 계획(`ADOPTION_PLAN.md`, 삭제됨 — 기준 커밋에 남아 있다) — 상단 태스크 목록·의존 표·결정 표의 형식을 여기서 따랐다

대조하지 **않은** 것도 적는다. `Npc.Studio` 의 `Live.razor` 가 실제로 무엇을 그리는지(§8 표는 파일 이름만 옮겼다), `docs/reference_metrics.html` §14 의 미측정 목록 전문은 읽지 않았다. 결정 반영 때 더한 것 중에는 사용자 정의 액션이 게임 대역과 4단 검증을 데이터만으로 통과하는지(V2-115), 정적 플래그 표를 세계별 표로 옮겼을 때 예제 마을의 해시가 실제로 같게 나오는지(V2-114)를 돌려 보지 않았다 — 둘 다 그 태스크의 첫 일이다. 이 문서의 v2 경로·이름·코드 구간·JSON 형태는 전부 제안이고 실측값은 하나도 새로 만들지 않았다.

이 문서는 위 실제 코드/문서에서 확인된 v1 사실과 v2 신규 제안을 구분한다. 코드·API·테스트·문서의 같은 버전에서 확인된 증거만 완료로 기록한다.
