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
  .npc/generated/masterdata/    v1 형식 생성물
  .npc/generated/planstore/     있을 때만
  state/                        운영 상태 (커밋하지 않는다)
    server.log                  `world run` 이 띄운 서버의 출력
    server.json                 돌고 있는 서버의 주소 (`npc.world.server/1`). 끝나면 지운다
  reports/<이름>/               회차 폴더, 아래 §4
```

v1 에서 들여온 세계는 원천이 `masterdata/` 다. `world.json` 에 `"import": { "kind": "v1", "masterdata": "masterdata", "planstore": "planstore" }` 만 적고, 생성물 폴더를 만들지 않는다.

NPC 의 사람용 이름은 `<직업 id>_<두 자리 순번>` 이다(`blacksmith_02`). 순번은 그 직업 안에서 인스턴스 id 오름차순이고 1 부터다. NPC 를 받는 명령은 이 이름과 숫자 id 를 다 받는다.

## 3. 생성물 manifest

`Npc.WorldSpec` 이 쓰고 `Npc.Hosting` · `Npc.Sdk` 가 읽는다. 경로는 manifest 가 있는 폴더 기준이다. 시각을 적지 않는다.

```json
{
  "schema": "npc.world.manifest/1",
  "worldId": "my-village",
  "sourceSha256": "world.json 의 SHA-256",
  "lockSha256": "…",
  "compilerVersion": 1,
  "seed": 42, "timeScale": 60, "initialHour": 7, "npcs": 60,
  "masterdata": "masterdata", "planstore": null,
  "structuralHash": "…", "contentHash": "…",
  "plans": { "pinned": 0, "generated": 0, "fallback": 3 },
  "artifacts": { "actions.json": "sha256…" }
}
```

`sourceSha256` 이 지금 `world.json` 과 다르면 낡은 생성물이다. 읽는 쪽은 `npc world build` 를 하라고 말하고 멈춘다. `artifacts` 의 이름은 `masterdata` 폴더 기준이고 값은 파일 바이트의 SHA-256 이다. `plans.generated` 는 지금 `contentHash` 로 구운 플랜만 센다.

빌드는 임시 폴더에서 전부 만들어 검증한 뒤에 반영한다. 순서는 잠금 → manifest 치우기 → 바뀐 파일 → manifest 다. 반영하다 죽으면 manifest 가 없으므로 읽는 쪽이 멈춘다. `planstore/` 는 건드리지 않는다.

## 4. 회차 폴더

`world preview` · `test` · `run --report` 가 같은 모양을 남기고 `compare` · `explain` · `replay` 가 읽는다.

| 파일 | 내용 | 쓰는 쪽 |
|---|---|---|
| `run.json` | `npc.world.run/1` — 세계·콘텐츠 해시, 프리픽스, seed, NPC 수, 틱 수, 배속, 시나리오, 종료 코드, `resultHash`(= `link.jsonl` 의 SHA-256) | `Npc.WorldSpec` |
| `link.jsonl` | 이벤트와 명령 기록 (`--link record --trace`) | 호스트 |
| `decisions.jsonl` | 결정 기록 (`--decisions <경로>`) | 호스트 |
| `summary.json` | 회차 요약 수치 (`--report <경로>`) | 호스트 |
| `server.log` | 호스트 표준출력 | `Npc.WorldSpec` |

## 5. 실행 주체 (결정 D4)

`npc` 와 Studio 는 틱 루프를 돌리지 않고 `npc-server` 프로세스를 띄운다. 찾는 순서는 `--server <경로>` → 환경변수 `NPC_SERVER` → 실행 파일 기준 `../host/npc-server` → 저장소 빌드 산출물(`src/Npc.Host/bin/…`)이다. 못 찾으면 찾아본 자리를 전부 말한다.

띄울 때 환경변수 `NPCSERVER_SUPERVISED=1` 을 준다. 그러면 서버는 출력을 UTF-8 로 내고, **표준입력이 닫히면 드레인하고 끝난다.** 콘솔이 없는 곳에서는 Ctrl+C 가 자식에게 가지 않고, 띄운 쪽이 강제로 죽으면 주인 없는 서버가 포트를 잡고 남기 때문이다. `server.json` 은 강제 종료 뒤에 남을 수 있으므로 읽는 쪽은 `/status` 로 물어 콘텐츠 해시가 이 세계의 것인지 본다.

`world run` 은 선언이 바뀌었으면 먼저 빌드하고, 게임 쪽은 대역(루프백)이 맡는다. 대역은 늘 처음부터 시작하므로 상태를 복원하지 않는다. 지도를 띄우면 멈출 때까지, `--no-dashboard` 면 게임 하루만 돈다. `--` 뒤의 인자는 서버에 그대로 간다.

## 6. 진단과 기계 출력

진단 한 건은 `code` · `severity` · `pointer` · `message` · `hint` · `related` 다. `--json` 이면 표준출력에 봉투 하나만 낸다: `{ "schema": "npc.world.<명령>/1", "ok": bool, "diagnostics": [], … }`. 사람용 문장은 표준오류로 간다. 종료 코드는 0(성공) · 1(검사 실패) · 2(인자 오류)다.

코드 구간은 `W1xx` 구문 · `W2xx` 참조 · `W3xx` v1 의 선 · `W4xx` 의미 · `W5xx` 미지원 · `W6xx` 실행·산출물(서버를 못 찾음, 낡은 생성물, 회차 실패) · `W9xx` 컴파일러 결함이다. 사전의 원천은 `src/Npc.WorldSpec/Diagnostics/DiagnosticCatalog.cs` 이고 문서 `docs/v2/DIAGNOSTICS.md` 는 `npc world codes --out` 이 만드는 생성물이다. `npc world` 의 하위 명령은 `tools/Npc.Cli/World/WorldCommand.cs` 의 표 한 줄로 더한다.

## 7. 결정 기록 (결정 D5)

틱 루프는 고정 크기 구조체 링에 종류 · NPC · 틱 · 플랜 · 원인 코드 · 상관 ID 만 적고, 호스트가 루프 밖에서 비운다. 링이 없으면(기본) 비용이 0 이고, 있어도 `bytesPerTick` 은 0 이다. 링이 넘치면 덮어쓰고 **몇 건을 잃었는지** 기록에 남긴다.

`decisions.jsonl` 은 한 줄에 하나다. 첫 줄은 회차 조건(`schema: npc.world.decisions/1` · `contentHash` · `seed` · `npcs` · `timeScale`), 마지막 줄은 `{"end":true,"written":…,"lost":…,"worker":…}` 다. **마지막 줄이 없으면 끝까지 쓰지 못한 기록이다.**

| 필드 | 뜻 |
|---|---|
| `id` · `parent` | 순증 번호와 이 결정을 부른 결정. 같은 입력이면 같은 번호다 |
| `tick` · `npc` | 틱과 전역 NPC id |
| `kind` | `PlanSwap` · `BucketChange` · `Interrupt` · `StepFailed` · `StepTimeout` · `FailPolicy` · `ReplanRequested` |
| `cause` | `Startup` · `Spawned` · `BucketChange` · `Replan` · `StepFailed` · `PlanReclaimed` · `TimeOfDay` · `ZoneState` · `Weather` · `Event` · `NoResponse` · `Deviation` · `Interrupt` · `Unknown`(모름) |
| `sequence` | 원인 이벤트의 시퀀스. 이벤트가 원인일 때만 있다 |
| `correlation` | 관련 명령. `PlanSwap` · `FailPolicy` 는 다음에 발급될 번호라 이 값 이상인 그 NPC 의 첫 명령이 결과다 |
| `plan` · `previousPlan` · `goal` · `origin` · `planVersion` · `bucket` | 결정한 뒤의 플랜과 그 전 플랜 |
| `step` · `action` | 이어서 할(실패면 실패한, 인터럽트면 강제한) 스텝과 행동 |
| `event` · `rule` · `reason` · `policy` | 인터럽트의 이벤트와 규칙 · 실패 사유 · 실패 정책 |
| `flags` | 결정한 순간의 월드 플래그 |

재계획 워커의 채택·거절(`PlanAccepted` · `PlanRejected`)은 `id` 대신 `worker` 번호를 쓴다. 스레드 순서에 따라 달라지는 줄이라 결정 번호와 섞지 않는다.

`summary.json`(`npc.world.summary/1`)은 `conditions` · `counts` · `timing` · `decisions` · `verdict` 다. 같은 입력이면 같은 것은 `counts` 까지이고, `timing` 은 실행마다 다르다.

설명의 `certainty` 는 `confirmed` · `assumed` · `unsupported` · `unknown` 넷이다. 퍼센트를 쓰지 않는다. 런타임은 행동 후보를 견주지 않으므로 `candidates` 에는 항상 `"basis": "definition"` 이 붙는다.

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

표면은 V2-206 에서 스냅숏으로 고정한다. 내부 플랜·배열 첨자·`RunTick` 은 드러내지 않는다.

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
