#pragma once
#include "native_abi.h"

namespace fi115::abi {
class VerifiedImage {
public:
    bool bind(const Memory&, std::uintptr_t base);
    const Bindings& calls() const { return calls_; }
    const Vtable& vtable() const { return vtable_; }
    bool ready() const { return ready_; }
    std::uintptr_t registrar_slot() const { return registrar_slot_; }
private:
    Bindings calls_;
    Vtable vtable_;
    bool ready_ = false;
    std::uintptr_t registrar_slot_ = 0;
};
}
