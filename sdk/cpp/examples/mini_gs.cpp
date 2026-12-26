// 최소 게임서버. samples/python_gs/mini_gs_sdk.py 와 같은 규칙이다.
//
//   mini_gs bundle.json [port] [time_scale] [wire]

#include <chrono>
#include <cmath>
#include <cstdio>
#include <cstdlib>
#include <exception>
#include <map>
#include <string>
#include <thread>
#include <utility>
#include <vector>

#include "npc/sidecar.hpp"

namespace {

class MiniWorld {
public:
    MiniWorld(npc::Sidecar& npc, int time_scale) : npc_(npc), time_scale_(time_scale), proximity_(npc) {}

    void step(std::int64_t tick) {
        for (const npc::Command& command : npc_.read_commands()) handle(command, tick);
        while (!pending_.empty() && pending_.begin()->first <= tick) {
            for (const npc::Event& e : pending_.begin()->second) npc_.submit(e);
            pending_.erase(pending_.begin());
        }
        // 플레이어 한 명이 첫 장소에서 출발해 동쪽으로 갔다가 돌아온다.
        const npc::Position start = npc_.bundle().pois.begin()->second.position;
        const auto lap = static_cast<float>(tick % 400);
        proximity_.set_player(1, {start.x + (lap < 200 ? lap : 400 - lap) * 3, start.y, start.z});
        proximity_.update(tick);
        npc_.publish_tick(tick);
    }

private:
    // 게임 시간이 그만큼 지난 뒤에 사건을 낸다.
    void after(double game_seconds, std::int64_t tick, std::vector<npc::Event> events) {
        const auto ticks = std::max<std::int64_t>(1, std::llround(game_seconds * 10 / time_scale_));
        auto& slot = pending_[tick + ticks];
        slot.insert(slot.end(), events.begin(), events.end());
    }

    void handle(const npc::Command& c, std::int64_t tick) {
        const npc::Actor* actor = npc_.find(c.npc);
        const npc::Position here = actor ? actor->position : npc::Position{};
        if (npc::kind_of(c) == npc::CommandKind::MoveTo && c.target_poi != 0) {
            const auto poi = npc_.bundle().pois.find(c.target_poi);
            if (poi == npc_.bundle().pois.end()) return npc_.submit(npc::reply::failed(c, npc::FailReason::Unreachable));
            const npc::Position to = poi->second.position;
            const double distance = std::sqrt(std::pow(to.x - here.x, 2) + std::pow(to.y - here.y, 2) + std::pow(to.z - here.z, 2));
            after(distance * (c.flags == 1 ? 0.36 : 0.6), tick, {npc::reply::succeeded(c, to)});
        } else if (npc::kind_of(c) == npc::CommandKind::Interact) {
            const int count = std::max(1, c.amount);
            const auto recipe = npc_.bundle().recipes.find(c.item);
            std::vector<npc::Event> events;
            if (c.item != 0) events.push_back(npc::reply::item_changed(c, c.item, count));
            events.push_back(npc::reply::succeeded(c));
            after((recipe == npc_.bundle().recipes.end() ? 300 : recipe->second.seconds) * count, tick, std::move(events));
        } else {
            after(0, tick, {npc::reply::succeeded(c, here)});
        }
    }

    npc::Sidecar& npc_;
    int time_scale_;
    npc::ProximityTracker proximity_;
    std::map<std::int64_t, std::vector<npc::Event>> pending_;
};

int number(int argc, char** argv, int index, int fallback) { return argc > index ? std::atoi(argv[index]) : fallback; }

}  // namespace

int main(int argc, char** argv) try {
    if (argc < 2) {
        std::fprintf(stderr, "usage: mini_gs <bundle.json> [port] [time_scale] [wire]\n");
        return 2;
    }

    npc::SidecarOptions options;
    options.bundle = npc::Bundle::load(argv[1]);
    options.port = static_cast<std::uint16_t>(number(argc, argv, 2, 7010));
    options.time_scale = number(argc, argv, 3, 60);
    options.max_protocol = number(argc, argv, 4, 2);
    options.secret = npc::secret_from_environment();
    options.on_warning = [](const std::string& text) { std::printf("주의: %s\n", text.c_str()); };
    options.on_link = [](bool on) { std::printf(on ? "NPC 서버 연결됨\n" : "NPC 서버 끊김\n"); };

    const int time_scale = options.time_scale;
    npc::Sidecar npc(std::move(options));
    MiniWorld world(npc, time_scale);
    std::printf("%d 포트에서 NPC 서버를 기다린다\n", npc.port());
    std::fflush(stdout);

    auto due = std::chrono::steady_clock::now();
    for (std::int64_t tick = 1;; ++tick) {
        world.step(tick);
        if (tick % 100 == 0) {
            const npc::SidecarStats& s = npc.stats();
            std::printf("틱 %lld · 와이어 v%d · 명령 %llu (남음 %zu) · 사건 %llu · 주의 %llu\n", static_cast<long long>(tick),
                        s.protocol_version, static_cast<unsigned long long>(s.commands_received), npc.pending(),
                        static_cast<unsigned long long>(s.events_sent), static_cast<unsigned long long>(s.warnings));
            std::fflush(stdout);
        }
        due += std::chrono::milliseconds(100);
        std::this_thread::sleep_until(due);
    }
} catch (const std::exception& e) {
    std::fprintf(stderr, "%s\n", e.what());
    return 1;
}
