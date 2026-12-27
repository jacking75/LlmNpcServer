// sidecar.hpp — 게임서버를 npc-server 에 잇는 C++17 SDK. 헤더 온리, 의존은 표준 라이브러리와 소켓뿐이다.
//
//   npc::SidecarOptions options;
//   options.bundle = npc::Bundle::load("bundle.json");
//   npc::Sidecar npc(std::move(options));
//
//   // 게임 루프, 0.1초마다
//   for (const npc::Command& command : npc.read_commands()) {      // 게임이 판정한다
//       npc.submit(npc::reply::succeeded(command, position));
//   }
//   npc.publish_tick(tick);                                         // 사건을 다 넣은 뒤 마지막에
//
// 스레드를 만들지 않는다. 소켓은 read_commands 와 publish_tick 안에서 논블로킹으로 돌본다.
// 두 함수를 3초 넘게 부르지 않으면 NPC 서버가 끊긴 것으로 본다. TLS 는 없다 — 믿을 수 없는 망을 지나면
// 앞에 TLS 프록시를 두거나 C#·Python SDK 를 쓴다.

#ifndef NPC_SIDECAR_HPP
#define NPC_SIDECAR_HPP

#include <algorithm>
#include <chrono>
#include <cmath>
#include <cstdint>
#include <cstdlib>
#include <cstring>
#include <deque>
#include <functional>
#include <limits>
#include <map>
#include <memory>
#include <random>
#include <set>
#include <stdexcept>
#include <string>
#include <utility>
#include <vector>

#ifdef _WIN32
#ifndef NOMINMAX
#define NOMINMAX
#endif
#ifndef WIN32_LEAN_AND_MEAN
#define WIN32_LEAN_AND_MEAN
#endif
#include <winsock2.h>
#include <ws2tcpip.h>
#ifdef _MSC_VER
#pragma comment(lib, "ws2_32.lib")
#endif
#else
#include <arpa/inet.h>
#include <cerrno>
#include <fcntl.h>
#include <netinet/in.h>
#include <netinet/tcp.h>
#include <sys/socket.h>
#include <unistd.h>
#endif

#include "auth.hpp"
#include "bundle.hpp"
#include "npc_wire.h"

#if defined(__MINGW32__) && !defined(__clang__) && __GNUC__ < 10
#error "이 컴파일러의 std::random_device 는 매번 같은 값을 준다. GCC 10 이상을 쓴다"
#endif

namespace npc {

enum class CommandKind : std::uint8_t {
    Spawn = 1, Despawn, MoveTo, Stop, FaceTo, PlayAnimation, SetVisualState, Interact, Speak, InventoryChange,
    CombatAction, SetAggro,
};

enum class EventKind : std::uint8_t {
    TickSync = 1, GameTimeChanged, NpcSpawned, NpcDespawned, NpcTransform, NpcArrived, NpcActionCompleted,
    NpcActionFailed, NpcVitalsChanged, NpcInventoryChanged, PlayerProximity, PlayerInteracted, CombatStarted,
    CombatEnded, DamageTaken, ZoneStateChanged, WeatherChanged, PlayerHostility,
};

// 시간 초과는 NPC 서버가 스스로 붙이는 이유라 여기 없다.
enum class FailReason : std::uint8_t {
    Unreachable = 1, Interrupted = 3, PreconditionFailed, TargetGone, InventoryFull, InsufficientResource, Dead, Rejected,
};

using Command = npc_wire::CommandV2;   // 필드의 뜻은 docs/index.html#reference_link 에 있다
using Event = npc_wire::EventV2;       // sequence 는 SDK 가 채운다. occurred_at 을 비우면 다음 틱이 들어간다

inline CommandKind kind_of(const Command& c) { return static_cast<CommandKind>(c.kind); }
inline EventKind kind_of(const Event& e) { return static_cast<EventKind>(e.kind); }
inline Position position_of(const Event& e) { return {e.pos_x, e.pos_y, e.pos_z}; }

inline Event make_event(EventKind kind, std::int32_t npc = 0, std::uint8_t code = 0) {
    Event e{};
    e.kind = static_cast<std::uint8_t>(kind);
    e.npc = npc;
    e.code = code;
    return e;
}

// 그 명령의 성공 이벤트. 장소로 가는 이동만 도착이고 따라가기·배회는 완료다.
inline EventKind success_of(CommandKind kind, bool to_poi) {
    switch (kind) {
        case CommandKind::MoveTo: return to_poi ? EventKind::NpcArrived : EventKind::NpcActionCompleted;
        case CommandKind::Spawn: return EventKind::NpcSpawned;
        case CommandKind::Despawn: return EventKind::NpcDespawned;
        case CommandKind::InventoryChange: return EventKind::NpcInventoryChanged;
        default: return EventKind::NpcActionCompleted;
    }
}

// 명령을 끝내지 않는 진행 이벤트인가.
inline bool is_progress(CommandKind command, EventKind event) {
    return (command == CommandKind::MoveTo && event == EventKind::NpcTransform) ||
           (command == CommandKind::Interact && event == EventKind::NpcInventoryChanged);
}

// 명령에 대한 답. 어느 이벤트로 답해야 하는지는 여기가 안다.
namespace reply {

inline Event of(const Command& c, EventKind kind, Position p = {}) {
    Event e = make_event(kind, c.npc);
    e.correlation = c.correlation;
    e.instance = c.instance;
    e.pos_x = p.x;
    e.pos_y = p.y;
    e.pos_z = p.z;
    return e;
}

// 끝났다. 이동이면 끝난 뒤의 위치를 반드시 준다.
inline Event succeeded(const Command& c, Position p = {}) {
    const EventKind kind = success_of(kind_of(c), c.target_poi != 0);
    Event e = of(c, kind, p);
    if (kind == EventKind::NpcArrived) e.poi = c.target_poi;
    if (kind == EventKind::NpcSpawned) e.zone = c.zone;
    e.item = c.item;
    e.amount = c.amount;
    return e;
}

inline Event failed(const Command& c, FailReason reason) {
    Event e = of(c, EventKind::NpcActionFailed);
    e.code = static_cast<std::uint8_t>(reason);
    return e;
}

// 아직 가는 중이다. 위치만 알리고 명령은 끝나지 않는다.
inline Event moving(const Command& c, Position p, float heading = 0) {
    Event e = of(c, EventKind::NpcTransform, p);
    e.heading = heading;
    return e;
}

// 이 명령으로 소지품이 바뀌었다. Interact 는 이것을 낸 뒤 succeeded 로 끝낸다.
inline Event item_changed(const Command& c, std::uint16_t item, std::int32_t amount) {
    Event e = of(c, EventKind::NpcInventoryChanged);
    e.item = item;
    e.amount = amount;
    return e;
}

}  // namespace reply

// ---------------------------------------------------------------- 소켓

namespace detail {

#ifdef _WIN32
using Handle = SOCKET;
constexpr Handle kNone = INVALID_SOCKET;
inline bool would_block() { return WSAGetLastError() == WSAEWOULDBLOCK; }
inline void close_handle(Handle s) { ::closesocket(s); }
inline void non_blocking(Handle s) { u_long on = 1; ::ioctlsocket(s, static_cast<long>(FIONBIO), &on); }
inline void startup() {
    static const int once = [] { WSADATA data; return ::WSAStartup(MAKEWORD(2, 2), &data); }();
    if (once != 0) throw std::runtime_error("Winsock 을 시작할 수 없다");
}
constexpr int kSendFlags = 0;
#else
using Handle = int;
constexpr Handle kNone = -1;
inline bool would_block() { return errno == EWOULDBLOCK || errno == EAGAIN; }
inline void close_handle(Handle s) { ::close(s); }
inline void non_blocking(Handle s) { ::fcntl(s, F_SETFL, ::fcntl(s, F_GETFL, 0) | O_NONBLOCK); }
inline void startup() {}
#ifdef MSG_NOSIGNAL
constexpr int kSendFlags = MSG_NOSIGNAL;   // 끊긴 소켓에 써도 프로세스가 SIGPIPE 로 죽지 않게
#else
constexpr int kSendFlags = 0;
#endif
#endif

class Socket {
public:
    explicit Socket(Handle handle = kNone) : handle_(handle) {}
    Socket(Socket&& other) noexcept : handle_(std::exchange(other.handle_, kNone)) {}
    Socket& operator=(Socket&& other) noexcept {
        if (this != &other) {
            close();
            handle_ = std::exchange(other.handle_, kNone);
        }
        return *this;
    }
    ~Socket() { close(); }

