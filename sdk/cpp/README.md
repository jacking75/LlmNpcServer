# npc::Sidecar — C++17 SDK

C++ 게임서버를 `npc-server` 에 잇는다. 헤더 온리이고 표준 라이브러리와 소켓만 쓴다.

```cpp
#include "npc/sidecar.hpp"

npc::SidecarOptions options;
options.bundle = npc::Bundle::load("bundle.json");
options.on_warning = [](const std::string& text) { log(text); };
npc::Sidecar npc(std::move(options));

// 게임 루프, 0.1초마다
for (const npc::Command& command : npc.read_commands()) {      // 게임이 판정한다
    npc.submit(npc::reply::succeeded(command, position));
}
npc.publish_tick(tick);                                        // 사건을 다 넣은 뒤 마지막에
```

`include/` 를 포함 경로에 넣으면 끝이다. CMake 면 `add_subdirectory(sdk/cpp)` 뒤에 `npc::sidecar` 를 링크한다.
Windows 에서는 `ws2_32` 가 필요하고, `sidecar.hpp` 를 `windows.h` 보다 먼저 포함한다.
번들은 `npc world export-link <세계 폴더>` 가 만든다. NPC 서버의 설정도 같이 만들어 NPC 수·존·배속이 어긋나지 않는다.

## 지킬 것

- 읽은 명령에는 **전부 답한다.** 오래 걸리는 일은 명령을 들고 있다가 끝났을 때 답한다. `pending()` 이 계속 늘면 빠뜨린 것이다.
- 답은 `npc::reply` 로 만든다. 명령마다 맞는 사건 종류가 다르고 그것을 여기가 안다.
- 한 스레드에서만 쓴다. `read_commands` 나 `publish_tick` 을 3초 넘게 부르지 않으면 끊긴다.
- 설정이 틀리면 생성자가 `std::invalid_argument` 나 `std::runtime_error` 를 던진다. 그 뒤로는 던지지 않고 `on_warning` 으로 알린다.
  `submit` 에 `TickSync` 를 넣거나 `publish_tick` 의 틱을 되감으면 던진다.

NPC 서버가 껐다 켜지면 SDK 가 지금 상태를 다시 맞춘다. 게임이 할 일은 없다.

## 다른 기계에 둘 때

`options.address` 를 바꾸면 비밀이 있어야 열린다. 양쪽에 환경변수 `NPC_LINK_SECRET`(hex 64자)를 같은 값으로 넣고
`options.secret = npc::secret_from_environment()` 로 읽는다. NPC 서버에는 `--require-link-auth` 를 준다.
**TLS 는 없다.** 망을 믿을 수 없으면 앞에 TLS 프록시를 둔다. IPv6 도 아직 없다.

## 빌드와 시험

```powershell
cmake -S sdk/cpp -B out/cpp ; cmake --build out/cpp ; ctest --test-dir out/cpp
out/cpp/mini_gs bundle.json 7010 60
```

| 컴파일러 | 상태 |
|---|---|
| clang 22 (`zig c++`, x86_64-windows-gnu) | 골든 벡터 · 실제 `npc-server` 와 적합성 키트 연결 확인 |
| MSVC 14.44 (VS 2022 Build Tools, `/std:c++17 /W4 /WX`) | 골든 벡터 · 적합성 키트 합격(전투는 확인 못 함) · 실제 `npc-server` 연결과 재시작 뒤 재접속 확인 |
| g++ | **미실시** |
| CMake 로 빌드 | **미실시** (위 확인은 컴파일러를 직접 불렀다) |

`include/npc/npc_wire.h` 는 `docs/schema/wire/reference/npc_wire.h` 의 사본이다. 원본을 고치고 복사한다.
