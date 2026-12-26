# v2 설계 계약

> 상태: **구현 중.** 여기 적힌 이름은 구현이 끝난 것부터 레퍼런스(`docs/reference_*.html`)에 현재형으로 옮긴다.
> 근거와 태스크는 `docs_working/llmnpcserver-v2-implementation-plan-2026-12-26.md`, 확정된 결정은 그 문서의 결정 기록에 있다.

서로 다른 태스크가 같은 파일 형식과 이름을 쓰도록, 경계에 걸리는 것만 여기에 고정한다. 바꾸려면 이 문서를 먼저 고친다.

## 1. 프로젝트와 의존

`AGENTS.md` §3 과 `ArchitectureTests` 가 강제한다.

| 프로젝트 | 참조 | 책임 |
|---|---|---|
| `src/Npc.WorldSpec` | Core, MasterData | 선언(`world.json`) 파서·정규화·잠금·컴파일·진단, 회차 실행과 비교. **서버 기동 경로가 참조하지 않는다** |
| `src/Npc.Hosting` | Contracts, Core, MasterData, Planning, Runtime, Gateway | 런타임 조립과 수명주기. LLM·웹·기억을 모른다 |
| `src/Npc.Sdk` | Contracts, Npc.Hosting | C# 게임이 참조하는 Embedded 공개 API |
| `src/Npc.Sdk.Sidecar` | Contracts, Wire | 게임서버 쪽 클라이언트. 번들 JSON 으로 이름과 번호를 잇는다 |
| `src/Npc.World` | Contracts, Core, MasterData | 독립 세계의 시계·경제·사회. 링크의 게임서버 쪽에 선다 |
| `src/Npc.World.Storage` | Npc.World | 저널·스냅숏·복구. 파일 I/O 는 여기에만 |

`Npc.Host` 는 위에서 `Npc.Hosting` · `Npc.World` · `Npc.World.Storage` 를 더 참조한다. `Npc.Runtime` 은 이 중 어느 것도 모른다.

**조립의 경계 (V2-201).** `Npc.Hosting` 은 로스터 선택(`RosterPlan`) · 플랜 적재(`PlanStoreBoot`) · 런타임 한 벌(`NpcRuntimeCore`) · 인프로세스 세션(`InProcessSession`)을 갖는다. LLM 배선(`Replan/`) · 스냅숏 · 경보 · 웹은 `Npc.Host` 에 남는다. 인프로세스 링크는 `Npc.Gateway` 의 `LoopbackGameServerLink` 를 그대로 쓴다 — 역압 정책을 TCP 링크와 나눠 갖지 않으려는 것이고, 대신 SDK 에 MemoryPack 이 따라온다.

**게임서버 대역은 하나다.** `Npc.Sim.SimWorld` 가 이동·욕구·명령 접수를 계속 맡고, 행동의 **성패와 재고**를 정하는 자리만 `Npc.Sim` 의 작은 인터페이스로 뺀다. 독립 세계에서는 `Npc.World` 가 그 판정을 하고 둘을 잇는 어댑터는 `Npc.Host` 에 둔다. 인터페이스를 끼우지 않으면 지금 동작 그대로다.

## 2. 세계 폴더

```text
MyVillage/
  world.json                    원천. 사람과 에이전트가 고치는 유일한 파일
  world.lock.json               이름 → 번호. 커밋한다
  world.schema.json             입력 스키마 (생성물)
  scenarios/<id>.jsonl
  .npc/generated/manifest.json  아래 §3
  .npc/generated/masterdata/    v1 과 같은 파일 형식의 생성물 (v1.0.0 서버가 받아 준다는 뜻은 아니다)
  .npc/generated/world.sim.json 독립 세계의 규칙. 경제를 켠 세계에만 있다 (§10.11)
  .npc/generated/planstore/     있을 때만
  .npc/link/                    `world export-link` 가 쓴다. 게임서버가 읽는 `bundle.json` 과 NPC 서버가 읽는 `npc.settings.json`
  state/                        운영 상태 (커밋하지 않는다)
    server.log                  `world run` 이 띄운 서버의 출력
    server.json                 돌고 있는 서버의 주소 (`npc.world.server/1`). 끝나면 지운다
  reports/<이름>/               회차 폴더, 아래 §4
  reports/conformance/          `world conformance` 의 마지막 보고서. 회차 폴더가 아니다
```

preset 은 `village`(기본)와 `village-economy`(경제를 켠 작은 마을과 시나리오 둘)다.

v1 에서 들여온 세계는 원천이 `masterdata/` 다. `world.json` 에 `world`(이름·씨앗·시간)와 `"import": { "kind": "v1", "masterdata": "masterdata", "planstore": "planstore" }` 만 적고, 생성물 폴더와 잠금을 만들지 않는다 — 번호는 마스터데이터 파일에 있다. 경로는 `world.json` 기준이고 폴더 밖을 가리켜도 된다(`import-v1 --reference`). `npc world build` 는 검사만 한다.

NPC 의 사람용 이름은 `<직업 id>_<두 자리 순번>` 이다(`blacksmith_02`). 순번은 그 직업 안에서 인스턴스 id 오름차순이고 1 부터다. NPC 를 받는 명령은 이 이름과 숫자 id 를 다 받는다.

## 3. 생성물 manifest

`Npc.WorldSpec` 이 쓰고 `Npc.Hosting` · `Npc.Sdk` 가 읽는다. 경로는 manifest 가 있는 폴더 기준이다. 시각을 적지 않는다.

```json
{
  "schema": "npc.world.manifest/1",
  "worldId": "my-village",
  "sourceSha256": "world.json 의 SHA-256",
  "lockSha256": "…",
  "compilerVersion": 2,
  "seed": 42, "timeScale": 60, "initialHour": 7, "npcs": 60,
  "masterdata": "masterdata", "planstore": null,
  "structuralHash": "…", "contentHash": "…",
  "plans": { "pinned": 0, "generated": 0, "fallback": 3 },
  "artifacts": { "actions.json": "sha256…" }
}
```

`sourceSha256` 이 지금 `world.json` 과 다르면 낡은 생성물이다. 읽는 쪽은 `npc world build` 를 하라고 말하고 멈춘다. `artifacts` 의 이름은 `masterdata` 폴더 기준이고 값은 파일 바이트의 SHA-256 이다. `plans.generated` 는 지금 `contentHash` 로 구운 플랜만 센다.
경제를 켠 세계에는 `"simulation": { "file": "world.sim.json", "sha256": "…" }` 가 더 있다. 없으면 항목도 없다. 규칙은 마스터데이터 밖이라 `contentHash` 에 들지 않는다 — 값과 재고를 고쳐도 구워 둔 플랜이 산다.

빌드는 임시 폴더에서 전부 만들어 검증한 뒤에 반영한다. 순서는 잠금 → manifest 치우기 → 바뀐 파일 → manifest 다. 반영하다 죽으면 manifest 가 없으므로 읽는 쪽이 멈춘다. `planstore/` 는 건드리지 않는다.

### 3.1 세계 묶음 `npc.world.package/1`

`npc world pack <폴더>` 가 빌드를 마친 세계를 zip 하나(`<폴더 이름>.npcworld`)로 만들고 `npc world unpack` 이 새 폴더에 푼다. 같은 세계는 같은 바이트가 된다.

| 담는다 | 담지 않는다 |
|---|---|
| `world.json` · 잠금 · 스키마 · `scenarios/` · `.npc/generated/` 전부(플랜 포함) · `extra/` | `state/` · `reports/` · `.npc/link/` · `.npc/backup/` · 그 밖의 모든 파일 |

들여온 v1 세계는 `.npc/generated/` 대신 그 안의 `masterdata/` 와 `planstore/` 를 담는다. 폴더 밖을 가리키면 묶지 않는다(`W670`).

첫 항목은 `package.json` 이다: `schema` · `worldId` · `contentHash` · `npcs` · `requires` · `files`(경로마다 크기와 SHA-256). 늘리는 길은 둘이다.

- **엔진의 새 형식**은 `requires` 에 이름을 더한다. 읽는 쪽은 모르는 이름이 하나라도 있으면 열지 않는다(`W672`). 빼고 돌리면 다른 세계가 된다.
- **게임의 자기 파일**은 `extra/` 에 둔다. 엔진은 읽지 않고 나르기만 한다.

푸는 쪽은 목록에 없는 파일, 폴더 밖 경로, 크기와 해시가 다른 내용을 거절하고(`W671`) 다 맞은 뒤에만 폴더를 만든다. 해시는 깨진 것을 잡을 뿐 **누가 만들었는지는 말하지 않는다.** 서명은 없다.

## 4. 회차 폴더

`world preview` · `test` · `run --report` 가 같은 모양을 남기고 `compare` · `explain` · `replay` 가 읽는다.

