# AGENTS.md

이 저장소에서 작업할 때 반드시 따를 규칙. **읽고 시작한다.**
개요 · 실행 방법 · 문서 지도는 [README](README.md) 에 있다. 여기에는 지침만 둔다.

## 0. 기본

- **`masterdata/` 와 코드가 사실의 출처다.** 문서는 그것을 설명한다. 둘이 어긋나면 **둘 중 하나가 버그다** —
  임의로 코드에 맞추지 말고 어느 쪽이 맞는지 물어본 뒤 **같은 커밋에서 문서도 고친다.**
- **`docs/index.html#reference_link`(연동 계약) · `docs/index.html#reference_masterdata`(스키마) 을 읽지 않고
  계약·마스터데이터를 건드리지 않는다.** 타입 이름·ID 체계·스키마가 전부 여기 있다.
- 사양에 없는 구조를 새로 도입하지 않는다. 필요하면 **먼저 레퍼런스 문서에 추가**한다.
- 근거가 불충분하면 **멈추고 보고한다.** 추정치를 쓰지 않고, 어긋난 값은 어긋난 대로 적는다.
- 언어: 코드 주석·커밋 메시지·문서는 **한국어**. 식별자·타입명·로그 메시지는 영어.
- **생성물을 손으로 고치지 않는다** — `docs/openapi.json` · `docs/index.html#manual-layout-v2` · `docs/schema/*.json` · `docs/schema/wire/vectors_v2/` ·
  `docs/index.html#manual-validation` · `docs/index.html#manual-diagnostics` · `masterdata/npc_instances.json` · `masterdata/poi_distances.bin`. 원천을 고치고 생성기를 돌린다.
- `docs/index.html`의 보안·라이선스 문서에서 **"미실시" 표시를 지우지 않는다.**
- MCP 가 붙어 있으면(`.mcp.json`) 파일을 뒤지기 전에 툴을 부른다. CLI 와 같은 코어라 답이 같다.
- 코드 주석의 `docs/NN §M` 은 삭제된 사양을 가리키는 이력이다. 원문은 `git log --diff-filter=D -- docs/` 에 있다.
  새 주석에는 쓰지 않는다.

---

## 1. 빌드 · 테스트

```powershell
dotnet build -c Release                        # 경고 0 · 오류 0
dotnet test "--filter Category!=Golden&Category!=Gate&Category!=Load"   # CI 기본 (= .\build.ps1)
dotnet format --verify-no-changes
dotnet run --project tools/Npc.Cli -- validate                 # V1~V13 + 로더 + 파생물 신선도
dotnet run --project tools/Npc.Cli -- regen --check            # 파생물이 낡았으면 비0
dotnet run --project tools/Npc.Cli -- next-code flags          # 다음 bit·code (예약 구간부터)
dotnet run --project tools/Npc.Cli -- perf --check             # 부하 CSV 를 기준선에 견준다

# LLM 없이 스모크
dotnet run -c Release --project src/Npc.Host -- --loopback --npcs 500 --time-scale 600 --days 1 --no-llm
```

- **경고는 오류다.** 억제(`#pragma warning disable`)하지 말고 고친다.
- 공통 빌드 설정과 제품 버전은 `src/Directory.Build.props`, 패키지 버전은 `src/Directory.Packages.props` **한 곳에서만** 정한다.
  csproj 에는 패키지 이름만 적는다. 새 최상위 폴더에 프로젝트를 두면 `tools/Directory.Build.props` 같은 연결 파일을 같이 둔다.

---

## 2. 절대 규칙 (위반 시 리뷰 반려)

### 2.1 틱 루프 — `Npc.Runtime`

10Hz, 예산 20ms, NPC 5,000. 이 루프 안에서:

| 금지 | 이유 |
|---|---|
| `await` (예외: `link.FlushAsync` 하나) | 틱이 밀린다 |
| **LLM 호출** | 재계획은 별도 `BackgroundService`. 결과는 `Volatile.Write` 로 전달 |
| 힙 할당 (`new`, LINQ, 문자열 보간, 클로저) | 틱당 할당 0 이 목표 |
| `lock` / `Monitor` / `SemaphoreSlim` | 공유 상태는 `Volatile` 읽기/쓰기 + 원자 참조 교체만 |
| `Dictionary` 순회 | 순서 비결정성 |
| `DateTime.Now` / `Stopwatch` | §2.3 |