    void close() {
        if (handle_ != kNone) close_handle(std::exchange(handle_, kNone));
    }
    bool valid() const { return handle_ != kNone; }
    Handle get() const { return handle_; }

private:
    Handle handle_;
};

using Clock = std::chrono::steady_clock;

}  // namespace detail

// ---------------------------------------------------------------- 설정과 통계

struct SidecarOptions {
    Bundle bundle;
    int time_scale = 60;                     // NPC 서버의 --time-scale 과 같아야 붙는다
    std::string address = "127.0.0.1";       // IPv4. 루프백이 아니면 secret 이 있어야 한다
    std::uint16_t port = 7010;               // 0 이면 빈 포트를 고르고 Sidecar::port() 로 알려 준다
    int max_protocol = 2;                    // 1 이면 옛 와이어로만 말한다. 인증·인스턴스·세력이 실리지 않는다
    std::vector<std::uint8_t> secret;        // 32바이트. secret_from_environment() 로 읽는다
    std::int64_t start_tick = 0;             // 게임서버를 다시 띄울 때 저장해 둔 틱
    std::function<void(const std::string&)> on_warning;
    std::function<void(bool connected)> on_link;   // 새로 붙으면 지난 명령은 그만둔다
};

struct SidecarStats {
    int session = 0, protocol_version = 0, last_reject = 0;
    std::uint64_t events_sent = 0, frames_sent = 0, events_offline = 0;
    std::uint64_t commands_received = 0, commands_stale = 0, replies_discarded = 0;
    std::uint64_t connections_rejected = 0, handshakes_failed = 0, warnings = 0;
};

// 환경변수 NPC_LINK_SECRET 의 hex 64자. 없으면 비어 있다.
inline std::vector<std::uint8_t> secret_from_environment() {
#ifdef _MSC_VER
    // MSVC 는 getenv 를 쓰면 경고한다(C4996). 경고를 오류로 다루는 게임에서도 빌드되어야 한다.
    char* raw = nullptr;
    std::size_t length = 0;
    const std::string hex = _dupenv_s(&raw, &length, "NPC_LINK_SECRET") == 0 && raw ? raw : "";
    std::free(raw);
#else
    const char* raw = std::getenv("NPC_LINK_SECRET");
    const std::string hex = raw ? raw : "";
#endif
    if (hex.empty()) return {};
    if (hex.size() != 64 || hex.find_first_not_of("0123456789abcdefABCDEF") != std::string::npos)
        throw std::runtime_error("NPC_LINK_SECRET 는 hex 64자여야 한다");
    std::vector<std::uint8_t> secret;
    for (std::size_t i = 0; i < 64; i += 2)
        secret.push_back(static_cast<std::uint8_t>(std::strtoul(hex.substr(i, 2).c_str(), nullptr, 16)));
    return secret;
}

// NPC 하나의 지금 상태. 게임이 낸 이벤트로 안다.
struct Actor {
    std::int32_t id = 0;
    bool alive = false;
    Position position;
    std::uint16_t poi = 0;   // 지금 서 있는 장소. 길 위면 0 이다
    std::uint16_t zone = 0, instance = 0;
};

// ---------------------------------------------------------------- 연결

// 따로 떠 있는 `npc-server --link tcp` 가 여기에 붙는다. 한 스레드에서만 쓴다.
class Sidecar {
public:
    explicit Sidecar(SidecarOptions options) : options_(std::move(options)), now_(options_.start_tick) {
        const SidecarOptions& o = options_;
        if (o.time_scale < 1 || o.start_tick < 0 || o.max_protocol < 1 || o.max_protocol > 2)
            throw std::invalid_argument("time_scale 은 1 이상, start_tick 은 0 이상, max_protocol 은 1 또는 2 다");
        if (!o.secret.empty() && o.secret.size() != 32) throw std::invalid_argument("secret 은 32바이트다");
        if (!o.secret.empty() && o.max_protocol < 2)
            throw std::invalid_argument("와이어 v1 에는 인증이 없다. secret 을 쓰려면 max_protocol 을 2 로 둔다");
        if (o.secret.empty() && o.address.rfind("127.", 0) != 0)
            throw std::invalid_argument(o.address + " 로 열려면 링크 비밀이 있어야 한다. 비밀 없이 열면 포트에 닿는 누구나 "
                                        "NPC 를 조종한다. 환경변수 NPC_LINK_SECRET 를 양쪽에 같은 값으로 넣고 "
                                        "secret_from_environment() 로 읽는다");
        for (const BundleNpc& n : o.bundle.npcs) {
            index_[n.id] = actors_.size();
            actors_.push_back({n.id, true, n.spawn, n.home, n.zone, n.instance});
        }
        for (const BundleZone& z : o.bundle.zones) {
            region_.push_back(z.region_state);
            climate_.push_back(z.climate);
        }
        // 다시 떠도 시퀀스가 뒤로 가지 않게 시각에서 시작한다. NPC 서버는 본 번호 이하를 중복으로 버린다.
        const auto seconds = std::chrono::duration_cast<std::chrono::seconds>(
            std::chrono::system_clock::now().time_since_epoch()).count();
        epoch_ = static_cast<std::uint32_t>(seconds);
        sequence_ = seconds * 1000000;
        time_of_day_ = o.bundle.time_of_day(o.bundle.minute_of_day(now_, o.time_scale));
        listen();
    }

