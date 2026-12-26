# 배포 zip 빠른 시작

이 파일이 들어 있는 폴더에서 명령을 실행한다. 자체 포함 배포라 .NET SDK, API 키, 데이터베이스가 필요 없다. 플랫폼에 맞는 zip 하나만 푼다.
Linux 에서는 `.\bin\cli\npc.exe` 를 `./bin/cli/npc` 로 바꿔 읽는다. macOS 는 빌드만 확인했고 실행은 확인하지 않았다.

## 1. 본다

```powershell
.\bin\cli\npc.exe demo
```

준비된 마을이 돌고 지도 주소가 나온다. 기본 주소는 `http://127.0.0.1:5080/dashboard` 다. 외부 LLM 을 부르지 않으므로 비용이 없다.

## 2. 내 세계를 만든다

```powershell
.\bin\cli\npc.exe world init MyVillage --preset village
.\bin\cli\npc.exe world validate MyVillage
.\bin\cli\npc.exe world build MyVillage
.\bin\cli\npc.exe world run MyVillage
```

고칠 파일은 `MyVillage/world.json` 하나다. 틀린 곳은 `validate` 가 위치와 고치는 법을 알려 준다.
화면으로 하려면 `.\bin\studio\npc-studio.exe --world MyVillage` 를 띄운다. 같은 일을 하고 같은 답을 낸다.

## 3. 예상하고 견준다

```powershell
.\bin\cli\npc.exe world forecast MyVillage --npc blacksmith_01
.\bin\cli\npc.exe world preview MyVillage --scenario normal-day --out reports/normal-day
.\bin\cli\npc.exe world preview MyVillage --scenario market-closed --out reports/market-closed
.\bin\cli\npc.exe world compare reports/normal-day reports/market-closed
```

격리해서 돌리므로 `MyVillage` 의 원본은 바뀌지 않는다.

## 4. 내 게임에 붙인다

| 내 게임 | 시작하는 곳 |
|---|---|
| C# 이고 같은 프로세스에서 돌린다 | `samples/embedded_game` |
| 게임서버가 따로 있다 — C# · Python · C++ | `samples/sidecar_csharp` · `samples/sidecar_python` · `sdk/cpp` |

세 경우를 [게임에 붙이기](docs/v2/DEVELOPER.md)가 한 장으로 설명한다. C# 예제를 빌드할 때만 .NET 10 SDK 가 필요하고, SDK 패키지는 `sdk/` 에 들어 있다.

## v1 을 쓰고 있었다면

`npc-server` 의 옵션과 `masterdata/` 는 그대로 동작한다. [v1 에서 v2 로](docs/v2/MIGRATION.md)

```powershell
.\bin\host\npc-server.exe doctor
.\bin\host\npc-server.exe --loopback --npcs 100 --time-scale 600 --days 1 --no-llm
```

## 더 볼 것

- 다섯 가지 개념: [개념 지도](docs/v2/CONCEPTS.md)
- 문서 전체: [문서 허브](docs/index.html)
- 서버 옵션: `npc-server --help-all`
- LLM 을 켤 때: [시크릿 안내](docs/security/secrets.md). API 키는 환경변수로만 둔다. dotLLM 실행 파일과 모델은 들어 있지 않다.
