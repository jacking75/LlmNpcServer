# LlmNpcServer

![NPC 서버 개요](docs/infographics/01-what-is-llmnpcserver.png)

게임 속 NPC 수백~수천 명의 하루를 결정하는 .NET 10 엔진이다. 세계를 파일 하나(`world.json`)로 정의하고, 예상을 보고, 돌려 보고, 왜 그랬는지 읽는다. 게임 서버 옆의 별도 서버로 쓰거나 C# 게임 안에 넣는다. LLM 없이도 돌고, 켜도 연결이 끊기면 기본 행동으로 계속 실행한다.

## 우리 게임에 맞는가

| 맞는 경우 | 맞지 않는 경우 |
|---|---|
| NPC가 수백~수천 명이고, 같은 상황의 행동을 재사용할 수 있다 | NPC마다 사람이 지정한 장면을 정확히 재생해야 한다 |
| 게임이 위치·시간·행동 결과를 이벤트로 알려 줄 수 있다 | 게임이 행동의 결과를 돌려줄 수 없다 |
| 콘텐츠 팀이 직업·장소·아이템·폴백을 데이터로 관리한다 | NPC 이동 경로·충돌·전투 판정까지 이 서버에 맡겨야 한다 |

게임 서버가 이동·인벤토리·전투의 최종 상태를 소유한다. 이 엔진은 행동을 결정하고 명령 결과를 기다린다. 알아야 할 다섯 가지는 [개념 지도](docs/v2/CONCEPTS.md) 한 장에 있다. [도입 판단과 역할별 절차](docs/ADOPTION.md)에 연결 순서가 있다.
기능별 설명은 [구현 기능 개요](docs/feature_overview.md)에 있다.

| 구성 요소 | 지원 플랫폼 |
|---|---|
| 서버·CLI·Studio·적합성 검사·테스트 게임 서버 | Windows·Linux, macOS는 빌드 가능하나 실행 미검증 |
| WinForms 테스트 뷰어 | Windows 전용 |

## 실측 한눈에

| 항목 | 확인된 값 |
|---|---|
| NPC 5,000명 틱 처리 | p99 0.291ms, 틱당 할당 0B (2026-09-24 재측정) |
| LLM 연결 전면 차단 | 기본 행동으로 회차 완주 |
| 첫 실행 데모 플랜 | 생성 242건 + 고정 19건, 100 NPC 회차 1,312틱 시점 버킷 캐시 적중률 98.14% |
| 상황 플랜 생성 비용 | 2,880건 과거 회차 $5.12, 이번 데모 팩 $0.347 (워밍업 포함) |

측정 조건과 미측정 항목은 [성능·한계 레퍼런스](docs/reference_metrics.html)에 있다. 데모 팩의 평시 도달 집합 264개 중 17개는 생성 검증에 계속 실패해 기본 행동으로 해소된다. 비용은 해당 회차의 값이며 다른 세계에 그대로 적용되지 않는다.

## 5분 체험

.NET 10 SDK를 설치하고 저장소 루트에서 실행한다. 준비된 마을이 바로 돌고 지도 주소가 나온다. 외부 LLM 비용은 발생하지 않는다. 배포 zip에서는 `npc demo` 한 줄이고 SDK가 필요 없다 — [zip 빠른 시작](QUICKSTART.md).

```powershell
dotnet build -c Release
dotnet run -c Release --project tools/Npc.Cli -- demo
```

내 마을은 이렇게 만든다. 고칠 파일은 `MyVillage/world.json` 하나다. 전체 흐름은 [빠른 시작](docs/v2/QUICKSTART.md)에 있다.

```powershell
dotnet run -c Release --project tools/Npc.Cli -- world init MyVillage
dotnet run -c Release --project tools/Npc.Cli -- world build MyVillage
dotnet run -c Release --project tools/Npc.Cli -- world run MyVillage
```