- 로깅은 소스 생성 로거(`[LoggerMessage]`)만 쓴다.
- NPC 상태는 **SoA** 다. `class Npc` 를 5,000개 만들지 않는다. `NpcStore` 의 핫 배열은 합쳐 ~100KB 로 L2 에 들어가야 한다.

### 2.2 게임서버 연동 계약 — `Npc.Contracts` (N1~N8)

우리가 만드는 것은 **NPC 서버**다. `IGameServerLink` 는 게임서버의 인터페이스가 아니라 **게임서버로 향하는
아웃바운드 포트**이고, `Npc.Sim` 은 상대방 역할을 하는 우리 쪽 가짜 구현이다. 전문은 `docs/index.html#reference_link`.

| # | 규칙 |
|---|---|
| N1 | 명령은 fire-and-forget. **반환값 있는 메서드를 `IGameServerLink` 에 추가하지 않는다.** 결과는 이벤트로만 |
| N2 | 모든 패킷은 `readonly record struct`. 참조 필드·가변 컬렉션·`object` 금지 |
| N3 | **패킷에 `string` 필드 금지.** 전부 강타입 ID |
| N4 | **패킷에 `DateTime`/`TimeSpan` 금지.** 시간은 `Tick`(long)만 |
| N5 | 모든 명령에 `CorrelationId` |
| N6 | 모든 이벤트에 `Sequence`. 갭 검출 → 경보 |
| N7 | 이벤트 처리는 멱등. 2회 주입 → 상태 해시 동일 |
| N8 | 배치가 기본. `Enqueue` + `FlushAsync` 만 노출 |

**명령은 유실된다고 가정한다.** 모든 플랜 스텝에 `timeout_s` 가 있고, 응답이 안 오면 로컬에서
`ActionFailed(Timeout)` 을 합성한다. `timeout_s` 는 하한이며, 게임서버가 시간을 소유하는 동작은
`max(timeout_s, ceil(예상 소요 초 × 1.5) + 30)` 초를 기다린다. 이 경로는 `Npc.Sim --drop-rate` 로 시험한다.

### 2.3 결정론

리플레이 100% 일치가 게이트다. 게임 로직에서:

| 금지 | 대체 |
|---|---|
| `DateTime.Now` / `DateTime.UtcNow` / `Stopwatch` | `Tick` |
| `Random` (무시드) | `(npcId, tick)` 해시. 예: 시간대 전환 분산 `Hash(npcId) % 601 - 300` |
| `Guid.NewGuid()` | 순증 `CorrelationId` |
| `Dictionary`/`HashSet` 순회 의존 | 정렬된 배열 |
| 병렬 실행 순서 의존 | 틱 루프는 단일 스레드. 워커 결과는 스텝 경계에서만 반영 |

기록 파일(`manifest.json` · 보고서)의 시각은 밖에서 인자로 넣는다.
**리플레이 일치는 루프백 경로의 성질이다.** TCP 에서는 명령이 몇 틱 늦게 도착해 성립하지 않으며 결함이 아니다.

### 2.4 마스터데이터

- **`masterdata/` 가 단일 원천(SSOT)이다.** 액션·플래그·아키타입을 코드에 하드코딩하지 않는다.
- **`code` 번호와 `bit` 번호는 절대 재배치하지 않는다.** 구워 둔 플랜이 통째로 깨진다. 추가는 뒤에만.
- **플래그는 두 단이다.** 엔진 코드는 코어 플래그 25개(`WorldFlags` enum 의 멤버)만 이름으로 읽는다. 나머지는 세계가 정의하고,
  이름은 그 세계의 표(`MasterDataSet.Flags`)로만 풀고 보여 준다. `WorldFlags.ToString()` 을 쓰지 않는다.
