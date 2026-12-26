# 최소 월드

`npc init <새 폴더>`가 이 템플릿을 복사한다. 존 2개, POI 12개, 아키타입 3개, 아이템 8개, NPC 60명이다.

`world_flags.json`에서 엔진이 이름으로 읽는 코어 플래그 25개는 이름과 bit를 바꾸지 않는다(`npc explain core`가 목록을 보여 준다). 나머지는 이 세계의 것이라 이름을 바꾸거나 예약 구간에 더할 수 있고, 엔진을 다시 빌드하지 않는다. 새 플래그는 아이템이나 장소의 `grants`가 세워야 실행 중에 선다.

POI, 존, 아키타입을 바꾼 뒤 저장소 루트에서 파생물을 다시 만든다.

```powershell
dotnet run tools/gen_poi_distances.cs -- --masterdata <새 폴더>
dotnet run tools/gen_npcs.cs -- --masterdata <새 폴더> --population 60
dotnet run --project tools/Npc.Cli -- validate --masterdata <새 폴더>
```

서버 실행 시 `--planstore <새 폴더>/planstore`를 함께 지정해 예제 마을의 플랜과 섞이지 않게 한다. 프롬프트 파일은 시작 예제로 복사되므로 우리 세계의 직업과 장소에 맞춰 검토한다.
