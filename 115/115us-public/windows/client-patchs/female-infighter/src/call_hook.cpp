#define WIN32_LEAN_AND_MEAN
#define NOMINMAX
#include <windows.h>
#include <tlhelp32.h>
#include "call_hook.h"
#include <array>
#include <cstring>
#include <vector>

namespace fi115::abi {
bool CallHook::encode(std::uintptr_t site, std::uintptr_t target, const unsigned char (&before)[8], unsigned char (&after)[8]) {
    if (!site || site % 8 || site > UINTPTR_MAX - 8 || !target ||
        before[0] != 0x48 || before[1] != 0x8b || before[2] != 0xce || before[3] != 0xe8) return false;
    const auto delta = static_cast<std::int64_t>(target) - static_cast<std::int64_t>(site + 8);
    if (delta < INT32_MIN || delta > INT32_MAX) return false;
    std::memcpy(after, before, 8);
    const auto rel = static_cast<std::int32_t>(delta);
    std::memcpy(after + 4, &rel, 4);
    return true;
}
CallHook::Result CallHook::install(const Memory& memory, std::uintptr_t site,
    const unsigned char (&before)[8], std::uintptr_t callback) {
    unsigned char after[8]{}, current[8]{};
    if (installed_ || !callback || !encode(site, site + 8, before, after)) return Result::Invalid;
    if (!memory.read(site, current, 8) || std::memcmp(current, before, 8)) return Result::Mismatch;
    SYSTEM_INFO info{}; GetSystemInfo(&info);
    const auto step = static_cast<std::uintptr_t>(info.dwAllocationGranularity);
    const auto center = site & ~(step - 1);
    for (std::uintptr_t distance = step; distance < 0x7fff0000 && !bridge_; distance += step) {
        const std::uintptr_t candidates[] = { center >= distance ? center-distance : 0,
            center <= UINTPTR_MAX-distance ? center+distance : 0 };
        for (const auto address : candidates) {
            if (!address || !encode(site, address, before, after)) continue;
            bridge_ = VirtualAlloc(reinterpret_cast<void*>(address), step, MEM_RESERVE | MEM_COMMIT, PAGE_READWRITE);
            if (bridge_) break;
        }
    }
    if (!bridge_) return Result::Allocate;
    auto discard = [&](Result result) { VirtualFree(bridge_, 0, MEM_RELEASE); bridge_ = nullptr; return result; };
    // RIP-indirect tail jump leaves the original call's return address and
    // Win64 arguments intact, without clobbering a volatile register.
    unsigned char code[14] = {0xff,0x25,0,0,0,0};
    std::memcpy(code + 6, &callback, 8); std::memcpy(bridge_, code, sizeof(code));
    DWORD ignored = 0;
    if (!VirtualProtect(bridge_, step, PAGE_EXECUTE_READ, &ignored)) return discard(Result::Protect);
    if (!FlushInstructionCache(GetCurrentProcess(), bridge_, sizeof(code))) return discard(Result::Flush);
    if (!encode(site, reinterpret_cast<std::uintptr_t>(bridge_), before, after)) return discard(Result::Invalid);
    const auto snapshot = CreateToolhelp32Snapshot(TH32CS_SNAPTHREAD, 0);
    if (snapshot == INVALID_HANDLE_VALUE) return discard(Result::Threads);
    struct Thread { HANDLE handle; bool suspended = false; };
    std::vector<Thread> threads;
    THREADENTRY32 entry{}; entry.dwSize = sizeof(entry);
    bool enumerated = Thread32First(snapshot, &entry) != 0;
    if (enumerated) do {
        if (entry.th32OwnerProcessID != GetCurrentProcessId() || entry.th32ThreadID == GetCurrentThreadId()) continue;
        const auto handle = OpenThread(THREAD_SUSPEND_RESUME | THREAD_GET_CONTEXT | SYNCHRONIZE, FALSE, entry.th32ThreadID);
        // Toolhelp is a snapshot: startup workers may exit before we open
        // them. Only a vanished thread is harmless; access errors still fail.
        if (!handle) {
            if (GetLastError() == ERROR_INVALID_PARAMETER) continue;
            enumerated = false; break;
        }
        threads.push_back({handle, false});
    } while (Thread32Next(snapshot, &entry));
    CloseHandle(snapshot);
    Result result = enumerated ? Result::Ok : Result::Threads;
    // No heap allocations occur while another thread may hold allocator locks.
    for (auto& thread : threads) {
        if (result != Result::Ok) break;
        if (WaitForSingleObject(thread.handle, 0) == WAIT_OBJECT_0) continue;
        if (SuspendThread(thread.handle) == static_cast<DWORD>(-1)) {
            if (WaitForSingleObject(thread.handle, 0) == WAIT_OBJECT_0) continue;
            result = Result::Threads; break;
        }
        thread.suspended = true;
        CONTEXT context{}; context.ContextFlags = CONTEXT_CONTROL;
        if (!GetThreadContext(thread.handle, &context)) {
            if (WaitForSingleObject(thread.handle, 0) != WAIT_OBJECT_0) result = Result::Threads;
        }
        else if (context.Rip >= site && context.Rip < site + 8) result = Result::Busy;
    }
    DWORD protection = 0;
    if (result == Result::Ok) {
        if (!VirtualProtect(reinterpret_cast<void*>(site), 8, PAGE_EXECUTE_READWRITE, &protection)) result = Result::Protect;
        else {
            LONG64 old_value = 0, new_value = 0;
            std::memcpy(&old_value, before, 8); std::memcpy(&new_value, after, 8);
            installed_ = InterlockedCompareExchange64(reinterpret_cast<volatile LONG64*>(site), new_value, old_value) == old_value;
            result = installed_ ? Result::Ok : Result::Mismatch;
            if (installed_ && !FlushInstructionCache(GetCurrentProcess(), reinterpret_cast<void*>(site), 8)) result = Result::Flush;
            if (!VirtualProtect(reinterpret_cast<void*>(site), 8, protection, &ignored)) result = Result::RestoreProtection;
        }
    }
    for (auto& thread : threads) {
        if (thread.suspended) ResumeThread(thread.handle);
        CloseHandle(thread.handle);
    }
    return installed_ ? result : discard(result);
}
}