| 파일 | 내용 | 쓰는 쪽 |
|---|---|---|
| `run.json` | `npc.world.run/1` — 세계·콘텐츠 해시, 프리픽스, seed, NPC 수, 틱 수, 배속, 시나리오, 종료 코드, `startTick`(되살려 이어 돈 회차가 시작한 틱. 없으면 0), `plans`(기동 때 올린 플랜 묶음 — `generated` · `pinned` 는 그것으로 채운 버킷 수, `sha256` 은 버킷과 플랜 내용의 해시라 올린 순서 · 파일 시각 · 들여쓰기에 흔들리지 않는다. 없으면 **모른다**), `gameServer`(이동·행동의 결과를 게임서버가 정했는가. 없으면 false), `resultHash`(= `link.jsonl` 의 SHA-256) | `Npc.WorldSpec` |
| `link.jsonl` | 이벤트와 명령 기록 (`--link record --trace`) | 호스트 |
| `decisions.jsonl` | 결정 기록 (`--decisions <경로>`) | 호스트 |
| `summary.json` | 회차 요약 수치 (`--report <경로>`) | 호스트 |
| `server.log` | 호스트 표준출력 | `Npc.WorldSpec` |
| `scenario.jsonl` | 쓴 시나리오의 사본. 원본을 고쳐도 이 회차가 무엇을 겪었는지 남는다 | `Npc.WorldSpec` |
| `definitions/` | 이 회차가 쓴 마스터데이터의 사본. 서버도 이것을 읽고 돈다. 세계를 고친 뒤에도 고치기 전의 회차를 읽고, 고친 뒤의 회차와 견준다. `run.json` 의 `masterdata` 가 가리킨다 | `Npc.WorldSpec` |
| `simulation.json` | 독립 세계의 보고서 (`--world-report <경로>`, §10.8). 규칙 파일이 있는 세계에만 있다 | 호스트 |
| `simulation.ledger.jsonl` · `simulation.choices.jsonl` · `simulation.history.jsonl` · `simulation.residents.jsonl` | 독립 세계의 원장 · 주민이 고른 것 · 역사 · 끝난 순간의 주민들. 보고서와 같이 생긴다 (§10.8) | 호스트 |

NPC 서버를 **게임서버에 붙여** `--link record --trace link.jsonl --decisions decisions.jsonl --report summary.json` 으로 돌리면 `run.json` 과 `definitions/` 만 없는 같은 폴더가 된다. `npc world import-run <기록 폴더> <세계 폴더>` 가 조건을 `summary.json` 에서 읽어 둘을 더한다. 나머지 파일은 고치지 않는다. 기록이 모자라거나 `contentHash` 가 그 세계의 것과 다르면 들이지 않는다(`W651`).

## 5. 실행 주체 (결정 D4)

`npc` 와 Studio 는 틱 루프를 돌리지 않고 `npc-server` 프로세스를 띄운다. 찾는 순서는 `--server <경로>` → 환경변수 `NPC_SERVER` → 실행 파일 기준 `../host/npc-server` → 저장소 빌드 산출물(`src/Npc.Host/bin/…`)이다. 못 찾으면 찾아본 자리를 전부 말한다. `world conformance` 가 띄우는 `npc-conformance` 도 옆 폴더와 저장소 산출물에서 같은 식으로 찾는다.

띄울 때 환경변수 `NPCSERVER_SUPERVISED=1` 을 준다. 그러면 서버는 출력을 UTF-8 로 내고, **표준입력이 닫히면 드레인하고 끝난다.** 콘솔이 없는 곳에서는 Ctrl+C 가 자식에게 가지 않고, 띄운 쪽이 강제로 죽으면 주인 없는 서버가 포트를 잡고 남기 때문이다. `server.json` 은 강제 종료 뒤에 남을 수 있으므로 읽는 쪽은 `/status` 로 물어 콘텐츠 해시가 이 세계의 것인지 본다.

`world run` 은 선언이 바뀌었으면 먼저 빌드하고, 게임 쪽은 대역(루프백)이 맡는다. 대역은 늘 처음부터 시작하므로 상태를 복원하지 않는다. 경제를 켠 세계면 규칙 파일을 `--world` 로 같이 넘기고, 원장도 처음부터 시작하며 저널을 남기지 않는다. 지도를 띄우면 멈출 때까지, `--no-dashboard` 면 게임 하루만 돈다. `--` 뒤의 인자는 서버에 그대로 간다.

띄운 서버는 처리한 틱 수를 표준출력에 `@progress <수>` 한 줄로 알린다(1초마다, 바뀌었을 때만). 사람이 볼 것이 아니라 `server.log` 에 남지 않는다. 격리 회차와 재생은 이 수가 **2분 동안 늘지 않으면** 멎은 것으로 보고 자기가 띄운 서버만 끝낸 뒤 `W659` 로 실패한다. 전체 시간에는 제한이 없다. 이 줄을 한 번도 보내지 않는 서버(옛 판)는 감시하지 않는다.

격리 회차(`world preview` · `test`)는 임시 폴더에서 돈다. 플랜 스토어는 사본을 주고, 상태 스냅샷은 임시 폴더로 돌리고, 사용자의 `NPC_*` 환경변수와 설정 파일은 듣지 않고, LLM 을 부르지 않는다. `--days` 를 안 주면 시나리오의 마지막 기대까지, 끝을 적은 기대가 없으면 하루를 돈다.

## 6. 진단과 기계 출력

진단 한 건은 `code` · `severity` · `pointer` · `message` · `hint` · `related` 다. `--json` 이면 표준출력에 봉투 하나만 낸다: `{ "schema": "npc.world.<명령>/1", "ok": bool, "diagnostics": [], … }`. 사람용 문장은 표준오류로 간다. 종료 코드는 0(성공) · 1(검사 실패) · 2(인자 오류)다.

코드 구간은 `W1xx` 구문 · `W2xx` 참조 · `W3xx` v1 의 선 · `W4xx` 의미 · `W5xx` 선언은 받지만 아직 없는 기능(지금은 없다) · `W6xx` 실행·산출물(서버를 못 찾음, 낡은 생성물, 회차 실패) · `W9xx` 컴파일러 결함이다. 사전의 원천은 `src/Npc.WorldSpec/Diagnostics/DiagnosticCatalog.cs` 이고 문서 `docs/v2/DIAGNOSTICS.md` 는 `npc world codes --out` 이 만드는 생성물이다. `npc world` 의 하위 명령은 `tools/Npc.Cli/World/WorldCommand.cs` 의 표 한 줄로 더한다.

### 6.1 Studio 와 MCP

Studio(`Npc.Studio --world <폴더>`)와 MCP 는 CLI 와 같은 답을 낸다. 판정을 새로 쓰지 않는다 — Studio 는 `Npc.WorldSpec` 을, MCP 는 `npc world … --json` 의 함수를 그대로 부른다. 도중에 난 예외를 진단 코드로 옮기는 것도 `DiagnosticBag.TryAdd` 한 곳이다.

| 규칙 | 이유 |
|---|---|
| Studio 는 `world.json` 만 고친다. 생성물의 폼은 읽기 전용이다 | 다음 빌드가 덮어쓰므로 고친 것이 조용히 사라진다 |
| Studio 의 저장은 초안 컴파일 → 백업 → 원자 교체 → 빌드다. 빌드가 안 되면 선언을 되돌린다. 읽은 뒤에 디스크가 바뀌었으면 거절한다 | 선언과 생성물이 어긋난 채로 남지 않는다 |
| Studio 의 플레이는 `world run` 과 같은 `LiveRun` 이고 주소 파일(`state/server.json`)도 같다. 한 세계에 서버 하나다 | 터미널에서 띄운 서버를 Studio 가 보고, 그 반대도 된다 |
| Studio 의 견주기(`/runs`)는 세계 폴더의 `reports/` 를 읽고 쓴다. 회차를 돌리고(`WorldRunner`) 견주고(`RunComparison`) 설명하는(`DecisionExplainer`) 것은 전부 `Npc.WorldSpec.Runs` 다. NPC 의 두 하루는 `RunTimeline` 이 `link.jsonl` 에서 뽑는다 | CLI 로 만든 회차를 Studio 가 열고 그 반대도 된다. 같은 결정에 두 답이 나오지 않는다 |
| Studio 의 경제 화면(`/economy`)은 읽기 모델만 본다. 도는 서버면 `/world/*` 의 답을, 끝난 회차면 `simulation.json` 과 원장 파일을 같은 타입(`EconomyReport` · `EconomyLedger`)으로 읽어 같은 화면이 그린다. 값·재고·합계를 다시 셈하지 않는다 | headless 회차의 보고서와 화면이 다른 수치를 말하지 않는다 |
| Studio 의 사회 · 역사 화면(`/society`)도 같다. 끝난 회차면 줄 파일 셋(고른 것 · 역사 · 주민들)을, 도는 서버면 `/world/history` · `/world/decisions` · `/world/residents/{npc}` 를 같은 타입으로 읽는다. 관계는 짙은 것부터 60쌍만 그리고, 도는 서버에서는 고른 한 사람의 둘레만 그린다 | 1만 명의 관계는 수만 줄이라 다 그리면 읽을 수 없다. 모두의 관계를 살아 있는 세계에 물으면 그만큼 세계가 밀린다 |
| Studio 는 같은 질의를 1초에 한 번만 서버에 보내고 열린 화면끼리 답을 나눈다. 서로 다른 질의도 **합쳐서 1초에 4건**(쉬었다면 한꺼번에 8건)까지다. 차례가 2초보다 멀면 보내지 않고 그 자리에서 미뤘다고 말한다 | 세계는 틱 하나에 질문 하나만 답한다(§10.8). 화면의 수만큼 물으면 서로 차례를 빼앗는다. 사람마다 다른 주민을 보면 나눌 답이 없다 |
| 모델이나 게임서버의 답이 들어간 것은 "다시 돌리면 다를 수 있다", 답이 오기 전에 기록이 끝난 것은 "미확정" 으로 표시한다. 확실성(기록에서 확인 · 가정 기반 …)과 다른 축이다 | 있었던 일이 맞다는 것과 다시 해도 같다는 것은 다르다. 모르는 것을 거절로 세면 없던 일을 말하게 된다 |
| 예상과 가정은 화면에서 "가정 기반" 으로 표시한다. 하루 미리보기와, 대역이 답한 회차의 결과가 그렇다 | 실제 게임은 다르게 답할 수 있다 |
| MCP 의 `world_validate` · `world_diff` · `world_inspect` · `world_forecast` · `world_preview` · `world_test` · `world_compare` · `world_explain` 은 언제나 있다. `world_build` 는 `--allow-write` 에서만 목록에 뜬다 | 읽기 툴은 선언·생성물·운영 상태를 고치지 않는다. `preview` · `test` 는 회차 기록만 그 세계의 `reports/` 에 남긴다 |
| MCP 는 서버 실행 파일과 출력 경로를 인자로 받지 않는다. `world_preview` 는 회차의 이름만 받는다 | 읽기 툴이 남의 실행 파일을 띄우거나 아무 데나 쓰는 길을 막는다 |

