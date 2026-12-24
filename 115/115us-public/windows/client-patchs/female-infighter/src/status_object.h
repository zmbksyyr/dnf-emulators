#pragma once
#include "native_abi.h"
#include <memory>
#include <vector>

namespace fi115::abi {
struct StatusValue { std::int32_t type; bool percent; float value; };
// Owns a native shared reference. Only this appendage is ever removed; keys
// already used by the actor are rejected. All calls run on native callbacks.
class StatusObject {
public:
    static std::unique_ptr<StatusObject> create(const Memory&, const Bindings&, std::uintptr_t skill,
                                               std::uint64_t key, const std::vector<StatusValue>&,
                                               std::int32_t max_stacks = -1);
    static std::unique_ptr<StatusObject> create_guard(const Memory&, const Bindings&, std::uintptr_t skill,
        std::uint64_t key, std::int32_t left_percent, std::int32_t duration_ms, bool invincible);
    static std::unique_ptr<StatusObject> create_grab(const Memory&, const Bindings&, std::uintptr_t skill,
        const Target&, std::uint64_t key, std::int32_t duration_ms);
    static bool create_hold(const Memory&, const Bindings&, std::uintptr_t skill, const Target&,
        std::unique_ptr<StatusObject>& result);
    static bool create_attraction(const Memory&, const Bindings&, std::uintptr_t skill, const Target&,
        std::uint64_t key, std::int32_t dx, std::int32_t dy, float speed_x, float speed_y,
        std::int32_t interval, std::unique_ptr<StatusObject>& result);
    ~StatusObject();
    StatusObject(const StatusObject&) = delete;
    StatusObject& operator=(const StatusObject&) = delete;
    bool attached() const;
    bool remove();
    void abandon() { published_ = false; }
    std::uintptr_t address() const { return shared_.object; }
private:
    StatusObject(const Memory& m, const Bindings& b, std::uintptr_t skill, std::uintptr_t actor,
                 std::uintptr_t control, std::uint64_t key)
        : memory_(m), bindings_(b), skill_(skill), actor_(actor), control_(control), key_(key), owner_actor_(actor) {}
    bool live_owner() const;
    bool publish(std::int32_t max_stacks);
    const Memory& memory_;
    const Bindings& bindings_;
    std::uintptr_t skill_, actor_, control_;
    std::uint64_t key_;
    std::uintptr_t owner_actor_;
    Target target_;
    SharedObject shared_;
    bool published_ = false;
    bool keep_dead_target_ = false;
};
}
