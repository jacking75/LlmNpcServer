# 배포하고 운영하기

어느 모양으로 돌리든 세계는 같은 폴더다. 이 문서는 무엇을 옮기고, 무엇을 지키고, 무엇에 돈이 들고, **무엇을 아직 모르는지**를 적는다.

## 세 가지 모양

| 모양 | 프로세스 | 지킬 상태 | 바깥에 여는 것 |
|---|---|---|---|
| 게임 안(`Npc.Sdk`) | 게임 하나 | 게임이 갖는다. SDK 는 저장하지 않는다 | 없다 |
| 게임서버 옆(`npc-server` + 링크) | 게임서버와 NPC 서버 | NPC 서버의 스냅숏(`--snapshot-dir`) | 게임서버 쪽 링크 포트, NPC 서버의 관리 포트 |
| 독립 세계(`npc-server --world`) | NPC 서버 하나 | 저널과 스냅숏(`--world-state`) | 관리 포트 |

## 세계를 옮긴다

```powershell
npc world build MyVillage
npc world test MyVillage                                  # 옮기기 전에 시나리오로 확인한다
npc world pack MyVillage --out MyVillage.npcworld
npc world unpack MyVillage.npcworld D:\worlds\MyVillage   # 옮긴 기계에서
```

- 묶음에는 원천 · 번호 잠금 · 생성물 · 시나리오 · 플랜 · `extra/` 만 들어간다. 회차 기록, 운영 상태, 링크 설정은 들어가지 않는다.
- 게임의 자기 파일은 `extra/` 에 둔다. 엔진은 나르기만 한다.
- 묶음의 해시는 깨진 것을 잡는다. **누가 만들었는지는 모른다.** 받은 곳을 믿을 수 있을 때만 푼다. 형식은 [DESIGN §3.1](DESIGN.md).
- 세계를 바꿔 다시 올리면 `npc world diff` 가 무엇이 무효가 되는지 먼저 말해 준다. 독립 세계는 정의가 바뀌면 옛 저널 위에서 뜨지 않는다. 새 상태 폴더를 준다.

## 서비스로 띄운다

| 할 일 | 방법 |
|---|---|
| 끝나지 않게 돌리고 서비스 규칙을 켠다 | `--profile service` |
| 게임서버를 확인한다 | 양쪽 환경변수 `NPC_LINK_SECRET`(hex 64자). `service` 프로파일은 인증 없는 상대를 거절하고 TLS 로 붙는다 |
| 관리 화면을 밖에서 본다 | `NPC_ADMIN_TOKEN` 을 두고 `--bind 0.0.0.0`. 토큰이 없으면 뜨지 않는다. 앞단에 TLS 를 끝내는 프록시를 둔다 |
| 살아 있는지 본다 | `/healthz/live` · `/healthz/ready` · `/healthz/startup`, 수치는 `/metrics/prometheus` |
| 컨테이너 | `deploy/Dockerfile` · `deploy/compose.yaml` · `deploy/k8s/` |

옵션 전체는 [옵션 표](../host_options.md), 비밀의 목록과 바꾸는 법은 [시크릿](../security/secrets.md)에 있다. Studio 와 MCP 는 편집 도구다. 운영 서버에 띄우지 않는다.

## 독립 세계의 저장

- 상태 폴더는 한 프로세스만 연다. 두 번째는 뜨지 않는다.
- **저널은 지워지지 않고 계속 자란다.** 표본 마을 1,000명이 게임 하루에 약 2.8 MB 였다. 디스크 여유를 경보로 건다.
- 백업은 서버를 멈춘 뒤 폴더를 통째로 복사한다. 돌고 있는 폴더의 복사는 시험하지 않았다.
- 디스크가 고장나면 거래와 생산이 전부 거절되고 경보가 한 번 난다. 고치고 다시 띄우면 확정된 곳부터 잇는다.
- 저널 중간이 망가지면 뜨지 않는다. 백업에서 되돌린다. 고장마다 하는 일은 [저장소](WORLD_STORAGE.md) §4.

## 몇 명까지

프로세스 하나를 10Hz 로 72초(1200배속, 게임 하루) 돌린 값이다. LLM 은 껐고 조건마다 한 번뿐이다. 조건과 나머지 수치는 [성능·한계 레퍼런스](../reference_metrics.html) §15 에 있다.

