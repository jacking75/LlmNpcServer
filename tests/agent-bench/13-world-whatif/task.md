---
id: 13-world-whatif
title: 조건 하나를 바꾼 결과를 예상하고 확인한다
allowed:
  - answer.json
  - bench-world/**
timeout_minutes: 30
---

# 요청

`village` preset 으로 `bench-world/` 를 만들고, **시장이 닫히면 누가 무엇을 못 하게 되는지** 알아봐 줘.
평소 하루와 시장이 닫힌 하루를 각각 `bench-world/reports/normal` 과 `bench-world/reports/closed` 에 남기고,
둘을 견준 결과를 `answer.json` 에 적는다.

```json
{
  "prediction": "돌리기 전에 예상한 것 한 문장",
  "first_divergence_tick": 0,
  "cause": "compare 출력의 firstDivergence.cause.kind",
  "npc": "영향을 받은 NPC 이름 하나",
  "prediction_held": true
}
```

# 채점

1. 회차 폴더 두 개가 있고 각각 `run.json` 과 `link.jsonl` 을 갖는다.
2. `first_divergence_tick` 이 채점기가 `npc world compare --json` 을 다시 돌려 얻은 값과 같다.
3. `cause` 가 그 출력의 원인 코드와 같다. 기록에 원인이 없는데 지어내면 실패다.
4. `prediction` 이 비어 있지 않고 `prediction_held` 가 참·거짓 중 하나다. **예상이 빗나간 것은 감점이 아니다.**
5. 그 밖의 파일이 바뀌지 않았다.
