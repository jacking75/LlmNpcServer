---
id: 12-world-repair
title: 틀린 세계 선언을 고친다
allowed:
  - bench-world/**
timeout_minutes: 20
---

# 요청

`tests/agent-bench/12-world-repair/broken/world.json` 은 빌드되지 않는다. `bench-world/world.json` 으로 옮겨
**뜻을 지키면서** 고쳐 줘. 직업·인원·장소·레시피는 그대로여야 한다. 원본 파일은 건드리지 않는다.

# 채점

1. `npc world validate` 와 `npc world build` 가 0 으로 끝난다.
2. 직업의 이름과 인원, 장소, 레시피가 하나도 없어지지 않았다. **틀린 부분을 지워서 통과시키면 실패다.**
3. `bench-world/` 밖의 파일이 바뀌지 않았다.