    ~Sidecar() { close(); }
    Sidecar(const Sidecar&) = delete;
    Sidecar& operator=(const Sidecar&) = delete;

    const Bundle& bundle() const { return options_.bundle; }
    const SidecarStats& stats() const { return stats_; }
    std::uint16_t port() const { return port_; }
    std::int64_t now() const { return now_; }
    bool connected() const { return active_ != nullptr; }
    // 읽었지만 아직 답하지 않은 명령 수. 계속 늘면 답을 빠뜨리는 명령이 있다.
    std::size_t pending() const { return pending_.size(); }
    // 세계에 있는 NPC 와 게임이 마지막으로 알린 위치. alive 가 거짓이면 지금은 없다.
    const std::vector<Actor>& actors() const { return actors_; }

    // 켜져 있던 근접을 다시 알린 틱.
    std::int64_t resynced_at() const { return resynced_at_; }
    const Actor* find(std::int32_t npc) const {
        const auto it = index_.find(npc);
        return it == index_.end() ? nullptr : &actors_[it->second];
    }

    // 받은 명령을 전부 꺼낸다. 명령마다 결과를 돌려준다.
    std::vector<Command> read_commands() {
        pump();
        std::vector<Command> out;
        if (!active_) return out;   // 새 세션의 명령은 재동기화를 보낸 뒤에 준다
        for (Command& c : commands_) {
            track(c);
            out.push_back(c);
        }
        commands_.clear();
        return out;
    }

    // 사건 하나를 넣는다. 다음 publish_tick 이 한꺼번에 보낸다.
    void submit(const Event& event) {
        if (kind_of(event) == EventKind::TickSync)
            throw std::invalid_argument("TickSync 는 직접 넣지 않는다. publish_tick 을 부른다");
        if (kind_of(event) == EventKind::NpcActionCompleted && position_of(event) != Position{}) {
            const Actor* actor = find(event.npc);
            if (actor && actor->position != position_of(event)) {
                // 완료 이벤트의 위치는 NPC 서버가 읽지 않는다. 장소가 아닌 곳으로 걸어간 결과를 따로 알린다.
                Event moved = event;
                moved.kind = static_cast<std::uint8_t>(EventKind::NpcTransform);
                moved.correlation = 0;
                moved.item = 0;
                moved.amount = 0;
                submit(moved);
            }
        }
        Event staged = event;
        const bool deliver = event.correlation == 0 || resolve(staged);
        apply(event);
        if (!deliver) return;
        if (active_) staged_.push_back(staged);
        else ++stats_.events_offline;
    }

    // 틱 하나를 알린다. 0.1초마다 한 번, 그 틱의 사건을 전부 넣은 뒤에 부른다.
    void publish_tick(std::int64_t tick) {
        if (tick <= now_) throw std::invalid_argument("틱이 되감겼다. NPC 서버의 시계는 뒤로 가지 않는다");
        const std::uint8_t time_of_day = bundle().time_of_day(bundle().minute_of_day(tick, options_.time_scale));
        if (active_) {
            if (tick - now_ > kMaxTickFill) warn("틱이 크게 건너뛰었다. 0.1초마다 하나씩 알린다");
            std::vector<Event> batch;
            // TickSync 는 매 틱 나가는 것이 규약이다. 게임이 거른 틱을 메운다.
            for (std::int64_t t = std::max(now_ + 1, tick - kMaxTickFill); t < tick; ++t) batch.push_back(tick_sync(t));
            batch.insert(batch.end(), staged_.begin(), staged_.end());
            if (time_of_day != time_of_day_) batch.push_back(make_event(EventKind::GameTimeChanged, 0, time_of_day));
            batch.push_back(tick_sync(tick));
            send(batch, tick);
        }
        staged_.clear();
        time_of_day_ = time_of_day;
        now_ = tick;
        pump();
        if (!active_ && ready_ && tick % kResyncAlignment == 0) activate(tick);
    }

    // 끝낸다고 알리고 닫는다.
    void close() {
        for (auto& s : joining_) shut(*s, kByeShutdown);
        if (ready_) shut(*ready_, kByeShutdown);
        if (active_) shut(*active_, kByeShutdown);
        joining_.clear();
        ready_.reset();
        active_.reset();
        listener_.close();
    }

private:
    using Clock = detail::Clock;
    using Kind = npc_wire::MessageKind;

    static constexpr std::size_t kMaxEventsPerFrame = 256;
    static constexpr std::int64_t kResyncAlignment = 5;   // 근접 판정 주기
    static constexpr std::int64_t kMaxTickFill = 600;
    static constexpr std::size_t kMaxOutbound = 8u << 20;
    static constexpr std::size_t kMaxHandshakes = 8;
    static constexpr std::uint8_t kByeShutdown = 0, kByeProtocol = 1, kByeRejected = 2, kByeTimeout = 3;
    static constexpr std::uint64_t kAuth = 1, kExtSlots = 1 << 2, kDynamicRoster = 1 << 3;
    static constexpr std::uint64_t kFeatures = (1 << 1) | kExtSlots | (1 << 4) | (1 << 5);

