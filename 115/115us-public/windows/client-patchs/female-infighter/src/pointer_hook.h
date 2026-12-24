#pragma once
#include "native_abi.h"

namespace fi115::abi {
// A single aligned native vtable slot. CAS preserves another mod's changes
// both when installing and when restoring. No EXE instructions are patched.
class PointerHook {
public:
    enum class Result { Ok, Invalid, Unreadable, Mismatch, Protect, RestoreProtection };
    Result install(const Memory&, std::uintptr_t slot, std::uintptr_t expected, std::uintptr_t replacement);
    Result remove(const Memory&);
    bool installed() const { return installed_; }
private:
    Result exchange(const Memory&, std::uintptr_t expected, std::uintptr_t replacement, bool installing);
    std::uintptr_t slot_ = 0, original_ = 0, replacement_ = 0;
    bool installed_ = false;
};
}
