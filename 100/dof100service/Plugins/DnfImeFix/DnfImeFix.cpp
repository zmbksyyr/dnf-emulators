// DnfImeFix.cpp — 成品服 DNF100CN.ClientEnhancement.dll (1.20 / 客户端 37.9.13.0) IME 模块的独立复刻
//
// 来源：成品 DLL 运行态映像 .text RVA 0x1A6B0..0x1A9A0、0x1AC00..0x1AC80（未虚拟化，直接 x64 代码）。
//   RVA 0x1A930  ImmNotifyIME 守卫（吞掉 NI_COMPOSITIONSTR / CPS_CANCEL）
//   RVA 0x1A860  WM_IME_ENDCOMPOSITION 清理包装（先跑原 memset，再 SEH 保护清理残留候选）
//   RVA 0x1A700  残留候选清理（DNF.exe 数据区 0xA0C6B70..0xA8697E0）
//   RVA 0x1AC80  镜像签名校验（5 处）
//   RVA 0x1AC30  状态查询 / 0x1AC00 SEH 只记一次日志
// 安装方式与成品一致：在 DNF.exe 基址附近分配 4KB 跳板页（每槽 16 字节：FF 25 00000000 + abs64），
// 把 DNF.exe+0x514B2B5（call ImmNotifyIME）和 DNF.exe+0x514B061（call memset）两处 E8 rel32 改到跳板槽。
// 原调用点的原始字节（DNF.exe 37.9.13.0）：
//   0x514B2B5: E8 40 D7 33 01   -> 0x64889FA (ImmNotifyIME thunk)
//   0x514B061: E8 3A 87 35 01   -> 0x64A37A0 (memset)
//
// 构建：见同目录 BUILD.bat（MSVC x64，/LD）。加载：放到 <客户端>\DnfDebug\ 下由启动器
// DebugPlugin 以 WH_GETMESSAGE 线程钩子装入（导出 DnfDebugGetMsgHook），或任意方式注入 DNF.exe。

#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <stdint.h>
#include <stdio.h>
#include <stdarg.h>
#include <string.h>