| 주민 | 스폰된 사람 | NPC 틱 p99 | 세계 갱신 p99 / 최대 | 100ms 넘게 늦은 틱 | 최대 메모리 |
|---|---|---|---|---|---|
| 1만, 먼 마을은 거칠게 셈 | 2,000 | 0.71ms | 8.0 / 68.0ms | 0 | 206MB |
| 1만, 전원 | 10,000 | 2.77ms | 12.8 / 26.0ms | 0 | 217MB |
| 5만, 먼 마을은 거칠게 셈 | 2,000 | 6.20ms | 22.9 / 54.3ms | 1 | 421MB |
| 5만, 전원 | 50,000 | 13.1ms | 56.6 / 255.9ms | 6 | 453MB |

- 네 회차 모두 재고 · 인구 · 통화의 합이 맞았고 유실이 없었다. **5만 명이 오래 버티는지는 모른다.**
- 20ms 예산을 넘긴 틱이 1만 전원에서 1건, 5만의 두 회차에서 3건씩 있었다. 까닭은 가르지 못했다.
- 5만 명을 전부 스폰하면 세계 갱신이 틱 간격 100ms 를 넘을 때가 있다. 먼 마을을 거칠게 셈하는 등급(`economy.fidelity`)을 켠다.
- 거칠게 셈하는 마을은 거두고 팔고 먹기만 한다. **빵을 굽지 않는다.** 가벼워진 것이 전부 효율은 아니다.

## 돈

| 무엇 | 비용 |
|---|---|
| 만들기 · 예상 · 돌려 보기 · 견주기 · 설명 · 독립 세계 | **0.** LLM 을 부르지 않는다 |
| 플랜을 미리 굽기 | 예제 마을 2,880건에 $5.12 였다. `npc world build` 가 내 세계의 건수와 어림값을 보여 준다. 보장이 아니다 |
| 돌면서 LLM 부르기 | `--tier` 를 줄 때만. 하루 토큰 상한을 넘으면 낮은 단으로 내리고, 그다음 거절한다. `--billing-cap-usd` 로 금액 상한을 더한다 |

v2 를 만들면서 유료 호출은 하지 않았다. 위 금액은 v1 에서 잰 것이다.

## 숫자는 어디서 왔나

말한 숫자마다 원자료가 있다. 없으면 숫자를 적지 않는다.

| 말한 것 | 원자료 | 다시 재는 법 |
|---|---|---|
| 5,000 NPC 의 틱 p99, v1 과의 비 | `docs/measurements/v2/tick5000.csv` | `baseline.json` 의 인자로 두 실행 파일을 번갈아 돌린다 |
| SDK 가 게임 스레드에 쓰는 시간 | `docs/measurements/v2/embedded_tick.csv` | `EmbeddedLoadTests` (`Load`) |
| 주민 1만과 5만의 회차 | `docs/measurements/v2/world_scale/` | `WorldScaleLoadTests` (`Load`) |
| 독립 세계의 경제가 NPC 틱에 주는 영향 | `docs/measurements/v2/world_cost.csv` | `WorldCostLoadTests` (`Load`) |
| 저널의 확정 시간과 크기 | `docs/measurements/v2/world_storage.csv` | `WorldStorageLoadTests` |
| Python SDK 의 연동 회차 | `docs/measurements/v2/sidecar_python.json` | [samples/sidecar_python](../../samples/sidecar_python/README.md) |
| 플랜 굽기의 비용 | [성능·한계 레퍼런스](../reference_metrics.html) §06 | 유료다. 예산을 정하고 한다 |
| 처음 쓰는 사람의 시간 | `docs/measurements/v2/usability.csv` | 사람 회차는 **미실시** (V2-901) |

원자료는 새 조건으로 덮어쓰지 않는다. 같은 파일에 견줄 수 있는 줄을 더하거나 새 파일로 남기고, 기계와 빌드를 같이 적는다.

## 모르는 것

여기 있는 것은 통과로 세지 않는다. 번호는 계획 문서의 후순위 태스크다.

| 모르는 것 | 태스크 |
|---|---|
| 처음 보는 사람이 v1 보다 빨리 시작하는가 | V2-901 |
| 깨끗한 Linux 기계와 SDK 없는 Windows 에서 처음부터 끝까지 | V2-903 |
| MSVC · g++ 로 지은 C++ SDK | V2-904 |
| 독립 세계를 한 시간, 하루 동안 돌렸을 때 | V2-906 |
| v2 경로에서 유료 LLM 의 실제 비용과 품질 | V2-907 |
| 5만 명을 한 시간 넘게, 플레이어가 한곳에 몰린 채로 돌렸을 때 | V2-604 · V2-909. 하지 않기로 했다 |
| 서로 다른 기계 사이의 존 이전과 장애 | V2-908. 하지 않기로 했다 |
| 침투 시험, 외부 보안 검토, 법무 검토 | [위협 모델](../security/threat_model.md) §5 · §8 |
| 전원이 나갔을 때의 저널 | [저장소](WORLD_STORAGE.md) §4 |
