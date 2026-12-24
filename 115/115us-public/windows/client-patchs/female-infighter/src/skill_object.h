#pragma once
#include "native_abi.h"
#include <memory>

namespace fi115::abi {
struct Callbacks {
    std::uintptr_t start, proc, try_cast, animation_event, destroy, exit, hit;
    struct Override { std::size_t byte_slot; std::uintptr_t function; };
    const Override* overrides = nullptr;
    std::size_t override_count = 0;
};

// Keeps the private primary vtable alive until native deletion. The registry
// stores weak refs, but 145CBD2E0 -> 142A8C3E0 explicitly destroys live skills.
// The destructor bridge must call native_destroy before discarding the handle.
class SkillObject {
public:
    ~SkillObject();
    SkillObject(const SkillObject&) = delete;
    SkillObject& operator=(const SkillObject&) = delete;
    std::uintptr_t address() const { return object_; }
    bool registered() const { return registered_; }
    std::uintptr_t native_destroy(std::uint8_t flags);
    // Publish the returned handle in the callback registry before registering.
    // Register may synchronously call or delete the skill.
    static std::unique_ptr<SkillObject> prepare(const Memory&, const Bindings&,
        const Vtable& original_vtable, std::uintptr_t actor,
        std::uint32_t skill, std::uint32_t state, const Callbacks&);
    bool register_native(const Memory&, const Bindings&);
    std::uintptr_t native_exit(std::uint32_t previous, std::uint32_t next) const;
    void native_hit(std::uintptr_t target, std::uintptr_t info, std::uint8_t flag, std::uint8_t extra) const;
private:
    SkillObject() = default;
    std::array<std::uintptr_t, primary_vtable_entries + 1> vtable_{};
    std::uintptr_t object_ = 0, original_vtable_ = 0, destroy_ = 0;
    std::uintptr_t actor_ = 0, exit_ = 0, hit_ = 0;
    std::uint32_t skill_ = 0, state_ = 0;
    bool registered_ = false;
};
}