namespace {

const uintptr_t kDnfPreferredBase = 0x140000000ULL;

const uint32_t kRvaImmNotifyImeThunk = 0x64889FA;
const uint32_t kRvaMemset            = 0x64A37A0;
const uint32_t kRvaStringClear       = 0x142B60;
const uint32_t kRvaNotifyCallSite    = 0x514B2B5;  // E8 rel32 -> ImmNotifyIME thunk
const uint32_t kRvaEndCompCallSite   = 0x514B061;  // E8 rel32 -> memset
const uint32_t kRvaValidateNotifyFn  = 0x514B290;  // 0x2a 字节
const uint32_t kRvaValidateEndCompFn = 0x514B040;  // 0x26 字节

// 原调用点里 E8 后面的 rel32（成品校验表里的原始值）
const int32_t kOrigRelNotify  = 0x0133D740;  // 0x514B2BA + 0x0133D740 = 0x64889FA
const int32_t kOrigRelEndComp = 0x0135873A;  // 0x514B066 + 0x0135873A = 0x64A37A0

// DNF.exe 数据区：残留候选状态
const uint32_t kRvaCandidateBegin = 0xA0C6C00;  // 8 字节指针
const uint32_t kRvaCandidateEnd   = 0xA0C6C08;  // 8 字节指针
const uint32_t kRvaCompString     = 0xA0C6BF8;  // DNF+0x142B60(obj, 0) 清空
const uint32_t kRvaCandidateCount = 0xA0C6B70;  // dword -> -1
const uint32_t kRvaCandidateIndex = 0xA8697D4;  // dword -> 0
const uint32_t kRvaCandidateBuf   = 0xA8697E0;  // 0x11000 字节 -> 0
const uint32_t kCandidateBufSize  = 0x11000;
const uintptr_t kMaxCleanupBytes  = 0x100000;

// 成品校验表（DNF.exe 37.9.13.0，原始未打补丁字节）
const BYTE kSigNotifyFn[0x2a] = {
    0x48,0x83,0xEC,0x28,0x48,0x8B,0x0D,0x15,0xE5,0x71,0x05,0xE8,0x30,0xD7,0x33,0x01,
    0x45,0x33,0xC9,0x48,0x89,0x05,0x0E,0xE5,0x71,0x05,0x48,0x8B,0xC8,0x41,0x8D,0x51,
    0x15,0x45,0x8D,0x41,0x04,0xE8,0x40,0xD7,0x33,0x01 };
const BYTE kSigEndCompFn[0x26] = {
    0x33,0xD2,0xC6,0x05,0x7A,0xE7,0x71,0x05,0x00,0xC6,0x05,0x75,0xE7,0x71,0x05,0x00,
    0xC6,0x05,0x70,0xE7,0x71,0x05,0x00,0x66,0x89,0x08,0x48,0x8D,0x0D,0x7F,0xFF,0x72,
    0x05,0xE8,0x3A,0x87,0x35,0x01 };
const BYTE kSigNotifyThunk[6]  = { 0xFF,0x25,0xF8,0x38,0xCF,0x00 };
const BYTE kSigMemset[16]      = { 0x4C,0x8B,0xD9,0x0F,0xB6,0xD2,0x49,0xB9,0x01,0x01,0x01,0x01,0x01,0x01,0x01,0x01 };
const BYTE kSigStringClear[16] = { 0x48,0x89,0x5C,0x24,0x10,0x48,0x89,0x74,0x24,0x18,0x57,0x48,0x83,0xEC,0x20,0x48 };

// 与成品 DLL .data 0xC8578..0xC85A0 一一对应的全局状态
uintptr_t g_dnfBase = 0;
void* g_pfnImmNotifyIme = nullptr;
void* g_pfnMemset = nullptr;
void* g_pfnStringClear = nullptr;
volatile BYTE g_imeDisabled = 0;        // 0xC8599：SEH 熔断后回退原生行为
volatile BYTE g_sehLogged = 0;          // 0xC859A：SEH 只记一次日志
volatile LONG g_swallowedCount = 0;     // 0xC859C：吞掉的 CPS_CANCEL 次数
volatile LONG g_staleCleanupCount = 0;  // 0xC85A0：清理残留候选次数
volatile LONG g_installed = 0;
BYTE* g_trampoline = nullptr;
int32_t g_savedRel[2] = { 0, 0 };
bool g_hadPatch[2] = { false, false };
char g_logPath[MAX_PATH] = { 0 };
SRWLOCK g_logLock = SRWLOCK_INIT;

void Log(const char* tag, const char* fmt, ...)
{
    char body[1024];
    va_list ap;
    va_start(ap, fmt);
    _vsnprintf_s(body, sizeof(body), _TRUNCATE, fmt, ap);
    va_end(ap);

    SYSTEMTIME st;
    GetLocalTime(&st);
    char line[1200];
    int n = _snprintf_s(line, sizeof(line), _TRUNCATE, "[%04u-%02u-%02u %02u:%02u:%02u.%03u][%s] %s\r\n",
        st.wYear, st.wMonth, st.wDay, st.wHour, st.wMinute, st.wSecond, st.wMilliseconds, tag, body);
    if (n <= 0) return;

    AcquireSRWLockExclusive(&g_logLock);
    if (!g_logPath[0]) {
        char dllPath[MAX_PATH] = { 0 };
        HMODULE self = nullptr;
        GetModuleHandleExA(GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS | GET_MODULE_HANDLE_EX_FLAG_UNCHANGED_REFCOUNT,
            (LPCSTR)&Log, &self);
        GetModuleFileNameA(self, dllPath, MAX_PATH);
        char* slash = strrchr(dllPath, '\\');
        if (slash) {
            slash[1] = 0;
            _snprintf_s(g_logPath, sizeof(g_logPath), _TRUNCATE, "%sDnfImeFix.log", dllPath);
        }
    }
    if (g_logPath[0]) {
        HANDLE h = CreateFileA(g_logPath, FILE_APPEND_DATA, FILE_SHARE_READ | FILE_SHARE_WRITE, nullptr,
            OPEN_ALWAYS, FILE_ATTRIBUTE_NORMAL, nullptr);
        if (h != INVALID_HANDLE_VALUE) {
            DWORD written = 0;
            WriteFile(h, line, (DWORD)strlen(line), &written, nullptr);
            CloseHandle(h);
        }
    }
    ReleaseSRWLockExclusive(&g_logLock);
    OutputDebugStringA(line);
}

// ---------- 0x1A700：WM_IME_ENDCOMPOSITION 残留候选清理 ----------
// 读 DNF 数据区 [0xA0C6C00, 0xA0C6C08) 得到残留长度；1..0x100000 才认为有效。
// 有效时：清空组合串对象（DNF+0x142B60(obj,0)）、候选数置 -1、选中项置 0、候选缓冲清零 0x11000。
// 调用方用 __try/__except 包住它（成品里是 0x1A6B0 + 0x1A700）。
size_t CleanupStaleCandidates()
{
    uintptr_t base = g_dnfBase;
    uintptr_t begin = *(volatile uintptr_t*)(base + kRvaCandidateBegin);
    uintptr_t end = *(volatile uintptr_t*)(base + kRvaCandidateEnd);
    if (!begin || end <= begin) return 0;
    uintptr_t len = end - begin;
    if (len - 1 > kMaxCleanupBytes) return 0;

    if (g_pfnStringClear)
        ((void(__fastcall*)(void*, size_t))g_pfnStringClear)((void*)(base + kRvaCompString), 0);
    *(volatile uint32_t*)(base + kRvaCandidateCount) = 0xFFFFFFFFu;
    *(volatile uint32_t*)(base + kRvaCandidateIndex) = 0;
    if (g_pfnMemset)
        ((void*(__cdecl*)(void*, int, size_t))g_pfnMemset)((void*)(base + kRvaCandidateBuf), 0, kCandidateBufSize);
    return (size_t)len;
}

// ---------- 0x1A930：ImmNotifyIME 守卫 ----------
// 成品里替换 DNF+0x514B2B5 的 E8（原调用 ImmNotifyIME(himc, 0x15, 4, 0)）。
// 命中 (NI_COMPOSITIONSTR, CPS_CANCEL) 直接返回 TRUE（不让游戏取消组字），其余原样转发给原函数。
BOOL WINAPI ImeNotifyGuard(HIMC himc, DWORD action, DWORD index, DWORD value)
{
    if (!g_imeDisabled && action == 0x15 /*NI_COMPOSITIONSTR*/ && index == 4 /*CPS_CANCEL*/) {
        LONG n = InterlockedIncrement(&g_swallowedCount);
        if (n <= 8 || (n & 0x3F) == 0)
            Log("IME", "swallowed ImmNotifyIME(NI_COMPOSITIONSTR, CPS_CANCEL) #%u (himc=0x%llX)",
                (unsigned)n, (unsigned long long)(uintptr_t)himc);
        return TRUE;
    }
    if (g_pfnImmNotifyIme)
        return ((BOOL(WINAPI*)(HIMC, DWORD, DWORD, DWORD))g_pfnImmNotifyIme)(himc, action, index, value);
    return FALSE;
}

// 0x1AC00：SEH 熔断只记一次
void LogSehTripOnce(const char* where, DWORD code)
{
    if (InterlockedExchange8((volatile char*)&g_sehLogged, 1) == 0)
        Log("IME", "SEH tripped in %s (code=0x%08lX); falling back to native IME behavior", where, (unsigned long)code);
}

// ---------- 0x1A860：HookEndCompositionClearCompBuf ----------
// 成品里替换 DNF+0x514B061 的 E8（原调用 memset(buf, 0, 0x400)）。
// 先按原参数跑 memset 并保留返回值语义，再做 SEH 保护的残留候选清理。
// 清理抛异常：g_imeDisabled=1（守卫从此回退原生 ImmNotifyIME），首次记一条 SEH 日志。
void* __fastcall HookEndCompositionClearCompBuf(void* buf, int fill, size_t size)
{
    void* result = buf;
    if (g_pfnMemset)
        result = ((void*(__cdecl*)(void*, int, size_t))g_pfnMemset)(buf, fill, size);

    if (g_imeDisabled) return result;

    size_t stale = 0;
    BOOL ok = FALSE;
    DWORD code = 0;
    __try {
        stale = CleanupStaleCandidates();
        ok = TRUE;
    }
    __except (code = GetExceptionCode(), EXCEPTION_EXECUTE_HANDLER) {
        ok = FALSE;
    }
    if (!ok) {
        g_imeDisabled = 1;
        LogSehTripOnce("HookEndCompositionClearCompBuf", code);
        return result;
    }
    if (stale) {
        LONG n = InterlockedIncrement(&g_staleCleanupCount);
        if (n <= 8 || (n & 0x3F) == 0)
            Log("IME", "cleared stale candidate list on WM_IME_ENDCOMPOSITION #%u (stale_bytes=%zu)",
                (unsigned)n, stale);
    }
    return result;
}

// ---------- 镜像校验（0x1AC80） ----------
bool CheckBytes(const BYTE* p, const BYTE* sig, size_t n, size_t skipAt = (size_t)-1, size_t skipLen = 0)
{
    for (size_t i = 0; i < n; ++i) {
        if (skipAt != (size_t)-1 && i >= skipAt && i < skipAt + skipLen) continue;
        if (p[i] != sig[i]) return false;
    }
    return true;
}

bool ValidateDnfImage(uintptr_t base, bool allowAlreadyPatched)
{
    const BYTE* pNotify = (const BYTE*)(base + kRvaValidateNotifyFn);
    const BYTE* pEndComp = (const BYTE*)(base + kRvaValidateEndCompFn);
    // E8 位于 0x514B290+0x25 与 0x514B040+0x21，其后 4 字节 rel32 允许是原始值或已指向跳板（重复安装）
    if (!CheckBytes(pNotify, kSigNotifyFn, sizeof(kSigNotifyFn), 0x26, 4)) return false;
    if (!CheckBytes(pEndComp, kSigEndCompFn, sizeof(kSigEndCompFn), 0x22, 4)) return false;
    if (!CheckBytes((const BYTE*)(base + kRvaImmNotifyImeThunk), kSigNotifyThunk, sizeof(kSigNotifyThunk))) return false;
    if (!CheckBytes((const BYTE*)(base + kRvaMemset), kSigMemset, sizeof(kSigMemset))) return false;
    if (!CheckBytes((const BYTE*)(base + kRvaStringClear), kSigStringClear, sizeof(kSigStringClear))) return false;

    if (!allowAlreadyPatched) return true;
    // 调用点必须是 E8；rel32 要么是原始值，要么已经指向本模块的跳板槽
    for (int i = 0; i < 2; ++i) {
        uint32_t rva = i == 0 ? kRvaNotifyCallSite : kRvaEndCompCallSite;
        const BYTE* p = (const BYTE*)(base + rva);
        if (p[0] != 0xE8) return false;
        int32_t rel = *(const int32_t*)(p + 1);
        int32_t orig = i == 0 ? kOrigRelNotify : kOrigRelEndComp;
        uintptr_t target = base + rva + 5 + (intptr_t)rel;
        bool ours = g_trampoline && target == (uintptr_t)(g_trampoline + i * 16);
        if (rel != orig && !ours) return false;
    }
    return true;
}

// 在 DNF.exe 基址附近（rel32 可达的 ±2GB 内）找一个空闲页当跳板。
// 成品用的是 0x13FFB0000 / 0x13FFD0000（基址下方 0x30000~0x50000），这里先向下扫 512MB，再向上扫。
BYTE* StageTrampoline(uintptr_t base)
{
    SYSTEM_INFO si;
    GetSystemInfo(&si);
    uintptr_t gran = si.dwAllocationGranularity ? si.dwAllocationGranularity : 0x10000;
    for (uintptr_t off = gran; off <= 0x20000000ULL; off += gran) {
        uintptr_t want = base - off;
        if (want < 0x10000) break;
        void* p = VirtualAlloc((void*)want, 0x1000, MEM_RESERVE | MEM_COMMIT, PAGE_EXECUTE_READWRITE);
        if (p) return (BYTE*)p;
    }
    for (uintptr_t off = 0x10000000ULL; off <= 0x40000000ULL; off += gran) {
        uintptr_t want = base + off;
        if (want < base) break;
        void* p = VirtualAlloc((void*)want, 0x1000, MEM_RESERVE | MEM_COMMIT, PAGE_EXECUTE_READWRITE);
        if (p) return (BYTE*)p;
    }
    return nullptr;
}

bool WriteRel32(uint32_t rva, void* target, int32_t* savedOld)
{
    uintptr_t base = g_dnfBase;
    BYTE* p = (BYTE*)(base + rva);
    if (p[0] != 0xE8) return false;
    int32_t rel = (int32_t)((intptr_t)target - (intptr_t)(base + rva + 5));
    DWORD oldProt = 0;
    if (!VirtualProtect(p, 5, PAGE_EXECUTE_READWRITE, &oldProt)) return false;
    if (savedOld) *savedOld = *(int32_t*)(p + 1);
    *(int32_t*)(p + 1) = rel;
    FlushInstructionCache(GetCurrentProcess(), p, 5);
    DWORD tmp = 0;
    VirtualProtect(p, 5, oldProt, &tmp);
    return true;
}

// 把 16 字节跳板槽写成 FF 25 00000000 + abs64
void WriteSlot(BYTE* slot, void* target)
{
    static const BYTE kJmp[6] = { 0xFF, 0x25, 0x00, 0x00, 0x00, 0x00 };
    memcpy(slot, kJmp, 6);
    uint64_t abs = (uint64_t)(uintptr_t)target;
    memcpy(slot + 6, &abs, 8);
    memset(slot + 14, 0xCC, 2);
}

bool IsDnfHost()
{
    wchar_t path[MAX_PATH] = { 0 };
    GetModuleFileNameW(nullptr, path, MAX_PATH);
    const wchar_t* name = wcsrchr(path, L'\\');
    name = name ? name + 1 : path;
    return _wcsicmp(name, L"DNF.exe") == 0;
}

} // namespace