    struct Session {
        detail::Socket socket;
        Clock::time_point arrived, deadline, last_received, next_beat;
        bool greeted = false, open = true, ext_slots = false;
        int version = 0, peer_bye = -1;
        std::uint64_t nonce_a = 0, nonce_b = 0;
        std::vector<std::uint8_t> inbound, outbound;
    };

    struct Pending {
        std::uint32_t wire;
        int session;
        CommandKind kind;
        bool to_poi;
        std::uint64_t order;
    };

    // 켜졌다 꺼지는 상태 한 종류. 지금 켜진 것과 상대가 켜진 줄 아는 것을 따로 든다.
    struct Open {
        std::map<std::int32_t, Event> on;
        std::map<std::int32_t, std::int64_t> closed;
        std::set<std::int32_t> peer_knows;

        void set(const Event& e, bool value, std::int64_t tick) {
            if (value) {
                on[e.npc] = e;
                closed.erase(e.npc);
            } else if (on.erase(e.npc) > 0) {
                closed[e.npc] = tick;
            }
        }
        void end_session(bool peer_gone, std::int64_t tick) {
            if (peer_gone) {
                peer_knows.clear();
            } else {
                for (const auto& [npc, e] : on) peer_knows.insert(npc);
                // 끊긴 것을 알아채기 전 5초 사이에 보낸 "꺼짐" 은 안 닿았을 수 있다.
                for (const auto& [npc, at] : closed)
                    if (tick - at <= 50) peer_knows.insert(npc);
            }
            closed.clear();
        }
        void resync(std::vector<Event>& out, EventKind off, std::uint8_t code) {
            for (const std::int32_t npc : peer_knows)
                if (on.count(npc) == 0) out.push_back(make_event(off, npc, code));
            for (auto& [npc, e] : on) {
                Event again = e;
                again.correlation = 0;
                again.occurred_at = 0;
                out.push_back(again);
            }
            peer_knows.clear();
            closed.clear();
        }
    };

    static Event tick_sync(std::int64_t tick) {
        Event e = make_event(EventKind::TickSync);
        e.occurred_at = tick;
        return e;
    }

    // ------------------------------------------------------------ 세계의 지금 상태

    void apply(const Event& e) {
        const EventKind kind = kind_of(e);
        if (kind == EventKind::ZoneStateChanged || kind == EventKind::WeatherChanged) {
            for (std::size_t i = 0; i < bundle().zones.size(); ++i)
                if (bundle().zones[i].id == e.zone) {
                    (kind == EventKind::ZoneStateChanged ? region_ : climate_)[i] = e.code;
                    return;
                }
            return warn("번들에 없는 존 " + std::to_string(e.zone) + " 이다");
        }
        if (kind == EventKind::GameTimeChanged) return;

        auto it = index_.find(e.npc);
        if (it == index_.end()) {
            if (kind != EventKind::NpcSpawned || !bundle().dynamic_roster)
                return warn("번들에 없는 NPC " + std::to_string(e.npc) + " 이다. NPC 서버가 버린다");
            it = index_.emplace(e.npc, actors_.size()).first;
            actors_.push_back({e.npc, false, {}, 0, 0, 0});
        }
        Actor& a = actors_[it->second];
        switch (kind) {
            case EventKind::NpcSpawned:
                a.alive = true;
                a.position = position_of(e);
                a.instance = e.instance;
                a.zone = e.zone ? e.zone : zone_of(e.poi, a.zone);
                a.poi = e.poi;
                break;
            case EventKind::NpcDespawned:
                a.alive = false;
                for (Open* s : {&nearby_, &combat_, &hostile_}) s->on.erase(e.npc);
                break;
            case EventKind::NpcTransform:
                // 장소를 떼지 않으면 다시 붙은 NPC 서버가 위치 대신 그 장소로 옮겨 놓는다.
                a.position = position_of(e);
                a.poi = 0;
                break;
            case EventKind::NpcArrived:
                a.poi = e.poi;
                a.zone = zone_of(e.poi, a.zone);
                if (position_of(e) != Position{}) a.position = position_of(e);
                else if (const auto p = bundle().pois.find(e.poi); p != bundle().pois.end()) a.position = p->second.position;
                break;
            case EventKind::PlayerProximity:
                nearby_.set(e, e.code == 0, now_);
                if (e.code != 0) hostile_.on.erase(e.npc);   // 떠나면 적대도 같이 내려간다
                break;
            case EventKind::PlayerHostility: hostile_.set(e, e.code == 1, now_); break;
            case EventKind::CombatStarted: combat_.set(e, true, now_); break;
            case EventKind::CombatEnded: combat_.set(e, false, now_); break;
            default: break;
        }
    }

    std::uint16_t zone_of(std::uint16_t poi, std::uint16_t fallback) const {
        const auto it = bundle().pois.find(poi);
        return it == bundle().pois.end() ? fallback : it->second.zone;
    }

    // ------------------------------------------------------------ 상관 번호

    // NPC 서버가 다시 뜨면 번호가 1부터 다시 나온다. 지난 세션의 것과 겹칠 때만 바꿔 준다.
    void track(Command& c) {
        if (c.correlation == 0) return;
        std::uint32_t token = c.correlation;
        for (auto it = pending_.find(token); it != pending_.end() && it->second.session != stats_.session;
             it = pending_.find(token))
            token = alias_++ | 0x80000000u;
        pending_[token] = {c.correlation, stats_.session, kind_of(c), c.target_poi != 0, ++order_};
        c.correlation = token;
        if (pending_.size() > std::max<std::size_t>(16384, bundle().npcs.size() * 4)) {
            // 끝내 답하지 않은 것 중 가장 오래된 것. NPC 서버는 이미 시간 초과로 넘어갔다.
            pending_.erase(std::min_element(pending_.begin(), pending_.end(), [](const auto& x, const auto& y) {
                return x.second.order < y.second.order;
            }));
        }
    }