**예상(`npc.world.forecast/1`)** 은 서버를 띄우지 않고 셈한 것이라 전부 `"certainty": "assumed"` 다. 셈은 `Npc.Narrative` 의 `DayForecast` · `ReactionForecast` · `PlacementForecast` 가 하고 `npc forecast` · Studio 와 같은 시간표가 나온다.

| 필드 | 뜻 |
|---|---|
| `npc` · `situation` · `plan` | 누구의, 어느 상황(시간대·지역·기후와 시작 상태)에서, 어느 플랜(지금은 늘 직업의 폴백)으로. 하루는 회차와 같이 세계의 `initialHour` 에 시작하고(`situation.startsAt`), 그 시각을 담지 않는 시간대를 `--bucket` 으로 물으면 그 시간대의 처음에 시작한다. `npc forecast` 는 `initialHour` 가 없는 v1 폴더를 보므로 늘 시간대의 처음이다 |
| `timeline[]` | `at`(게임 시각) · `startSeconds` · `endSeconds` · `step` · `lap` · `kind` · `action` · `place` · `requires` · `statesAfter` · `problem`(건너뛰거나 멈춘 이유) |
| `candidates[]` · `notAllowed[]` | 직업에 허용된 행동과 조건, 허용되지 않은 행동. `inDay` 는 시간표에 나오는가 |
| `reactions[]` | 정해 둔 상황마다 걸리는 인터럽트 규칙과 행동 |
| `placement[]` | 같은 직업이 사는 구역. `expected` 는 어림, `actual` 은 명단에서 센 수 |
| `assumptions[]` · `limits[]` | 무엇을 놓고 셈했고 어디서 틀릴 수 있는가. `about` 이 `timeline` · `reactions` · `placement` 가운데 어느 예상의 것인지 말한다 |

## 7. 결정 기록 (결정 D5)

틱 루프는 고정 크기 구조체 링에 종류 · NPC · 틱 · 플랜 · 원인 코드 · 상관 ID 만 적고, 호스트가 루프 밖에서 비운다. 링이 없으면(기본) 비용이 0 이고, 있어도 `bytesPerTick` 은 0 이다. 링이 넘치면 덮어쓰고 **몇 건을 잃었는지** 기록에 남긴다.

`decisions.jsonl` 은 한 줄에 하나다. 첫 줄은 회차 조건(`schema: npc.world.decisions/1` · `contentHash` · `seed` · `npcs` · `timeScale`), 마지막 줄은 `{"end":true,"written":…,"lost":…,"worker":…}` 다. **마지막 줄이 없으면 끝까지 쓰지 못한 기록이다.**

| 필드 | 뜻 |
|---|---|
| `id` · `parent` | 순증 번호와 이 결정을 부른 결정. 같은 입력이면 같은 번호다 |
| `tick` · `npc` | 틱과 전역 NPC id |
| `kind` | `PlanSwap` · `BucketChange` · `Interrupt` · `StepFailed` · `StepTimeout` · `FailPolicy` · `ReplanRequested` · `RetryDelayed`(실패가 이어져 다음 명령을 미뤘다) |
| `cause` | `Startup` · `Spawned` · `BucketChange` · `Replan` · `StepFailed` · `PlanReclaimed` · `TimeOfDay` · `ZoneState` · `Weather` · `Event` · `NoResponse` · `Deviation` · `Interrupt` · `Unknown`(모름) |
| `sequence` | 원인 이벤트의 시퀀스. 이벤트가 원인일 때만 있다 |
| `correlation` | 관련 명령. `PlanSwap` · `FailPolicy` · `RetryDelayed` 는 다음에 발급될 번호라 이 값 이상인 그 NPC 의 첫 명령이 결과다 |
| `plan` · `previousPlan` · `goal` · `origin` · `planVersion` · `bucket` | 결정한 뒤의 플랜과 그 전 플랜 |
| `step` · `action` | 이어서 할(실패면 실패한, 인터럽트면 강제한) 스텝과 행동 |
| `event` · `rule` · `reason` · `policy` | 인터럽트의 이벤트와 규칙 · 실패 사유 · 실패 정책 |
| `failures` · `untilTick` | `RetryDelayed` 만. 이번까지 이어진 실패 수와 다시 움직이는 틱. 그 전에 플랜이 바뀌거나 인터럽트가 오면 더 일찍 움직인다 |
| `flags` | 결정한 순간의 월드 플래그 |

`Deviation` 은 플랜 전체의 전제조건을 지금 상태와 한꺼번에 견준 결과다. 플랜이 나중에 찾아갈 장소(`At…`)도 조건에 들므로 두 곳 이상을 들르는 플랜은 어디에 있든 걸린다. 그래서 같은 플랜을 따르는 동안 한 번만 적는다. LLM 을 끈 회차에서는 청한 것을 처리하지 않으므로 행동이 달라지지 않는다. 켠 회차에서는 이것만으로 청한 재계획을 NPC 마다 게임 하루에 한 번만 한다. 켠 회차에서 드러나는 한계는 `docs/reference_metrics.html` §15 의 “알려진 한계” 에 있다.

재계획 워커의 채택·거절(`PlanAccepted` · `PlanRejected`)은 `id` 대신 `worker` 번호를 쓴다. 스레드 순서에 따라 달라지는 줄이라 결정 번호와 섞지 않는다.

`summary.json`(`npc.world.summary/1`)은 `conditions` · `counts` · `timing` · `process` · `decisions` · `verdict` 다. 같은 입력이면 같은 것은 `counts` 까지이고, `timing` · `process` 는 실행마다 다르다.
`timing` 의 `tick*` 은 NPC 틱 하나의 처리 시간이고 `late*` 는 대역이 10Hz 의 제시각을 지켰는가다(`--max-speed` 면 없다). `process` 는 프로세스 하나가 쓴 CPU·메모리·GC 로, 어느 한 부분의 비용이 아니다.

설명의 `certainty` 는 `confirmed` · `assumed` · `unsupported` · `unknown` 넷이다. 퍼센트를 쓰지 않는다. 런타임은 행동 후보를 견주지 않으므로 `candidates` 에는 항상 `"basis": "definition"` 이 붙는다.

읽는 코드는 `Npc.WorldSpec.Runs` 한 벌이다 — `RunRecord.Open`(회차) · `RunComparison.Of`(비교) · `DecisionExplainer.Explain`(설명). CLI · Studio · MCP 가 같이 쓴다. `--json` 의 필드는 `tests/golden/world/{explain,compare}.json` 이 고정한다. 두 회차의 사람은 번호가 아니라 이름으로 짝짓는다 — 인원을 바꾸면 뒤 직업의 번호가 밀린다. 회차가 가리키는 정의의 콘텐츠 해시가 회차의 것과 다르면 읽지 않는다(`W651`) — 번호에 틀린 이름이 붙는다.

`npc world explain <회차|세계> --npc <이름> [--decision <번호>] [--against <회차>]`(`npc.world.explain/1`)

| 필드 | 뜻 |
|---|---|
| `cause` | `kind` · `detail` · `certainty` · `sequence` · `scenario`(그 일을 일으킨 시나리오의 줄). `parent` 를 뿌리까지 따라가 얻는다 |
| `chain` | 이 결정을 부른 결정들. 가까운 것부터다 |
| `facts[].source` | `event`(통보로 알았다) · `state`(결정한 순간의 상태) · `scenario`(**NPC 서버는 모르고 있던 것**) |
| `chosen` | `PlanSwap` · `FailPolicy` · `RetryDelayed` · `Interrupt` 만 있다. 실패와 버킷 변경은 고른 것이 아니라 겪은 것이라 null 이다. `target` 은 실제로 나간 명령의 장소다 |
| `result` | 그 명령에 돌아온 도착 · 완료 · 실패. 회차가 먼저 끝났으면 null. `certainty` 는 게임서버나 독립 세계가 답했으면 `confirmed`, 대역이 답했으면 `assumed` 다 |
| `divergence` | `--against` 를 준 때만. 그 회차와 이 NPC 가 처음 갈라진 곳 |
| `answer` | 새 계획을 청한 결정에만. `status` 는 `adopted` · `rejected`(`reason`) · `pending`(**회차가 끝날 때까지 모른다**. 거절이 아니다) · `notAsked`(이 회차는 모델을 부르지 않았다) |
| `reproducible` | 같은 조건으로 다시 돌려도 이 결정이 나오는가. 모델이 돌면서 세운 계획을 따른 것이면 거짓이다 |
| `choice` | 그 거래에서 무엇을 왜 골랐나. 그때의 목표와 급한 정도, 파는 이에게 가진 호감, 공급 사슬에서 멈춰 있던 곳(`upstream`). `/world/decisions` 의 한 줄이다 |
| `trade` | 그 명령이 부른 거래의 원장 줄. `candidates` 는 **세계가 그 순간에 실제로 견준 것**이라 값 때문인지 재고 때문인지 돈 때문인지 나온다. 독립 세계의 회차에만 있다 |
| `wait` | `failures` · `untilTick`. 실패가 이어져 가만히 있는 결정(`RetryDelayed`)에만 있다 |
| `decisions` | 이 NPC 의 결정 목록. `--decision` 을 안 주면 할 일을 정한 마지막 것을 설명한다 — 재계획을 청한 것(`ReplanRequested`)은 행동을 정한 것이 아니라 치지 않는다 |

