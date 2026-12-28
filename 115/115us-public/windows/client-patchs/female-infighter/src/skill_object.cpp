#include "skill_object.h"
#include <cstring>

namespace fi115::abi {
SkillObject::~SkillObject() {
    native_destroy(1);
}
std::uintptr_t SkillObject::native_destroy(std::uint8_t flags) {
    if (!object_) return 0;
    // Restore before invoking the game's scalar deleting destructor. That
    // destructor releases native containers, shared/weak references and the
    // game allocation; the plugin's CRT must never free any of those.
    const auto object = object_;
    object_ = 0;
    registered_ = false;
    *reinterpret_cast<std::uintptr_t*>(object) = original_vtable_;
    using Destroy = std::uintptr_t (__fastcall*)(std::uintptr_t, std::uint8_t);
    return reinterpret_cast<Destroy>(destroy_)(object, flags);
}
std::uintptr_t SkillObject::native_exit(std::uint32_t previous, std::uint32_t next) const {
    if (!object_) return 0;
    using Exit = std::uintptr_t (__fastcall*)(std::uintptr_t, std::uint32_t, std::uint32_t);
    return reinterpret_cast<Exit>(exit_)(object_, previous, next);
}
void SkillObject::native_hit(std::uintptr_t target, std::uintptr_t info, std::uint8_t flag, std::uint8_t extra) const {
    if (!object_) return;
    using Hit = void (__fastcall*)(std::uintptr_t, std::uintptr_t, std::uintptr_t, std::uint8_t, std::uint8_t);
    reinterpret_cast<Hit>(hit_)(object_, target, info, flag, extra);
}
std::unique_ptr<SkillObject> SkillObject::prepare(const Memory& memory, const Bindings& bindings,
    const Vtable& verified_vtable, std::uintptr_t actor, std::uint32_t skill,
    std::uint32_t state, const Callbacks& callbacks) {
    const auto original_vtable = verified_vtable.address();
    if (!bindings.ready() || !actor || original_vtable < sizeof(std::uintptr_t) ||
        !callbacks.start || !callbacks.proc || !callbacks.try_cast || !callbacks.animation_event ||
        !callbacks.destroy || !callbacks.exit || !callbacks.hit) return {};
    if (callbacks.override_count && (!callbacks.overrides || (skill != 285 && skill != 286))) return {};
    for (std::size_t i = 0; i < callbacks.override_count; ++i) {
        const auto& item = callbacks.overrides[i];
        // These are the independently verified base-action extension queries.
        const auto slot = item.byte_slot;
        if (!item.function || (slot != 976 && slot != 984 &&
            slot != 1704 && slot != 1720 && slot != 1728 && slot != 1736 && slot != 1744 && slot != 1752 &&
            slot != 1760 && slot != 1768 && slot != 1776 && slot != 1784 && slot != 1800 &&
            slot != 1808 && slot != 1816 && slot != 1824 && slot != 1832 && slot != 1840 && slot != 1848)) return {};
        for (std::size_t j = 0; j < i; ++j)
            if (callbacks.overrides[j].byte_slot == slot) return {};
    }
    using Eligible = std::uint8_t (__fastcall*)(std::uintptr_t, std::uint32_t, std::uint32_t);
    if (!reinterpret_cast<Eligible>(bindings.get(Entry::Eligible))(actor, state, skill)) return {};
    auto result = std::unique_ptr<SkillObject>(new SkillObject);
    if (!verified_vtable.snapshot(memory, result->vtable_)) return {};
    // Include the MSVC complete-object-locator at [-1]. Secondary vtables and
    // all unmodified methods retain the original native implementation.
    if (!result->vtable_[0] || result->vtable_[1] != bindings.get(Entry::Destroy)) return {};
    using Allocate = std::uintptr_t (__fastcall*)(std::uint64_t);
    const auto allocation = reinterpret_cast<Allocate>(bindings.get(Entry::Allocate))(skill_bytes);
    if (!allocation) return {};
    using Construct = std::uintptr_t (__fastcall*)(std::uintptr_t, std::uintptr_t, std::uint32_t);
    const auto constructed = reinterpret_cast<Construct>(bindings.get(Entry::Construct))(allocation, actor, skill);
    // A native C++ constructor returns this. The known implementation never
    // returns a different object or null; no plugin allocator is substituted.
    result->object_ = allocation;
    result->original_vtable_ = original_vtable;
    result->destroy_ = bindings.get(Entry::Destroy);
    result->actor_ = actor;
    result->skill_ = skill;
    result->state_ = state;
    SkillPrefix prefix{};
    std::uintptr_t actual_vtable = 0, actual_actor = 0;
    if (constructed != allocation || !memory.read(allocation, &actual_vtable, sizeof(actual_vtable)) ||
        actual_vtable != original_vtable || !memory.read(allocation, &prefix, sizeof(prefix)) ||
        prefix.id != skill || !owner(memory, allocation, actual_actor) || actual_actor != actor) return {};
    constexpr std::size_t origin = 1;
    result->exit_ = result->vtable_[origin + 0x2e0 / 8];
    result->hit_ = result->vtable_[origin + 0x480 / 8];
    result->vtable_[origin] = callbacks.destroy;
    result->vtable_[origin + 0x180 / 8] = callbacks.start;
    result->vtable_[origin + 0x188 / 8] = callbacks.proc;
    result->vtable_[origin + 0x1a0 / 8] = callbacks.try_cast;
    // 145D3A230 broadcasts (previous,next) through byte slot736 before start.
    // Slot424 is 145383490: begin cooldown, including deferred/link cooldowns.
    // A cooldown notification must never invalidate a running cast.
    result->vtable_[origin + 0x2e0 / 8] = callbacks.exit;
    result->vtable_[origin + 0x4b0 / 8] = callbacks.animation_event;
    // 145D80680 authorizes the attack, then actor slot 3344 dispatches
    // 145D0A4B0 -> extension slot 0x480. This is the attacker's notification;
    // slot 0x458/0x468 and the defender's notification are different events.
    result->vtable_[origin + 0x480 / 8] = callbacks.hit;
    for (std::size_t i = 0; i < callbacks.override_count; ++i)
        result->vtable_[origin + callbacks.overrides[i].byte_slot / 8] = callbacks.overrides[i].function;
    *reinterpret_cast<std::uintptr_t*>(allocation) = reinterpret_cast<std::uintptr_t>(result->vtable_.data() + origin);
    return result;
}
bool SkillObject::register_native(const Memory& memory, const Bindings& bindings) {
    if (!object_ || registered_ || !bindings.ready()) return false;
    std::uintptr_t actor = 0;
    if (!owner(memory, object_, actor) || actor != actor_) return false;
    // Set before the call: a synchronous destroy resets it. Never overwrite
    // that reset after Register returns.
    registered_ = true;
    using Register = void (__fastcall*)(std::uintptr_t, std::uintptr_t, std::uint32_t, std::uint32_t);
    reinterpret_cast<Register>(bindings.get(Entry::Register))(actor_, object_, state_, skill_);
    return object_ && registered_;
}
}
