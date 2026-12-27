# LlmNpcServer

**게임 속 NPC 수백~수천 명의 다음 행동을 결정하는 .NET 10 엔진입니다.** 예를 들어 위병의 일과에 따라 장터로 이동하라는 명령을 내립니다. 게임이 “길이 막혔다”고 알려 주면 엔진은 현재 플랜의 실패 규칙에 따라 다음 행동을 고릅니다. 실제 이동·충돌·전투 판정은 게임이 맡습니다.

[첫 실행](#첫-실행) · [전체 구조](#전체-구조) · [코드 읽는 순서](#코드-읽는-순서) · [게임에 연결](#게임에-연결) · [문서 지도](#문서-지도)

## 첫 실행

**소스에서 실행**할 때는 .NET 10 SDK를 준비하고 저장소 루트에서 아래 두 줄을 실행합니다. API 키와 별도 게임 서버는 필요 없습니다. 배포 zip을 받았다면 [zip용 실행 방법](QUICKSTART.md)을 따르세요.

```powershell
dotnet build -c Release
dotnet run -c Release --project tools/Npc.Cli -- demo
```

1. 터미널에서 **`지도:` 뒤의 주소**를 엽니다. 기본값은 `http://127.0.0.1:5080/dashboard`이고 포트가 사용 중이면 다른 주소가 출력됩니다.
2. 지도에서 NPC 점 하나를 눌러 현재 행동을 확인합니다. 처음 만든 기본 마을이라면 시작 로그에 `npcs 60`, `link Loopback`, `llm off`가 보입니다. 게임 서버 대역이 결과를 돌려주고 주민은 직업별 기본 일과를 따릅니다.
3. **Ctrl+C**로 종료합니다. `npc-demo/world.json`이 남습니다. 같은 폴더에서 다시 실행하면 기존 마을을 엽니다.

<details>
<summary>대시보드 모양과 첫 실행에서 막히는 곳</summary>

![지도에서 NPC를 선택해 상태를 확인하는 화면. 이 예시는 NPC 100명으로 실행했다.](docs/assets/dashboard_map.png)

이 화면은 100명으로 실행한 예시입니다. 인원수는 세계에 따라 다릅니다.

| 보이는 현상 | 확인할 것 |
|---|---|
| `--project` 경로를 찾지 못함 | 현재 폴더에 `NpcServer.sln`과 `tools/Npc.Cli`가 있는지 확인합니다. |
| 대시보드가 열리지 않음 | 터미널을 열어 둔 채 이번 실행에서 출력된 주소를 사용합니다. 기동 오류는 `npc-demo/state/server.log`에서도 확인합니다. |
| 생성 플랜 0건 | 기본 데모에서는 정상입니다. 직업마다 준비된 일과를 **폴백 플랜**이라고 합니다. |

</details>

**다음 실습**은 [장터를 닫고 두 회차 비교하기](docs/index.html#manual-quickstart)입니다. 지도에서 본 행동이 왜 바뀌었는지 기록으로 확인할 수 있습니다.

## 전체 구조

```mermaid
flowchart LR
    W["world.json<br/>직업 · 장소 · 하루 일과"] -->|빌드| D["실행 데이터"]
    D --> R["NPC 엔진<br/>계획 선택 · 한 단계 실행"]
    R -->|명령 · 장터로 이동| G["게임 서버 또는 대역<br/>이동과 전투 판정"]
    G -->|이벤트 · 도착 또는 실패| R
    L["선택 사항 · LLM<br/>틱 밖에서 계획 제안"] -->|검증을 통과한 계획| R
    R -->|회차를 기록할 때| H["기록 · 비교 · 설명"]
```

- **준비할 때** `world.json`에 직업·장소·행동을 적습니다. 빌드가 실행 데이터를 만듭니다. 행동을 순서대로 묶은 것이 **플랜**, 그 안의 한 동작이 **스텝**입니다.
- **실행할 때** 엔진은 초당 10번 상태를 갱신합니다. 한 번의 갱신을 **틱**이라고 합니다. 이동 명령을 보낸 NPC가 결과를 기다리는 동안 엔진은 다른 NPC의 행동을 계속 처리합니다.
- **LLM을 켰을 때** 새 계획은 틱 밖에서 만들고 검증합니다. 실행 중인 NPC는 교체 가능한 스텝 경계에서 새 계획을 받습니다. 응답이 늦어도 기존 일과를 이어 갑니다.

### 위병 한 명을 따라가 보기

기본 마을의 `normal-day`와 `market-closed`를 비교한 기록입니다. 장터가 닫힌 시점과 위병의 행동이 달라진 시점은 **서로 다릅니다**.

| 틱 | 일어난 일 | 엔진이 알 수 있는 것 |
|---|---|---|
| 30 | 시나리오가 장터를 닫습니다. | 게임 서버 대역의 장소 상태가 바뀝니다. |
| 245 | 위병 `guard_01`이 장터로 이동하려 합니다. | 엔진이 `MoveTo` 명령을 보냈습니다. 도착은 아직 확인되지 않았습니다. |
| 246 | 대역이 `Unreachable`로 응답합니다. | 실패한 이동을 건너뛰고(`Skip`) 다음 행동인 `Observe`를 시작합니다. |
| 247 | 관찰 완료 이벤트가 옵니다. | 관찰은 성공했습니다. 장터에 도착했다는 뜻은 아닙니다. |

[단계별로 보기](docs/index.html#walkthrough) · [실행 기록과 코드 대조하기](docs/book/ch07.html#guard-trace) · [더 큰 구조도](docs/index.html#arch)

## 코드 읽는 순서

처음에는 [NpcServerLoop.cs](src/Npc.Runtime/NpcServerLoop.cs)의 **`RunTick`**을 엽니다. 아래 순서로 호출을 따라가면 위병의 명령과 응답이 어디서 만나는지 볼 수 있습니다.

| 질문 | 열 파일과 찾을 이름 |
|---|---|
| 데모는 어떻게 시작하는가? | [DemoVerb.Run](tools/Npc.Cli/World/DemoVerb.cs) → [RunVerb.Run](tools/Npc.Cli/World/RunVerb.cs) → [LiveRun.RunAsync](src/Npc.WorldSpec/Runs/LiveRun.cs) |
| 한 틱에 무슨 일이 일어나는가? | [NpcServerLoop.cs](src/Npc.Runtime/NpcServerLoop.cs)에서 `DrainEvents` → `RunTick` → `FlushAsync` 순으로 봅니다. |
| 이동 실패를 누구에게 적용하는가? | [EventApplier.cs](src/Npc.Runtime/EventApplier.cs)의 `Apply`와 `FailStep`에서 NPC와 명령의 상관 ID를 확인합니다. |
| 왜 관찰로 넘어갔는가? | [PlanExecutor.cs](src/Npc.Runtime/PlanExecutor.cs)의 `Step` → `ApplyFailPolicy`에서 `Skip`을 따라갑니다. |
| 명령은 어디로 나가는가? | [CommandEmitter.cs](src/Npc.Runtime/CommandEmitter.cs)에서 명령을 만들고 [IGameServerLink](src/Npc.Contracts/IGameServerLink.cs)를 통해 게임으로 보냅니다. |

**멀티스레드가 쓰이는 두 곳**

- **이번 틱의 명령 계산** — [StepWorkers.Flush](src/Npc.Runtime/StepWorkers.cs)는 일이 충분하면 이번 틱의 명령 계산을 나눕니다. 틱 루프가 계산 완료를 기다렸다가 순서대로 반영합니다.
- **개별 NPC의 재계획** — [ReplanWorker](src/Npc.Host/Replan/ReplanWorker.cs)가 새 플랜을 검증해 넘기면 [PlanSwapper](src/Npc.Runtime/PlanSwapper.cs)가 교체 시점을 확인합니다. 틱 루프는 LLM 응답을 기다리지 않습니다. [5장 그림과 워커 실험](docs/book/ch05.html#threads)

## 게임에 연결

| 목적 | 시작점 | 확인할 결과 |
|---|---|---|
| 내 마을을 만들고 수정 | [마을 실습](docs/index.html#manual-quickstart) 또는 [Studio](docs/index.html#npc_studio_manual) | 검증을 통과하고 예상과 실제 행동을 비교할 수 있습니다. |
| C# 게임 안에서 실행 | `dotnet run -c Release --project samples/embedded_game` · [예제](samples/embedded_game/README.md) | 게임 루프가 틱을 보내고 받은 명령의 결과를 돌려줍니다. |
| 별도 게임 서버와 연결 | `npc world export-link <세계 폴더>` · [연동 순서](docs/index.html#manual-developer) | 게임이 명령을 받고 성공·실패 이벤트를 같은 상관 ID로 회신합니다. |
| LLM으로 일과 생성 | [엔진 연결과 비용 제한](docs/index.html#manual-llm) · [플랜 검수](docs/index.html#recipe-prebake-and-review) | 생성한 플랜이 검증을 통과했는지 확인합니다. 외부 호출은 비용이 발생할 수 있습니다. |

문서의 `npc`는 CLI 실행 파일입니다. 소스에서는 `npc world …`를 `dotnet run -c Release --project tools/Npc.Cli -- world …`로 바꿉니다. 전체 명령은 `dotnet run -c Release --project tools/Npc.Cli -- --help`로 확인합니다.

콘텐츠 편집기는 `dotnet run --project tools/Npc.Studio -- --world npc-demo`로 엽니다. [호스트 옵션](docs/index.html#manual-host-options) · [배포 예제](deploy/compose.yaml) · [기존 v1 프로젝트 이전](docs/index.html#manual-migration)

## 우리 게임에 맞는가

| 맞는 경우 | 맞지 않는 경우 |
|---|---|
| NPC가 수백~수천 명이고, 같은 상황의 행동을 재사용할 수 있다 | NPC마다 사람이 지정한 장면을 정확히 재생해야 한다 |
| 게임이 위치·시간·행동 결과를 이벤트로 알려 줄 수 있다 | 게임이 행동의 결과를 돌려줄 수 없다 |
| 콘텐츠 팀이 직업·장소·아이템·폴백을 데이터로 관리한다 | NPC 이동 경로·충돌·전투 판정까지 이 서버에 맡겨야 한다 |

게임 서버가 이동·인벤토리·전투의 최종 상태를 관리합니다. [개념 지도](docs/index.html#manual-concepts)에서 엔진과 게임 사이에 오가는 데이터를, [도입 가이드](docs/index.html#manual-adoption--구현-기능-개요)에서 담당자별 준비 사항을 확인하세요.

| 구성 요소 | 지원 플랫폼 |
|---|---|
| 서버·CLI·Studio·적합성 검사·테스트 게임 서버 | Windows·Linux, macOS는 빌드 가능하나 실행 미검증 |
| WinForms 테스트 뷰어 | Windows 전용 |

<details>
<summary>프로젝트 개요 그림</summary>

![NPC 서버 개요](docs/assets/01-what-is-llmnpcserver.png)

</details>

## 실측 한눈에

아래는 별도 성능 시험과 플랜 생성 실험에서 얻은 값입니다. 위에서 실행한 60명 마을은 LLM 호출 없이 직업별 기본 일과를 사용합니다.

| 항목 | 확인된 값 |
|---|---|
| NPC 5,000명 틱 처리 | p99 0.291ms, 틱당 할당 0B (2026-09-24 재측정) |
| LLM 연결 전면 차단 | 기본 행동으로 회차 완주 |
| 100명 데모 팩 | 생성 242건 + 고정 19건, 1,312틱 시점 버킷 캐시 적중률 98.14% |
| 상황 플랜 생성 비용 | 2,880건 과거 회차 $5.12, 100명 데모 팩 $0.347 (워밍업 포함) |

데모 팩에서 평소에 도달하는 상황 264개 중 17개는 플랜 생성 검증을 통과하지 못해 기본 일과를 사용합니다. 비용은 해당 회차의 값입니다. [측정 조건과 한계](docs/index.html#reference_metrics)를 확인한 뒤 실제 게임에서 다시 측정하세요.

## 현재 상태와 한계

이 프로젝트는 기술 검증 단계입니다. 게임 서버 대역과 [Python 최소 서버](samples/python_gs/README.md)를 이용해 연결과 응답 규약을 시험할 수 있습니다.

- 실제 게임의 경로 탐색, 플레이어 근접 판정, 전투 판정은 게임에서 구현해야 합니다.
- 독립 세계(`--world`)는 여러 프로세스가 존을 나눠 맡고 넘길 수 있습니다. 서로 다른 기계에서의 실행과 실제 게임 서버에 붙인 샤드 간 존 이전은 검증이 남아 있습니다.
- 법무 검토와 블라인드 품질 평가는 완료되지 않았습니다. [미측정·미구현 항목](docs/index.html#reference_metrics-open)에서 전체 목록을 확인하세요.

## 문서 지도

HTML의 그림과 실습 버튼을 사용하려면 내려받은 저장소의 `docs/index.html`을 브라우저에서 여세요. 별도 웹 서버는 필요 없습니다.

[개발·운영 문서 목차](docs/index.html#manual-readme)에서 세계 제작, 게임 연동, LLM 설정, 보안과 라이선스 문서를 작업별로 찾을 수 있습니다.

| 읽는 사람 | 문서 |
|---|---|
| 처음 보는 사람 | [개념 지도](docs/index.html#manual-concepts), [빠른 시작](docs/index.html#manual-quickstart), [도입 가이드](docs/index.html#manual-adoption), [FAQ](docs/index.html#FAQ) |
| 콘텐츠 담당 | [Studio 설명서](docs/index.html#npc_studio_manual), [실습서](docs/index.html#tutorial) |
| 게임 담당 | [게임에 붙이기](docs/index.html#manual-developer), [연동 계약](docs/index.html#reference_link), [SDK 없는 파이썬 예제](samples/python_gs/README.md) |
| LLM 담당 | [엔진 연결](docs/index.html#manual-llm), [플랜 검증](docs/index.html#manual-validation) |
| 운영 담당 | [배포하고 운영하기](docs/index.html#manual-operations), [문서 허브](docs/index.html), [보안](docs/index.html#manual-secrets) |
| 코드 기여자 | [기여 안내](CONTRIBUTING.md), [작업 규칙](AGENTS.md), [작업별 파일 표](docs/index.html#manual-context) |
| 코드를 이해하려는 사람 | [코드 안내서](docs/book/index.html), [멀티스레드 구조](docs/book/ch05.html#threads), [기동 흐름](docs/index.html#startup_flow) |
| 연동을 시험하는 사람 | [테스트 베드](docs/testbed_guide.html), [이기종 와이어 구현](docs/schema/wire/) |
| 개발 에이전트 | [작업 규칙](AGENTS.md), [온보딩 팩](docs/index.html#manual-skill), [관리 API 명세](docs/openapi.json) |

## 라이선스

저장소 코드는 [MIT 라이선스](LICENSE)로 배포합니다. dotLLM은 GPLv3 별도 프로그램이므로 이 저장소와 배포 zip에 포함하지 않습니다. 모델을 연결할 때는 [모델별 약관](docs/index.html#manual-models)을 확인하세요.