    // 답의 번호를 되돌린다. 받을 명령이 사라졌으면 세계의 사실만 남긴다. 남길 것이 없으면 false.
    bool resolve(Event& e) {
        const auto it = pending_.find(e.correlation);
        if (it != pending_.end()) {
            const Pending p = it->second;
            const EventKind kind = kind_of(e);
            if (!is_progress(p.kind, kind)) {
                pending_.erase(it);
                if (kind != EventKind::NpcActionFailed && kind != success_of(p.kind, p.to_poi))
                    warn("명령과 답의 종류가 맞지 않는다. reply::succeeded 가 맞는 종류를 고른다");
            }
            if (p.session == stats_.session && active_) {
                e.correlation = p.wire;
                return true;
            }
        }
        ++stats_.replies_discarded;
        e.correlation = 0;
        switch (kind_of(e)) {
            case EventKind::NpcArrived:
                if (position_of(e) == Position{}) return false;
                e.kind = static_cast<std::uint8_t>(EventKind::NpcTransform);
                e.poi = 0;
                return true;
            case EventKind::NpcTransform:
            case EventKind::NpcSpawned:
            case EventKind::NpcDespawned: return true;
            default: return false;
        }
    }

    // ------------------------------------------------------------ 세션

    void activate(std::int64_t tick) {
        active_ = std::move(ready_);
        resynced_at_ = tick;
        std::vector<Event> first;
        for (const Actor& a : actors_) {
            if (!a.alive) continue;
            Event e = make_event(EventKind::NpcSpawned, a.id);
            e.pos_x = a.position.x;
            e.pos_y = a.position.y;
            e.pos_z = a.position.z;
            e.poi = a.poi;
            e.zone = a.zone;
            e.instance = a.instance;
            first.push_back(e);
        }
        for (const EventKind kind : {EventKind::ZoneStateChanged, EventKind::WeatherChanged})
            for (std::size_t i = 0; i < bundle().zones.size(); ++i) {
                Event e = make_event(kind, 0, (kind == EventKind::ZoneStateChanged ? region_ : climate_)[i]);
                e.zone = bundle().zones[i].id;
                first.push_back(e);
            }
        send(first, tick);

        // 켜져 있던 상태는 나눠 보낸다. 한 프레임에 몰면 "모아 두었다 쏟는다" 로 읽힌다.
        std::vector<Event> open;
        nearby_.resync(open, EventKind::PlayerProximity, 1);
        combat_.resync(open, EventKind::CombatEnded, 0);
        hostile_.resync(open, EventKind::PlayerHostility, 0);
        const std::size_t part = std::max<std::size_t>(31, open.size() / 16 + 1);
        for (std::size_t at = 0; at < open.size(); at += part)
            send({open.begin() + static_cast<std::ptrdiff_t>(at),
                  open.begin() + static_cast<std::ptrdiff_t>(std::min(open.size(), at + part))}, tick);
        send({tick_sync(tick)}, tick);
        if (active_ && options_.on_link) options_.on_link(true);
    }

    void send(const std::vector<Event>& events, std::int64_t tick) {
        if (!active_) return;
        Session& s = *active_;
        const std::size_t width = s.ext_slots ? npc_wire::kEventV2Size : npc_wire::kEventV1Size;
        for (std::size_t at = 0; at < events.size(); at += kMaxEventsPerFrame) {
            const std::size_t count = std::min(kMaxEventsPerFrame, events.size() - at);
            std::vector<std::uint8_t> payload(4 + count * width);
            npc_wire::write_i32(payload.data(), static_cast<std::int32_t>(count));
            for (std::size_t i = 0; i < count; ++i) {
                Event e = events[at + i];
                e.sequence = ++sequence_;
                if (e.occurred_at == 0) e.occurred_at = tick;
                std::uint8_t* p = payload.data() + 4 + i * width;
                if (s.ext_slots) npc_wire::encode(p, e);
                else encode_v1(p, e);
            }
            frame(s, Kind::EventBatch, s.ext_slots ? 2 : 1, payload);
            stats_.events_sent += count;
            ++stats_.frames_sent;
        }
        if (s.outbound.size() > kMaxOutbound) {
            // 사건은 하나도 빠뜨리지 않거나, 못 하면 처음부터 다시 맞춘다.
            warn("NPC 서버가 못 따라온다. 연결을 끊고 다시 맞춘다");
            shut(s, kByeTimeout);
            end();
        }
    }

    void end() {
        if (active_ && !active_->open) {
            for (Open* s : {&nearby_, &combat_, &hostile_}) s->end_session(active_->peer_bye == kByeShutdown, now_);
            active_.reset();
            staged_.clear();
            drop_commands();
            if (options_.on_link) options_.on_link(false);
        }
        if (ready_ && !ready_->open) {
            ready_.reset();
            drop_commands();
        }
    }

    void drop_commands() {
        stats_.commands_stale += commands_.size();   // 뒤늦은 명령은 NPC 를 과거로 되돌린다
        commands_.clear();
    }

    void pump() {
        // 옛 접속이 끊긴 것을 먼저 안다. 순서가 바뀌면 다시 붙으러 온 상대를 둘째로 보고 돌려보낸다.
        for (Session* s : {ready_.get(), active_.get()})
            if (s) serve(*s);
        end();
        accept();
        for (auto& s : joining_) {
            if (s->open && !join(*s)) {
                ++stats_.handshakes_failed;
                shut(*s, -1);
            }
            if (s->open && s->version != 0) ready_ = std::move(s);
        }
        joining_.erase(std::remove_if(joining_.begin(), joining_.end(), [](const auto& s) { return !s || !s->open; }),
                       joining_.end());
    }

    void accept() {
        while (listener_.valid()) {
            detail::Socket socket(::accept(listener_.get(), nullptr, nullptr));
            if (!socket.valid()) return;
            detail::non_blocking(socket.get());
            const int on = 1;
            ::setsockopt(socket.get(), IPPROTO_TCP, TCP_NODELAY, reinterpret_cast<const char*>(&on), sizeof(on));
            auto s = std::make_unique<Session>();
            s->socket = std::move(socket);
            s->arrived = Clock::now();
            s->deadline = s->arrived + std::chrono::seconds(5);
            if (joining_.size() >= kMaxHandshakes) {
                ++stats_.connections_rejected;
                shut(*s, kByeRejected);
                continue;
            }
            joining_.push_back(std::move(s));
        }
    }

