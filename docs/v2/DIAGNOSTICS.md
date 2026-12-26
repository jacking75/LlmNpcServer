# 세계 선언 진단 사전

> **이 파일은 생성물이다.** 손으로 고치지 않는다 — `npc world codes --out docs/v2/DIAGNOSTICS.md` 가 다시 만든다.
> 원천은 `src/Npc.WorldSpec/Diagnostics/DiagnosticCatalog.cs` 다.

`npc world` 명령이 내는 `code` 로 여기를 찾아 **무엇을 하면 되는지**를 읽는다. 같은 힌트가 `--json` 의 `diagnostics[].hint` 에 실린다.
`related` 의 `V…` 코드는 `docs/llm/VALIDATION.md` 의 마스터데이터 검증 코드다.

## 실행 · 산출물 (W6xx)

| 코드 | 언제 | 무엇을 하면 되는가 | 관련 |
|---|---|---|---|
| `W601` | NPC 서버 실행 파일을 찾지 못했다 | `--server <경로>` 나 환경변수 `NPC_SERVER` 로 `npc-server` 실행 파일을 가리킨다. 배포 zip 이면 `bin/cli` 와 `bin/host` 를 같은 폴더 아래에 둔다. 저장소라면 `dotnet build -c Release` 를 먼저 한다. | `docs/v2/DESIGN.md` |
| `W602` | 파일이나 폴더를 읽고 쓰지 못했다 | 경로가 맞는지, 다른 프로그램이 파일을 잡고 있지 않은지 본다. | — |

## 컴파일러 결함 (W9xx)

| 코드 | 언제 | 무엇을 하면 되는가 | 관련 |
|---|---|---|---|
| `W900` | 예상하지 못한 오류로 멈췄다 | 선언을 고쳐서 풀 문제가 아니다. 이 메시지와 `world.json` 을 붙여 버그로 알린다. | — |

