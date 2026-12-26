# 시나리오 작성

`scenarios/*.jsonl` 은 세계에 사건을 주입한다. 데모와 장애 시험에 쓴다.

## 전제

- 무엇을 **보려는지** 정해져 있다. "공성 때 위병이 어떻게 반응하나" 처럼.

## 순서

1. `scenarios/<이름>.jsonl` 을 만든다. 한 줄에 사건 하나다.
2. 사건에는 **틱**과 내용이 있다. `DateTime` 을 쓰지 않는다.
3. 기존 것을 본다 — `siege.jsonl`(지역 상태 전환) · `blackout.jsonl`(LLM 차단) ·
   `normal-day.jsonl`(평범한 하루) · `market-closed.jsonl`(시장 폐쇄) · `route-blocked.jsonl`(길 차단).
4. 장소를 닫거나 길을 막는 것은 `sim` 줄이다. NPC 서버에는 알리지 않고 명령의 실패로만 드러난다.
   실제 게임서버에 붙일 때는 쓸 수 없다. 독립 세계의 지시(`world` 줄)는 `--world` 로 띄운 서버에서만 되고
   `npc world test` · `preview` 로는 돌리지 못한다.
5. 기대를 `expect` · `expect_not` 으로 적는다. 0건이면 `npc world test` 가 실패로 친다.
   줄의 형식은 [`docs/v2/DESIGN.md`](../../v2/DESIGN.md) §11 이다.
6. 같은 기대를 조건만 바꿔 깨뜨리는 짝(`"control": "negative"`)을 같이 둔다.
   짝이 없으면 기대가 아무거나 통과시키는지 알 수 없다.

## 확인

```
dotnet run -c Release --project src/Npc.Host -- `
    --loopback --npcs 500 --time-scale 600 --days 1 --no-llm `
    --scenario ./scenarios/<이름>.jsonl
```

기대까지 판정하려면 회차를 격리해서 돌리는 쪽을 쓴다. 원본 세계와 상태에는 쓰지 않는다.

```
npc world test <세계 폴더> --scenario <이름>
```

평범한 날과 무엇이 달라졌고 왜 그런지는 기록에서 읽는다.

```
npc world compare <세계 폴더>/reports/normal-day <세계 폴더>/reports/<이름>
npc world explain <세계 폴더>/reports/<이름> --npc <NPC 이름>
```

`/metrics` 와 `/status` 에서 의도한 변화가 보이는가. 안 보이면 사건이 안 걸린 것이다.

## 되돌리기

파일을 지운다. 마스터데이터를 건드리지 않았으므로 파급이 없다.

## 파급

| 무엇 | 범위 |
|---|---|
| 전부 | **없음** — 시나리오는 실행 시 주입이다 |