`npc world compare <회차> <회차>`(`npc.world.compare/1`)

| 필드 | 뜻 |
|---|---|
| `left` · `right` | 두 회차의 조건. `resultCertainty` 는 그 회차의 이동·행동 결과를 얼마나 믿을 수 있는가다 |
| `conditions` | 다른 조건. 세계 · 서버 · 시드 순으로 먼저 말한다. 한쪽만 게임서버에 붙였으면 `gameServer` 가, 쓰인 플랜이 다르면 `plans` 가 나온다. 한쪽이라도 `plans` 가 없는 회차면 다르다고 하지 않고, 화면과 `cause.detail` 이 플랜이 같은지 모른다고 말한다 |
| `comparable` | 시나리오만 다른가. 아니면 **원인을 말하지 않는다** — 어느 조건 때문인지 가를 수 없다 |
| `reproducible` | 두 회차 모두 다시 돌려도 같은가. 모델이 한 번이라도 답했거나 게임서버에 붙인 회차가 끼면 거짓이다 |
| `firstDivergence` | `link.jsonl` 이 처음 달라진 틱의 두 줄과 `cause`. 상관 ID 와 시퀀스는 앞의 차이에 밀려 달라지므로 견주지 않는다 |
| `impact` | 하루가 달라진 NPC 수, 먼저 달라진 NPC, 직업별 도착 · 행동 · 실패의 차, 구역 사건의 차 |
| `economy` | 둘 다 독립 세계의 회차일 때만. `shock`(하나만 다른 세계 지시) · `shifts`(달라진 값 · 재고 · 생산 · 소비 · 거래 · 굶은 주민. 먼저 달라진 순서) · `leftDays` · `rightDays` · `trips` · `refusals`. 날은 틱 0 부터 센다 |
| `society` | 둘 다 관계와 역사를 기록한 회차일 때만. 관계의 크기(`left` · `right`), 고른 까닭마다의 횟수(`reasons`, `Bought/Friend` 꼴), 역사의 종류마다의 횟수(`facts`), 한쪽에만 있는 사건 40건(`onlyLeft` · `onlyRight`. 때는 보지 않는다), 달라진 관계(`bondsChanged` · `bonds`), 모델에게 물은 것(`leftProposals` · `rightProposals`) |

원인은 **그 회차의 시나리오에만 있는 줄**이 그 이벤트를 일으켰을 때만 `confirmed` 다. 두 회차에 다 있는 줄이거나 근거 이벤트 · 부모 결정이 기록에 없으면 `unknown` 이고 "설명 불가" 와 까닭을 적는다. 시기가 맞는다는 이유로 원인을 짓지 않는다.

독립 세계의 지시(`CloseRoute` 등)는 이벤트를 남기지 않는다. 두 회차에서 **다른 것이 그 지시 하나뿐이고** 갈라진 곳이 그 뒤면 그 줄을 원인으로 대고 `assumed` 라고 적는다 — 같은 입력은 같은 결과를 내므로 남은 차이는 거기서 왔다. 다른 지시가 둘 이상이면 가를 수 없어 `unknown` 이다. `reproducible` 이 거짓이면 이 논법이 서지 않으므로 지시가 하나여도 `unknown` 이다 — 모델이 달리 답한 것인지 지시 때문인지 가를 수 없다. `shifts` 의 차례는 시간 순서이고 인과의 증명이 아니다.

## 8. Embedded 공개 API (V2-202)

```csharp
await using NpcWorld npc = await NpcWorld.OpenAsync("MyVillage", new WorldOptions(), ct);

npc.ReportPosition(id, position);   // 게임에서 일어난 일. 다음 틱에 실린다
npc.PublishTick(tick);              // 기본은 잠금 보조 — 이 틱의 명령이 커밋될 때까지 기다린다 (D6)

while (npc.TryReadCommands(buffer, out int count))
{
    // 게임이 판정하고 답한다: ReportDone(command) 또는 ReportFailed(command, reason)
}
```

| 정한 것 | 이유 |
|---|---|
| 게임의 한 스레드에서만 부른다 | 잠금이 없다. 틱 루프는 따로 돈다 |
| 한 틱의 이벤트는 틱과 함께 한꺼번에 보인다 | 하나씩 보이면 명령 순서가 스레드 스케줄에 달린다 |
| `TickSync` · `GameTimeChanged` 는 넣을 수 없다 | 둘 다 `PublishTick` 이 낸다. 두 곳에서 내면 시계가 둘이 된다 |
| 모르는 번호는 넣는 자리에서 예외다 | 틱 루프까지 가면 어느 줄이 넣었는지 알 수 없다 |
| 낡은 생성물이면 열지 않는다 | 옛 세계로 조용히 도는 것이 가장 찾기 어렵다 |

공개 표면은 `tests/Npc.Tests/Sdk/PublicApi.txt` 가 고정한다. 바뀌면 테스트가 깨지고, 사람이 그 파일을 고쳐 승인한다.
내부 플랜·배열 첨자·`RunTick` 은 드러내지 않는다.

배포는 zip 동봉이다(D7). `tools/pack-sdk.ps1` 이 `Npc.Sdk` · `Npc.Sdk.Sidecar` 와 그 의존을 폴더 하나(로컬 NuGet 피드)로 묶고,
`tools/publish.ps1` 이 그것을 `sdk/` 로, 그것으로 빌드되는 샘플을 `samples/embedded_game/` 로 넣는다. 공개 피드에는 올리지 않는다.

## 9. 게이트

| 기준 | 판정 방법 | 기본 비용 |
|---|---|---|
| U01~U10 | 자동으로 확인할 수 있는 부분은 테스트, 사람·새 에이전트 세션이 필요한 부분은 후순위 태스크 V2-901 | 0 |
| P01 | v1 실행 파일과 v2 실행 파일을 같은 기계에서 번갈아 돌려 p99 비교. 회귀 10% 이내, 오버런과 `bytesPerTick` 은 v1 과 같다 | 0 |
| P02 · P03 · P08 | 1분 안팎 회차는 태스크 안에서, 시간 단위 회차와 다중 머신은 후순위 태스크에서 | 0 |
| P04 | 가짜 `IChatClient` 로 차단·지연·예산 초과를 만든다. 유료 호출은 V2-907 에서만 | 0 |
| P05 | `link.jsonl` 의 SHA-256 | 0 |

LLM 을 실제로 부르는 시험은 전부 opt-in 이다. 기본 명령·기본 테스트는 네트워크로 나가지 않는다.

사용성 기록은 `docs/measurements/v2/usability.csv` 에 회차마다 한 줄을 남긴다. 표본이 작으므로 방향만 본다.

## 10. 독립 세계 `npc.world.sim/1` (V2-401 ~ V2-505)

`npc-server --world <파일> [--world-state <폴더>]` 로 켠다. 켜지 않으면 대역의 규칙 그대로다. 루프백·정적 로스터에서만 쓴다.
예는 `samples/worlds/market-town/world.sim.json` 이고 그 폴더의 `masterdata/` 와 같이 돈다.

### 10.1 자리

```text
틱 루프 ─명령→ SimWorld ─IInteractionAuthority→ StandaloneWorld(Npc.Host/World) → WorldEngine → WorldRecord
                   ↑                                                                             │ 저장(확정)
                   └──────────────── 이벤트 ←── 다음 틱의 끝에서, 확정된 기록의 outbox 만 ←──────────┘
```

- `Npc.Sim.IInteractionAuthority` 가 판정 자리다. `SimWorld.Authority` 가 null 이면 대역의 규칙이다. 이동·욕구·연출은 계속 대역이 한다.
- `WorldEngine` 은 명령과 틱을 받아 `WorldRecord` 를 만들고, 상태는 **`WorldState.Apply(record)` 로만** 바뀐다. 라이브와 재생이 같은 길이다.
- `goods` 에 적은 물건만 원장에 오른다. 나머지는 대역의 규칙 그대로다.
- 결과는 한 틱 늦게 나간다. 틱 T 의 기록이 확정된 것을 T+1 의 끝에서 확인하고 이벤트를 낸다. 저장이 밀리면 세계가 느려지고, 고장나면 그 뒤의 경제 명령을 전부 `Rejected` 로 거절한다.

### 10.2 정의 파일

