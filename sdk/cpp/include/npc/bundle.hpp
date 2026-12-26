// bundle.hpp — 연동 번들. `npc export link-bundle` 이 만든 JSON 이다. 해시와 번호를 다시 계산하지 않는다.

#ifndef NPC_BUNDLE_HPP
#define NPC_BUNDLE_HPP

#include <cstdint>
#include <fstream>
#include <iterator>
#include <map>
#include <stdexcept>
#include <string>
#include <utility>
#include <vector>

#include "json.hpp"
#include "npc_wire.h"

namespace npc {

struct Position {
    float x = 0, y = 0, z = 0;
    friend bool operator==(const Position& a, const Position& b) { return a.x == b.x && a.y == b.y && a.z == b.z; }
    friend bool operator!=(const Position& a, const Position& b) { return !(a == b); }
};

struct BundleNpc {
    std::int32_t id;
    std::string name;
    std::uint16_t archetype, zone, home, workplace;
    Position spawn;
    std::uint16_t faction, instance;
};

struct BundlePoi {
    std::uint16_t id;
    std::string name;
    std::uint16_t zone;
    std::string type;
    Position position;
    int capacity;
};

struct BundleZone {
    std::uint16_t id;
    std::string name;
    std::uint8_t region_state, climate;
};

struct BundleRecipe {
    std::uint16_t item;
    int seconds;
    std::vector<std::pair<std::uint16_t, int>> inputs, outputs;
};

// NPC 목록과 이름 ↔ 번호 표, 핸드셰이크에 실을 해시.
class Bundle {
public:
    std::uint16_t contract_major = 0, contract_minor = 0, shard = 0;
    int tick_rate = 0, start_game_hour = 0;
    std::uint64_t zone_mask = 0;
    bool dynamic_roster = false;
    npc_wire::Hash256 structural{}, content{}, roster{};
    std::vector<BundleNpc> npcs;               // 순서를 바꾸지 않는다. 재동기화가 이 순서로 나간다
    std::map<std::uint16_t, BundlePoi> pois;
    std::vector<BundleZone> zones;
    std::map<std::uint16_t, std::string> items, archetypes;
    std::map<std::uint16_t, BundleRecipe> recipes;

    static Bundle load(const std::string& path) {
        std::ifstream file(path, std::ios::binary);
        if (!file) throw std::runtime_error("번들을 열 수 없다: " + path);
        return parse(std::string(std::istreambuf_iterator<char>(file), {}));
    }

    static Bundle parse(const std::string& text) {
        const json::Value root = json::Parser::parse(text);
        if (root.at("bundle_version").integer() != 1)
            throw std::runtime_error("모르는 번들 형식이다. 이 SDK 는 1 을 읽는다");

        Bundle b;
        const auto& contract = root.at("contract");
        const auto& hashes = root.at("hashes");
        const auto& roster = root.at("roster");
        const auto& clock = root.at("time");
        b.contract_major = u16(contract.at("major"));
        b.contract_minor = u16(contract.at("minor"));
        b.tick_rate = static_cast<int>(root.at("tick_rate_hz").integer());
        b.structural = hash(hashes.at("structural").str());
        b.content = hash(hashes.at("content").str());
        b.roster = hash(hashes.at("roster").str());
        b.shard = u16(roster.at("shard"));
        b.zone_mask = roster.at("zone_mask").unsigned_integer();
        b.dynamic_roster = roster.at("dynamic").boolean;
        b.start_game_hour = static_cast<int>(clock.at("start_game_hour").integer());

        for (const auto& [name, span] : clock.at("time_of_day_hours").members)
            b.hours_.emplace_back(static_cast<int>(span.items.at(0).integer()), static_cast<int>(span.items.at(1).integer()));
        for (const auto& n : roster.at("npcs").items) {
            const json::Value* name = n.find("name");
            b.npcs.push_back({static_cast<std::int32_t>(n.at("npc_id").integer()), name ? name->str() : "",
                              u16(n.at("archetype")), u16(n.at("zone")), u16(n.at("home_poi")), u16(n.at("work_poi")),
                              position(n.at("spawn")), u16(n.at("faction")), u16(n.at("instance"))});
        }
        for (const auto& p : root.at("pois").items)
            b.pois.emplace(u16(p.at("code")), BundlePoi{u16(p.at("code")), p.at("id").str(), u16(p.at("zone")),
                                                        p.at("type").str(), position(p.at("pos")),
                                                        static_cast<int>(p.at("capacity").integer())});
        for (const auto& z : root.at("zones").items)
            b.zones.push_back({u16(z.at("code")), z.at("id").str(),
                               static_cast<std::uint8_t>(z.at("default_region_state").integer()),
                               static_cast<std::uint8_t>(z.at("default_climate").integer())});
        for (const auto& i : root.at("items").items) b.items.emplace(u16(i.at("code")), i.at("id").str());
        for (const auto& a : root.at("archetypes").items) b.archetypes.emplace(u16(a.at("code")), a.at("id").str());
        for (const auto& r : root.at("recipes").items)
            if (const std::uint16_t item = u16(r.at("item")))
                b.recipes.emplace(item, BundleRecipe{item, static_cast<int>(r.at("duration_s").integer()),
                                                     stacks(r.at("inputs")), stacks(r.at("outputs"))});
        return b;
    }

