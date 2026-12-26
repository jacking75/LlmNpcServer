# v1 호환의 증거

"v1 회귀 없음" 은 아래가 전부 통과한다는 뜻이다 (V2-003). 새 테스트를 늘리는 대신 이미 있는 것을 정의로 삼는다.

| 지키는 것 | 테스트 | 카테고리 |
|---|---|---|
| 계약 N1~N8, 계약 ↔ 와이어 드리프트 | `Contracts/` 전부 | `Contracts` |
| 와이어 v1 동결·v2 배치, 골든 벡터 | `Wire/` 전부 | `Wire` |
| 리플레이 바이트 일치, 두 기록의 일치 | `Determinism/ReplayTests` | `Determinism` |
| 틱당 할당 0 | `Runtime/TickAllocationTests` | (항상) |
| `Resolve` 가 null 을 주지 않음, 폴백 완주 | `Planning/PlanStoreTests` · `Scenarios/BlackoutTests` | (항상) |
| 인터럽트·공성 반응 | `Scenarios/SiegeTests` | (항상) |
| 장애 주입 | `FaultInjection/` | `FaultInjection` |
| 게임서버 대역과의 종단 | `TestBed/EndToEndTests` · `Conformance/` | `TestBed` |
| 기존 CLI·호스트 옵션 | `Cli/` · `Host/HostOptionsTests` | (항상) |

## 코드 변경 전후로 같아야 하는 값

예제 마을(`masterdata/`)을 v1.0.0 실행 파일로 돌려 얻은 값이다. 원자료와 명령은 `docs/measurements/v2/baseline.json` 에 있다.
이 값이 달라지면 데모 플랜 팩과 고정 플랜이 무효가 되거나 런타임 동작이 바뀐 것이다.
마스터데이터를 의도해서 고친 커밋이라면 기준선도 같은 커밋에서 다시 잰다.