모르는 항목·없는 이름·빠진 필수 항목은 전부 모아 거절한다. 기본값이 있는 것은 표에 적었다.
`referencePopulation` 이 있으면 별표(*) 붙은 수량은 `실제 인구 / 기준 인구` 로 늘고 준다(올림).

| 항목 | 내용 |
|---|---|
| `schema` · `worldId` | `npc.world.sim/1` · 이름 |
| `features` | `{economy: true, social: false, history: false}` 가 기본 |
| `currency` · `goods[]` | 통화 아이템 · 추적할 아이템. 합쳐 64개까지 |
| `periodMinutes` (60) | 경제 마감 간격(게임 분). 공급·값·목표·운송·이체가 여기서 돈다 |
| `accounts[]` | `{id, role: market\|workshop\|treasury, places[], coins*, stock{}*, capacity*}`. 한 장소는 한 계정이 맡는다 |
| `sources[]` | `{id, item, places[], stock*, max*, perDay*}`. 물건이 세계로 들어오는 유일한 자리다 |
| `recipes[]` | `items.json` 의 레시피 id. 여기 없는 레시피의 산출물은 만들 수 없다 |
| `markets[]` | `{account, buyPercent (75), goods: [{item, basePrice, minPrice, maxPrice, targetStock*, maxStepPercent (15)}]}` |
| `traders[]` | `{profession, sells[], outputPerDay (0)}`. 이 직업은 `sells` 를 팔고 나머지는 산다. `outputPerDay` 는 먼 존의 거친 갱신만 읽는다 |
| `substitutes[]` | 서로 갈음하는 아이템 묶음 |
| `routes[]` | `{id, from, to, item, batch*, reorderBelow*, keep* (0), travelMinutes}`. 길 하나에 짐 하나다. `keep` 은 보내는 쪽에 남기는 양이다 |
| `transfers[]` | `{id, from\|fromProfession, to\|toProfession, coins, keep, everyHours}`. `coins` 가 0 이면 `keep` 을 넘는 만큼. 직업 쪽의 금액은 1인당이고, 계정 쪽의 `keep` 과 계정끼리의 `coins` 는 별표다 |
| `households` | `{mealHours (12), carryLimit (60)}` |
| `decisions` | `{rationBelow* (0), rationUrgency (50), panicPercent (1000), relationWeight (5)}` |
| `social` | `{maxRelations (12), relationTtlDays (14), memoryCapacity (8), memoryTtlDays (7), tradeDelta (3), refusedDelta (-2), talkDelta (2), helpDelta (20), helpThreshold (10), talkCooldownHours (6)}` |
| `fidelity` | `{focusZones[], localHops (1), remoteHops (2), remoteStepMinutes (240), aggregateStepMinutes (60)}`. 없으면 전원이 활성이다 |

### 10.3 명령의 뜻

명령에는 액션 이름이 실리지 않는다. 그래서 **서 있는 자리의 역할과 직업**이 뜻을 정한다.

| 명령 | 자리 | 뜻 |
|---|---|---|
| `Interact(물건, 횟수)` | 레시피의 산출물 | 재료를 자기 것 → 그 자리 일터 순으로 예약하고, 시간이 다 되면 산출한다 |
| | 공급원이 있는 자리 | 남은 만큼만 거둔다 |
| `InventoryChange(물건, −n)` | 어디서나 | 소비 |
| `InventoryChange(물건, +n)` | `market` | 직업이 `sells` 면 팔고, 아니면 산다 |
| | `workshop` | 들고 있으면 넣고, 없으면 꺼낸다 |
| | 그 밖 | `PreconditionFailed` |

거래는 **요청 → 예약 → 확정 또는 실패** 다. 예약은 산 쪽의 통화와 판 쪽의 물건을 묶고, 다음 틱에 확정한다.
성립하지 않은 까닭(`TradeWhy`)은 기록에 남고 런타임에는 `ActionFailReason` 으로 옮겨 알린다.

사는 사람은 시장과 그 자리의 장사꾼, 그리고 갈음할 물건을 전부 후보로 놓고 점수가 가장 낮은 것을 산다.

- 점수는 **값 ÷ 기준가**(천분율)다. 갈음할 물건에는 25% 를 얹고, 관계가 좋은 장사꾼에게는 `relationWeight` 만큼 깎는다. 값을 그대로 견주면 원래 싼 물건이 늘 이긴다.
- `carryLimit` 은 살 때는 **그 물건의 소지만**, 거둘 때는 든 것 전부를 센다. 팔 물건을 한가득 든 사람이 끼니를 못 사면 안 된다. 재료를 전부 들고 온 일은 자리를 따지지 않는다.
- 시장은 `targetStock` 의 두 배까지만 사들인다. 값이 하한에 닿는 양이고, 그 위로 사면 시장의 돈이 한 물건에 묶인다.

### 10.4 원장의 규칙

- 분개는 재화마다 합이 0 이다. 초기·생산·소비·폐기는 음수 번호의 경계 계정이다. 그래서 **계정의 합 = 초기 + 생산 − 소비 − 폐기** 다. 나눠 맡은 세계의 샤드 하나에서는 다른 샤드로 내보낸 몫을 더 뺀다(§10.14).
- 어떤 계정도 음수가 되지 않고, 예약은 보유를 넘지 않는다. 깨는 기록은 적용되지 않고 던진다.
- 멱등 키는 `(epoch, 주민, 상관 ID)` 다. 이미 닫힌 명령이 다시 와도 아무 일도 하지 않는다.
- 양·값·통화는 전부 정수다. 값은 재고와 못 채운 수요에서만 나오고 한 주기에 `maxStepPercent` 넘게 움직이지 않는다.

### 10.5 저널과 복원

형식·고장 처리·측정은 `docs/v2/WORLD_STORAGE.md` 에 있다. 짝 맞추기만 여기 못 박는다.

- `--world-state <폴더>` 를 주면 런타임 스냅숏도 `<폴더>/runtime/` 에 둔다. 언제나 이어서 돌므로 `--restore none` 과 같이 주면 기동을 거절한다. 새로 시작하려면 새 폴더를 준다.
- 되살리는 것은 **세계 스냅숏의 틱 = 런타임 스냅숏의 틱이고, 그 뒤로 확정된 기록이 하나도 없을 때만** 이다.
- 아니면 둘 다 버린다. 세계는 저널의 끝까지 재생하고, 런타임은 새로 시드해 같은 틱에서 잇고, 재고 차이를 `NpcInventoryChanged` 로 알린다. 주민은 집에서 시작한다.
- 정의·마스터데이터·주민·배속 중 하나라도 바뀌면 다른 세계다. 있는 저널 위에서 기동하지 않고 멈춘다.

### 10.6 시나리오의 세계 지시

기존 시나리오 jsonl 에 줄로 적는다. `until_tick` 이 있으면 그 틱에 되돌린다. `--world` 없이 쓰면 기동 오류(종료 코드 2)다.

```json
{"at_tick": 2880, "world": "CloseRoute", "target": "farm_road", "until_tick": 5760}
```

`StopSource`(공급원) · `CloseRoute`(운송로) · `CloseAccount`(시장·일터) · `FocusZone`(관심 존) · `ForgetResident`(NPC id).
`ForgetResident` 는 한 번 하고 끝이라 `until_tick` 이 뜻이 없다.

배속은 **120 을 권한다.** 상한은 1,200 이지만, 시간대가 바뀌는 때는 NPC 마다 배속과 상관없이 ±300틱 흩어진다. 약 179배속을 넘으면 낮(3시간)이 그 폭보다 짧아져 일부 NPC 가 시간대를 건너뛰고 밤 계획에 머문다.

스텝 실패의 `fallback` 은 그 직업의 `Morning.Peace.Fair` 플랜을 찾는다. 거기에 실패한 계획을 고정해 두면 같은 실패를 되풀이한다. 표본의 주민에게 아침 고정 플랜이 없는 것은 그래서다.

### 10.7 기록의 인자

`WorldRecord.Args` 의 자리다. 번호와 자리를 바꾸면 저장된 저널을 못 읽는다.

| 종류 | 인자 |
|---|---|
| `WorkReserved` · `WorkSettled` · `WorkFailed` | 재화, 횟수, 공급원(-1 이면 레시피) |
| `TradeReserved` · `TradeSettled` · `TradeFailed` | 재화, 수량, 계정, 사는 쪽(1/0), 값, 후보 수, (재화, 파는 계정, 값, 수량, 점수, 까닭)…, 목표, 급함, 후보마다의 호감… (`TradeSettled` 는 앞의 여섯만) |
| `Consumed` · `ConsumeFailed` | 재화, 수량 |
| `Moved` | 재화, 수량(넣으면 +, 꺼내면 −), 계정 |
| `Transferred` | 이체 첨자, 합계 |
| `ShipmentSent` · `ShipmentArrived` | 운송로, 재화, 수량, (걸리는 틱) |
| `PeriodClosed` | 주기, 시장 수, (시장, 전, 후, 유효 재고)…, 목표 수, (주민, 목표, 급함)… |
| `Shock` | 종류, 대상, 켜짐 |
| `Helped` | 재화, 수량. Actor 가 준 쪽이다 |
| `TierChanged` | 존, 새 등급, 수, 주민… |
| `RemoteStepped` · `AggregateStepped` | 존, 거른 끼니, 먹은 수, 주민… |
| `DecisionOpened` · `DecisionClosed` | 요청, (목표 버전, 기한) |
| `EpochOpened` | epoch, (샤드. 처음 여는 기록에만 있고, 없으면 나누지 않은 세계다) |
| `Sent` · `Received` | 상대 샤드, 번호, 종류(1 물건 · 2 존 · 3 주문 · 4 사람), 보낸 쪽 epoch, 보낸 쪽 표식, 본문… (§10.14) |

