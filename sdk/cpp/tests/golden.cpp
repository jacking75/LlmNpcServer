// 골든 바이트와 인증 태그를 확인한다. 인자는 docs/schema/wire/vectors_v2 폴더다. 어긋나면 0 이 아닌 값으로 끝난다.

#include <cstdio>
#include <fstream>
#include <iterator>
#include <string>
#include <vector>

#include "npc/sidecar.hpp"

namespace {

int failures = 0;

void check(bool ok, const char* what) {
    std::printf("%s %s\n", ok ? "ok  " : "FAIL", what);
    if (!ok) ++failures;
}

std::vector<std::uint8_t> from_hex(const std::string& text) {
    std::string digits;
    for (const char c : text)
        if (std::isxdigit(static_cast<unsigned char>(c))) digits += c;
    std::vector<std::uint8_t> out;
    for (std::size_t i = 0; i + 1 < digits.size(); i += 2)
        out.push_back(static_cast<std::uint8_t>(std::strtoul(digits.substr(i, 2).c_str(), nullptr, 16)));
    return out;
}

std::vector<std::uint8_t> vector_of(const std::string& folder, const char* name) {
    std::ifstream file(folder + "/" + name + ".hex");
    return from_hex(std::string(std::istreambuf_iterator<char>(file), {}));
}

// 읽었다가 다시 쓰면 같은 바이트여야 한다. 읽기만 맞고 쓰기가 틀린 코덱은 상대만 깨뜨린다.
template <class T>
bool round_trip(const std::vector<std::uint8_t>& golden) {
    T value{};
    npc_wire::decode(golden.data(), value);
    std::vector<std::uint8_t> again(golden.size());
    npc_wire::encode(again.data(), value);
    return again == golden;
}

template <class T>
bool round_trip_batch(const std::vector<std::uint8_t>& golden, std::size_t width) {
    std::int32_t count = 0;
    if (!npc_wire::batch_count(golden.data(), golden.size(), count)) return false;
    if (golden.size() != 4 + static_cast<std::size_t>(count) * width) return false;
    for (std::int32_t i = 0; i < count; ++i) {
        const auto at = golden.begin() + 4 + static_cast<std::ptrdiff_t>(static_cast<std::size_t>(i) * width);
        if (!round_trip<T>({at, at + static_cast<std::ptrdiff_t>(width)})) return false;
    }
    return true;
}

}  // namespace

int main(int argc, char** argv) {
    if (argc != 2) {
        std::fprintf(stderr, "usage: npc_golden <docs/schema/wire/vectors_v2>\n");
        return 2;
    }
    const std::string folder = argv[1];

    const auto hello = vector_of(folder, "hello_v2");
    const auto ack = vector_of(folder, "hello_ack_v2");
    check(hello.size() == npc_wire::kHelloV2Size && round_trip<npc_wire::HelloV2>(hello), "hello_v2");
    check(ack.size() == npc_wire::kHelloAckV2Size && round_trip<npc_wire::HelloAckV2>(ack), "hello_ack_v2");
    check(round_trip<npc_wire::Heartbeat>(vector_of(folder, "heartbeat")), "heartbeat");
    check(round_trip_batch<npc_wire::CommandV2>(vector_of(folder, "command_batch_v2"), npc_wire::kCommandV2Size),
          "command_batch_v2");
    check(round_trip_batch<npc_wire::CommandV2>(vector_of(folder, "command_batch_v2_empty"), npc_wire::kCommandV2Size),
          "command_batch_v2_empty");
    check(round_trip_batch<npc_wire::EventV2>(vector_of(folder, "event_batch_v2"), npc_wire::kEventV2Size),
          "event_batch_v2");

    // RFC 4231 의 시험 2.
    const std::string key = "Jefe", message = "what do ya want for nothing?";
    const npc::auth::Tag tag = npc::auth::hmac_sha256({key.begin(), key.end()}, {message.begin(), message.end()});
    check(std::vector<std::uint8_t>(tag.begin(), tag.end()) ==
              from_hex("5bdcc146bf60754e6a042426089575c75a003f089d2739839dec58b964ec3843"),
          "hmac_sha256");

    // 헤더가 두 블록에 걸치는 길이도 본다. 태그 재료는 178바이트다.
    const std::string million(1000, 'a');
    const npc::auth::Tag digest = npc::auth::sha256({million.begin(), million.end()});
    check(std::vector<std::uint8_t>(digest.begin(), digest.end()) ==
              from_hex("41edece42d63e8d9bf515a9ba6932e1c20cbc9f5a5d134645adb5db1b9737ea3"),
          "sha256");

    std::printf("%s\n", failures == 0 ? "golden: pass" : "golden: FAIL");
    return failures == 0 ? 0 : 1;
}
