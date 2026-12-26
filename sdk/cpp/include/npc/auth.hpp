// auth.hpp — 링크 상호 인증. SHA-256 · HMAC-SHA256 과 태그 계산. 외부 라이브러리를 쓰지 않는다.
//
// 이미 OpenSSL 같은 것을 쓰고 있으면 hmac_sha256 만 그쪽으로 바꿔도 된다. tests/golden.cpp 가 답을 확인한다.

#ifndef NPC_AUTH_HPP
#define NPC_AUTH_HPP

#include <array>
#include <cstddef>
#include <cstdint>
#include <vector>

#include "npc_wire.h"

namespace npc::auth {

using Tag = std::array<std::uint8_t, 32>;

inline Tag sha256(const std::vector<std::uint8_t>& message) {
    static constexpr std::uint32_t k[64] = {
        0x428a2f98, 0x71374491, 0xb5c0fbcf, 0xe9b5dba5, 0x3956c25b, 0x59f111f1, 0x923f82a4, 0xab1c5ed5,
        0xd807aa98, 0x12835b01, 0x243185be, 0x550c7dc3, 0x72be5d74, 0x80deb1fe, 0x9bdc06a7, 0xc19bf174,
        0xe49b69c1, 0xefbe4786, 0x0fc19dc6, 0x240ca1cc, 0x2de92c6f, 0x4a7484aa, 0x5cb0a9dc, 0x76f988da,
        0x983e5152, 0xa831c66d, 0xb00327c8, 0xbf597fc7, 0xc6e00bf3, 0xd5a79147, 0x06ca6351, 0x14292967,
        0x27b70a85, 0x2e1b2138, 0x4d2c6dfc, 0x53380d13, 0x650a7354, 0x766a0abb, 0x81c2c92e, 0x92722c85,
        0xa2bfe8a1, 0xa81a664b, 0xc24b8b70, 0xc76c51a3, 0xd192e819, 0xd6990624, 0xf40e3585, 0x106aa070,
        0x19a4c116, 0x1e376c08, 0x2748774c, 0x34b0bcb5, 0x391c0cb3, 0x4ed8aa4a, 0x5b9cca4f, 0x682e6ff3,
        0x748f82ee, 0x78a5636f, 0x84c87814, 0x8cc70208, 0x90befffa, 0xa4506ceb, 0xbef9a3f7, 0xc67178f2};
    std::uint32_t h[8] = {0x6a09e667, 0xbb67ae85, 0x3c6ef372, 0xa54ff53a, 0x510e527f, 0x9b05688c, 0x1f83d9ab, 0x5be0cd19};

    std::vector<std::uint8_t> data = message;
    const std::uint64_t bits = static_cast<std::uint64_t>(message.size()) * 8;
    data.push_back(0x80);
    while (data.size() % 64 != 56) data.push_back(0);
    for (int shift = 56; shift >= 0; shift -= 8) data.push_back(static_cast<std::uint8_t>(bits >> shift));

    const auto rotate = [](std::uint32_t v, int n) { return (v >> n) | (v << (32 - n)); };
    for (std::size_t block = 0; block < data.size(); block += 64) {
        std::uint32_t w[64];
        for (std::size_t i = 0; i < 16; ++i) {
            const std::uint8_t* p = &data[block + i * 4];
            w[i] = (std::uint32_t{p[0]} << 24) | (std::uint32_t{p[1]} << 16) | (std::uint32_t{p[2]} << 8) | p[3];
        }
        for (std::size_t i = 16; i < 64; ++i) {
            const std::uint32_t a = rotate(w[i - 15], 7) ^ rotate(w[i - 15], 18) ^ (w[i - 15] >> 3);
            const std::uint32_t b = rotate(w[i - 2], 17) ^ rotate(w[i - 2], 19) ^ (w[i - 2] >> 10);
            w[i] = w[i - 16] + a + w[i - 7] + b;
        }
        std::uint32_t s[8];
        for (int i = 0; i < 8; ++i) s[i] = h[i];
        for (std::size_t i = 0; i < 64; ++i) {
            const std::uint32_t e1 = rotate(s[4], 6) ^ rotate(s[4], 11) ^ rotate(s[4], 25);
            const std::uint32_t t1 = s[7] + e1 + ((s[4] & s[5]) ^ (~s[4] & s[6])) + k[i] + w[i];
            const std::uint32_t e0 = rotate(s[0], 2) ^ rotate(s[0], 13) ^ rotate(s[0], 22);
            const std::uint32_t t2 = e0 + ((s[0] & s[1]) ^ (s[0] & s[2]) ^ (s[1] & s[2]));
            for (int j = 7; j > 0; --j) s[j] = s[j - 1];
            s[4] += t1;
            s[0] = t1 + t2;
        }
        for (int i = 0; i < 8; ++i) h[i] += s[i];
    }

    Tag out{};
    for (std::size_t i = 0; i < 32; ++i) out[i] = static_cast<std::uint8_t>(h[i / 4] >> (24 - 8 * (i % 4)));
    return out;
}

inline Tag hmac_sha256(const std::vector<std::uint8_t>& key, const std::vector<std::uint8_t>& message) {
    std::vector<std::uint8_t> block = key;
    if (block.size() > 64) {
        const Tag digest = sha256(block);
        block.assign(digest.begin(), digest.end());
    }
    block.resize(64, 0);
    std::vector<std::uint8_t> inner, outer;
    for (const std::uint8_t b : block) {
        inner.push_back(b ^ 0x36);
        outer.push_back(b ^ 0x5c);
    }
    inner.insert(inner.end(), message.begin(), message.end());
    const Tag digest = sha256(inner);
    outer.insert(outer.end(), digest.begin(), digest.end());
    return sha256(outer);
}

// 태그의 재료는 필드를 빅엔디언으로 이어 붙인 것이다. 와이어의 리틀엔디언과 다르다.
class Material {
public:
    template <class T>
    Material& add(T value) {
        const auto v = static_cast<std::uint64_t>(value);
        for (int shift = static_cast<int>(sizeof(T)) * 8 - 8; shift >= 0; shift -= 8)
            bytes.push_back(static_cast<std::uint8_t>(v >> shift));
        return *this;
    }
    Material& add(const npc_wire::Hash256& h) { return add(h.a).add(h.b).add(h.c).add(h.d); }