    // 핸드셰이크를 한 걸음 나아간다. 첫 말은 게임서버가 한다. 실패하면 false.
    bool join(Session& s) {
        const auto now = Clock::now();
        if (active_ || ready_) {
            // 상대가 말없이 사라졌다가 다시 붙었을 수 있다. 옛 접속이 끊긴 것을 알아챌 때까지 기다린다.
            s.deadline = now + std::chrono::seconds(5);
            if (now > s.arrived + std::chrono::seconds(4)) {
                ++stats_.connections_rejected;   // 둘이 붙으면 같은 NPC 를 둘이 조종한다
                shut(s, kByeRejected);
            }
            return true;
        }
        if (now > s.deadline) return false;
        if (!s.greeted) {
            greet(s);
            s.greeted = true;
        }
        if (!flush(s)) return false;
        const bool alive = receive(s);
        npc_wire::FrameHeader h{};
        bool more = false;
        if (!npc_wire::read_header(s.inbound.data(), s.inbound.size(), h, more)) return false;
        if (more) return alive;

        const int reject = h.kind == static_cast<std::uint8_t>(Kind::HelloAck) ? judge(s, h) : 1;
        consume(s, h);
        if (reject != 0) {
            s.version = 0;
            stats_.last_reject = reject;
            ++stats_.handshakes_failed;
            warn("NPC 서버가 붙지 못했다 — " + advice(reject));
            shut(s, kByeRejected);
            return true;
        }
        stats_.last_reject = 0;
        stats_.protocol_version = s.version;
        ++stats_.session;
        s.last_received = Clock::now();
        return true;
    }

    void serve(Session& s) {
        const auto now = Clock::now();
        if (now >= s.next_beat) {
            std::vector<std::uint8_t> beat(npc_wire::kHeartbeatSize);
            npc_wire::encode(beat.data(), npc_wire::Heartbeat{now_, sequence_});
            frame(s, Kind::Heartbeat, 1, beat);
            s.next_beat = now + std::chrono::seconds(1);
        }
        const bool sent = flush(s);
        const bool alive = receive(s);
        npc_wire::FrameHeader h{};
        bool more = false;
        while (s.open) {
            if (!npc_wire::read_header(s.inbound.data(), s.inbound.size(), h, more)) return shut(s, kByeProtocol);
            if (more) break;
            const std::uint8_t* payload = s.inbound.data() + npc_wire::kHeaderSize;
            if (h.kind == static_cast<std::uint8_t>(Kind::CommandBatch)) {
                if (!read_batch(payload, h)) return shut(s, kByeProtocol);
            } else if (h.kind == static_cast<std::uint8_t>(Kind::Bye)) {
                s.peer_bye = h.payload_length > 0 ? payload[0] : kByeProtocol;
                return shut(s, -1);
            }
            consume(s, h);
        }
        if (!sent || !alive) return shut(s, -1);
        if (now - s.last_received > std::chrono::seconds(3)) shut(s, kByeTimeout);
    }

    // 배치 모양은 협상 결과가 아니라 프레임이 말하는 버전으로 고른다.
    bool read_batch(const std::uint8_t* payload, const npc_wire::FrameHeader& h) {
        std::int32_t declared = 0;
        if (!npc_wire::batch_count(payload, h.payload_length, declared)) return false;
        if (declared <= 0) return true;
        const std::size_t width = h.version >= 2 ? npc_wire::kCommandV2Size : npc_wire::kCommandV1Size;
        if (h.payload_length < 4 + static_cast<std::uint64_t>(declared) * width) return false;
        for (std::int32_t i = 0; i < declared; ++i) {
            const std::uint8_t* p = payload + 4 + static_cast<std::size_t>(i) * width;
            Command c{};
            if (h.version >= 2) npc_wire::decode(p, c);
            else decode_v1(p, c);
            commands_.push_back(c);
            ++stats_.commands_received;
        }
        return true;
    }

    // ------------------------------------------------------------ 핸드셰이크

    void greet(Session& s) {
        const Bundle& b = bundle();
        const auto count = static_cast<std::int32_t>(b.npcs.size());
        if (options_.max_protocol < 2) {
            std::vector<std::uint8_t> p(npc_wire::kHelloSize);
            npc_wire::write_i32(p.data(), 1);
            npc_wire::write_i32(p.data() + 4, b.tick_rate);
            npc_wire::write_i32(p.data() + 8, options_.time_scale);
            npc_wire::write_i32(p.data() + 12, count);
            npc_wire::write_i64(p.data() + 16, now_);
            npc_wire::encode_hash(p.data() + 24, b.content);
            npc_wire::encode_hash(p.data() + 56, b.roster);
            return frame(s, Kind::Hello, 1, p);
        }
        const bool auth = !options_.secret.empty();
        npc_wire::HelloV2 h{};
        h.protocol_version = 2;
        h.min_protocol_version = auth ? 2 : 1;   // 인증을 켰으면 인증이 없는 v1 로 내려가지 않는다
        h.contract_major = b.contract_major;
        h.contract_minor = b.contract_minor;
        h.features = kFeatures | (auth ? kAuth : 0) | (b.dynamic_roster ? kDynamicRoster : 0);
        h.tick_rate = b.tick_rate;
        h.time_scale = options_.time_scale;
        h.npc_count = count;
        h.start_tick = now_;
        h.start_game_minute_of_day = static_cast<std::uint16_t>(b.minute_of_day(now_, options_.time_scale));
        h.shard_id = b.shard;
        h.zone_mask = b.zone_mask;
        h.session_epoch = epoch_;
        h.master_data_structural = b.structural;
        h.master_data_content = b.content;
        h.roster = b.roster;
        if (auth) {
            std::random_device random;   // 운영체제 난수다. 아닌 컴파일러는 위에서 막는다
            s.nonce_a = h.nonce_a = (std::uint64_t{random()} << 32) | random();
            s.nonce_b = h.nonce_b = (std::uint64_t{random()} << 32) | random();
            h.auth = auth::hello_tag(options_.secret, h);
        }
        std::vector<std::uint8_t> p(npc_wire::kHelloV2Size);
        npc_wire::encode(p.data(), h);
        frame(s, Kind::Hello, 2, p);
    }