실행 중 [대시보드](http://127.0.0.1:5080/dashboard)의 지도에서 NPC 점을 누르면 상태와 추적을 볼 수 있다.

![100 NPC가 표시된 대시보드 지도](docs/img/dashboard_map.png)

콘텐츠 편집 화면은 `dotnet run --project tools/Npc.Studio`로 연다. 새 세계를 만들려면 `-- --world <폴더>`를 붙인다 — 시작 화면에서 마을을 만들고 고치고 돌려 본다. 전체 옵션은 [호스트 옵션 표](docs/host_options.md), 명령은 `dotnet run --project tools/Npc.Cli -- --help`에서 확인한다.

## 내 게임으로 옮기는 경로

| 담당 | 시작 명령 또는 예제 | 다음 문서 |
|---|---|---|
| 콘텐츠 | `dotnet run --project tools/Npc.Cli -- world init <새 폴더>` | [빠른 시작](docs/v2/QUICKSTART.md), [Studio 설명서](docs/npc_studio_manual.html) |
| C# 게임 (서버 없이) | `dotnet run -c Release --project samples/embedded_game` | [게임 안에서 NPC 돌리기](samples/embedded_game/README.md) |
| 게임 서버 (C#·Python·C++) | `npc world export-link <세계 폴더>` | [게임에 붙이기](docs/v2/DEVELOPER.md), [연동 계약](docs/reference_link.html) |
| LLM | OpenAI 키·Ollama·LM Studio 중 하나 선택 | [엔진 연결](docs/llm/README.md), [시크릿](docs/security/secrets.md) |
| 운영 | `deploy/compose.yaml` 또는 `deploy/k8s/` | [도입 가이드](docs/ADOPTION.md), [관측·한계](docs/reference_metrics.html) |

v1 사용자는 `masterdata/`와 옵션을 그대로 쓴다 — [v1에서 v2로](docs/v2/MIGRATION.md). 게임 서버 연동 번들에는 계약 해시·로스터·POI·명령별 응답 규약이 들어 있다. 런타임 LLM과 개발 에이전트의 설정은 [LLM 안내](docs/llm/README.md)에서 구분한다.

## 현재 상태와 한계

기술 검증 구현체다. 게임 서버 대역과 파이썬 최소 서버를 통한 연결·적합성 검사는 가능하다. 실제 게임 서버의 경로 탐색, 플레이어 근접 판정, 전투 판정은 게임 쪽 구현이 필요하다. 법무 검토, 게임 서버에 붙인 샤드 사이의 존 간 이동(샤딩 2단계), 블라인드 품질 평가는 완료되지 않았다. 독립 세계(`--world`)는 여러 프로세스가 존을 나눠 맡고 넘길 수 있지만 다른 기계 사이에서는 시험하지 않았다. 미측정 성능은 통과로 표기하지 않는다. 전체 목록은 [레퍼런스 §14](docs/reference_metrics.html)에 있다.

## 문서 지도

| 읽는 사람 | 문서 |
|---|---|
| 처음 보는 사람 | [개념 지도](docs/v2/CONCEPTS.md), [빠른 시작](docs/v2/QUICKSTART.md), [도입 가이드](docs/ADOPTION.md), [FAQ](docs/FAQ.html) |
| 콘텐츠 담당 | [Studio 설명서](docs/npc_studio_manual.html), [실습서](docs/tutorial/index.html) |
| 게임 담당 | [게임에 붙이기](docs/v2/DEVELOPER.md), [연동 계약](docs/reference_link.html), [SDK 없는 파이썬 예제](samples/python_gs/README.md) |
| LLM 담당 | [엔진 연결](docs/llm/README.md), [플랜 검증](docs/llm/VALIDATION.md) |
| 운영 담당 | [배포하고 운영하기](docs/v2/OPERATIONS.md), [문서 허브](docs/index.html), [보안](docs/security/secrets.md) |
| 코드 기여자 | [기여 안내](CONTRIBUTING.md), [작업 규칙](AGENTS.md), [작업별 파일 표](docs/llm/CONTEXT.md) |
| 코드를 이해하려는 사람 | [코드 안내서](docs/book/index.html), [기동 흐름](docs/startup_flow.html) |
| 연동을 시험하는 사람 | [테스트 베드](docs/testbed_guide.html), [이기종 와이어 구현](docs/wire/) |
| 개발 에이전트 | [작업 규칙](AGENTS.md), [온보딩 팩](docs/llm/SKILL.md), [관리 API 명세](docs/openapi.json) |

## 라이선스

저장소 코드는 [MIT 라이선스](LICENSE)로 배포한다. dotLLM은 GPLv3 별도 프로그램이므로 이 저장소와 배포 zip에 포함하지 않는다. 모델을 연결할 때는 [모델별 약관](docs/legal/models.md)을 확인한다.
