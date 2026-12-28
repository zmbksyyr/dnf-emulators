// DnfDuel.dll：把客户端同步包的攒包间隔从 60 毫秒降到 16 毫秒，减少双方画面的延迟。
// 只改客户端自己的一个间隔变量，不改任何代码段；重发、重同步间隔保持原值。
// 地址对应 DNF.exe SHA-256 F8AAF5D9…；特征对不上时什么也不做。
#include <windows.h>
#include <cstdarg>
#include <cstdint>
#include <cstdio>
#include <cstring>

namespace {
constexpr uint32_t kFlushInterval = 0xA0CBEA8;  // 攒包间隔（毫秒）；前两个 DWORD 是重同步和重发间隔
constexpr uint32_t kSetLevel = 0x5228FC0;       // 按网络档位写入三个间隔
constexpr uint32_t kFlushCompare = 0x5222B90;   // 发包前与攒包间隔比较
constexpr LONG kClientDefault = 60;
constexpr LONG kWanted = 16;

const uint8_t kSetLevelSig[] = {
    0x89,0x0D,0xE6,0x2E,0xEA,0x04,0x85,0xC9,0x74,0x48,0x83,0xE9,0x01,0x74,0x24,0x83,0xF9,0x01,0x75,0x5C,
    0xC7,0x05,0xC2,0x2E,0xEA,0x04,0xC8,0x00,0x00,0x00,0xC7,0x05,0xBC,0x2E,0xEA,0x04,0xC8,0x00,0x00,0x00,
    0xC7,0x05,0xB6,0x2E,0xEA,0x04,0x3C,0x00,0x00,0x00,0xC3};
const uint8_t kFlushCompareSig[] = {
    0xFF,0x15,0xE2,0x97,0xF5,0x01,0x41,0x2B,0x46,0x34,0x3B,0x05,0x08,0x93,0xEA,0x04,0x76,0x12};

HMODULE g_module;
uint8_t* g_base;
HANDLE g_log = INVALID_HANDLE_VALUE;

void Log(const char* format, ...) {
    if (g_log == INVALID_HANDLE_VALUE) return;
    char text[400];
    SYSTEMTIME t; GetLocalTime(&t);
    int n = sprintf_s(text, "%02u:%02u:%02u.%03u ", t.wHour, t.wMinute, t.wSecond, t.wMilliseconds);
    va_list args; va_start(args, format);
    int m = _vsnprintf_s(text + n, sizeof(text) - n - 2, _TRUNCATE, format, args);
    va_end(args);
    n = m < 0 ? (int)strlen(text) : n + m;
    text[n++] = '\r'; text[n++] = '\n';
    DWORD written; WriteFile(g_log, text, n, &written, nullptr);
}

bool SupportedClient() {
    const auto* dos = reinterpret_cast<const IMAGE_DOS_HEADER*>(g_base);
    if (dos->e_magic != IMAGE_DOS_SIGNATURE) return false;
    const auto* nt = reinterpret_cast<const IMAGE_NT_HEADERS64*>(g_base + dos->e_lfanew);
    if (nt->Signature != IMAGE_NT_SIGNATURE || nt->OptionalHeader.SizeOfImage <= kFlushInterval + sizeof(LONG)) return false;
    __try {
        return memcmp(g_base + kSetLevel, kSetLevelSig, sizeof(kSetLevelSig)) == 0 &&
            memcmp(g_base + kFlushCompare, kFlushCompareSig, sizeof(kFlushCompareSig)) == 0;
    } __except (EXCEPTION_EXECUTE_HANDLER) { return false; }
}

DWORD WINAPI Boot(void*) {
    wchar_t dir[MAX_PATH * 2] = {}, path[MAX_PATH * 2 + 40];
    GetModuleFileNameW(g_module, dir, MAX_PATH * 2 - 1);
    if (wchar_t* slash = wcsrchr(dir, L'\\')) *slash = 0;
    swprintf_s(path, L"%ls\\dnfduel.log", dir);
    g_log = CreateFileW(path, FILE_APPEND_DATA, FILE_SHARE_READ | FILE_SHARE_WRITE | FILE_SHARE_DELETE,
        nullptr, CREATE_ALWAYS, FILE_ATTRIBUTE_NORMAL, nullptr);
    Log("ready pid=%lu", (unsigned long)GetCurrentProcessId());
    if (!SupportedClient()) { Log("unsupported DNF.exe build; plugin idle"); return 0; }
    // 客户端重建网络对象时会写回默认值，所以持续检查。
    auto* interval = reinterpret_cast<volatile LONG*>(g_base + kFlushInterval);
    Log("client flush interval=%ld ms", *interval);
    for (;;) {
        if (InterlockedCompareExchange(interval, kWanted, kClientDefault) == kClientDefault)
            Log("flush interval %ld -> %ld ms", kClientDefault, kWanted);
        Sleep(200);
    }
}

void Start(uint8_t* base) {
    g_base = base;
    HMODULE pinned;
    GetModuleHandleExW(GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS | GET_MODULE_HANDLE_EX_FLAG_PIN,
        reinterpret_cast<LPCWSTR>(&Start), &pinned);
    if (HANDLE thread = CreateThread(nullptr, 0, Boot, nullptr, 0, nullptr)) CloseHandle(thread);
}
bool HostIsDnf() {
    wchar_t exe[MAX_PATH * 2] = {};
    GetModuleFileNameW(nullptr, exe, MAX_PATH * 2 - 1);
    const wchar_t* name = wcsrchr(exe, L'\\');
    return _wcsicmp(name ? name + 1 : exe, L"DNF.exe") == 0;
}
}

// 启动器用一次性 WH_GETMESSAGE 钩子装入本 DLL，过程本身不做事。
extern "C" __declspec(dllexport) LRESULT CALLBACK DnfDebugGetMsgHook(int code, WPARAM w, LPARAM l) {
    return CallNextHookEx(nullptr, code, w, l);
}

BOOL WINAPI DllMain(HINSTANCE module, DWORD reason, LPVOID) {
    if (reason == DLL_PROCESS_ATTACH) {
        g_module = module;
        DisableThreadLibraryCalls(module);
        if (HostIsDnf()) Start(reinterpret_cast<uint8_t*>(GetModuleHandleW(nullptr)));
    }
    return TRUE;
}
