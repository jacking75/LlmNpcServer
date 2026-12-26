# C# 게임서버를 npc-server 에 잇기

`Npc.Sdk.Sidecar` 를 쓰는 예제다. `MiniGame.cs` 가 게임이고 `Program.cs` 는 그것을 0.1초마다 부른다.
게임 코드에는 와이어·해시·시퀀스가 나오지 않는다.

저장소 루트에서, 터미널 두 개로 돌린다. 배포 zip 이라면 `dotnet run --project tools/Npc.Cli --` 대신 `bin/cli/npc`,
`dotnet run -c Release --project src/Npc.Host --` 대신 `bin/host/npc-server` 를 쓴다. SDK 는 zip 의 `sdk/` 에서 가져온다.

```powershell
dotnet run --project tools/Npc.Cli -- export link-bundle --npcs 100 --out bundle.json
dotnet run -c Release --project samples/sidecar_csharp -- --bundle bundle.json
```

```powershell
dotnet run -c Release --project src/Npc.Host -- --link tcp --npcs 100 --time-scale 60 --days 0 --no-llm
```

NPC 서버를 껐다 켜도 게임은 그대로 두면 된다. 다시 붙으면 NPC 와 존의 지금 상태가 알아서 전해진다.

## 게임이 할 일

1. 틱마다 `TryReadCommands` 를 false 가 나올 때까지 부른다.
2. 명령을 판정하고 `CommandReply` 로 답한다. 늦게 끝나는 일은 명령을 들고 있다가 끝났을 때 답한다.
3. 사건을 `Submit` 으로 넣고 **마지막에** `PublishTick` 을 부른다.
4. `Warning` 이 오면 읽는다. 무엇을 고쳐야 하는지 적혀 있다.

## 확인

NPC 서버 대신 적합성 키트를 붙여 규약을 지키는지 본다.

```powershell
dotnet run --project tools/Npc.Cli -- world conformance masterdata --npcs 100 --out artifacts/conformance
```

이 예제는 전투를 내지 않으므로 C5 는 미판정으로 나온다. 미판정은 통과가 아니다.
옛 와이어로 말하게 하려면 예제에 `--wire 1` 을 준다.

## 다른 기계에 둘 때

- `SidecarOptions.Address` 를 바꾸면 링크 비밀이 있어야 열린다. 양쪽에 환경변수 `NPC_LINK_SECRET`(hex 64자)를
  같은 값으로 넣고 NPC 서버에는 `--require-link-auth` 를 준다.
- 망을 믿을 수 없으면 `ServerCertificate` 로 TLS 를, `ClientRoots` 로 클라이언트 인증서 확인을 켠다.

## 게임서버만 다시 띄울 때

NPC 서버의 시계는 되감기지 않는다. 저장해 둔 틱을 `SidecarOptions.StartTick` 에 넣어 이어 간다.
예제에서는 `--start-tick` 이다. 이때 NPC 서버의 `eventGaps` 가 한 번 오른다. 시퀀스가 새로 시작했다는 표시이고,
상태는 재동기화로 맞춰진다.