extern "C" {

// 返回 1 安装成功；0 校验失败；-1 跳板/写入失败；2 已经是本模块打的补丁
__declspec(dllexport) int __cdecl DnfImeFix_InstallAt(uintptr_t dnfBase)
{
    if (!dnfBase) return 0;
    g_dnfBase = dnfBase;

    bool already = false;
    if (g_trampoline && g_installed) {
        const BYTE* p = (const BYTE*)(dnfBase + kRvaNotifyCallSite);
        int32_t rel = *(const int32_t*)(p + 1);
        if (p[0] == 0xE8 && dnfBase + kRvaNotifyCallSite + 5 + (intptr_t)rel == (uintptr_t)g_trampoline)
            already = true;
    }
    if (already) return 2;

    if (!ValidateDnfImage(dnfBase, true)) {
        Log("IME", "preimage mismatch; module safely disabled");
        return 0;
    }
    // 已经指向别人的跳板（例如成品 ClientEnhancement 先装了）——不覆盖
    {
        const BYTE* p1 = (const BYTE*)(dnfBase + kRvaNotifyCallSite);
        const BYTE* p2 = (const BYTE*)(dnfBase + kRvaEndCompCallSite);
        int32_t r1 = *(const int32_t*)(p1 + 1), r2 = *(const int32_t*)(p2 + 1);
        if (r1 != kOrigRelNotify || r2 != kOrigRelEndComp) {
            Log("IME", "call sites already redirected by another module (rel=0x%08X/0x%08X); skip",
                (unsigned)r1, (unsigned)r2);
            return 0;
        }
    }

    g_pfnImmNotifyIme = (void*)(dnfBase + kRvaImmNotifyImeThunk);
    g_pfnMemset = (void*)(dnfBase + kRvaMemset);
    g_pfnStringClear = (void*)(dnfBase + kRvaStringClear);

    BYTE* page = StageTrampoline(dnfBase);
    if (!page) {
        Log("IME", "failed to stage E8 call hooks; module safely disabled");
        return -1;
    }
    g_trampoline = page;
    WriteSlot(page + 0, (void*)&ImeNotifyGuard);
    WriteSlot(page + 16, (void*)&HookEndCompositionClearCompBuf);
    FlushInstructionCache(GetCurrentProcess(), page, 32);

    if (!WriteRel32(kRvaNotifyCallSite, page + 0, &g_savedRel[0]) ||
        !WriteRel32(kRvaEndCompCallSite, page + 16, &g_savedRel[1])) {
        Log("IME", "failed to stage E8 call hooks; module safely disabled");
        return -1;
    }
    g_hadPatch[0] = g_hadPatch[1] = true;
    InterlockedExchange(&g_installed, 1);
    Log("IME", "installed 37.9 IME composition cancel guard + end-composition stale candidate cleanup (2 E8 call sites, 0 detours)");
    return 1;
}

__declspec(dllexport) int __cdecl DnfImeFix_Install(void)
{
    if (!IsDnfHost()) return 0;
    uintptr_t base = (uintptr_t)GetModuleHandleW(nullptr);
    return DnfImeFix_InstallAt(base);
}

// 还原两处 E8 rel32，释放跳板（回滚用）
__declspec(dllexport) void __cdecl DnfImeFix_Uninstall(void)
{
    if (!g_dnfBase || !g_trampoline) return;
    if (g_hadPatch[0]) {
        DWORD oldProt = 0;
        BYTE* p = (BYTE*)(g_dnfBase + kRvaNotifyCallSite);
        if (VirtualProtect(p, 5, PAGE_EXECUTE_READWRITE, &oldProt)) {
            *(int32_t*)(p + 1) = kOrigRelNotify;
            FlushInstructionCache(GetCurrentProcess(), p, 5);
            DWORD tmp = 0; VirtualProtect(p, 5, oldProt, &tmp);
        }
    }
    if (g_hadPatch[1]) {
        DWORD oldProt = 0;
        BYTE* p = (BYTE*)(g_dnfBase + kRvaEndCompCallSite);
        if (VirtualProtect(p, 5, PAGE_EXECUTE_READWRITE, &oldProt)) {
            *(int32_t*)(p + 1) = kOrigRelEndComp;
            FlushInstructionCache(GetCurrentProcess(), p, 5);
            DWORD tmp = 0; VirtualProtect(p, 5, oldProt, &tmp);
        }
    }
    g_hadPatch[0] = g_hadPatch[1] = false;
    InterlockedExchange(&g_installed, 0);
    Log("IME", "uninstalled (call sites restored)");
}

struct DnfImeFixStatus {
    uint32_t installed;
    uint32_t disabled;
    uint32_t sehLogged;
    uint32_t swallowedCount;
    uint32_t staleCleanupCount;
    uint64_t dnfBase;
    uint64_t trampoline;
};

__declspec(dllexport) void __cdecl DnfImeFix_GetStatus(DnfImeFixStatus* out)
{
    if (!out) return;
    out->installed = (uint32_t)g_installed;
    out->disabled = g_imeDisabled;
    out->sehLogged = g_sehLogged;
    out->swallowedCount = (uint32_t)g_swallowedCount;
    out->staleCleanupCount = (uint32_t)g_staleCleanupCount;
    out->dnfBase = (uint64_t)g_dnfBase;
    out->trampoline = (uint64_t)(uintptr_t)g_trampoline;
}

// 测试入口：直接调两个被安装的函数
__declspec(dllexport) int __cdecl DnfImeFix_Guard(void* himc, uint32_t action, uint32_t index, uint32_t value)
{
    return ImeNotifyGuard((HIMC)himc, action, index, value);
}

__declspec(dllexport) void* __cdecl DnfImeFix_EndComposition(void* buf, int fill, size_t size)
{
    return HookEndCompositionClearCompBuf(buf, fill, size);
}

// 供启动器 DebugPlugin 的 WH_GETMESSAGE 线程钩子装入
__declspec(dllexport) LRESULT CALLBACK DnfDebugGetMsgHook(int code, WPARAM wParam, LPARAM lParam)
{
    return CallNextHookEx(nullptr, code, wParam, lParam);
}

} // extern "C"

