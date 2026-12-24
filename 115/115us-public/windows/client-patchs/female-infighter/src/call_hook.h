#pragma once
#include "native_abi.h"
namespace fi115::abi {
// This US call is preceded by a 3-byte MOV: the complete 8-byte unit is
// aligned. Patch both instructions with one CAS, never write a torn rel32.
class CallHook {
public:
    enum class Result { Ok, Invalid, Mismatch, Allocate, Protect, Threads, Busy, RestoreProtection, Flush };
    Result install(const Memory&, std::uintptr_t aligned_site, const unsigned char (&before)[8], std::uintptr_t callback);
    bool installed() const { return installed_; }
    static bool encode(std::uintptr_t site, std::uintptr_t target, const unsigned char (&before)[8], unsigned char (&after)[8]);
private:
    bool installed_ = false;
    void* bridge_ = nullptr; // Pinned with plugin after a successful patch.
};
}
