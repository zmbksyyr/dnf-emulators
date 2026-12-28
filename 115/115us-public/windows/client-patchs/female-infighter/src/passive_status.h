#pragma once
#include "behavior.h"
#include "status_object.h"

namespace fi115 {
// Only compatibility metadata lives in the program. Learned values always
// come from this actor's current native PVF level columns.
class PassiveStatus {
public:
    PassiveStatus(const abi::Memory&, const abi::Bindings&, std::uintptr_t skill, const Program&);
    bool refresh();
    bool clear();
private:
    struct Rule { int type; unsigned column; float factor; bool percent; };
    const abi::Memory& memory_;
    const abi::Bindings& bindings_;
    std::uintptr_t skill_, definition_ = 0;
    std::uint64_t key_;
    abi::Calls calls_;
    std::vector<Rule> rules_;
    std::vector<abi::StatusValue> values_;
    std::unique_ptr<abi::StatusObject> status_;
    bool valid_ = true, busy_ = false, cancel_ = false;
};
}