### 10.8 읽기 질의와 보고서

`--world-report <경로>` 는 끝날 때 `npc.world.report/1` 을 쓴다. `npc world test` · `preview` 는 규칙 파일(`world.sim.json`)이 마스터데이터 폴더와 나란히 있으면 `--world` 와 이 보고서를 같이 켠다.
화면과 보고서는 같은 읽기 모델을 본다. **밖으로 나가는 번호(`npc` · `other` · `npc:번호`)는 전부 NPC id 다.**

| 질의 | 보고서의 자리 | 내용 |
|---|---|---|
| `/world/status` | `worldId` · `tick` · `epoch` · `seq` · `stateHash` · `fault` · `snapshot` · `timing` | 어디까지 왔고 저장이 멀쩡한가. `snapshotFailures` 가 늘고 `snapshotTick` 이 서 있으면 스냅숏이 계속 실패하는 것이다. `timing` 은 경제 갱신에 든 벽시계 시간이고 판정에 쓰지 않는다 |
| `/world/economy` | `economy` · `broken` | 재화마다 초기·생산·소비·폐기·보유(나눠 맡은 세계면 다른 샤드로 내보낸 양 `away` 도), 계정마다 재고, 깨진 규칙 |
| `/world/series` | `series` | 주기마다 값·재고·생산·소비·거래·거절·굶는 주민 수. 최근 4,096주기 |
| `/world/history` | `history` · `simulation.history.jsonl` | 일어난 사실의 연표(§10.9). 보고서에는 마지막 500줄, 파일에는 들고 있는 것 전부 |
| `/world/decisions` | `simulation.choices.jsonl` | 사거나 못 사거나 나눠 받은 결정마다 견준 후보·관계·까닭, 그리고 그 물건의 공급 사슬에서 그때 멈춰 있던 곳. 원인일 수 있는 것이지 증명은 아니다 |
| `/world/residents/{npc}` | `simulation.residents.jsonl` | 주민 하나의 처리 등급·목표·가진 것·관계·기억. 없는 번호면 404. 나눠 맡은 세계에서 다른 샤드가 맡은 주민도 404 이고 `shard` 가 그 번호다. 파일에는 이 샤드가 맡은 주민만 있다 |
| 없음 | `social` | 관계 줄의 수와 한 사람의 최대, 날마다의 대화와 나눔, 세력 사이의 평판 |
| `/world/ledger` | `simulation.ledger.jsonl` | 저널 한 쪽(최대 500줄). 거래에는 견준 후보와 까닭이 붙는다. 최근 32,768줄이고 그 앞은 저널 파일에만 있다 |
| 없음 | `proposals` | 모델에게 물은 수, 채택한 수, 까닭마다의 거절(§10.13) |
| 없음 | `trips` | 날·직업·장소마다 낸 이동 명령의 수. 원장이 바뀌어도 이것이 그대로면 행동은 안 바뀐 것이다 |
| 없음 | `refusals` · `groups` | 날·직업·물건·까닭마다 거절의 수, 직업마다 가진 것 |
| 없음 | `tiers` | 처리 등급마다의 주민 수 (§10.10) |

줄 파일 넷은 보고서 경로의 확장자를 `.ledger.jsonl` · `.choices.jsonl` · `.history.jsonl` · `.residents.jsonl` 로 바꾼 자리에 쓴다. 첫 줄이 형식이고 나머지는 그 질의가 주는 한 줄과 같다.

| 형식 | 첫 줄 |
|---|---|
| `npc.world.ledger/1` · `npc.world.choices/1` | `{schema, oldest, last}`. 순번은 둘 다 원장의 것이다. `oldest` 가 1 보다 크면 앞이 잘린 큰 회차다 |
| `npc.world.history/1` | `{schema, oldest, count, hash}` |
| `npc.world.residents/1` | `{schema}`. 주민마다 한 줄이다 |

마지막 틱에 적힌 기록은 확정을 기다리다 닫히므로 원장 파일에 없다. 역사가 그 순번을 근거로 댈 수 있다.

### 10.9 관계 · 기억 · 역사

`features.social` 로 켠다. **쓰는 곳은 세계의 저널 하나뿐이고** NPC 런타임과 화면은 읽기만 한다. 플레이어와의 기억(`Npc.Memory`)과는 다른 저장소다.

- 관계는 **실제로 상대한 쌍에만** 생긴다. 양쪽이 한 줄씩 갖고 값은 서로 다를 수 있다. 바꾸는 것은 확정된 기록 넷뿐이다 — `Talked` · `TradeSettled`(장사꾼과의) · `TradeFailed`(확정하다 거절된) · `Helped`. 예약만 하고 끊긴 거래, 상대가 없던 말, 다시 재생된 기록은 아무것도 바꾸지 않는다.
- 세력이 다른 두 사람의 거래·거절·도움은 세력 사이의 평판(−100~100)도 한 칸 옮긴다. 세력의 쌍마다 숫자 하나라 늘지 않고 기한도 없다. **보여 주기만 하고 아직 어떤 결정도 바꾸지 않는다.** 표본 마을은 세력이 하나라 늘 비어 있다.
- 줄 수는 주민마다 `maxRelations` 까지다. 차면 가장 옅은 사이가 밀려난다. `relationTtlDays` 동안 다시 만나지 않은 사이와 `memoryTtlDays` 가 지난 기억은 하루가 끝날 때 사라진다.
- `ForgetResident` 는 그 주민과 닿은 관계·기억을 **남들 쪽의 줄까지** 지우고 역사에서 이름을 뺀다. 원장과 저널 파일의 지난 기록은 그대로 남는다. 저널까지 지우려면 상태 폴더를 버리고 새로 시작해야 한다.
- 관계가 바꾸는 결정은 둘이다. 값이 비슷하면 가까운 장사꾼에게 산다(`relationWeight`). 급하고 먹을 것이 없는 사람에게 곁의 가까운 사람이 하나 나눈다(`helpThreshold` — **주는 쪽의** 호감이다. 자기 몫이 하나는 남아야 한다).
  표본 마을에서는 나눔이 일어나지 않는다. 굶주려 거절당하는 것은 농부인데 농부의 일과에 대화가 없어 아는 사람이 없다.
- 부족이 바꾸는 결정은 셋이다. 급한 정도가 `rationUrgency` 를 넘어야 배급 중인 물건을 살 수 있고, 급할 때만 `panicPercent` 를 넘는 값을 받아들이고, 못 사면 갈음할 물건을 견준다.
- 역사는 **일어난 사실의 색인**이다. 줄마다 근거가 된 저널 순번(`cause`)이 있다. 지어낸 문장은 없다. 최근 4,096줄을 들고 있고, 버린 줄까지 이은 해시(`hash`)가 있어 두 세계의 역사가 같은지 견줄 수 있다. 저널만 있으면 같은 역사가 다시 나온다.

### 10.10 처리 등급

`fidelity` 를 적으면 관심 존(`focusZones` 와 `FocusZone` 지시)에서 몇 홉인지로 존마다 등급을 매긴다. **NPC 런타임의 인지 LOD 와는 다른 축이다** — 저쪽은 얼마나 자주 생각하느냐이고, 이쪽은 세계가 그 존을 얼마나 잘게 계산하느냐다.

| 등급 | 홉 | 런타임 | 세계 |
|---|---|---|---|
| `Active` · `Local` | 0 · `localHops` 까지 | 스폰되어 있다 | 명령마다 |
| `Remote` | `remoteHops` 까지 | 내려가 있다 | `remoteStepMinutes` 마다 한 사람씩 셈한다 |
| `Aggregate` | 그 밖 | 내려가 있다 | 존 계정 하나로 모아 `aggregateStepMinutes` 마다 셈한다 |

- 올리는 것은 바로, 내리는 것은 경제 마감에서만 한다. 관심이 흔들려도 한 주기에 한 번 넘게 오르내리지 않는다.
- 등급을 바꾸는 기록(`TierChanged`)은 물건을 **옮기기만** 하고 경계 계정을 지나지 않는다. 그래서 몇 번을 오가도 인구·통화·재고의 합이 같다. 등급을 바꾸기 전에 그때까지의 끼니와 산출을 먼저 셈한다.
- 새 세계는 처음부터 등급을 매기고 시작한다. 먼 존의 차례는 존마다 어긋나 한 틱에 몰리지 않는다.
- 먼 존 사람들이 거두고 사고파는 자리는 그 물건을 다루는 **가장 가까운 존**의 것뿐이다. 거기가 비면 더 멀리 가지 않는다.
- 존 계정에서 나눌 때의 비율은 모일 때 각자 가져온 양이다. 시간이 흐르지 않은 왕복은 한 사람 한 사람의 주머니까지 그대로다.
- 먼 존(`Remote` · `Aggregate`)의 산출은 공급원에서만 나온다. **레시피로 만드는 물건은 나오지 않는다** — 밀은 거두지만 빵은 굽지 않으므로, 시장에 있던 빵이 떨어지면 거기 있는 다른 먹을 것을 사고 그것도 없으면 그 끼니를 거른다. 팔고 먹는 값은 시장의 지금 값이다. 먼 존에는 새 관계가 생기지 않는다. 있던 관계는 그대로이고 기한만 흐른다.