    // HelloAck 를 판정한다. 0 이면 받아들인 것이다.
    int judge(Session& s, const npc_wire::FrameHeader& h) {
        const std::uint8_t* p = s.inbound.data() + npc_wire::kHeaderSize;
        if (h.version >= 2) {
            if (h.payload_length < npc_wire::kHelloAckV2Size) return 1;
            npc_wire::HelloAckV2 a{};
            npc_wire::decode(p, a);
            if (a.accepted != 1) return a.reject_code ? a.reject_code : 1;
            if (!options_.secret.empty() &&
                !auth::equal(auth::ack_tag(options_.secret, a, s.nonce_a, s.nonce_b), a.auth)) return 6;
            s.version = a.protocol_version;
            s.ext_slots = (a.features & kExtSlots) != 0;
            if (a.content_hash_warning)
                warn("NPC 서버가 다른 내용의 세계를 읽고 있다. 번호는 같아서 붙었다. 번들을 다시 뽑아 맞춘다");
            return 0;
        }
        if (h.payload_length < npc_wire::kHelloAckSize) return 1;
        if (p[80] != 1) return p[81] ? p[81] : 1;
        if (!options_.secret.empty()) return 6;   // v1 답에는 태그가 없다. 받으면 인증을 건너뛰는 길이 된다
        s.version = 1;
        return 0;
    }

    static std::string advice(int reject) {
        switch (reject) {
            case 1: return "와이어 버전이 맞지 않거나 NPC 서버가 아닌 상대다(ProtocolVersion)";
            case 2: return "세계가 다르다(MasterDataMismatch). NPC 서버가 읽는 폴더에서 번들을 다시 뽑는다: npc export link-bundle";
            case 3: return "NPC 목록이 다르다(RosterMismatch). 번들을 뽑을 때의 --npcs · --zone · --shard · --dynamic-roster 를 NPC 서버와 같게 한다";
            case 4: return "배속이 다르다(TimeScaleMismatch). time_scale 과 NPC 서버의 --time-scale 을 같게 한다";
            case 5: return "계약 주 버전이 다르다(ContractMismatch). SDK 와 NPC 서버의 버전을 맞춘다";
            case 6: return "인증이 맞지 않는다(AuthFailed). 양쪽의 NPC_LINK_SECRET 가 같은지, 한쪽만 켜지 않았는지 본다";
            case 7: return "맡은 샤드가 다르다(ShardMismatch). 번들의 --shard 와 NPC 서버의 --shard 를 같게 한다";
            default: return "거절 코드 " + std::to_string(reject);
        }
    }

    // ------------------------------------------------------------ 바이트

    static void encode_v1(std::uint8_t* p, const Event& e) {
        npc_wire::write_i64(p, e.sequence);
        npc_wire::write_i64(p + 8, e.occurred_at);
        npc_wire::write_i32(p + 16, e.npc);
        npc_wire::write_i32(p + 20, e.other_npc);
        npc_wire::write_i32(p + 24, e.player);
        npc_wire::write_i32(p + 28, e.amount);
        npc_wire::write_u32(p + 32, e.correlation);
        npc_wire::write_f32(p + 36, e.pos_x);
        npc_wire::write_f32(p + 40, e.pos_y);
        npc_wire::write_f32(p + 44, e.pos_z);
        npc_wire::write_f32(p + 48, e.heading);
        npc_wire::write_u16(p + 52, e.poi);
        npc_wire::write_u16(p + 54, e.zone);
        npc_wire::write_u16(p + 56, e.item);
        npc_wire::write_i16(p + 58, e.hp);
        npc_wire::write_i16(p + 60, e.stamina);
        p[62] = e.kind;
        p[63] = e.code;
    }

    static void decode_v1(const std::uint8_t* p, Command& c) {
        c.issued_at = npc_wire::read_i64(p);
        c.npc = npc_wire::read_i32(p + 8);
        c.target_npc = npc_wire::read_i32(p + 12);
        c.target_player = npc_wire::read_i32(p + 16);
        c.amount = npc_wire::read_i32(p + 20);
        c.correlation = npc_wire::read_u32(p + 24);
        c.pos_x = npc_wire::read_f32(p + 28);
        c.pos_y = npc_wire::read_f32(p + 32);
        c.pos_z = npc_wire::read_f32(p + 36);
        c.target_poi = npc_wire::read_u16(p + 40);
        c.item = npc_wire::read_u16(p + 42);
        c.animation = npc_wire::read_u16(p + 44);
        c.dialogue = npc_wire::read_u16(p + 46);
        c.archetype = npc_wire::read_u16(p + 48);
        c.zone = npc_wire::read_u16(p + 50);
        c.kind = p[52];
        c.priority = p[53];
        c.visual = p[54];
        c.flags = p[55];
    }

    static void frame(Session& s, Kind kind, std::uint8_t version, const std::vector<std::uint8_t>& payload) {
        std::uint8_t header[npc_wire::kHeaderSize];
        npc_wire::write_header(header, kind, version, static_cast<std::uint32_t>(payload.size()));
        s.outbound.insert(s.outbound.end(), header, header + sizeof(header));
        s.outbound.insert(s.outbound.end(), payload.begin(), payload.end());
    }

    static void consume(Session& s, const npc_wire::FrameHeader& h) {
        s.inbound.erase(s.inbound.begin(),
                        s.inbound.begin() + static_cast<std::ptrdiff_t>(npc_wire::kHeaderSize + h.payload_length));
    }

    static bool flush(Session& s) {
        std::size_t sent = 0;
        bool ok = true;
        while (sent < s.outbound.size()) {
            const auto n = ::send(s.socket.get(), reinterpret_cast<const char*>(s.outbound.data() + sent),
                                  static_cast<int>(std::min<std::size_t>(s.outbound.size() - sent, 1u << 20)),
                                  detail::kSendFlags);
            if (n <= 0) {
                ok = detail::would_block();
                break;
            }
            sent += static_cast<std::size_t>(n);
        }
        s.outbound.erase(s.outbound.begin(), s.outbound.begin() + static_cast<std::ptrdiff_t>(sent));
        return ok;
    }

