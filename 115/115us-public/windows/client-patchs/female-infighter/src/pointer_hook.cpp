#define WIN32_LEAN_AND_MEAN
#define NOMINMAX
#include <windows.h>
#include "pointer_hook.h"

namespace fi115::abi {
PointerHook::Result PointerHook::install(const Memory& memory, std::uintptr_t slot,
    std::uintptr_t expected, std::uintptr_t replacement) {
    if (installed_ || !slot || slot % alignof(void*) || !expected || !replacement || expected == replacement)
        return Result::Invalid;
    slot_ = slot; original_ = expected; replacement_ = replacement;
    return exchange(memory, expected, replacement, true);
}
PointerHook::Result PointerHook::remove(const Memory& memory) {
    if (!installed_) return Result::Invalid;
    return exchange(memory, replacement_, original_, false);
}
PointerHook::Result PointerHook::exchange(const Memory& memory, std::uintptr_t expected,
    std::uintptr_t replacement, bool installing) {
    std::uintptr_t current = 0;
    if (!memory.read(slot_, &current, sizeof(current))) return Result::Unreadable;
    if (current != expected) return Result::Mismatch;
    auto slot = reinterpret_cast<void* volatile*>(slot_);
    DWORD before = 0;
    if (!VirtualProtect(reinterpret_cast<void*>(slot_), sizeof(void*), PAGE_READWRITE, &before))
        return Result::Protect;
    const auto previous = reinterpret_cast<std::uintptr_t>(InterlockedCompareExchangePointer(
        slot, reinterpret_cast<void*>(replacement), reinterpret_cast<void*>(expected)));
    const bool changed = previous == expected;
    if (changed) installed_ = installing;
    DWORD ignored = 0;
    const bool restored = VirtualProtect(reinterpret_cast<void*>(slot_), sizeof(void*), before, &ignored) != 0;
    // Even on this failure installed() records whether a callback is live;
    // callers must retain its code and context until safe process shutdown.
    if (!restored) return Result::RestoreProtection;
    return changed ? Result::Ok : Result::Mismatch;
}
}