- `prompt/` 의 액션 카탈로그는 `actions.json` 에서 **생성**된다. 손으로 편집하지 않는다.
- 검증 V1~V13 실패는 **기동 실패**다. 경고 후 진행을 허용하지 않는다.
- 파생물의 신선도는 `derived.lock.json` 이 건다. **생성기(`tools/gen_*.cs`)를 돌린 뒤 잠금도 같이 커밋한다.**

작업 순서를 지킨다 (역순이면 계속 되돌아온다):

```
world_flags → items → actions → zones → pois → archetypes
→ context_buckets → interrupts → fallback_plans → prompt(자동생성) → npc_instances(스크립트)
```

### 2.5 프롬프트

| 규칙 | 이유 |
|---|---|
| 고정 프리픽스는 기동 시 **1회 조립**하고 이후 불변 | 프롬프트 캐시 |
| 프리픽스 토큰 수 **하한 4,096** (상한 없음) | 제공사 캐시 최소 임계. 카탈로그를 줄이지 않는다 |
| 프리픽스 SHA-256 을 모든 요청 메트릭에 태그로 | 유니크 해시가 2개 이상 = 즉시 경보 |
| 가변 서픽스 **≤ 300 토큰** (테스트로 강제) | 방치하면 반드시 자란다 |
| 재시도 피드백은 **서픽스에만** 넣는다 | 프리픽스를 건드리면 캐시가 깨진다 |
| 프리픽스를 고치면 `prompt_manifest.json` 의 `prompt_version` 도 올린다 | 되돌릴 좌표가 SHA 문자열뿐이면 사람이 회차를 부를 수 없다 |
| **플레이어 작성 문자열을 프롬프트에 넣지 않는다** | 프롬프트 인젝션. 구조화 enum 과 내부 ID 만 |

### 2.6 LLM 출력

- **강제 디코딩을 신뢰하지 않는다.** 4단 검증기를 항상 통과시킨다.
- 검증 실패 시 재시도는 **1회만**. 실패분은 버리지 말고 `planstore/<sha8>/rejected/` 에 실패 코드와 함께 남긴다.
- `PlanStore.Resolve` 는 **절대 null 을 반환하지 않는다.** 미스여도 폴백 플랜을 준다.
- 플랜 스왑은 **스텝 경계에서만** 원자적으로. 인터럽트는 예외 — 즉시 스왑하되 진행 중 명령은 상관 ID 로 무시한다.

### 2.7 비용 · 라이선스

- 일일 토큰 하드 캡을 우회하는 코드를 만들지 않는다. 초과 시 T2 → T1 강등 → 거절이다.
- **dotLLM 은 GPLv3 다. NuGet 참조로 인프로세스 임베딩하지 않는다.** 별도 프로세스 + HTTP 로만 쓴다.
- LLM 호출은 반드시 `IChatClient` 추상화를 통한다. 특정 제공사 SDK 를 `Npc.Llm` 밖에서 직접 부르지 않는다.

---

## 3. 프로젝트 의존 규칙

`tests/Npc.Tests/Architecture/ArchitectureTests.cs` 의 사양 맵이 강제한다. 새 프로젝트는 여기와 그 맵에 먼저 적는다.