### 10.11 `world.json` 에서 켜기

`simulation.economy` 를 켜고 `economy` 에 규칙을 적으면 `npc world build` 가 §10.2 의 파일을 만든다. 이름은 같고, 다른 것만 적는다.

| `world.json` | `world.sim.json` | 까닭 |
|---|---|---|
| (없음) | `goods[]` | 계정의 재고 · 공급원 · 시장 · 운송과 `recipes` 의 재료 · 결과에 나온 물건을 모은다. 순서는 `items` 를 따른다 |
| `places` 의 묶음 이름(`type`) | 장소 하나하나 | §10.2 는 장소만 안다 |
| `recipes[]` 의 레시피 이름 | 그 레시피가 만드는 물건 | v1 의 레시피에는 이름이 없다 |
| `population` | `referencePopulation` | 적은 양은 선언한 인원에 맞춘 것이다. `--npcs` 로 줄이면 같이 준다 |
| `simulation` 의 스위치 | `features` | |
| `economy.fidelity` | `fidelity` | `focusZones` 는 구역의 이름이다. 이때 밭에서 거두는 직업은 `traders[].outputPerDay` 를 적는다 — 먼 구역은 하루 계획을 돌리지 않아 그 수를 알 길이 없다. 먼 구역은 레시피로 물건을 만들지 않는다(§10.10) |

**적지 않은 것을 채워 넣지 않는다.** 처음 재고와 돈, 공급의 양, 값의 기준은 빠지면 진단이다(`W412`). 들어오는 길이 없는 물건은 오류, 처음 재고가 전부인 물건은 경고다(`W413`). §10.2 에 기본값이 있는 항목은 비워 두면 비운 채로 넘어가고 값은 `Npc.World` 가 정한다 — 기본값을 두 곳에 적지 않는다.

`mode` 가 `standalone` 일 때만 켤 수 있다. 게임이 붙은 세계에서는 거래의 결과를 게임이 정한다. 게임서버에 붙이는 `export-link` 는 규칙 파일을 넘기지 않는다.
v1 에서 들여온 세계는 `economy` 를 적지 않고 `world.json` 옆의 `world.sim.json` 을 원천으로 쓴다.
`simulation.social` · `history` 는 경제와 같이만 켠다. 사이는 거래·나눔·대화에서 생기고 역사는 원장의 색인이라 원장이 없으면 쌓일 곳이 없다(`W412`). 세부는 `economy.social` 이고 비워 두면 엔진의 기본값이다.

### 10.12 시계를 잡기

게임서버가 붙지 않은 회차는 틱을 우리가 민다. 그 빠르기를 `/admin/clock` 으로 바꾼다. 다른 관리 라우트처럼 토큰이나 `--dev-control` 이 있을 때만 열린다. 토큰 없이 연 서버는 브라우저가 다른 사이트에서 보낸 변경 요청(`Origin` 이 다른 POST)을 403 으로 거절한다. 게임서버가 붙거나 기록을 재생하는 회차에는 없다(404).

| 요청 | 뜻 |
|---|---|
| `GET /admin/clock` | `{running, speed, tick, stopAt, ticksPerDay, timeScale, startHour}` |
| `POST /admin/clock?run=true\|false` | 간다 · 선다 |
| `POST /admin/clock?speed=N` | 초당 10틱의 N배. 1~1000 이고 0 은 쉬지 않는다 |
| `POST /admin/clock?days=N` | N번째로 날이 바뀌는 틱까지 가고 선다. 날은 틱 0 부터 세므로 `--days` 로 끝낸 회차와 같은 틱이다 |

- **언제 미는가만 정한다.** 세웠다 가도, 빨리 돌려도 같은 틱의 세계는 쉬지 않고 돌린 회차와 같다. 그래서 화면에서 하루를 밀고 본 수치가 `--max-speed` 회차의 보고서와 같다.
- 세계의 배속(`--time-scale`)은 바꾸지 못한다. 배속이 다르면 다른 세계다(§10.5).
- 서 있는 동안에도 읽기 질의에 답하고, 헬스와 틱 정지 경보는 그것을 고장으로 세지 않는다.

### 10.13 모델의 제안

`--tier t1` 이나 `all` 을 같이 켜면 세계가 급한 결정을 모델에게 묻는다. 기본(`--no-llm` · `--tier none`)은 끔이고, 그때는 관련 기록이 하나도 생기지 않는다.

```text
경제 마감 → 목표가 막 바뀐 관심 존의 주민 → DecisionOpened(요청, 목표 버전, 기한) ─확정→ 재계획 워커
   → TieredPlanCompiler(예산 · 킬스위치 · 브레이커) → 4단 검증 → 판정 → DecisionClosed(채택 | 까닭) ─확정→ 스텝 경계에서 갈아탄다
```

- **기다리는 동안 주민은 규칙대로 산다.** 틱도 마감도 답을 기다리지 않는다.
- 급한 사람부터, 한꺼번에 8건, 한 사람에 하나까지 묻는다. 기한은 300틱(10Hz 로 30초)이다.
- 제안은 그 주민의 **플랜 하나**다. 값·재고·관계를 바꾸는 제안은 없다. 채택한 플랜의 거래도 남들과 같은 규칙이 판정한다.
- 묻는 길은 개체 재계획이 쓰던 라우터·예산·검증 그대로고 재시도도 한 번이다. 컴파일러가 실패했을 때 대신 채워 주는 이웃 버킷이나 폴백의 플랜은 **제안으로 치지 않는다.**
- **T1 이 있을 때만 켠다.** 개체 요청은 T1 로 가므로 `--tier t2` 에서는 물어볼 곳이 없다. T1 자리에 외부 엔진을 적었으면 그 호출도 일일 캡과 T2 킬스위치를 따른다.
- 프롬프트의 가변부에는 버킷·플래그·아이템 번호와 수량(많은 것부터 12가지)만 실린다. 프리픽스는 그대로다.

| 거절의 까닭 | 언제 |
|---|---|
| `Blocked` · `OverBudget` | 쓸 티어를 킬스위치가 끊었다 · 예산이 없다. 모델을 부르지 않는다 |
| `Unreachable` · `Invalid` | 모델에 닿지 못했다 · 답이 검증을 통과하지 못했다 |
| `Late` | 기한 안에 답이 없었다. 뒤늦게 온 답은 세지만 세계에 아무 일도 하지 않는다 |
| `Stale` · `Gone` | 기다리는 사이에 목표가 바뀌었다 · 주민이 관심 밖으로 나갔다. 멀쩡한 답도 버린다 |

판정은 세계의 역사에 남는다(`DecisionAdopted` · `DecisionRejected`, `what` 은 `request:12/Stale` 꼴). 보고서의 `proposals` 가 합계다. NPC 서버의 결정 기록(`--decisions`)에는 이 요청이 없다 — 거기서는 검증을 통과한 것까지만 알 수 있어 버린 답을 채택했다고 적게 된다.
판정까지 저널에 있으므로 모델 없이 재생해도 같은 세계가 나온다.

### 10.14 존 분할과 소유권 이전

독립 세계 하나를 프로세스 여럿이 나눠 맡는다. 샤드 하나가 프로세스 하나이고 저널 폴더 하나다. 나누는 단위는 존이다.
`--world-peers` 를 주지 않으면 이 절의 어느 것도 켜지지 않고, 저장되는 상태와 해시도 그대로다.

```powershell
npc-server --world … --world-state ./s1 --shard 1 --port 5081 --world-peers 2=http://127.0.0.1:5082
npc-server --world … --world-state ./s2 --shard 2 --port 5082 --world-peers 1=http://127.0.0.1:5081
```

모든 샤드는 규칙 파일 · 마스터데이터 · 인구 · 배속이 같아야 한다. 다르면 세계의 신원이 달라 서로 받지 않는다.

**누가 소유자인가**

- 존마다 소유자는 하나다. 주민은 존과 따로 소유자가 있다 — 서 있는 존을 맡은 샤드다. 소유하지 않은 계정을 고치는 기록은 `WorldState.Apply` 가 던진다.
- **소유권은 저널에만 있다.** 세계를 여는 것은 언제나 샤드 1 이고, 처음에는 모든 존과 재고가 그 샤드의 것이다. 나머지는 빈손으로 시작해 넘겨받아야만 갖는다.
  `--shards` 의 배치 파일은 샤드 1 이 세계를 처음 열 때 한 번 읽는 "나눠 줄 목표" 다. 뒤에 고쳐도 소유권은 바뀌지 않으므로, 샤드마다 다른 파일을 읽어도 소유자가 둘이 되지 않는다.
- 돌고 있는 존은 `POST /admin/world/handoff?zone=&to=&reason=` 로 넘긴다. 지금 형편은 `GET /world/shards` 다.

**이전 하나의 길**

```text
보내는 쪽  걸린 일을 닫는다 → Sent 기록(재고·상태 전부) → 저널에 확정 → 전문으로 부친다 → 받았다는 답이 올 때까지 다시 부친다
받는 쪽                                                      번호 차례로 한 번만 → Received 기록 → 저널에 확정 → 받았다고 답한다
```