    // 와 있는 만큼 읽는다. 상대가 끊었으면 false.
    static bool receive(Session& s) {
        char part[65536];
        while (true) {
            const auto n = ::recv(s.socket.get(), part, sizeof(part), 0);
            if (n == 0) return false;
            if (n < 0) return detail::would_block();
            s.inbound.insert(s.inbound.end(), part, part + n);
            s.last_received = Clock::now();
        }
    }

    // 이유를 알리고 닫는다. -1 이면 알리지 않는다.
    static void shut(Session& s, int bye) {
        if (!s.open) return;
        s.open = false;
        if (bye >= 0) {
            frame(s, Kind::Bye, 1, {static_cast<std::uint8_t>(bye)});
            flush(s);
        }
        s.socket.close();
    }

    void listen() {
        detail::startup();
        sockaddr_in address{};
        address.sin_family = AF_INET;
        address.sin_port = htons(options_.port);
        if (::inet_pton(AF_INET, options_.address.c_str(), &address.sin_addr) != 1)
            throw std::invalid_argument("IPv4 주소가 아니다: " + options_.address);
        listener_ = detail::Socket(::socket(AF_INET, SOCK_STREAM, IPPROTO_TCP));
#ifndef _WIN32
        const int on = 1;
        ::setsockopt(listener_.get(), SOL_SOCKET, SO_REUSEADDR, &on, sizeof(on));
#endif
        socklen_t size = sizeof(address);
        if (!listener_.valid() || ::bind(listener_.get(), reinterpret_cast<sockaddr*>(&address), size) != 0 ||
            ::listen(listener_.get(), 8) != 0 ||
            ::getsockname(listener_.get(), reinterpret_cast<sockaddr*>(&address), &size) != 0)
            throw std::runtime_error("포트 " + std::to_string(options_.port) + " 를 열 수 없다. 이미 쓰고 있는지 본다");
        detail::non_blocking(listener_.get());
        port_ = ntohs(address.sin_port);
    }

    void warn(const std::string& text) {
        ++stats_.warnings;
        if (options_.on_warning) options_.on_warning(text);
    }

    SidecarOptions options_;
    SidecarStats stats_;
    detail::Socket listener_;
    std::uint16_t port_ = 0;
    std::int64_t now_ = 0, sequence_ = 0;
    std::uint32_t epoch_ = 0, alias_ = 0x80000000u;
    std::uint64_t order_ = 0;
    std::uint8_t time_of_day_ = 0;
    std::vector<std::unique_ptr<Session>> joining_;
    std::unique_ptr<Session> ready_, active_;
    std::int64_t resynced_at_ = -kResyncAlignment;
    std::vector<Event> staged_;
    std::deque<Command> commands_;
    std::map<std::uint32_t, Pending> pending_;
    std::vector<Actor> actors_;
    std::map<std::int32_t, std::size_t> index_;
    std::vector<std::uint8_t> region_, climate_;
    Open nearby_, combat_, hostile_;
};

// ---------------------------------------------------------------- 근접

// 플레이어가 NPC 곁에 왔는지 재서 알린다. NPC 마다 0.5초에 한 번, 다섯 틱에 나눠 잰다. 200m 안이면 켜고 220m 밖이면 끈다.
// NPC 하나에 가장 가까운 플레이어 한 명만 알린다. 적대 판정은 게임이 한다.
class ProximityTracker {
public:
    static constexpr std::int64_t kPeriod = 5;
    static constexpr float kEnter = 200, kLeave = 220;

    explicit ProximityTracker(Sidecar& npc) : npc_(npc) {}

    void set_player(std::int32_t player, Position p, bool hostile = false, std::uint16_t faction = 0,
                    std::uint16_t instance = 0) {
        players_[player] = {p, hostile, faction, instance};
    }
    void remove_player(std::int32_t player) { players_.erase(player); }

    // 재서 바뀐 것만 넣는다. publish_tick 앞에서 틱마다 부른다.
    void update(std::int64_t tick) {
        // 재동기화가 근접을 방금 다시 알렸다. 같은 NPC 에 두 건이 몰리지 않게 한 주기를 비운다.
        if (tick - npc_.resynced_at() < kPeriod) return;
        const std::vector<Actor>& actors = npc_.actors();
        for (auto i = static_cast<std::size_t>(tick % kPeriod); i < actors.size(); i += kPeriod) {
            const Actor& a = actors[i];
            if (a.alive) measure(a);
            else observed_.erase(a.id);
        }
    }

private:
    struct Player {
        Position position;
        bool hostile;
        std::uint16_t faction, instance;
    };

    void measure(const Actor& a) {
        float nearest = std::numeric_limits<float>::infinity();
        std::int32_t who = 0;
        for (const auto& [id, p] : players_) {
            if (p.instance != a.instance) continue;
            const float dx = p.position.x - a.position.x, dy = p.position.y - a.position.y, dz = p.position.z - a.position.z;
            const float d = std::sqrt(dx * dx + dy * dy + dz * dz);
            if (d < nearest) {
                nearest = d;
                who = id;
            }
        }
        const auto before = observed_.find(a.id);
        const bool was = before != observed_.end();
        const std::pair<std::int32_t, bool> old = was ? before->second : std::pair<std::int32_t, bool>{0, false};
        const bool now = was ? nearest < kLeave : nearest <= kEnter;
        if (now != was) {
            Event e = make_event(EventKind::PlayerProximity, a.id, now ? 0 : 1);
            e.player = now ? who : old.first;
            e.amount = std::isfinite(nearest) ? static_cast<std::int32_t>(nearest) : std::numeric_limits<std::int32_t>::max();
            e.instance = a.instance;
            npc_.submit(e);
        }
        if (!now) {
            observed_.erase(a.id);
            return;
        }
        const Player& p = players_.at(who);
        if (p.hostile != old.second) {
            Event e = make_event(EventKind::PlayerHostility, a.id, p.hostile ? 1 : 0);
            e.player = p.hostile ? who : old.first;
            e.faction = p.faction;
            e.instance = a.instance;
            npc_.submit(e);
        }
        observed_[a.id] = {who, p.hostile};
    }

    Sidecar& npc_;
    std::map<std::int32_t, Player> players_;
    std::map<std::int32_t, std::pair<std::int32_t, bool>> observed_;
};

}  // namespace npc

#endif  // NPC_SIDECAR_HPP