```
Npc.Contracts  ←  외부 NuGet 의존 0. 참조하는 프로젝트 없음
Npc.Core       ←  외부 NuGet 의존 0. Contracts 만 참조
Npc.MasterData ←  Core
Npc.Runtime    ←  Core, MasterData, Contracts, Planning
Npc.Planning   ←  Core, MasterData
Npc.Narrative  ←  Core, MasterData          (정의 설명 카드. LLM·시각·난수 없음)
Npc.Llm        ←  Core, MasterData (+ Microsoft.Extensions.AI)
Npc.Memory     ←  Core.  외부 NuGet 의존 0
Npc.Wire       ←  Contracts (+ MemoryPack)
Npc.Gateway    ←  Contracts, Wire
Npc.Sim        ←  Contracts, MasterData
Npc.Host       ←  전부 (Npc.WorldSpec · Npc.Sdk* 제외)

Npc.WorldSpec     ←  Core, MasterData                    v2. 선언 컴파일·회차 비교. 서버 기동 경로가 참조하지 않는다
Npc.Hosting       ←  Contracts, Core, MasterData, Planning, Runtime, Gateway    v2. 런타임 조립. LLM·웹을 모른다
Npc.Sdk           ←  Contracts, Npc.Hosting              v2. C# 게임이 참조하는 Embedded API
Npc.Sdk.Sidecar   ←  Contracts, Wire                     v2. 게임서버 쪽 클라이언트
Npc.World         ←  Contracts, Core, MasterData         v2. 독립 세계. 링크의 게임서버 쪽에 선다
Npc.World.Storage ←  Npc.World                           v2. 세계의 파일 I/O 는 여기에만

testbed/Npc.TestBed.Protocol  ←  Wire
testbed/Npc.TestGameServer    ←  Sim, MasterData, Wire, Protocol, Memory
testbed/Npc.TestClient        ←  MasterData, Protocol   (net10.0-windows)

samples/embedded_game ← Npc.Sdk                          v2. Embedded 샘플 게임. 저장소 밖에서는 패키지를 참조한다

tools/Npc.Cli       ←  Contracts, Core, MasterData, Narrative, Planning, Sim, WorldSpec   (npc 명령)
tools/Npc.Mcp       ←  Npc.Cli, Narrative (+ ModelContextProtocol)
tools/Npc.Studio    ←  Core, MasterData, Narrative, WorldSpec (+ ASP.NET Core)
tools/Npc.Conformance ← Contracts, Gateway, MasterData, Wire
tools/Npc.Prebake   ←  Core, MasterData, Planning, Llm, Sim
tools/Npc.Narrate   ←  Contracts, Core, Gateway, MasterData, Narrative
tools/Npc.Eval.Core ←  외부 의존 0. 판정·집계·보고서만
tools/Npc.Eval      ←  Npc.Eval.Core, Npc.Prebake, Core, MasterData, Planning, Llm
tools/gen_*.cs      ←  #:project 로 MasterData (파생물 잠금 갱신)
```

- **`Npc.Runtime` 은 `Npc.Llm` · `Npc.Wire` 를 참조하지 않는다.** 틱 루프에 LLM 과 전송 표현이 들어올 길을 막는다.
- **`Npc.Runtime` · `Npc.Planning` 은 `Npc.Memory` 를 참조하지 않는다.** 기억을 읽는 것은 재계획 워커이고
  받는 타입은 `IMemoryReader`(읽기 전용)다. 쓰기 주체는 게임서버와 대화 서비스다.
- **`Npc.Runtime` 은 `Npc.World` · `Npc.WorldSpec` 도 참조하지 않는다.** 런타임과 세계는 링크의 양쪽에 서고 서로의 상태 배열을 만지지 않는다.
- v2 의 파일 형식·이름은 `docs/index.html#manual-design` 가 정한다. 거기 없는 것을 새로 만들지 않는다.
- `Npc.Core` · `Npc.Contracts` 에 NuGet 패키지를 추가하지 않는다. `[MemoryPackable]` 은 `Npc.Wire` 의 DTO 에만 붙인다.
- `Npc.Narrative` 는 잎이다. `Npc.Host` · 런타임이 참조하지 않는다. `Npc.Studio` 도 Host · Runtime 을 참조하지 않는다.
- `Npc.MasterData/Authoring/` 은 편집 도구다. 로더가 의존하지 않는다 (예외: `DerivedArtifacts`).
- 테스트 베드와 도구는 잎이다. 도구 간 간선은 `Npc.Eval → Npc.Prebake` 와 `Npc.Mcp → Npc.Cli` 둘뿐이다 —
  코어를 두 벌로 쓰지 않으려는 것이다.
- `Npc.Tests` 는 `Npc.TestClient` 를 참조하지 않는다. 테스트가 `net10.0-windows` 로 끌려간다.

---

## 4. 작업 순서

시작하기 전:

