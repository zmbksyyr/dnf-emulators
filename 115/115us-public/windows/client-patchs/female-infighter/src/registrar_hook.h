#pragma once
#include "pointer_hook.h"

namespace fi115 {
class RegistrarHook {
public:
    using After = void (*)(std::uintptr_t actor, void* context);
    using Fault = void (*)(std::uintptr_t actor, void* context);
    abi::PointerHook::Result install(const abi::Memory&, std::uintptr_t slot,
        std::uintptr_t original, After, void* context, Fault);
    abi::PointerHook::Result remove(const abi::Memory&);
    bool installed() const { return hook_.installed(); }
private:
    static std::uintptr_t __fastcall bridge(std::uintptr_t actor);
    abi::PointerHook hook_;
    std::uintptr_t original_ = 0;
    After after_ = nullptr;
    Fault fault_ = nullptr;
    void* context_ = nullptr;
    static RegistrarHook* active_;
};
}