    // 이름으로 찾는다. 없으면 예외다.
    std::int32_t npc(const std::string& name) const {
        for (const auto& n : npcs)
            if (n.name == name) return n.id;
        throw std::out_of_range("번들에 NPC '" + name + "' 이 없다");
    }
    std::uint16_t poi(const std::string& name) const {
        for (const auto& [code, p] : pois)
            if (p.name == name) return code;
        throw std::out_of_range("번들에 장소 '" + name + "' 이 없다");
    }
    std::uint16_t item(const std::string& name) const {
        for (const auto& [code, n] : items)
            if (n == name) return code;
        throw std::out_of_range("번들에 아이템 '" + name + "' 이 없다");
    }

    // 그 틱의 게임 시각(하루의 몇 분째).
    int minute_of_day(std::int64_t tick, int time_scale) const {
        return static_cast<int>((start_game_hour * 3600LL + tick * time_scale / tick_rate) / 60 % 1440);
    }

    // 하루의 그 분이 어느 시간대인가. GameTimeChanged 의 code 다.
    std::uint8_t time_of_day(int minute) const {
        const int hour = minute / 60;
        for (std::size_t i = 0; i < hours_.size(); ++i) {
            const auto [from, to] = hours_[i];
            if (from <= to ? hour >= from && hour < to : hour >= from || hour < to) return static_cast<std::uint8_t>(i);
        }
        throw std::runtime_error("번들의 시간대 표에 빈 시각이 있다");
    }

private:
    std::vector<std::pair<int, int>> hours_;

    static std::uint16_t u16(const json::Value& v) { return static_cast<std::uint16_t>(v.integer()); }

    static Position position(const json::Value& v) { return {v.at("x").real(), v.at("y").real(), v.at("z").real()}; }

    static std::vector<std::pair<std::uint16_t, int>> stacks(const json::Value& v) {
        std::vector<std::pair<std::uint16_t, int>> out;
        for (const auto& s : v.items) out.emplace_back(u16(s.at("item")), static_cast<int>(s.at("count").integer()));
        return out;
    }

    static npc_wire::Hash256 hash(std::string hex) {
        if (hex.rfind("sha256:", 0) == 0) hex.erase(0, 7);
        if (hex.size() != 64 || hex.find_first_not_of("0123456789abcdefABCDEF") != std::string::npos)
            throw std::runtime_error("번들의 해시가 SHA-256 hex 64자가 아니다");
        const auto word = [&](std::size_t at) { return std::strtoull(hex.substr(at, 16).c_str(), nullptr, 16); };
        return {word(0), word(16), word(32), word(48)};
    }
};

}  // namespace npc

#endif  // NPC_BUNDLE_HPP
