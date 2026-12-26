# 시장 마을

독립 세계(`--world`)의 표본이다. 농부가 밀을 거두고, 운송로가 빵집으로 나르고, 제빵사가 구워 시장에 내고, 주민이 품삯으로 사 먹는다.
존 4개, POI 20개, 아키타입 5개, NPC 1,000명이다. 저장소 루트에서 돌린다. LLM 도 키도 쓰지 않는다.

```powershell
dotnet run -c Release --project src/Npc.Host -- --loopback --no-llm --max-speed --no-dashboard `
  --masterdata samples/worlds/market-town/masterdata --planstore samples/worlds/market-town/planstore `
  --world samples/worlds/market-town/world.sim.json --npcs 1000 --time-scale 600 --days 4
```

끝나면 재화마다 `초기 + 생산 − 소비 − 폐기 = 보유` 를 적는다. `--world-state <폴더>` 를 더하면 저널을 남기고 다음 회차가 이어서 돈다.

| 파일 | 내용 |
|---|---|
| `masterdata/` | [최소 월드](../minimal/README.md) 에 존 둘, 직업 둘, 푸성귀를 더한 것 |
| `world.sim.json` | 재고·생산·값·운송·이체의 규칙. 형식은 [DESIGN §10](../../../docs/v2/DESIGN.md) |
| `planstore/pinned/` | 주민의 평시 계획. 빵을 사러 가고, 못 사면 폴백(들에서 푸성귀 뜯기)으로 떨어진다 |
