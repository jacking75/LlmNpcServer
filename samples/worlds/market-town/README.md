# 시장 마을

독립 세계(`--world`)의 표본이다. 농부가 밀을 거두고, 운송로가 빵집으로 나르고, 제빵사가 구워 시장에 내고, 주민이 품삯으로 사 먹는다.
존 4개, POI 20개, 아키타입 5개, NPC 1,000명이다. 저장소 루트에서 돌린다. LLM 도 키도 쓰지 않는다.

```powershell
dotnet run -c Release --project src/Npc.Host -- --loopback --no-llm --max-speed --no-dashboard `
  --masterdata samples/worlds/market-town/masterdata --planstore samples/worlds/market-town/planstore `
  --world samples/worlds/market-town/world.sim.json --npcs 1000 --time-scale 120 --days 4
```

끝나면 재화마다 `초기 + 생산 − 소비 − 폐기 = 보유` 를 적는다. `--world-state <폴더>` 를 더하면 저널을 남기고 다음 회차가 이어서 돈다.

## 길이 막히면

농장 길을 셋째 날 아침에 막고 다섯째 날 아침에 연다. NPC 서버에는 알리지 않는다.

```powershell
dotnet run -c Release --project tools/Npc.Cli -- world test samples/worlds/market-town/masterdata `
  --scenario samples/worlds/market-town/scenarios/road-closed.jsonl,samples/worlds/market-town/scenarios/road-closed-negative.jsonl `
  --npcs 100 --days 6 --out <폴더>
```

NPC 100명 · 배속 120 에서 길이 막힌 이튿날(넷째 날)과, 막지 않은 같은 날의 수치다. LLM 은 쓰지 않는다.

| | 막지 않음 | 막음 |
|---|---:|---:|
| 빵 값 (그날 끝) | 5 | 32 |
| 시장의 빵 재고 (그날 최저) | 64 | 3 |
| 먹은 빵 / 푸성귀 | 368 / 407 | 0 / 601 |
| 주민이 시장으로 떠난 횟수 | 322 | 277 |
| 주민이 들로 떠난 횟수 | 110 | 232 |

길이 열린 이튿날이면 값과 발길이 돌아온다. 쌓였던 밀이 구워져 나오는 동안은 빵을 평소보다 많이 먹고, 아홉째 날쯤 평소로 돌아온다.
회차 폴더의 `simulation.json` 에 주기마다의 값·재고와 날마다의 이동·거절이 남는다. 한 주민이 무엇을 견주고 왜 못 샀는지는 그 옆의 `simulation.ledger.jsonl` 에 있고, 서버를 띄워 두었으면 `/world/ledger?npc=<번호>` 로도 본다.

누구와 가까워졌고 무슨 일이 있었는지는 `simulation.residents.jsonl` · `simulation.history.jsonl` 에, 산 것마다의 까닭은 `simulation.choices.jsonl` 에 있다.
Studio 의 **사회 · 역사** 화면이 셋을 읽는다.

두 회차를 `npc world compare <폴더>/road-closed-negative <폴더>/road-closed` 로 견주면 무엇이 먼저 달라졌는지와 그 원인을 말한다.
화면으로는 `dotnet run -c Release --project tools/Npc.Studio -- --masterdata samples/worlds/market-town/masterdata` 를 띄워 **견주기** 에서 두 시나리오를 돌린다.

| 파일 | 내용 |
|---|---|
| `masterdata/` | [최소 월드](../minimal/README.md) 에 존 둘, 직업 둘, 푸성귀를 더한 것 |
| `world.sim.json` | 재고·생산·값·운송·이체의 규칙. 형식은 [DESIGN §10](../../../docs/index.html#manual-design) |
| `scenarios/` | 길이 막혔다 열리는 시나리오와 그 대조군 |
| `planstore/pinned/` | 주민의 평시 계획. 빵을 사러 가고, 못 사면 폴백(들에서 푸성귀 뜯기)으로 떨어진다 |