    std::vector<std::uint8_t> bytes;
};

inline npc_wire::Hash256 to_hash(const Tag& tag) {
    npc_wire::Hash256 h{};
    std::uint64_t* words[4] = {&h.a, &h.b, &h.c, &h.d};
    for (std::size_t i = 0; i < 32; ++i) *words[i / 8] = (*words[i / 8] << 8) | tag[i];
    return h;
}

inline npc_wire::Hash256 hello_tag(const std::vector<std::uint8_t>& secret, const npc_wire::HelloV2& h) {
    Material m;
    m.add(h.protocol_version).add(h.min_protocol_version).add(h.contract_major).add(h.contract_minor);
    m.add(h.features).add(h.tick_rate).add(h.time_scale).add(h.npc_count).add(h.start_tick);
    m.add(h.start_game_minute_of_day).add(h.shard_id).add(h.zone_mask).add(h.session_epoch);
    m.add(h.master_data_structural).add(h.master_data_content).add(h.roster).add(h.nonce_a).add(h.nonce_b);
    return to_hash(hmac_sha256(secret, m.bytes));
}

// 우리가 보낸 논스가 들어간다. 옛 답을 다시 쓸 수 없다.
inline npc_wire::Hash256 ack_tag(const std::vector<std::uint8_t>& secret, const npc_wire::HelloAckV2& a,
                                 std::uint64_t nonce_a, std::uint64_t nonce_b) {
    Material m;
    m.add(a.protocol_version).add(a.contract_major).add(a.contract_minor).add(a.features);
    m.add(a.time_scale).add(a.npc_count).add(a.accepted).add(a.reject_code);
    m.add(a.master_data_structural).add(a.master_data_content).add(a.roster).add(nonce_a).add(nonce_b);
    return to_hash(hmac_sha256(secret, m.bytes));
}

// 고정 시간 비교. 어디서 틀렸는지가 걸린 시간으로 새지 않는다.
inline bool equal(const npc_wire::Hash256& x, const npc_wire::Hash256& y) {
    const volatile std::uint64_t difference = (x.a ^ y.a) | (x.b ^ y.b) | (x.c ^ y.c) | (x.d ^ y.d);
    return difference == 0;
}

}  // namespace npc::auth

#endif  // NPC_AUTH_HPP
