#define WIN32_LEAN_AND_MEAN
#include "../plugin_api.h"
#include "logging.h"
#include "network.h"
#include <MinHook.h>
#include <dbghelp.h>
#include <cstdint>
#include <cstring>
#include <cwchar>
#include <string>

bool LoadConfiguredPlugins(const std::wstring& clientDirectory);

namespace {
INIT_ONCE once = INIT_ONCE_STATIC_INIT;
BOOL initialized = FALSE;
using NativeLog = uintptr_t (*)(void*, const void*, const void*, unsigned, const wchar_t*);
NativeLog originalLog;
LONG exceptionRecorded;
FILETIME processCreated{};

uintptr_t Log(void* logger, const void* file, const void* function, unsigned line,
              const wchar_t* message) {
    LoggingObserve(line, message);
    return originalLog(logger, file, function, line, message);
}

LONG CALLBACK ExceptionObserver(EXCEPTION_POINTERS* e) {
    const DWORD saved = GetLastError();
    const DWORD code = e->ExceptionRecord->ExceptionCode;
    if ((code != EXCEPTION_ACCESS_VIOLATION && code != EXCEPTION_ILLEGAL_INSTRUCTION &&
         code != EXCEPTION_STACK_OVERFLOW && code != 0xc0000409) ||
        InterlockedCompareExchange(&exceptionRecorded, 1, 0))
        return EXCEPTION_CONTINUE_SEARCH;
    wchar_t record[400];
    swprintf_s(record,
        L"first-exception code=%08lX tid=%lu address=%p rip=%llX rsp=%llX rcx=%llX rdx=%llX r8=%llX r9=%llX",
        code, GetCurrentThreadId(), e->ExceptionRecord->ExceptionAddress,
        e->ContextRecord->Rip, e->ContextRecord->Rsp, e->ContextRecord->Rcx,
        e->ContextRecord->Rdx, e->ContextRecord->R8, e->ContextRecord->R9);
    LoggingHost(record);
    LoggingFlush(200);
    if (!*LoggingDirectory()) {
        SetLastError(saved);
        return EXCEPTION_CONTINUE_SEARCH;
    }
    wchar_t path[1024];
    swprintf_s(path, L"%s\\DNF-%lu-%08lX%08lX-first-exception.dmp",
               LoggingDirectory(), GetCurrentProcessId(), processCreated.dwHighDateTime,
               processCreated.dwLowDateTime);
    HANDLE file = CreateFileW(path, GENERIC_WRITE, FILE_SHARE_READ, nullptr, CREATE_NEW,
                              FILE_ATTRIBUTE_NORMAL, nullptr);
    if (file != INVALID_HANDLE_VALUE) {
        MINIDUMP_EXCEPTION_INFORMATION info{GetCurrentThreadId(), e, FALSE};
        const auto type = static_cast<MINIDUMP_TYPE>(
            MiniDumpWithIndirectlyReferencedMemory | MiniDumpScanMemory);
        const BOOL ok = MiniDumpWriteDump(GetCurrentProcess(), GetCurrentProcessId(),
                                         file, type, &info, nullptr, nullptr);
        CloseHandle(file);
        LoggingHost(ok ? L"first-exception dump-written" : L"first-exception dump-failed");
        LoggingFlush(200);
    }
    SetLastError(saved);
    return EXCEPTION_CONTINUE_SEARCH;
}

bool InitializeHost(const std::wstring& directory) {
    LoggingInitialize(directory.c_str());
    FILETIME exited{}, kernel{}, user{};
    if (!GetProcessTimes(GetCurrentProcess(), &processCreated, &exited, &kernel, &user))
        return false;
    LoggingHost(L"GameNative initialized with network restrictions");
    auto sink = reinterpret_cast<void*>(
        reinterpret_cast<uintptr_t>(GetModuleHandleW(nullptr)) + 0x6443970);
    const unsigned char expected[]{
        0x48,0x8b,0xc4,0x55,0x41,0x54,0x41,0x55,0x41,0x56,0x41,0x57};
    if (memcmp(sink, expected, sizeof(expected)) ||
        MH_CreateHook(sink, reinterpret_cast<void*>(Log),
                      reinterpret_cast<void**>(&originalLog)) != MH_OK ||
        MH_EnableHook(sink) != MH_OK) {
        LoggingHost(L"native-log-hook-failed");
        return false;
    }
    if (!AddVectoredExceptionHandler(1, ExceptionObserver)) {
        LoggingHost(L"exception-observer-failed");
        return false;
    }
    LoggingHost(L"GameNative native logging active");
    return LoadConfiguredPlugins(directory);
}

BOOL CALLBACK InitializeOnce(PINIT_ONCE, PVOID, PVOID*) {
    wchar_t path[MAX_PATH];
    const DWORD length = GetModuleFileNameW(nullptr, path, _countof(path));
    if (!length || length >= _countof(path)) return TRUE;
    std::wstring directory(path, length);
    const auto slash = directory.find_last_of(L'\\');
    if (slash == std::wstring::npos) return TRUE;
    directory.resize(slash);

    initialized = InitializeHost(directory) ? TRUE : FALSE;
    LoggingFlush(200);
    return TRUE;
}
}

extern "C" __declspec(dllexport) extern const ClientPatchVersionInfo ClientPatchPluginHostVersion = {
    ClientPatchVersionMagic, sizeof(ClientPatchVersionInfo), ClientPatchHostApi, 0x01000000, 0, 0, 0, 0,
};

extern "C" __declspec(dllexport) BOOL Initialize() {
    const DWORD saved = GetLastError();
    const BOOL ok = InitOnceExecuteOnce(&once, InitializeOnce, nullptr, nullptr) && initialized;
    SetLastError(saved);
    return ok;
}

extern "C" __declspec(dllexport) void ClientPatchWriteLog(const wchar_t* message) {
    LoggingHost(message);
}

extern "C" __declspec(dllexport) BOOL ClientPatchFlushLogs(DWORD milliseconds) {
    return LoggingFlush(milliseconds) ? TRUE : FALSE;
}

BOOL WINAPI DllMain(HINSTANCE module, DWORD reason, LPVOID) {
    if (reason == DLL_PROCESS_ATTACH) {
        DisableThreadLibraryCalls(module);
        if (MH_Initialize() != MH_OK || !NetworkInitializeFromCommandLine() ||
            MH_EnableHook(MH_ALL_HOOKS) != MH_OK) {
            MH_Uninitialize();
            return FALSE;
        }
    }
    return TRUE;
}