0. 고칠 것이 `world.json` 으로 만든 세계면 `docs/index.html#recipe-build-world` 만 따른다. 빌드 성공으로 끝내지 않고 `npc world test` 로 판정한다
1. `docs/index.html#manual-context` §4 의 작업별 표에서 해당 줄을 찾아 **거기 적힌 파일만 연다.** 없으면 이름으로 검색한다
2. 고칠 파일의 `tests/Npc.Tests/<같은이름>Tests.cs` 를 먼저 읽는다 — 무엇을 보장하는지가 거기 있다
3. 건드리는 타입이 두 레퍼런스에 정의되어 있으면 그 이름·시그니처를 그대로 쓴다
4. §2 의 절대 규칙에 걸리는지 본다
5. 수용 기준(`docs/index.html#reference_metrics` §13)에 해당 항목이 있으면 테스트를 같이 쓴다

끝내기 전:

- [ ] CI 기본 테스트와 `dotnet format --verify-no-changes` 통과
- [ ] 틱 루프를 건드렸다면 부하 테스트로 p99 ≤ 20ms, **`/metrics` 의 `bytesPerTick` = 0** 확인
      (`gen0Collections` 로 재지 않는다 — 프로세스 전역 값이다)
- [ ] 패킷을 건드렸다면 `Contracts_*` · `Wire_*` 테스트 통과
- [ ] 마스터데이터를 건드렸다면 무효화 범위 확인 — `ContentHash` 가 바뀌면 프리베이크 재실행이 필요하다
- [ ] 프롬프트를 건드렸다면 프리픽스 해시 변경 → **플랜 스토어 전량 무효**. 의도한 것인지 확인
- [ ] 문서와 어긋나는 변경이면 같은 커밋에서 해당 레퍼런스 HTML 도 수정

---

## 5. 테스트 카테고리

| Category | 내용 | 언제 |
|---|---|---|
| (없음) · `Contracts` · `Wire` · `TestBed` · `Determinism` | 단위 · N1~N8 강제 · 와이어 드리프트 · 종단 · 리플레이 | 항상 |
| `FaultInjection` | LLM 전면 차단, 링크 장애 | 야간 |
| `Load` | NPC 5,000 부하, 수 분. **`docs/measurements/W10_load.csv` 와 `v2/embedded_tick.csv` 를 덮어쓴다** — `git diff` 로 의도한 갱신인지 본다 | 야간 |
| `Golden` | 골든 50건 × 3회. **LLM 호출·비용 발생** | 수동 / 릴리스 전 |
| `Gate` | 실측 산출물이 있어야 판정된다. 없으면 **실패한다** — 없는 것을 통과로 세지 않는다 | 수동 |

골든 테스트는 **속성 단언만** 쓴다. 문자열 비교를 하지 않는다. 3회 중 2회 통과가 합격이다.

### 5.1 테스트를 쓸까 말까

**"이 테스트를 지우면 어떤 현실적인 결함을 놓치는가."** 답이 안 나오면 쓰지 않고, 이미 있으면 지운다.
건수·커버리지를 목적으로 삼지 않는다.

- **쓰지 않는다** — 구현을 다시 계산해 견주기 · 상수 되읽기 · 개수 단언(`Assert.Equal(37, …Count)`) ·
  타입/BCL 보증 · 모킹의 호출 횟수 단언 · 같은 불변식의 중복 · private 필드나 호출 순서 · 같은 분기를 도는 `InlineData` 여러 줄
- **남긴다** — 경계·전이 · 불변식(null 을 안 준다, 번호가 안 바뀐다) · 손으로 둘 이상 유지하는 것의 드리프트 ·
  검사기의 자체 시험(대조군으로 실제로 잡는지) · 실제 사고의 회귀(주석에 무슨 사고였는지)
- 깨지면 먼저 묻는다: **계약이 바뀐 것인가, 구현이 새어 나온 것인가.** 후자면 지울 후보다
- 불안정한 테스트는 즉시 고치거나 지운다. 지우는 커밋에는 **무엇을 더 이상 지키지 않는지**를 적는다

---

## 6. 버전 관리