- 전문의 짐은 보내는 쪽 저널의 `Sent` 기록 **그대로** 다. 보낼 함을 따로 저장하지 않고 기동할 때 저널에서 다시 만든다.
- 그래서 어느 순간에 끊어도 존과 사람은 정확히 한 곳에 있다 — 어느 샤드이거나, 확정됐지만 아직 안 받은 기록 한 줄이거나. 건너는 동안에는 아무도 그 존을 돌리지 않는다.
- 물건과 돈은 경계 계정 `Away` 로 나가고 `Away` 에서 들어온다. 한 샤드의 규칙은 `보유 = 초기 + 생산 − 소비 − 폐기 − 내보냄` 이고, 모든 샤드의 "내보냄" 을 더하면 건너는 중인 양이다. 읽기 질의는 이 계정을 `away` 로, 주인이 바뀐 존(`OwnerChanged`)을 `zone:<id>` 로 적는다.
- 번호는 상대마다 1 부터 빈틈없이 오른다. 이미 받은 번호는 버리고, 건너뛴 번호는 받지 않는다. 존에는 주인을 바꾼 횟수(존 epoch)도 붙는다.

**소유자가 둘이 되지 않게**

| 무슨 일 | 하는 일 |
|---|---|
| 같은 폴더를 둘이 연다 | 뒤에 온 쪽이 기동하지 못한다 (`world.lock`) |
| 폴더의 사본을 다른 자리에서 띄운다 | 보내는 기록마다 저널 epoch 와 프로세스 표식이 실려 받는 쪽 저널에도 남는다. 상대는 epoch 이 높은 쪽을, 같으면 먼저 받은 쪽을 남기고 다른 쪽을 거절한다. 거절당한 쪽이 스스로 멈춘다 |
| 옛 백업으로 되돌린 폴더를 띄운다 | 상대가 확인한 번호나 그 번호까지의 내용 해시가 이쪽 저널과 다르다. 기록을 잃은 쪽이 멈춘다 |
| 샤드의 폴더를 잃었다 | 빈 폴더는 상대 전부와 인사한 뒤에야 열린다. 상대가 옛 epoch 을 기억하면 열지 않는다 |
| 옛 소유자가 뒤늦게 쓴다 | 원장이 적용하지 않는다. 다른 샤드에는 닿을 길이 없다 |

멈춘 샤드는 원장을 얼리고 경제 명령을 `Rejected` 로 답하고 경보를 낸다. **죽은 샤드의 존을 남이 빼앗는 일은 없다** — 그 폴더를 다시 띄워야 존이 돌아온다. 존을 살리려고 소유자를 둘 만드는 것보다 멈춰 있는 쪽을 고른다.
사본 둘이 **상대와 말하지 않는 동안** 각자 앞서 간 몫은 막지 못한다. 상대와 말이 닿는 순간 한쪽만 남고, 멈춘 쪽이 혼자 앞서 간 몫은 버려진다.

**존을 넘는 이동과 거래**

- 존을 넘는 걸음이 곧 이전이다. 걷는 동안은 떠난 샤드가 맡고, 다른 샤드의 존에 닿으면 가진 것·관계·기억·끼니·기력을 들고 그쪽으로 간다. 떠난 쪽 런타임에서는 `Despawn`, 받은 쪽에서는 그 자리에 `Spawn` 이다.
  그래서 거래와 작업은 언제나 한 샤드 안에서 끝나고, 두 샤드에 걸친 예약은 없다.
- 존을 통째로 넘기면 그 존에 적힌 주민도 간다. 집을 맡은 주민은 집에, 손님은 머무는 존에 적힌다. 넘어간 주민은 집에서 시작한다.
- 운송은 닿은 짐을 내릴 때, 주기 이체는 낼 때 받는 쪽 샤드로 부친다. 받는 쪽만 맡은 길은 재고가 모자라면 주문을 보낸다.
- 다른 샤드의 존에 있는 시장·일터의 값과 재고는 모른다. 닫힌 것과 같다. 먼 존의 거친 갱신도 같아서, 가장 가까운 밭과 시장이 다른 샤드에 있는 존은 그동안 캐지도 팔지도 못한다.
- 모델의 제안(§10.13)을 기다리던 주민이 떠나면 그 요청은 `Gone` 으로 닫는다. 받은 쪽은 필요하면 새로 묻는다.

**하지 않는 것**

- 시계를 맞추지 않는다. 넘기는 상태의 시각은 전부 "지난 시간" 이라 뜻이 유지되지만, 하루 한 번의 이체처럼 틱에 맞춘 일은 그 존을 맡은 샤드의 시계로 센다. 시계가 다른 샤드로 넘긴 직후에는 한 번 겹치거나 빠질 수 있다. 합은 변하지 않는다.
- 원장에 없는 물건(`goods` 에 적지 않은 것)은 따라가지 않는다.
- **플랜의 진행 위치도 따라가지 않는다.** 받은 쪽 런타임은 자기가 기억하는 스텝에서 잇고, 그 스텝의 장소가 지금 자리와 다르면 한 번 거절당한 뒤 다음으로 넘어간다.
  세계는 링크의 게임서버 쪽에 있어 런타임의 상태를 만지지 않는다. 실어 보내려면 계약에 이관 이벤트가 있어야 한다.
  그래서 나눈 세계의 하루는 나누지 않은 세계의 하루와 **같지 않다.** 표본 마을을 농지에서 둘로 나눠 1,000명을 하루 남짓 돌린 한 번의 기록에서
  거절이 4,854 → 7,393건(그 가운데 자리가 아니라는 것이 0 → 2,356건), 채소 생산이 5,633 → 2,200, 빵 소비가 5,281 → 4,356 이었다
  (`docs/measurements/v2/world_shards.json`). **출퇴근이 잦은 존끼리는 같은 샤드에 둔다.**
- 리플레이 일치는 샤드 하나의 저널에서만 성립한다. 전문이 닿는 틱은 망에 달렸다.
- 세계 지시(§10.6)는 모든 샤드에 같이 준다. 맡지 않은 대상에는 아무 일도 하지 않고, 멈춘 표시는 존과 함께 건너간다.
  **건너는 중인 존에 온 지시는 어느 쪽에도 닿지 않는다.** `ForgetResident` 도 그때 건너던 주민이 들고 있던 관계는 지우지 못한다. 건너는 것이 다 닿은 뒤에(`/world/shards` 의 `waiting` 이 0) 한 번 더 준다.

## 11. 시나리오 파일

한 줄에 JSON 객체 하나다. 읽는 코드는 `Npc.MasterData.Scenarios.ScenarioScript` 한 벌이고 게임 대역(`Npc.Sim`)과 채점기(`Npc.WorldSpec`)가 같이 쓴다. **모르는 줄과 모르는 필드는 오류다.** 메모는 이름이 `_` 로 시작하는 필드에 적는다.

| 줄 | 필드 | 뜻 |
|---|---|---|
| `event` | `at_tick` · `zone` · `code` · `target`(KillSwitch) | 게임서버 이벤트를 넣는다. v1 의 형식 그대로다 |
| `sim` | `at_tick` · `until_tick`(이 틱부터 풀린다. 없으면 끝까지) | 게임 대역에게 조건을 건다 |
| `world` | `at_tick` · `target` · `until_tick` | 독립 세계에 지시한다. 이름은 §10.6 |
| `expect` · `expect_not` | `npc` · `from_tick` · `to_tick`(포함) | 회차가 끝난 뒤 기록에서 판정한다 |
| `control` | `negative` | 기대가 **깨져야** 통과인 대조군 |
| `time_scale` | 수 | 이 파일의 틱이 기준으로 삼은 배속. `world test` · `preview` 의 기본 배속이 된다 |

| `sim` | 필드 | 대역의 답 |
|---|---|---|
| `ClosePlace` | `place` | 그곳으로 가는 `MoveTo` 는 `Unreachable`, 그곳에서의 `Interact` 는 `InsufficientResource` |
| `BlockRoute` | `from` · `to` | 두 곳 사이의 `MoveTo` 가 양방향으로 `Unreachable` |
| `FailCommand` | `command` · `reason` · `place`(없어도 된다) | 그 명령이 그 사유로 실패한다. 그 명령이 가질 수 없는 사유는 오류다 |

NPC 서버에는 조건을 알리지 않는다. 계약에 새 이벤트도 없다 — 명령의 결과로만 드러난다. 걸 상대가 우리 쪽 대역뿐이라 실제 게임서버에 붙이는 `--link tcp` 에서 `sim` 줄은 기동 오류(종료 코드 2)다.

| `expect` | 찾는 것 | 더 좁히는 필드 |
|---|---|---|
| `NpcAt` | `NpcArrived` · `NpcSpawned` | `place`(필수) |
| `CommandTo` | NPC 서버가 낸 명령 | `place`(필수) |
| `Event` | 이벤트 | `event`(필수) · `code` · `place`(실패 이벤트는 그 명령의 대상) |
| `Decision` | 결정 기록 | `decision`(필수) · `cause` |

`npc` 는 이름(`blacksmith_02`) · 번호 · 직업 id 다. 장소는 장소 id → 세부 종류(`market_stall`) → 종류(`market`) → 존 id 순으로 찾고, 종류면 해당하는 곳 전부다.

판정은 `Met` · `Broken` · `Unjudged` 다. 회차에 없는 NPC, 회차 끝보다 뒤인 구간, 온전하지 않은 결정 기록은 `Unjudged` 이고 **통과가 아니다.** 기대가 0건이거나 틱·명령이 0건인 회차도 실패다 — 대조군도 같다. 서버가 죽어서 깨진 기대는 채점기가 잡은 것이 아니다.
