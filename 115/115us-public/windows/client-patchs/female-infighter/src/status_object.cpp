#include "status_object.h"
#include <cmath>

namespace fi115::abi {
bool StatusObject::live_owner() const {
    SkillPrefix prefix{};
    std::uintptr_t actor = 0;
    if (!memory_.read(skill_, &prefix, sizeof(prefix)) || prefix.weak_control != control_ ||
        !owner(memory_, skill_, actor) || actor != owner_actor_) return false;
    if (!target_.reference) return true;
    Target current;
    return Calls(memory_, bindings_, skill_).target(target_, current, keep_dead_target_) && current.actor == actor_;
}
bool StatusObject::attached() const {
    if (!published_ || !shared_.object || !live_owner()) return false;
    std::uint8_t active = 0;
    std::uint64_t key = 0;
    return memory_.read(shared_.object + 292, &active, sizeof(active)) && active == 1 &&
        memory_.read(shared_.object + 320, &key, sizeof(key)) && key == key_;
}
bool StatusObject::remove() {
    if (!published_) return true;
    // Actor teardown owns its list. An expired/replaced weak owner must not
    // be passed to the native manager or interrupt a recycled actor address.
    if (!live_owner()) { published_ = false; return true; }
    if (attached()) {
        using Manager = std::uintptr_t (__fastcall*)(std::uintptr_t);
        const auto manager = reinterpret_cast<Manager>(bindings_.get(Entry::StatusManager))(actor_);
        if (!manager) return false;
        using Remove = void (__fastcall*)(std::uintptr_t, std::uintptr_t);
        reinterpret_cast<Remove>(bindings_.get(Entry::StatusRemove))(manager, shared_.object);
        if (attached()) return false;
    }
    published_ = false;
    return true;
}
StatusObject::~StatusObject() {
    remove();
    if (shared_.control) {
        using Release = void (__fastcall*)(SharedObject*);
        reinterpret_cast<Release>(bindings_.get(Entry::ReleaseShared))(&shared_);
    }
}
std::unique_ptr<StatusObject> StatusObject::create(const Memory& m, const Bindings& b,
    std::uintptr_t skill, std::uint64_t key, const std::vector<StatusValue>& values, std::int32_t max_stacks) {
    if (!b.ready() || !key || values.empty() || values.size() > 64 || max_stacks < -1) return {};
    for (const auto& v : values) if (v.type < 0 || !std::isfinite(v.value)) return {};
    SkillPrefix prefix{};
    std::uintptr_t actor = 0;
    if (!m.read(skill, &prefix, sizeof(prefix)) || !owner(m, skill, actor)) return {};
    using Present = std::uint8_t (__fastcall*)(std::uintptr_t, std::uint64_t, std::uintptr_t, std::int32_t);
    const auto present = reinterpret_cast<Present>(b.get(Entry::StatusPresent));
    if (present(actor, key, 0, -1)) return {};
    auto result = std::unique_ptr<StatusObject>(new StatusObject(m, b, skill, actor, prefix.weak_control, key));
    using Construct = SharedObject* (__fastcall*)(SharedObject*, const std::uint32_t*);
    // US kind 100 is CNChangeStatus; 110 kind 97 is CNChangeMonsterCoolTime
    // in US. Use the verified typed constructor and native shared allocator.
    const std::uint32_t kind = 100;
    const auto returned = reinterpret_cast<Construct>(b.get(Entry::StatusConstruct))(&result->shared_, &kind);
    std::uintptr_t add = 0;
    if (returned != &result->shared_ || !result->shared_.object || !result->shared_.control ||
        !virtual_entry(m, result->shared_.object, 1360, add) || add != b.get(Entry::StatusAdd)) return {};
    using Add = void (__fastcall*)(std::uintptr_t, std::int32_t, std::uint8_t, float);
    for (const auto& v : values)
        reinterpret_cast<Add>(add)(result->shared_.object, v.type, v.percent ? 1 : 0, v.value);
    // Native 145D4BBD0 associates status rules with their skill through this
    // setter. It sets origin category 7 and the skill ID without an icon.
    using Skill = void (__fastcall*)(std::uintptr_t, std::int32_t);
    reinterpret_cast<Skill>(b.get(Entry::StatusSkill))(result->shared_.object, static_cast<std::int32_t>(prefix.id));
    if (!result->publish(max_stacks)) return {};
    return result;
}
bool StatusObject::publish(std::int32_t max_stacks) {
    using Present = std::uint8_t (__fastcall*)(std::uintptr_t, std::uint64_t, std::uintptr_t, std::int32_t);
    const auto present = reinterpret_cast<Present>(bindings_.get(Entry::StatusPresent));
    if (!live_owner() || present(actor_, key_, 0, -1)) return false;
    using Attach = void (__fastcall*)(std::uintptr_t, std::uintptr_t, std::uintptr_t, std::uint8_t,
                                      std::uintptr_t*, std::uint64_t, std::int32_t, std::uintptr_t, std::int32_t);
    std::uintptr_t empty = 0; // Native intrusive ref pointer, not std::vector/string.
    published_ = true;
    // 145C01740 consumes argument 7 as a same-key appendage count limit.
    // Lifetime belongs to the appendage's packed duration, set separately.
    reinterpret_cast<Attach>(bindings_.get(Entry::StatusAttach))(actor_, shared_.object, owner_actor_, 0,
                                                        &empty, key_, max_stacks, 0, 0);
    return attached() && present(actor_, key_, 0, -1);
}
std::unique_ptr<StatusObject> StatusObject::create_guard(const Memory& m, const Bindings& b,
    std::uintptr_t skill, std::uint64_t key, std::int32_t left, std::int32_t duration, bool invincible) {
    if (!b.ready() || !key || left < 0 || left > 100 || duration <= 0) return {};
    SkillPrefix prefix{};
    std::uintptr_t actor = 0;
    if (!m.read(skill, &prefix, sizeof(prefix)) || !owner(m, skill, actor)) return {};
    using Present = std::uint8_t (__fastcall*)(std::uintptr_t, std::uint64_t, std::uintptr_t, std::int32_t);
    if (reinterpret_cast<Present>(b.get(Entry::StatusPresent))(actor, key, 0, -1)) return {};
    auto result = std::unique_ptr<StatusObject>(new StatusObject(m, b, skill, actor, prefix.weak_control, key));
    using Construct = SharedObject* (__fastcall*)(SharedObject*, const std::uint32_t*);
    // Factory 144B9A050 case 421 -> CNReduceDamage, independently identified
    // by RTTI and its physical/magical damage callback. Never use 110 kind 424.
    const std::uint32_t kind = 421;
    const auto returned = reinterpret_cast<Construct>(b.get(Entry::GuardConstruct))(&result->shared_, &kind);
    std::uintptr_t damage = 0;
    if (returned != &result->shared_ || !result->shared_.object || !result->shared_.control ||
        !virtual_entry(m, result->shared_.object, 120, damage) || damage != b.get(Entry::GuardDamage)) return {};
    using Rates = void (__fastcall*)(std::uintptr_t, std::int32_t, std::int32_t, std::int32_t);
    reinterpret_cast<Rates>(b.get(Entry::GuardRates))(result->shared_.object,
        invincible ? 0 : left, invincible ? 0 : left, invincible ? 0 : 100);
    using Flag = void (__fastcall*)(std::uintptr_t, std::uint8_t);
    reinterpret_cast<Flag>(b.get(Entry::GuardInvincible))(result->shared_.object, invincible ? 1 : 0);
    using Duration = void (__fastcall*)(std::uintptr_t, std::int32_t);
    reinterpret_cast<Duration>(b.get(Entry::StatusDuration))(result->shared_.object, duration);
    if (!result->publish(-1)) return {};
    return result;
}
std::unique_ptr<StatusObject> Calls::cast_guard(std::uint64_t key, std::int32_t left,
                                              std::int32_t duration, bool invincible) const {
    return StatusObject::create_guard(memory_, bindings_, skill_, key, left, duration, invincible);
}
std::unique_ptr<StatusObject> StatusObject::create_grab(const Memory& m, const Bindings& b,
    std::uintptr_t skill, const Target& target, std::uint64_t key, std::int32_t duration) {
    if (!b.ready() || !key || duration <= 0) return {};
    SkillPrefix prefix{};
    std::uintptr_t actor = 0;
    Target current;
    const Calls calls(m, b, skill);
    if (!m.read(skill, &prefix, sizeof(prefix)) || !owner(m, skill, actor) ||
        !calls.target(target, current) || !current.actor) return {};
    using Present = std::uint8_t (__fastcall*)(std::uintptr_t, std::uint64_t, std::uintptr_t, std::int32_t);
    if (reinterpret_cast<Present>(b.get(Entry::StatusPresent))(current.actor, key, 0, -1)) return {};
    auto result = std::unique_ptr<StatusObject>(new StatusObject(m, b, skill, actor, prefix.weak_control, key));
    result->actor_ = current.actor;
    result->target_ = std::move(current);
    using Construct = SharedObject* (__fastcall*)(SharedObject*, const std::uint32_t*);
    // Native BeginGrab and factory 144B9A050 case188 identify this as
    // CNRevivableActionGrab. The author's 110 factory number142 is retired.
    const std::uint32_t kind = 188;
    const auto returned = reinterpret_cast<Construct>(b.get(Entry::GrabConstruct))(&result->shared_, &kind);
    std::uintptr_t identity = 0;
    if (returned != &result->shared_ || !result->shared_.object || !result->shared_.control ||
        !virtual_entry(m, result->shared_.object, 0, identity) || identity != b.get(Entry::GrabIdentity)) return {};
    using Rates = void (__fastcall*)(std::uintptr_t, std::int32_t, std::int32_t);
    reinterpret_cast<Rates>(b.get(Entry::GrabRates))(result->shared_.object, 150, 150);
    using Flags = void (__fastcall*)(std::uintptr_t, std::uint8_t, std::uint8_t, std::uint8_t);
    reinterpret_cast<Flags>(b.get(Entry::GrabFlags))(result->shared_.object, 1, 1, 1);
    using Flag = void (__fastcall*)(std::uintptr_t, std::uint8_t);
    reinterpret_cast<Flag>(b.get(Entry::GrabEnabled))(result->shared_.object, 1);
    reinterpret_cast<Flag>(b.get(Entry::GrabKeep))(result->shared_.object, 1);
    using Duration = void (__fastcall*)(std::uintptr_t, std::int32_t);
    reinterpret_cast<Duration>(b.get(Entry::StatusDuration))(result->shared_.object, duration);
    if (!result->publish(-1)) return {};
    return result;
}
std::unique_ptr<StatusObject> Calls::grab(const Target& target, std::uint64_t key, std::int32_t duration) const {
    return StatusObject::create_grab(memory_, bindings_, skill_, target, key, duration);
}
bool StatusObject::create_attraction(const Memory& m, const Bindings& b, std::uintptr_t skill,
    const Target& target, std::uint64_t key, std::int32_t dx, std::int32_t dy,
    float speed_x, float speed_y, std::int32_t interval, std::unique_ptr<StatusObject>& out) {
    out.reset();
    if (!b.ready() || !key || !std::isfinite(speed_x) || !std::isfinite(speed_y) ||
        speed_x <= 0 || speed_y <= 0 || interval <= 0) return false;
    SkillPrefix prefix{};
    std::uintptr_t actor = 0;
    Target current;
    const Calls calls(m, b, skill);
    if (!m.read(skill, &prefix, sizeof(prefix)) || !owner(m, skill, actor) ||
        !calls.target(target, current)) return false;
    if (!current.actor) return true;
    using Present = std::uint8_t (__fastcall*)(std::uintptr_t, std::uint64_t, std::uintptr_t, std::int32_t);
    if (reinterpret_cast<Present>(b.get(Entry::StatusPresent))(current.actor, key, 0, -1)) return true;
    auto result = std::unique_ptr<StatusObject>(new StatusObject(m, b, skill, actor, prefix.weak_control, key));
    result->actor_ = current.actor;
    result->target_ = std::move(current);
    using Construct = SharedObject* (__fastcall*)(SharedObject*, const std::uint32_t*);
    // Factory 144B9A050 case80 -> shared CNAttractionForce, 1504 bytes.
    // Native 1408D2D70 uses the same configure/end-at-goal pair before attach.
    const std::uint32_t kind = 80;
    const auto returned = reinterpret_cast<Construct>(b.get(Entry::AttractionConstruct))(&result->shared_, &kind);
    std::uintptr_t identity = 0;
    if (returned != &result->shared_ || !result->shared_.object || !result->shared_.control ||
        !virtual_entry(m, result->shared_.object, 0, identity) || identity != b.get(Entry::AttractionIdentity)) return false;
    using Configure = void (__fastcall*)(std::uintptr_t, std::uintptr_t, std::uint8_t,
        std::int32_t, std::int32_t, float, float, std::uint8_t, std::int32_t);
    // RDX remains a 64-bit actor through 146049180. The decompiler's int
    // prototype truncates it; coordinates are offsets relative to that actor.
    reinterpret_cast<Configure>(b.get(Entry::AttractionConfigure))(result->shared_.object,
        actor, 1, dx, dy, speed_x, speed_y, 1, interval);
    using Flag = void (__fastcall*)(std::uintptr_t, std::uint8_t);
    reinterpret_cast<Flag>(b.get(Entry::AttractionEndAtGoal))(result->shared_.object, 1);
    if (!result->publish(-1)) return false;
    out = std::move(result);
    return true;
}
bool Calls::attract(const Target& target, std::uint64_t key, std::int32_t dx, std::int32_t dy,
    float speed_x, float speed_y, std::int32_t interval, std::unique_ptr<StatusObject>& out) const {
    return StatusObject::create_attraction(memory_, bindings_, skill_, target, key, dx, dy,
        speed_x, speed_y, interval, out);
}
bool StatusObject::create_hold(const Memory& m, const Bindings& b, std::uintptr_t skill,
    const Target& target, std::unique_ptr<StatusObject>& out) {
    out.reset();
    if (!b.ready()) return false;
    constexpr std::uint64_t key = 32595;
    SkillPrefix prefix{};
    std::uintptr_t actor = 0;
    Target current;
    const Calls calls(m, b, skill);
    if (!m.read(skill, &prefix, sizeof(prefix)) || !owner(m, skill, actor) ||
        !calls.target(target, current)) return false;
    if (!current.actor || current.actor == actor) return true;
    using Eligible = std::uint8_t (__fastcall*)(std::uintptr_t, std::uintptr_t, std::uint32_t);
    // 145388450 resolves the skill's native hold rules and target slot3824.
    // This is distinct from ordinary CanGrab(slot3800).
    const auto allowed = reinterpret_cast<Eligible>(b.get(Entry::HoldEligible))(skill, current.actor, prefix.id);
    Target after;
    std::uintptr_t actor_now = 0;
    SkillPrefix prefix_now{};
    if (!calls.target(current, after) || !owner(m, skill, actor_now) ||
        !m.read(skill, &prefix_now, sizeof(prefix_now))) return false;
    if (!allowed || !after.actor || actor_now != actor || prefix_now.weak_control != prefix.weak_control ||
        prefix_now.id != prefix.id) return true;
    using Present = std::uint8_t (__fastcall*)(std::uintptr_t, std::uint64_t, std::uintptr_t, std::int32_t);
    if (reinterpret_cast<Present>(b.get(Entry::StatusPresent))(after.actor, key, 0, -1)) return true;
    auto result = std::unique_ptr<StatusObject>(new StatusObject(m, b, skill, actor, prefix.weak_control, key));
    result->actor_ = after.actor;
    result->target_ = std::move(after);
    result->keep_dead_target_ = true;
    using Construct = SharedObject* (__fastcall*)(SharedObject*, const std::uint32_t*);
    // Factory144B9D9B0 maps US kind143 to CNHoldAndDelayedDie (110:142).
    const std::uint32_t kind = 143;
    const auto returned = reinterpret_cast<Construct>(b.get(Entry::HoldConstruct))(&result->shared_, &kind);
    std::uintptr_t identity = 0;
    if (returned != &result->shared_ || !result->shared_.object || !result->shared_.control ||
        !virtual_entry(m, result->shared_.object, 0, identity) || identity != b.get(Entry::HoldIdentity) ||
        !result->live_owner()) return false;
    using NativeId = std::uint32_t (__fastcall*)(std::uintptr_t);
    const std::uint32_t origin[4] = {1, reinterpret_cast<NativeId>(b.get(Entry::ActorNativeId))(actor), prefix.id, 0};
    if (!result->live_owner()) return false;
    using Origin = void (__fastcall*)(std::uintptr_t, const std::uint32_t*);
    reinterpret_cast<Origin>(b.get(Entry::HoldOrigin))(result->shared_.object, origin);
    using Configure = void (__fastcall*)(std::uintptr_t, std::uint8_t, std::uint8_t, std::uint8_t,
        std::int32_t, std::int32_t, std::int32_t, std::uint32_t);
    reinterpret_cast<Configure>(b.get(Entry::HoldConfigure))(result->shared_.object, 1, 0, 1, 0, 300, 4, 0);
    // Author expires/removes this exact appendage externally; no packed timer
    // writes and no substitution of the ordinary grab duration contract.
    if (!result->publish(-1)) return false;
    out = std::move(result);
    return true;
}
bool Calls::hold(const Target& target, std::unique_ptr<StatusObject>& out) const {
    return StatusObject::create_hold(memory_, bindings_, skill_, target, out);
}
}
