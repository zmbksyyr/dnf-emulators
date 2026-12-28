#include "registrar_hook.h"

namespace fi115 {
RegistrarHook* RegistrarHook::active_ = nullptr;
abi::PointerHook::Result RegistrarHook::install(const abi::Memory& memory, std::uintptr_t slot,
    std::uintptr_t original, After after, void* context, Fault fault) {
    if (active_ || !after || !fault) return abi::PointerHook::Result::Invalid;
    original_ = original; after_ = after; context_ = context; fault_ = fault;
    active_ = this;
    const auto result = hook_.install(memory, slot, original, reinterpret_cast<std::uintptr_t>(&bridge));
    if (!hook_.installed()) active_ = nullptr;
    return result;
}
abi::PointerHook::Result RegistrarHook::remove(const abi::Memory& memory) {
    const auto result = hook_.remove(memory);
    // This does not quiesce in-flight native calls. Production retains/pins
    // the plugin and registry for process lifetime even after removing slots.
    if (!hook_.installed() && active_ == this) active_ = nullptr;
    return result;
}
std::uintptr_t __fastcall RegistrarHook::bridge(std::uintptr_t actor) {
    auto self = active_;
    if (!self) return 0;
    using Original = std::uintptr_t (__fastcall*)(std::uintptr_t);
    const auto result = reinterpret_cast<Original>(self->original_)(actor);
    try { self->after_(actor, self->context_); }
    catch (...) { try { self->fault_(actor, self->context_); } catch (...) {} }
    return result;
}
}
