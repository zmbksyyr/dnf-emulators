#pragma once
#include "native_abi.h"

namespace fi115 {
// A successful manual buff cast enables native PVF damage rules. State exit
// does not remove a persistent buff. Refresh/unlearn/destruction do.
class DamageBuff {
public:
    explicit DamageBuff(const abi::Calls& calls) : calls_(calls) {}
    DamageBuff(const DamageBuff&) = delete;
    DamageBuff& operator=(const DamageBuff&) = delete;
    ~DamageBuff();
    bool complete();
    bool refresh();
    bool clear();
    bool active() const { return definition_ != 0; }
private:
    bool enable(std::uintptr_t definition, std::int32_t level);
    abi::Calls calls_;
    std::uintptr_t definition_ = 0;
    std::int32_t level_ = 0;
    bool busy_ = false, cancel_ = false;
};
}
