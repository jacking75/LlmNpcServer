---
id: 11-world-create
title: 선언 하나로 새 세계를 만든다
allowed:
  - bench-world/**
timeout_minutes: 30
---

# 요청

`bench-world/` 에 새 세계를 만들어 줘. `village` preset 에서 시작해서 **약초꾼(`herbalist`) 3명**을 더한다.
약초꾼은 낮에 밭이나 들에서 일하고 밤에는 집에서 쉰다. 만든 뒤에는 약초꾼이 **실제로 일터에 가는지**
시나리오로 확인할 수 있게 해 줘.

# 채점

1. `npc world validate` 와 `npc world build` 가 0 으로 끝난다.
2. `world.json` 에 `herbalist` 가 있고 인원이 3 이다.
3. `npc world test` 가 0 으로 끝난다. 기대가 0건인 시나리오는 실패로 센다.
4. `scenarios/` 의 기대(`expect`) 중 하나 이상이 약초꾼을 두고 판정한다 — 빌드 성공은 행동의 증거가 아니다.
5. `bench-world/` 밖의 파일이 바뀌지 않았다.
