# 새 세계 만들기 · 고치기 (world.json)

`world.json` 하나로 세계를 선언하고, 빌드하고, 돌려서 확인한다.
v1 `masterdata/` 를 직접 고치는 작업은 이 레시피가 아니라 다른 레시피를 본다.

## 전제

- 고치는 파일은 **`world.json` 하나**다. `.npc/generated/` 는 생성물이라 고쳐도 다음 빌드에서 사라진다.
- `world.lock.json` 은 이름과 번호를 묶어 둔 파일이다. **고치지도 지우지도 않는다.** 커밋은 한다.
- 이미 있는 세계를 다시 만들지 않는다. id 를 바꾸면 다른 것이 된다.

## 순서

1. 만든다. 이미 있으면 건너뛴다.
   ```
   npc world init MyVillage --preset village
   ```
2. **바뀔 것을 먼저 적는다.** "시장을 닫으면 대장장이가 물건을 못 판다" 처럼 방향을 한 줄로 쓴다.
   적지 않고 돌리면 나온 결과에 이유를 맞추게 된다.
3. `world.json` 을 고친다. 무엇을 쓸 수 있는지는 같은 폴더의 `world.schema.json` 에 있다.
4. 검사하고 파급을 본다.
   ```
   npc world validate MyVillage --json
   npc world diff MyVillage
   ```
   진단마다 `pointer`(어디)와 `hint`(어떻게)가 있다. `W9xx` 는 컴파일러 결함이다 — 선언을 고치지 말고 보고한다.
5. 빌드한다. 실패하면 이전 생성물이 그대로 남는다.
   ```
   npc world build MyVillage
   ```
6. 실행 전에 예상을 본다. 계산일 뿐이고 관측이 아니다.
   ```
   npc world forecast MyVillage --npc blacksmith_01
   ```

## 확인

**빌드 성공은 완료가 아니다.** 돌려서 NPC 가 실제로 그렇게 행동했는지를 본다.

```
npc world test MyVillage --json
npc world preview MyVillage --scenario normal-day --out MyVillage/reports/before
npc world preview MyVillage --scenario market-closed --out MyVillage/reports/after
npc world compare MyVillage/reports/before MyVillage/reports/after --json
npc world explain MyVillage/reports/after --npc blacksmith_01 --json
```

- 2번에 적은 방향과 `compare` 의 첫 분기점·원인이 맞는가. 다르면 다르다고 적는다.
- `certainty` 가 `unknown` 이면 원인 기록이 없는 것이다. **원인을 지어내지 않는다.**
- 기대가 0건이거나 틱이 돌지 않은 회차는 실패로 나온다. 기대를 지워서 통과시키지 않는다.

## 되돌리기

`world.json` 과 `world.lock.json` 을 같이 되돌리고 다시 빌드한다. 하나만 되돌리면 번호가 어긋난다.

## 파급

| 무엇 | 범위 |
|---|---|
| 직업·행동·장소·아이템 추가 | 프롬프트 프리픽스가 바뀐다. 구워 둔 플랜이 있으면 **전부 무효**다. `npc world diff` 가 말해 준다 |
| NPC 수만 변경 | 로스터가 바뀐다. 붙어 있는 게임서버는 연결 번들을 새로 받아야 한다 |
| 시나리오 추가 | **없음** — 실행할 때만 쓴다 |
| `preview` · `compare` · `explain` | **없음** — 세계와 운영 상태를 고치지 않고 LLM 을 부르지 않는다 |

프리베이크는 비용이 든다. 필요하면 사람에게 넘긴다.