- **변경 하나 = 커밋 하나.** 메시지는 한국어 `<scope>: <내용>`
  (예: `runtime: 인지 LOD 밴드 이동을 틱당 64건으로 제한`)
- **반드시 커밋한다** — `masterdata/**` · `planstore/pinned/**`(사람이 고친 플랜. 잃으면 검수가 날아간다) ·
  `planstore/75a41c7f/plans/**` · `planstore/demo-pack.txt`(키 없는 첫 실행용 데모 팩) · `planstore/**/manifest.json` ·
  `tests/golden/**` · `tests/agent-bench/**` · `docs/measurements/**`
- **커밋하지 않는다** — 그 밖의 `planstore/**/plans/` · `rejected/` · `prefix/`, `models/`, `tools/dotllm/`(GPLv3 바이너리),
  `logs/` · `replays/` · `artifacts/`, `appsettings.Llm.local.json`

---

## 7. 자주 하는 실수

증상과 확인 방법은 `docs/index.html#manual-antipatterns` 에 있다. 아래는 조용히 틀리는 것들이다.

| 하지 않는다 | 대신 |
|---|---|
| 아키타입에 `duty_hours` 없이 `Guard` · `Patrol` 허용 (재계획 큐 포화, V12) | `duty_hours` 를 준다. `OnDuty` 를 세우는 것은 그것뿐이다 |
| 재계획 큐에 같은 NPC 중복 삽입 | `_heapPos` 로 검출해 점수만 갱신 |
| 워커가 틱 루프 상태를 직접 수정 | `PendingPlanId` 에 `Volatile.Write` 만 |
| `code` · `bit` 를 눈으로 세어 다음 번호를 정함 | `npc next-code <파일>` |
| 문자열 치환으로 마스터데이터 JSON 을 고침 | `JsonSurgeon` — 무변경 편집은 바이트 동일 |
| 프롬프트를 고치고 플랜 스토어를 그대로 씀 (전량 미적중) | 기동 로그의 무효화 범위를 보고 다시 굽는다 |
| 프리픽스 캐시 무효화 주석을 뒤에 붙임 | 접두 일치다. 반드시 프리픽스 **앞** |
| v1 와이어 DTO(`Npc.Wire/V1/`)에 필드 추가 | **동결이다.** 새 필드는 `V2/` 에만 |
| 핸드셰이크 필드 순서를 바꿈 | 정렬 구멍이 바뀌어 붙어 있는 상대가 깨진다 (`HandshakePadding_IsPinned`) |
| 의미를 등록하지 않고 `ExtA` · `ExtB` 사용 | `ExtensionSlots` 에 등록 |
| 적대 판정을 NPC 서버에서 함 | `PlayerHostility` 를 받는다 |
| 디스폰에서 슬롯을 비우지 않음 (다음 거주자가 물려받는다) | `NpcStore.ClearSlot` |
| 적합성 보고서의 "미판정" 을 통과로 셈 | `Verdict.NotChecked` 는 합격이 아니다. 사유를 적는다 |

---

## 8. 판단이 필요할 때 기준

| 상황 | 기준 |
|---|---|
| 성능 vs 가독성 | 틱 루프는 성능(이유를 주석으로), 그 외는 가독성 |
| LLM 에 시킬까 규칙으로 짤까 | **반응 속도가 필요하면 규칙.** 인터럽트·전제조건 판정은 항상 규칙 |
| 캐시 vs 실시간 생성 | **재사용 횟수에 비례해 품질에 투자한다.** 수천 NPC 가 공유하면 T2, 1회용이면 T1 |
| 정확성 vs 처리량 (검증) | 정확성. 검증을 건너뛴 플랜을 런타임에 올리지 않는다 |
| 새 액션 추가 요청 | 40개 상한. 하나를 빼거나 기존 액션의 파라미터로 흡수 |
| 새 마스터데이터 필드 | 프롬프트 서픽스에 실리면 300토큰 예산부터 |
| 실측 수치가 필요할 때 | `docs/index.html#reference_metrics`. 로컬 수치는 VRAM 8 GB 에 묶여 있어 외삽하지 않는다 |