namespace {
DWORD WINAPI BootThread(LPVOID)
{
    // 等 DNF.exe 把 .text 解密好（启动约 8 秒后）；期间反复试，成功后写 ready 标记
    for (int i = 0; i < 600; ++i) {
        uintptr_t base = (uintptr_t)GetModuleHandleW(nullptr);
        if (base && ValidateDnfImage(base, true)) {
            int rc = DnfImeFix_InstallAt(base);
            if (rc == 1 || rc == 2) {
                char ready[MAX_PATH] = { 0 };
                GetModuleFileNameA(nullptr, ready, MAX_PATH);
                char* slash = strrchr(ready, '\\');
                if (slash) {
                    slash[1] = 0;
                    char marker[MAX_PATH];
                    _snprintf_s(marker, sizeof(marker), _TRUNCATE, "%sdnfimefix-ready-%lu.log", ready, GetCurrentProcessId());
                    HANDLE h = CreateFileA(marker, GENERIC_WRITE, FILE_SHARE_READ, nullptr, CREATE_ALWAYS, FILE_ATTRIBUTE_NORMAL, nullptr);
                    if (h != INVALID_HANDLE_VALUE) { DWORD w; WriteFile(h, "ready\r\n", 7, &w, nullptr); CloseHandle(h); }
                }
                return 0;
            }
            if (rc == 0) return 0; // 校验失败或已被别的模块改过，不再重试
        }
        Sleep(250);
    }
    return 0;
}
} // namespace

BOOL WINAPI DllMain(HINSTANCE inst, DWORD reason, LPVOID)
{
    if (reason == DLL_PROCESS_ATTACH) {
        DisableThreadLibraryCalls(inst);
        if (IsDnfHost()) {
            HMODULE pinned = nullptr;
            GetModuleHandleExW(GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS | GET_MODULE_HANDLE_EX_FLAG_PIN,
                (LPCWSTR)&DllMain, &pinned);
            HANDLE th = CreateThread(nullptr, 0, BootThread, nullptr, 0, nullptr);
            if (th) CloseHandle(th);
        }
    }
    return TRUE;
}
