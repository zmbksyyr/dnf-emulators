/*
 * ChineseInputProbe.dll —— 中文输入兼容与限定文本解码修复
 *
 * 契约（逆向自客户端自带的 dinput8.dll 代理 "DFO localization proxy v2"）：
 *   1. 代理在 DllMain 里起一个线程，取自己的模块路径，把文件名部分换成
 *      L"ChineseLocalization.dll"，即 <客户端目录>\ChineseLocalization.dll；
 *   2. LoadLibraryExW(该绝对路径, NULL, 0x900)；
 *   3. GetProcAddress(h, "StartLocalization") 并用**无参数**调用它，
 *      返回值即代理线程的退出码（1..5 是代理自己的失败码）。
 *   因此本文件必须导出无参数、未修饰的 StartLocalization。
 *
 * 历史探针入口（当前通过 client-host 插件通道加载）：
 *   A. 记录进程/窗口/键盘布局/IME 环境；
 *   B. 用 EAT 钩子记录客户端对 imm32 / user32 的调用（包装后原样转发）；
 *   C. 子类化本进程的窗口，记录按键、WM_CHAR 与 WM_IME_ 系列消息。
 * 下文还包含按配置启用的输入、聊天编码及活动标题修复；均核对原生调用位置。
 * 日志只写本 DLL 自己所在目录（AGENTS §0 第 9 条）。
 */

#define WIN32_LEAN_AND_MEAN
#define _CRT_SECURE_NO_WARNINGS
#include <windows.h>
#include <stdio.h>
#include <stdarg.h>
#include <stdlib.h>
#include <string.h>
#include <intrin.h>
#include "result-char.h"
#include "encoding-guard.h"
#include "encoding-trace-budget.h"
#include "chat-encoding.h"
#include "event-title-encoding.h"

/* ------------------------------------------------------------------ */
/* IMM32 最小声明（不依赖 imm.h，避免 SDK 版本差异）                    */
/* ------------------------------------------------------------------ */
typedef void *HIMC_;
typedef void *HIMCC_;

#define GCS_COMPREADSTR 0x0001
#define GCS_COMPSTR 0x0008
#define GCS_CURSORPOS 0x0080
#define GCS_RESULTSTR 0x0800

#ifndef CS_IME
#define CS_IME 0x00010000
#endif

#ifndef WM_IME_STARTCOMPOSITION
#define WM_IME_STARTCOMPOSITION 0x010D
#define WM_IME_ENDCOMPOSITION 0x010E
#define WM_IME_COMPOSITION 0x010F
#endif
#ifndef WM_IME_SETCONTEXT
#define WM_IME_SETCONTEXT 0x0281
#define WM_IME_NOTIFY 0x0282
#define WM_IME_CONTROL 0x0283
#define WM_IME_COMPOSITIONFULL 0x0284
#define WM_IME_SELECT 0x0285
#define WM_IME_CHAR 0x0286
#define WM_IME_REQUEST 0x0288
#define WM_IME_KEYDOWN 0x0290
#define WM_IME_KEYUP 0x0291
#endif

typedef HIMC_ (WINAPI *PFN_ImmGetContext)(HWND);
typedef BOOL(WINAPI *PFN_ImmReleaseContext)(HWND, HIMC_);
typedef HIMC_(WINAPI *PFN_ImmAssociateContext)(HWND, HIMC_);
typedef HIMC_(WINAPI *PFN_ImmCreateContext)(void);
typedef BOOL(WINAPI *PFN_ImmDestroyContext)(HIMC_);
typedef LONG(WINAPI *PFN_ImmGetCompositionStringW)(HIMC_, DWORD, LPVOID, DWORD);
typedef BOOL(WINAPI *PFN_ImmSetCompositionStringW)(HIMC_, DWORD, LPCVOID, DWORD, LPCVOID, DWORD);
typedef BOOL(WINAPI *PFN_ImmSetCompositionWindow)(HIMC_, const void *);
typedef BOOL(WINAPI *PFN_ImmSetCandidateWindow)(HIMC_, const void *);
typedef BOOL(WINAPI *PFN_ImmNotifyIME)(HIMC_, DWORD, DWORD, DWORD);
typedef BOOL(WINAPI *PFN_ImmGetOpenStatus)(HIMC_);
typedef BOOL(WINAPI *PFN_ImmSetOpenStatus)(HIMC_, BOOL);
typedef BOOL(WINAPI *PFN_ImmGetConversionStatus)(HIMC_, LPDWORD, LPDWORD);
typedef BOOL(WINAPI *PFN_ImmSetConversionStatus)(HIMC_, DWORD, DWORD);
typedef LPVOID(WINAPI *PFN_ImmLockIMC)(HIMC_);
typedef BOOL(WINAPI *PFN_ImmUnlockIMC)(HIMC_);
typedef LPVOID(WINAPI *PFN_ImmLockIMCC)(HIMCC_);
typedef BOOL(WINAPI *PFN_ImmUnlockIMCC)(HIMCC_);
typedef HWND(WINAPI *PFN_ImmGetDefaultIMEWnd)(HWND);
typedef BOOL(WINAPI *PFN_ImmIsIME)(HKL);
typedef UINT(WINAPI *PFN_ImmGetDescriptionW)(HKL, LPWSTR, UINT);
typedef UINT(WINAPI *PFN_ImmGetIMEFileNameW)(HKL, LPWSTR, UINT);
typedef BOOL(WINAPI *PFN_ImmAssociateContextEx)(HWND, HIMC_, DWORD);
/* ------------------------------------------------------------------ */
/* 状态                                                                */
/* ------------------------------------------------------------------ */
static HMODULE g_self;
static wchar_t g_dir[MAX_PATH];
static FILE *g_log;
static CRITICAL_SECTION g_lock;
static DWORD g_t0;
static LONG g_lines;

static PFN_ImmGetContext pImmGetContext;
static PFN_ImmReleaseContext pImmReleaseContext;
static PFN_ImmGetCompositionStringW pImmGetCompositionStringW;
static PFN_ImmGetOpenStatus pImmGetOpenStatus;
static PFN_ImmGetDescriptionW pImmGetDescriptionW;
static PFN_ImmIsIME pImmIsIME;
static PFN_ImmGetIMEFileNameW pImmGetIMEFileNameW;

/* ------------------------------------------------------------------ */
/* 实验性修复开关（chinese-input.ini，缺省全 0 = 只观察）                */
/*                                                                     */
/* 静态取证（见 analysis/tasks）：客户端的 IME 子系统只在                  */
/*   [IME管理器+0x68] ∈ { E0080404, E0090404, E00E0804 }               */
/* 且 ImmGetIMEFileNameW 返回的名字 ∈ { TINTLGNT.IME, CINTLGNT.IME,     */
/*   MSTCIPHA.IME, PINTLGNT.IME, MSSCIPYA.IME } 时才启用。              */
/* 本机布局是 0x08040804、ImmGetIMEFileNameW 返回 0 ⇒ 永远进不去。        */
/* 下面两个钩子就是把这个门禁"喂"过去。                                   */
/* ------------------------------------------------------------------ */
static int g_fixLayout = 1;        /* GetKeyboardLayout 对中文布局改报传统 IME HKL（编译期默认开） */
static int g_fixImeName = 1;       /* ImmGetIMEFileNameW 改报白名单里的名字 */
static int g_postLayout = 1;       /* 给顶层窗口补一条 WM_INPUTLANGCHANGE（覆盖另一条取 HKL 的路径） */
static int g_fixSlots = 1;         /* 修正 Themida 导入槽：客户端实际是从那些槽调 API 的 */
static int g_fixGate = 1;          /* 钩住客户端门禁本体（RVA 0x6F22400），强制喂传统 HKL */
/* 下面两个是**备用手段**，默认关：只在日志证明"客户端自己不处理组字"时才打开 */
static int g_fixCancel = 1;        /* 吞掉客户端主动取消组字（ImmNotifyIME/CPS_CANCEL）——实机验证必需 */
static int g_fixIsIme = 1;           /* ImmIsIME 对假 HKL 改报「是输入法」（实机 16:32 证据要求） */
static int g_fixCharPos = 1;        /* v2.0.3：自己回答 IME 的位置询问（WM_IME_REQUEST） */
/* 客户端通过 ImmSetCompositionWindow 告诉输入法的组字位置（客户区坐标），
 * 用来回答 IME 的 IMR_QUERYCHARPOSITION / IMR_CANDIDATEWINDOW。 */
static int g_compPointValid = 0;
static POINT g_compPoint;
/* >>> [115US-MOD:chinese-input] 中文输入探针 */
static int g_imeBridge = 0;        /* 兜底：客户端若不接收上屏文字，我们投 WM_CHAR */
static int g_bridgeForce = 0; /* v2.1.1-local：无视客户端"礼貌性读串"标志强制桥投 */
static int g_feedResult = 0;  /* v2.1.1-local：客户端读 GCS_RESULTSTR 得空时改喂缓存上屏串 */
static int g_bridgeMsg = 0;   /* v2.1.1-local：桥投消息类型 0=WM_CHAR 1=WM_IME_CHAR（传统 IME 上屏标准通道，游戏原生处理） */
static int g_testHangul = 0;  /* v2.1.1-local 诊断：投递前把 CJK 表意文字换成韩文音节 가，A/B 区分"字符集白名单"与"处理路径断" */
/* v2.1.1-local：上屏串缓存（声明提前：喂串钩子 h_ImmGetCompositionStringW 在 429 行就要用）。
 * 2026-10-18 实机（搜狗 TSF + 创建角色命名框）：组字在 SoPY_UI 窗口完成，
 * 游戏窗口随后只收到"迁移通知"，此时游戏 himc 里已读不到结果串。
 * 任何窗口的 RESULTSTR 通知都在 orig 处理之前抢读 himc 并缓存（非空才覆盖）。 */
static wchar_t g_lastResult[260];
static int g_resultChar; /* Opt-in candidate: synchronous WM_CHAR after native END. */
static int g_encodingGuard;
static int g_encodingTrace;
static int g_chatEncoding;
static volatile LONG g_chatEncodingReady;
static volatile LONG g_chatEncodingSends, g_chatEncodingReceives;
static volatile LONG g_eventTitleReady, g_eventTitleReceives;
static volatile LONG g_encodingTraceTick;
static volatile LONG g_encodingTraceArmed;
static volatile LONG g_encodingTraceWrites;
static volatile LONG g_encodingTraceReads;
static EncodingTraceBudget g_encodingWriteBudget, g_encodingReadBudget;
static SRWLOCK g_encodingBudgetLock = SRWLOCK_INIT;
static int g_closeCandidate;
static __declspec(thread) ResultChar g_resultTransaction;
static __declspec(thread) HWND g_resultWindow;
static int g_lastResultLen;
/* <<< [115US-MOD:chinese-input] */
static volatile LONG g_clientReadResult; /* 客户端本轮组字里有没有自己来读 GCS_RESULTSTR */
static wchar_t g_imeName[64] = L"CINTLGNT.IME";
static DWORD g_layoutZhCN = 0xE00E0804;
static DWORD g_layoutZhTW = 0xE0080404;

/* —— B-1：线路文本码页统一 UTF-8 + 角色名字符审查门（chinese-input.ini）—— */
static int g_wireCodepage = 65001;      /* 0=不动（跟随宿主码页）；65001=钉死 UTF-8 */
static int g_allowCjkName = 1;          /* P1+P2：审查门的两条窄字节规则 */
static int g_allowLocaleRejectedName;   /* P3：语言/字体谓词 */
static int g_neutralizeCharsetGate;     /* P4：整门放行（降级态） */
static int g_nameDiag = 1;              /* 只回报，不改行为 */
static int g_codepageWritten;
static LONG g_codepageRewrites;
static int g_p1Applied, g_p2Applied, g_p3Applied, g_p4Applied, g_diagApplied, g_diag5Applied,
    g_diagPredApplied;
static DWORD g_b1LastTry, g_b1LastNote;
static volatile LONG g_nameDiagHits, g_diag5Hits, g_diagPredHits;



/* v2.0.3：IME 位置询问用到的结构/常量（布局与 SDK 一致，自己定义避免依赖 imm.h 的包含顺序）。 */
#ifndef IMR_CANDIDATEWINDOW
#define IMR_CANDIDATEWINDOW 0x0002
#endif
#ifndef IMR_QUERYCHARPOSITION
#define IMR_QUERYCHARPOSITION 0x0006
#endif
#ifndef CFS_RECT
#define CFS_RECT 0x0001
#endif
#ifndef CFS_POINT
#define CFS_POINT 0x0002
#endif
#ifndef CFS_CANDIDATEPOS
#define CFS_CANDIDATEPOS 0x0008
#endif
typedef struct {
    DWORD dwStyle;
    POINT ptCurrentPos;
    RECT  rcArea;
} probe_compositionform;
typedef struct {
    DWORD dwIndex;
    DWORD dwStyle;
    POINT ptCurrentPos;
    RECT  rcArea;
} probe_candidateform;
typedef struct {
    DWORD dwSize;
    DWORD dwCharPos;
    POINT pt;
    UINT  cLineHeight;
    RECT  rcDocument;
} probe_imecharposition;

/* 我们报给客户端的三个传统 IME 布局（门禁取证见 analysis/tasks/chinese-input-probe-20261006.md） */
static const DWORD kFakeHkl[3] = {0xE0080404, 0xE0090404, 0xE00E0804};

static const wchar_t *kImeWhiteList[] = {L"TINTLGNT.IME", L"CINTLGNT.IME", L"MSTCIPHA.IME",
                                         L"PINTLGNT.IME", L"MSSCIPYA.IME"};

static int name_is_whitelisted(const wchar_t *name) {
    if (!name || !name[0]) return 0;
    for (int i = 0; i < (int)(sizeof(kImeWhiteList) / sizeof(kImeWhiteList[0])); i++)
        if (_wcsicmp(name, kImeWhiteList[i]) == 0) return 1;
    return 0;
}

/* 只对**游戏主模块**说谎：MSCTF（TSF 输入法框架）在同一个进程里也走 imm32 导出，
 * 把它的 IME 文件名/键盘布局换掉会真的把输入法搞坏。 */
static HMODULE g_mainModule;
/* >>> [115US-MOD:chinese-input] 中文输入探针 */
static unsigned g_exeImageSize; /* 主模块镜像大小（PE OptionalHeader.SizeOfImage）；定义提前，供 hwnd_is_game 用 */
/* <<< [115US-MOD:chinese-input] */
static int caller_is_main(void *ra) {
    HMODULE m = NULL;
    if (!GetModuleHandleExW(GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS |
                                GET_MODULE_HANDLE_EX_FLAG_UNCHANGED_REFCOUNT,
                            (LPCWSTR)ra, &m))
        return 0;
    return m != NULL && m == g_mainModule;
}

#define MAX_WIN 512
typedef struct {
    HWND hwnd;
    WNDPROC orig;
    char cls[64];
} WinSlot;
static WinSlot g_wins[MAX_WIN];
static int g_winCount;

/* ------------------------------------------------------------------ */
/* 日志                                                                */
/* ------------------------------------------------------------------ */
static void log_line(const char *text) {
    if (!g_log) return;
    EnterCriticalSection(&g_lock);
    if (g_lines < 200000) {
        fprintf(g_log, "[+%6lums][t%5lu] %s\n", (unsigned long)(GetTickCount() - g_t0),
                (unsigned long)GetCurrentThreadId(), text);
        fflush(g_log);
        g_lines++;
    }
    LeaveCriticalSection(&g_lock);
}

static void logf_(const char *fmt, ...) {
    char buf[2048];
    va_list ap;
    va_start(ap, fmt);
    _vsnprintf_s(buf, sizeof(buf), _TRUNCATE, fmt, ap);
    va_end(ap);
    log_line(buf);
}

/* UTF-16 → UTF-8（日志按字节写，避免 CRT 的 locale 依赖） */
static void w2u(const wchar_t *src, char *dst, size_t cap) {
    if (!src) { dst[0] = 0; return; }
    int n = WideCharToMultiByte(CP_UTF8, 0, src, -1, dst, (int)cap - 1, NULL, NULL);
    if (n <= 0) { dst[0] = 0; return; }
    dst[n] = 0;
}

/* 地址归属：返回 "模块名+0x偏移" */
static void mod_off(void *addr, char *out, size_t cap) {
    HMODULE m = NULL;
    if (GetModuleHandleExW(GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS |
                               GET_MODULE_HANDLE_EX_FLAG_UNCHANGED_REFCOUNT,
                           (LPCWSTR)addr, &m) &&
        m) {
        wchar_t path[MAX_PATH];
        DWORD n = GetModuleFileNameW(m, path, MAX_PATH);
        const wchar_t *base = path;
        for (DWORD i = 0; i < n; i++)
            if (path[i] == L'\\') base = path + i + 1;
        char nb[MAX_PATH];
        w2u(base, nb, sizeof(nb));
        _snprintf_s(out, cap, _TRUNCATE, "%s+0x%llx", nb,
                    (unsigned long long)((char *)addr - (char *)m));
        return;
    }
    _snprintf_s(out, cap, _TRUNCATE, "%p", addr);
}

static void log_backtrace(const char *tag) {
    void *frames[10];
    USHORT n = CaptureStackBackTrace(1, 10, frames, NULL);
    for (USHORT i = 0; i < n; i++) {
        char where[300];
        mod_off(frames[i], where, sizeof(where));
        logf_("    ^%s #%u %s", tag, (unsigned)i, where);
    }
}

/* ------------------------------------------------------------------ */
/* EAT（导出地址表）钩子：任何用 GetProcAddress 取函数的人都会拿到包装   */
/* ------------------------------------------------------------------ */
typedef struct {
    const char *name;
    void *hook;
    void *orig;
} HookSpec;

/*
 * 导出地址表（EAT）里存的是**32 位 RVA**，GetProcAddress 做的是 base+RVA。
 * 所以不能把 64 位函数指针直接写进去（会写坏相邻表项，而且 GetProcAddress
 * 算出来的地址是错的）。正确做法：在目标模块 ±2GB 内分配一小块可执行内存，
 * 放一段 14 字节的绝对跳转桩（FF 25 + 8 字节地址），再把 EAT 的 RVA 指向桩。
 */
static BYTE *alloc_near(HMODULE mod, SIZE_T size) {
    SYSTEM_INFO si;
    GetSystemInfo(&si);
    BYTE *base = (BYTE *)mod;
    ULONG_PTR gran = si.dwAllocationGranularity ? si.dwAllocationGranularity : 0x10000;
    for (ULONG_PTR delta = gran; delta < 0x70000000ULL; delta += gran) {
        BYTE *cand = base + delta;
        MEMORY_BASIC_INFORMATION mbi;
        if (VirtualQuery(cand, &mbi, sizeof(mbi)) != sizeof(mbi)) break;
        if (mbi.State != MEM_FREE) continue;
        BYTE *p = (BYTE *)VirtualAlloc(cand, size, MEM_COMMIT | MEM_RESERVE,
                                       PAGE_EXECUTE_READWRITE);
        if (!p) continue;
        ULONG_PTR off = (ULONG_PTR)p - (ULONG_PTR)base;
        if (off > 0 && off < 0x7FFF0000ULL) return p;
        VirtualFree(p, 0, MEM_RELEASE);
    }
    return NULL;
}

static void write_stub(BYTE *at, void *target) {
    at[0] = 0xFF;
    at[1] = 0x25;
    *(DWORD *)(at + 2) = 0; /* jmp qword ptr [rip+0] */
    *(void **)(at + 6) = target;
}

static int hook_exports(HMODULE mod, HookSpec *specs, int count, const char *tag) {
    if (!mod) return 0;
    BYTE *base = (BYTE *)mod;
    IMAGE_DOS_HEADER *dos = (IMAGE_DOS_HEADER *)base;
    if (dos->e_magic != IMAGE_DOS_SIGNATURE) return 0;
    IMAGE_NT_HEADERS *nt = (IMAGE_NT_HEADERS *)(base + dos->e_lfanew);
    if (nt->Signature != IMAGE_NT_SIGNATURE) return 0;
    IMAGE_DATA_DIRECTORY *ed = &nt->OptionalHeader.DataDirectory[IMAGE_DIRECTORY_ENTRY_EXPORT];
    if (!ed->VirtualAddress) return 0;
    IMAGE_EXPORT_DIRECTORY *dir = (IMAGE_EXPORT_DIRECTORY *)(base + ed->VirtualAddress);
    DWORD *names = (DWORD *)(base + dir->AddressOfNames);
    WORD *ords = (WORD *)(base + dir->AddressOfNameOrdinals);
    DWORD *funcs = (DWORD *)(base + dir->AddressOfFunctions);

    BYTE *stubs = NULL;
    SIZE_T stub_used = 0;
    int done = 0;
    for (DWORD i = 0; i < dir->NumberOfNames; i++) {
        const char *nm = (const char *)(base + names[i]);
        for (int k = 0; k < count; k++) {
            if (specs[k].orig || _stricmp(nm, specs[k].name) != 0) continue;
            DWORD rva = funcs[ords[i]];
            /* 转发导出（RVA 落在导出目录内）不动 */
            if (rva >= ed->VirtualAddress && rva < ed->VirtualAddress + ed->Size) break;
            if (!stubs) {
                stubs = alloc_near(mod, 0x10000);
                if (!stubs) {
                    logf_("EAT 钩子[%s]：无法在模块附近分配桩代码，跳过（不改内存，安全）", tag);
                    return done;
                }
            }
            if (stub_used + 16 > 0x10000) break;
            BYTE *stub = stubs + stub_used;
            stub_used += 16;
            write_stub(stub, specs[k].hook);

            void *original = (void *)(base + rva); /* 先记住原地址，再改表 */
            DWORD old = 0;
            if (!VirtualProtect(&funcs[ords[i]], sizeof(DWORD), PAGE_READWRITE, &old)) break;
            funcs[ords[i]] = (DWORD)(stub - base);
            DWORD tmp = 0;
            VirtualProtect(&funcs[ords[i]], sizeof(DWORD), old, &tmp);
            specs[k].orig = original;

            /* 自检：改完之后 GetProcAddress 必须真的返回我们的桩 */
            FARPROC check = GetProcAddress(mod, nm);
            logf_("  钩子 %s：原=%p 桩=%p 包装=%p GetProcAddress=%p %s", nm, original, stub,
                  specs[k].hook, (void *)check, check == (FARPROC)stub ? "OK" : "!!未生效");
            done++;
            break;
        }
    }
    logf_("EAT 钩子[%s]：命中 %d 项", tag, done);
    return done;
}

/* ------------------------------------------------------------------ */
/* imm32 包装                                                          */
/* ------------------------------------------------------------------ */
static PFN_ImmGetContext r_ImmGetContext;
static PFN_ImmReleaseContext r_ImmReleaseContext;
static PFN_ImmAssociateContext r_ImmAssociateContext;
static PFN_ImmAssociateContextEx r_ImmAssociateContextEx;
static PFN_ImmCreateContext r_ImmCreateContext;
static PFN_ImmDestroyContext r_ImmDestroyContext;
static PFN_ImmGetCompositionStringW r_ImmGetCompositionStringW;
static PFN_ImmSetCompositionStringW r_ImmSetCompositionStringW;
static PFN_ImmSetCompositionWindow r_ImmSetCompositionWindow;
static PFN_ImmSetCandidateWindow r_ImmSetCandidateWindow;
static PFN_ImmNotifyIME r_ImmNotifyIME;
static PFN_ImmGetOpenStatus r_ImmGetOpenStatus;
static PFN_ImmSetOpenStatus r_ImmSetOpenStatus;
static PFN_ImmGetConversionStatus r_ImmGetConversionStatus;
static PFN_ImmSetConversionStatus r_ImmSetConversionStatus;
static PFN_ImmLockIMC r_ImmLockIMC;
static PFN_ImmUnlockIMC r_ImmUnlockIMC;
static PFN_ImmLockIMCC r_ImmLockIMCC;
static PFN_ImmUnlockIMCC r_ImmUnlockIMCC;
static PFN_ImmGetDefaultIMEWnd r_ImmGetDefaultIMEWnd;
static PFN_ImmIsIME r_ImmIsIME;
static PFN_ImmGetDescriptionW r_ImmGetDescriptionW;
static PFN_ImmGetIMEFileNameW r_ImmGetIMEFileNameW;
typedef FARPROC(WINAPI *PFN_GPA)(HMODULE, LPCSTR);
static PFN_GPA r_GetProcAddress;

static HIMC_ WINAPI h_ImmGetContext(HWND h) {
    HIMC_ r = r_ImmGetContext ? r_ImmGetContext(h) : NULL;
    logf_("ImmGetContext(hwnd=%p) -> %p", (void *)h, r);
    log_backtrace("imm");
    return r;
}
static BOOL WINAPI h_ImmReleaseContext(HWND h, HIMC_ c) {
    BOOL r = r_ImmReleaseContext ? r_ImmReleaseContext(h, c) : FALSE;
    logf_("ImmReleaseContext(hwnd=%p, himc=%p) -> %d", (void *)h, c, (int)r);
    return r;
}
static HIMC_ WINAPI h_ImmAssociateContext(HWND h, HIMC_ c) {
    HIMC_ r = r_ImmAssociateContext ? r_ImmAssociateContext(h, c) : NULL;
    logf_("★ImmAssociateContext(hwnd=%p, himc=%p) -> %p%s", (void *)h, c, r,
          c == NULL ? "  ← 传入 NULL：等于关掉该窗口的输入法" : "");
    log_backtrace("imm");
    return r;
}
static BOOL WINAPI h_ImmAssociateContextEx(HWND h, HIMC_ c, DWORD f) {
    BOOL r = r_ImmAssociateContextEx ? r_ImmAssociateContextEx(h, c, f) : FALSE;
    logf_("ImmAssociateContextEx(hwnd=%p, himc=%p, flags=%#lx) -> %d", (void *)h, c,
          (unsigned long)f, (int)r);
    log_backtrace("imm");
    return r;
}
static HIMC_ WINAPI h_ImmCreateContext(void) {
    HIMC_ r = r_ImmCreateContext ? r_ImmCreateContext() : NULL;
    logf_("ImmCreateContext() -> %p", r);
    return r;
}
static BOOL WINAPI h_ImmDestroyContext(HIMC_ c) {
    BOOL r = r_ImmDestroyContext ? r_ImmDestroyContext(c) : FALSE;
    logf_("ImmDestroyContext(himc=%p) -> %d", c, (int)r);
    return r;
}
static LONG WINAPI h_ImmGetCompositionStringW(HIMC_ c, DWORD idx, LPVOID buf, DWORD cap) {
    LONG r = r_ImmGetCompositionStringW ? r_ImmGetCompositionStringW(c, idx, buf, cap) : 0;
    /* 客户端自己有没有来读"已上屏串"？用来决定 ime_bridge 要不要兜底插入，
     * 这样两边不会各插一遍（字不会重复）。 */
    if (idx == GCS_RESULTSTR) {
        InterlockedExchange(&g_clientReadResult, 1);
        /* >>> [115US-MOD:chinese-input] 中文输入探针 */
        /* v2.1.1-local（喂串）：搜狗 TSF 不把上屏串写进 himc，客户端处理
         * WM_IME_COMPOSITION 时读到的恒为空 → 名字进不了框；但它的消费链路
         * （读串→转码→插入文本）本身是活的（冒险团中文名链路已证实可用）。
         * 这里把 WM_IME_COMPOSITION orig 前抢读到的缓存串喂给它。客户端是
         * 两段式读取（先 buf=NULL 问长度、再要内容），两个分支都得喂；
         * 内容交付后清缓存防重复。 */
        if (r <= 0 && g_feedResult && g_lastResultLen > 0) {
            LONG need = (LONG)(g_lastResultLen * 2);
            if (!buf || cap == 0) {
                r = need; /* 只问长度：如实报告，缓存留着等它来取内容 */
            } else if ((LONG)cap >= need) {
                memcpy(buf, g_lastResult, (size_t)need);
                r = need;
                {
                    char u8f[512] = "";
                    w2u(g_lastResult, u8f, sizeof(u8f));
                    logf_("★ 喂串生效：客户端读 GCS_RESULTSTR 得空，改喂缓存「%s」（%ld 字节）",
                          u8f, need);
                }
                g_lastResultLen = 0;
            }
        }
        /* <<< [115US-MOD:chinese-input] */
    }
    if (idx == GCS_COMPSTR || idx == GCS_RESULTSTR || idx == GCS_COMPREADSTR) {
        wchar_t tmp[512];
        int shown = 0;
        if (r > 0) {
            if (buf && r <= (LONG)sizeof(tmp) - 2 && cap >= (DWORD)r) {
                memcpy(tmp, buf, (size_t)r);
                tmp[r / 2] = 0;
                shown = 1;
            } else if (r <= (LONG)sizeof(tmp) - 2) {
                /* 只问长度：再要一次内容 */
                wchar_t tmp2[512];
                LONG r2 = r_ImmGetCompositionStringW(c, idx, tmp2, (DWORD)sizeof(tmp2));
                if (r2 > 0) {
                    tmp2[r2 / 2] = 0;
                    memcpy(tmp, tmp2, sizeof(tmp2) < sizeof(tmp) ? sizeof(tmp2) : sizeof(tmp));
                    shown = 1;
                }
            }
        }
        char u8[1024] = "";
        if (shown) w2u(tmp, u8, sizeof(u8));
        logf_("ImmGetCompositionStringW(himc=%p, idx=%#lx, cap=%lu) -> %ld  \"%s\"", c,
              (unsigned long)idx, (unsigned long)cap, r, u8);
    } else {
        logf_("ImmGetCompositionStringW(himc=%p, idx=%#lx, cap=%lu) -> %ld", c,
              (unsigned long)idx, (unsigned long)cap, r);
    }
    return r;
}
static BOOL WINAPI h_ImmSetCompositionStringW(HIMC_ c, DWORD idx, LPCVOID p1, DWORD n1,
                                             LPCVOID p2, DWORD n2) {
    BOOL r = r_ImmSetCompositionStringW ? r_ImmSetCompositionStringW(c, idx, p1, n1, p2, n2) : FALSE;
    logf_("ImmSetCompositionStringW(himc=%p, idx=%#lx, n1=%lu, n2=%lu) -> %d", c,
          (unsigned long)idx, (unsigned long)n1, (unsigned long)n2, (int)r);
    return r;
}
static BOOL WINAPI h_ImmSetCompositionWindow(HIMC_ c, const void *f) {
    BOOL r = r_ImmSetCompositionWindow ? r_ImmSetCompositionWindow(c, f) : FALSE;
    logf_("ImmSetCompositionWindow(himc=%p, form=%p) -> %d", c, f, (int)r);
    /* v2.0.3：记下客户端给输入法的位置，稍后用来回答 IME 的位置询问。 */
    if (f) {
        const probe_compositionform *cf = (const probe_compositionform *)f;
        if (cf->dwStyle & (CFS_POINT | CFS_CANDIDATEPOS)) {
            g_compPoint = cf->ptCurrentPos;
            g_compPointValid = 1;
        } else if (cf->dwStyle & CFS_RECT) {
            g_compPoint.x = cf->rcArea.left;
            g_compPoint.y = cf->rcArea.top;
            g_compPointValid = 1;
        }
    }
    return r;
}
static BOOL WINAPI h_ImmSetCandidateWindow(HIMC_ c, const void *f) {
    BOOL r = r_ImmSetCandidateWindow ? r_ImmSetCandidateWindow(c, f) : FALSE;
    logf_("ImmSetCandidateWindow(himc=%p, form=%p) -> %d", c, f, (int)r);
    return r;
}
static BOOL WINAPI h_ImmNotifyIME(HIMC_ c, DWORD a, DWORD b, DWORD d) {
    /* 备用：客户端若主动取消组字（NI_COMPOSITIONSTR + CPS_CANCEL），把它吞掉，
     * 让输入法有机会把这一笔组字走完。默认关（fix_cancel=1 才生效）。 */
    if (g_fixCancel && a == 0x0015 /* NI_COMPOSITIONSTR */ && b == 0x0004 /* CPS_CANCEL */) {
        logf_("★ 吞掉 ImmNotifyIME(CPS_CANCEL)：himc=%p（fix_cancel=1）", c);
        return TRUE;
    }
    BOOL r = r_ImmNotifyIME ? r_ImmNotifyIME(c, a, b, d) : FALSE;
    logf_("ImmNotifyIME(himc=%p, action=%#lx, idx=%#lx, val=%#lx) -> %d", c,
          (unsigned long)a, (unsigned long)b, (unsigned long)d, (int)r);
    return r;
}
static BOOL WINAPI h_ImmGetOpenStatus(HIMC_ c) {
    BOOL r = r_ImmGetOpenStatus ? r_ImmGetOpenStatus(c) : FALSE;
    logf_("ImmGetOpenStatus(himc=%p) -> %d", c, (int)r);
    return r;
}
static BOOL WINAPI h_ImmSetOpenStatus(HIMC_ c, BOOL open) {
    BOOL r = r_ImmSetOpenStatus ? r_ImmSetOpenStatus(c, open) : FALSE;
    logf_("ImmSetOpenStatus(himc=%p, open=%d) -> %d", c, (int)open, (int)r);
    return r;
}
static BOOL WINAPI h_ImmGetConversionStatus(HIMC_ c, LPDWORD conv, LPDWORD sent) {
    BOOL r = r_ImmGetConversionStatus ? r_ImmGetConversionStatus(c, conv, sent) : FALSE;
    logf_("ImmGetConversionStatus(himc=%p) -> %d conv=%#lx sent=%#lx", c, (int)r,
          conv ? (unsigned long)*conv : 0, sent ? (unsigned long)*sent : 0);
    return r;
}
static BOOL WINAPI h_ImmSetConversionStatus(HIMC_ c, DWORD conv, DWORD sent) {
    BOOL r = r_ImmSetConversionStatus ? r_ImmSetConversionStatus(c, conv, sent) : FALSE;
    logf_("ImmSetConversionStatus(himc=%p, conv=%#lx, sent=%#lx) -> %d", c,
          (unsigned long)conv, (unsigned long)sent, (int)r);
    return r;
}
static LPVOID WINAPI h_ImmLockIMC(HIMC_ c) {
    LPVOID r = r_ImmLockIMC ? r_ImmLockIMC(c) : NULL;
    logf_("ImmLockIMC(himc=%p) -> %p", c, r);
    log_backtrace("imc");
    return r;
}
static BOOL WINAPI h_ImmUnlockIMC(HIMC_ c) {
    BOOL r = r_ImmUnlockIMC ? r_ImmUnlockIMC(c) : FALSE;
    logf_("ImmUnlockIMC(himc=%p) -> %d", c, (int)r);
    return r;
}
static LPVOID WINAPI h_ImmLockIMCC(HIMCC_ c) {
    LPVOID r = r_ImmLockIMCC ? r_ImmLockIMCC(c) : NULL;
    logf_("ImmLockIMCC(himcc=%p) -> %p", c, r);
    log_backtrace("imcc");
    return r;
}
static BOOL WINAPI h_ImmUnlockIMCC(HIMCC_ c) {
    BOOL r = r_ImmUnlockIMCC ? r_ImmUnlockIMCC(c) : FALSE;
    logf_("ImmUnlockIMCC(himcc=%p) -> %d", c, (int)r);
    return r;
}
static HWND WINAPI h_ImmGetDefaultIMEWnd(HWND h) {
    HWND r = r_ImmGetDefaultIMEWnd ? r_ImmGetDefaultIMEWnd(h) : NULL;
    logf_("ImmGetDefaultIMEWnd(hwnd=%p) -> %p", (void *)h, (void *)r);
    return r;
}
static BOOL WINAPI h_ImmIsIME(HKL hkl) {
    BOOL r = r_ImmIsIME ? r_ImmIsIME(hkl) : FALSE;
    /* fix_isime：把「这个布局是不是输入法」也喂过去。
     * 实机（2026-10-06 16:32）证据：门禁过了、拼音也能累积（k→ku→kuang），但客户端问
     * ImmIsIME(0xE00E0804) 得到 0 —— 因为那个传统布局在本机并不存在。它会据此把输入
     * 当普通字母处理（结果 commit 出来的是 kuang 而不是汉字）。
     * 既然我们已经在假装机器上有传统中文 IME（HKL 与文件名都假装了），这里必须一致地
     * 回答「是」，否则客户端拿到的几个答案互相矛盾。只对**游戏主模块**生效。 */
    if (!r && g_fixIsIme && hkl && caller_is_main(_ReturnAddress())) {
        DWORD v = (DWORD)(ULONG_PTR)hkl;
        DWORD lang = v & 0xFFFF;
        int fake = 0;
        for (int i = 0; i < 3; i++)
            if (v == kFakeHkl[i]) fake = 1;
        if (v == g_layoutZhCN || v == g_layoutZhTW) fake = 1;
        if (lang == 0x0804 || lang == 0x0404) fake = 1;
        if (fake) {
            logf_("\u2605 ImmIsIME(hkl=%p) 本来 0 → 改报 1（fix_isime=1，主模块）", (void *)hkl);
            return TRUE;
        }
    }
    logf_("ImmIsIME(hkl=%p) -> %d", (void *)hkl, (int)r);
    return r;
}
static UINT WINAPI h_ImmGetDescriptionW(HKL hkl, LPWSTR buf, UINT cap) {
    UINT r = r_ImmGetDescriptionW ? r_ImmGetDescriptionW(hkl, buf, cap) : 0;
    char u8[512] = "";
    if (buf && r) { buf[r < cap ? r : cap - 1] = 0; w2u(buf, u8, sizeof(u8)); }
    logf_("ImmGetDescriptionW(hkl=%p) -> %u \"%s\"", (void *)hkl, r, u8);
    return r;
}
static UINT WINAPI h_ImmGetIMEFileNameW(HKL hkl, LPWSTR buf, UINT cap) {
    UINT r = r_ImmGetIMEFileNameW ? r_ImmGetIMEFileNameW(hkl, buf, cap) : 0;
    char u8[512] = "";
    if (buf && r) { buf[r < cap ? r : cap - 1] = 0; w2u(buf, u8, sizeof(u8)); }
    int faked = 0;
    int mine = caller_is_main(_ReturnAddress());
    if (g_fixImeName && mine && !name_is_whitelisted(buf ? buf : L"")) {
        /* 客户端的门禁只认 5 个 XP 时代的输入法文件名；本机（TSF 输入法）
         * 这个名字取不到或不在白名单里，于是 IME 通路整条不被启用。 */
        size_t len = wcslen(g_imeName);
        if (buf && cap > len) {
            wcscpy_s(buf, cap, g_imeName);
            r = (UINT)len;
            faked = 1;
        } else if (!buf || cap == 0) {
            r = (UINT)(len + 1);
            faked = 2;
        }
        w2u(g_imeName, u8, sizeof(u8));
    }
    logf_("ImmGetIMEFileNameW(hkl=%p, cap=%lu) -> %u \"%s\"%s%s", (void *)hkl, (unsigned long)cap,
          r, u8, mine ? " [主模块]" : " [系统模块:不改]",
          faked ? (faked == 1 ? "  ← 已替换成白名单名字" : "  ← 只改返回值") : "");
    return r;
}

static HKL(WINAPI *r_GetKeyboardLayout)(DWORD);

static HKL WINAPI h_GetKeyboardLayout(DWORD tid) {
    HKL real = r_GetKeyboardLayout ? r_GetKeyboardLayout(tid) : NULL;
    HKL out = real;
    int mine = caller_is_main(_ReturnAddress());
    if (g_fixLayout && mine && real) {
        WORD lang = (WORD)((ULONG_PTR)real & 0xFFFF);
        if (lang == 0x0804)
            out = (HKL)(ULONG_PTR)g_layoutZhCN;
        else if (lang == 0x0404)
            out = (HKL)(ULONG_PTR)g_layoutZhTW;
    }
    if (out != real)
        logf_("GetKeyboardLayout(tid=%lu) -> %p%s%p%s", (unsigned long)tid, (void *)real,
              "  ← 改报传统 IME HKL ", (void *)out, " [主模块]");
    else
        logf_("GetKeyboardLayout(tid=%lu) -> %p%s", (unsigned long)tid, (void *)real,
              mine ? " [主模块]" : " [系统模块]");
    return out;
}

/* GetProcAddress：只记 imm32 的 Imm* 解析（客户端靠它动态取 IME API） */
static FARPROC WINAPI h_GetProcAddress(HMODULE m, LPCSTR name) {
    FARPROC r = r_GetProcAddress ? r_GetProcAddress(m, name) : NULL;
    if (name && (name[0] == 'I') && strncmp(name, "Imm", 3) == 0) {
        logf_("GetProcAddress(module=%p, \"%s\") -> %p", (void *)m, name, (void *)r);
        log_backtrace("gpa");
    }
    return r;
}

/* ------------------------------------------------------------------ */
/* user32：CreateWindowEx 钩子（发现窗口 + 子类化）                      */
/* ------------------------------------------------------------------ */
static HWND(WINAPI *r_CreateWindowExW)(DWORD, LPCWSTR, LPCWSTR, DWORD, int, int, int, int,
                                       HWND, HMENU, HINSTANCE, LPVOID);
static HWND(WINAPI *r_CreateWindowExA)(DWORD, LPCSTR, LPCSTR, DWORD, int, int, int, int,
                                       HWND, HMENU, HINSTANCE, LPVOID);
static BOOL(WINAPI *r_DestroyWindow)(HWND);

static const char *skip_classes[] = {"Default IME", "IME", "MSCTFIME UI", "Chrome_", "Cef",
                                     "Awesomium", "Intermediate D3D Window", "tooltips_class32"};

static BOOL class_skipped(const char *cls) {
    for (int i = 0; i < (int)(sizeof(skip_classes) / sizeof(skip_classes[0])); i++)
        if (strstr(cls, skip_classes[i])) return TRUE;
    return FALSE;
}

static WNDPROC orig_of(HWND h) {
    WNDPROC r = NULL;
    EnterCriticalSection(&g_lock);
    for (int i = 0; i < g_winCount; i++)
        if (g_wins[i].hwnd == h) { r = g_wins[i].orig; break; }
    LeaveCriticalSection(&g_lock);
    return r;
}

static void log_window_msg(HWND h, UINT msg, WPARAM w, LPARAM l);

/* >>> [115US-MOD:chinese-input] 中文输入探针 */
/* v2.1.1-local：上屏串缓存已提前到 128 行附近（喂串钩子要用）。
 * 原注释保留：搜狗 TSF 场景组字在 SoPY_UI 完成，游戏窗口的迁移通知到达时
 * himc 已读不到，只能靠这份先到的缓存；游戏窗口收到通知时优先投缓存全串，
 * 缓存为空则把 wparam 里的单字符直接投出（保底）。 */

static int read_result_now(HWND h, wchar_t *out, int cap) {
    if (!pImmGetContext || !pImmGetCompositionStringW) return 0;
    HIMC_ himc = pImmGetContext(h);
    if (!himc) return 0;
    LONG n = pImmGetCompositionStringW(himc, GCS_RESULTSTR, NULL, 0);
    int chars = 0;
    if (n > 0 && !(n & 1) && n <= 512 && n <= (cap - 1) * 2) {
        LONG got = pImmGetCompositionStringW(himc, GCS_RESULTSTR, out, (DWORD)n);
        if (got > 0 && got <= n && !(got & 1)) {
            chars = (int)(got / 2);
            if (chars >= cap) chars = cap - 1;
            out[chars] = 0;
        }
    }
    pImmReleaseContext(h, himc);
    return chars;
}

/* 窗口的原过程是不是在游戏主镜像里（区分游戏窗口与 SoPY_UI 等输入法窗口） */
static int hwnd_is_game(HWND h) {
    WNDPROC o = orig_of(h);
    if (!o || !g_mainModule || !g_exeImageSize) return 0;
    unsigned char *p = (unsigned char *)o;
    unsigned char *b = (unsigned char *)g_mainModule;
    return p >= b && p < b + g_exeImageSize;
}

static int range_readable(const void *addr, size_t len);
static EncodingConvert r_encodingConvert;
static EncodingDecode r_encodingDecode;

static __declspec(noinline) int chat_encoding_stack(int sending) {
    void *frames[6];
    USHORT n = CaptureStackBackTrace(1, 6, frames, NULL);
    return chat_encoding_frames((const ULONG_PTR *)frames, n, (ULONG_PTR)g_mainModule, sending);
}
static int chat_encoding_signatures(BYTE *base) {
    static const struct { size_t rva, size; BYTE bytes[10]; } checks[] = {
        {0x6e907ee, 10, {0xff,0x15,0xa4,0x61,0x2f,0x02,0x45,0x8b,0x04,0x3e}},
        {0x6d76095, 8, {0xe8,0xe6,0xa6,0x11,0,0x48,0x85,0xc0}},
        {0x601028a, 9, {0xe8,0xf1,0x5d,0xd6,0,0x8b,0x4c,0x24,0x68}},
        {0x6e90d58, 10, {0xff,0x15,0x32,0x5c,0x2f,0x02,0x45,0x8b,0x04,0x3e}},
        {0x6d780e9, 8, {0xe8,0x02,0x8c,0x11,0,0x48,0x8b,0xd7}},
        {0x530b056, 8, {0xe8,0x15,0xd0,0xa6,0x01,0x0f,0x57,0xc0}}
    };
    for (unsigned i = 0; i < sizeof(checks) / sizeof(checks[0]); ++i) {
        if (!range_readable(base + checks[i].rva, checks[i].size) ||
            memcmp(base + checks[i].rva, checks[i].bytes, checks[i].size)) {
            logf_("chat_encoding: rejected signature at RVA=%#llx", (unsigned long long)checks[i].rva);
            return 0;
        }
    }
    return 1;
}

static int event_title_signatures(BYTE *base) {
    static const struct { size_t rva, size; BYTE bytes[12]; } checks[] = {
        {0x6e90d58, 10, {0xff,0x15,0x32,0x5c,0x2f,0x02,0x45,0x8b,0x04,0x3e}},
        {0x6d780e9, 8, {0xe8,0x02,0x8c,0x11,0,0x48,0x8b,0xd7}},
        {0x56990a4, 12, {0xe8,0xc7,0xef,0x6d,0x01,0x48,0x8d,0x85,0xd0,0x02,0,0}}
    };
    for (unsigned i = 0; i < sizeof(checks) / sizeof(checks[0]); ++i) {
        if (!range_readable(base + checks[i].rva, checks[i].size) ||
            memcmp(base + checks[i].rva, checks[i].bytes, checks[i].size)) {
            logf_("event_title: rejected signature at RVA=%#llx", (unsigned long long)checks[i].rva);
            return 0;
        }
    }
    return 1;
}

static __declspec(noinline) int event_title_retry(UINT cp, DWORD flags, LPCCH text, int length,
                                                  LPWSTR out, int capacity, int original) {
    void *frames[6];
    USHORT n = CaptureStackBackTrace(1, 6, frames, NULL);
    return event_title_receive(r_encodingDecode, (const ULONG_PTR *)frames, n,
                              (ULONG_PTR)g_mainModule, cp, flags, text, length, out, capacity, original);
}

/* Diagnostic only: bounded snapshots after a CJK edit, no conversion changes. */
static void encoding_trace_hex(const void *data, int bytes, char *out, size_t cap) {
    const BYTE *p = (const BYTE *)data;
    int n = bytes > 32 ? 32 : bytes;
    if (!p || n <= 0 || cap < (size_t)n * 2 + 1) { out[0] = 0; return; }
    for (int i = 0; i < n; ++i)
        _snprintf_s(out + i * 2, cap - i * 2, _TRUNCATE, "%02X", p[i]);
}
static int encoding_trace_window(void) {
    return g_encodingTrace && InterlockedCompareExchange(&g_encodingTraceArmed, 0, 0) &&
        (DWORD)(GetTickCount() - (DWORD)InterlockedCompareExchange(&g_encodingTraceTick, 0, 0)) < 60000;
}
static __declspec(noinline) int encoding_trace_origin(EncodingTraceBudget *budget) {
    void *frames[4];
    /* 0=our API wrapper, 1=native converter, 2=its direct caller. */
    USHORT n = CaptureStackBackTrace(1, 4, frames, NULL);
    if (n < 3) return 0;
    AcquireSRWLockExclusive(&g_encodingBudgetLock);
    int keep = encoding_trace_admit(budget, (ULONG_PTR)frames[1], (ULONG_PTR)frames[2]);
    ReleaseSRWLockExclusive(&g_encodingBudgetLock);
    return keep;
}
static int WINAPI h_encodingDecode(UINT cp, DWORD flags, LPCCH text, int length,
                                   LPWSTR out, int capacity) {
    void *caller = _ReturnAddress();
    int result = r_encodingDecode(cp, flags, text, length, out, capacity);
    DWORD error = GetLastError();
    int chatFixed = 0;
    int eventFixed = 0;
    if (g_chatEncodingReady && cp == 437 && flags == 0 && length == -1 && out && capacity == 8192 &&
        caller == (BYTE *)g_mainModule + 0x6e90d5e && chat_encoding_stack(0)) {
        int before = result;
        result = chat_encoding_receive(r_encodingDecode, r_encodingConvert, text, length, out, capacity, result);
        chatFixed = result != before;
        if (chatFixed && InterlockedIncrement(&g_chatEncodingReceives) <= 32)
            logf_("chat_encoding: receive CP437 -> CP936 original_units=%d new_units=%d (chat text only)", before, result);
    }
    if (g_eventTitleReady && cp == 437 && flags == 0 && length == -1 && out && capacity == 8192 &&
        result == sizeof(event_title_utf8) && caller == (BYTE *)g_mainModule + 0x6e90d5e) {
        int before = result;
        result = event_title_retry(cp, flags, text, length, out, capacity, result);
        eventFixed = result != before;
        if (eventFixed && InterlockedIncrement(&g_eventTitleReceives) <= 8)
            logf_("event_title: receive CP437 -> UTF8 original_units=%d new_units=%d (verified Boost title field)", before, result);
    }
    if (cp == 437 && result > 0 && text && out && capacity >= result && encoding_trace_window()) {
        int n = 0, relevant = 0;
        while (n < 32 && (length == -1 || n < length)) {
            BYTE ch = (BYTE)text[n];
            if (ch >= 128 || ch == '?') relevant = 1;
            ++n;
            if (!ch && length == -1) break;
        }
        if (relevant && encoding_trace_origin(&g_encodingReadBudget)) {
            InterlockedIncrement(&g_encodingTraceReads);
            char input[65], output[65], where[300];
            encoding_trace_hex(text, n, input, sizeof(input));
            encoding_trace_hex(out, result > 16 ? 32 : result * 2, output, sizeof(output));
            mod_off(caller, where, sizeof(where));
            logf_("encoding_trace: decode caller=%s cp=%u effective_cp=%u flags=%lu len=%d result=%d in=%s utf16=%s",
                  where, cp, eventFixed ? CP_UTF8 : (chatFixed ? 936 : cp), flags, length, result, input, output);
            log_backtrace("encoding-decode");
        }
    }
    SetLastError(error);
    return result;
}
static int WINAPI h_encodingConvert(UINT cp, DWORD flags, LPCWCH text, int length,
                                    LPSTR out, int capacity, LPCCH replacement, LPBOOL used) {
    void *caller = _ReturnAddress();
    int result = r_encodingConvert(cp, flags, text, length, out, capacity, replacement, used);
    DWORD nativeError = GetLastError();
    int chatFixed = 0;
    if (g_chatEncodingReady && cp == 437 && flags == 0 && length == -1 && out && capacity == 8192 &&
        !replacement && !used && caller == (BYTE *)g_mainModule + 0x6e907f4 &&
        encoding_guard_has_cjk(text, length) && chat_encoding_stack(1)) {
        int before = result;
        result = chat_encoding_send(r_encodingConvert, text, length, out, capacity, result);
        chatFixed = result != before;
        if (chatFixed && InterlockedIncrement(&g_chatEncodingSends) <= 32) {
            char bytes[65];
            encoding_trace_hex(out, result, bytes, sizeof(bytes));
            logf_("chat_encoding: send CP437 -> CP936 original_bytes=%d new_bytes=%d out=%s (chat text only)",
                  before, result, bytes);
        }
    }
    SetLastError(nativeError);
    if (g_encodingGuard && caller == (unsigned char *)g_mainModule + 0x6efd2a6 &&
        cp == 437 && flags == 0 && !out && capacity == 0 && !replacement && used) {
        BOOL before = *used;
        result = encoding_guard_retry(r_encodingConvert, text, length, used, result);
        logf_("encoding_guard: edit validation cp=%u usedDefault=%d -> %d fallback=%s",
              cp, (int)before, (int)*used, before && !*used ? "CP936" : "none");
        if (g_encodingTrace && before && !*used) {
            InterlockedExchange(&g_encodingTraceTick, (LONG)GetTickCount());
            InterlockedExchange(&g_encodingTraceArmed, 1);
        }
    }
    DWORD error = GetLastError();
    if (cp == 437 && result > 0 && out && capacity >= result && encoding_trace_window() &&
        encoding_guard_has_cjk(text, length) && encoding_trace_origin(&g_encodingWriteBudget)) {
        InterlockedIncrement(&g_encodingTraceWrites);
        int chars = 0;
        while (chars < 16 && (length == -1 || chars < length)) {
            if (!text[chars++]) break;
        }
        char input[65], output[65], where[300];
        encoding_trace_hex(text, chars * 2, input, sizeof(input));
        encoding_trace_hex(out, result, output, sizeof(output));
        mod_off(caller, where, sizeof(where));
        logf_("encoding_trace: encode caller=%s cp=%u effective_cp=%u flags=%lu len=%d cap=%d result=%d utf16=%s out=%s",
              where, cp, chatFixed ? 936 : cp, flags, length, capacity, result, input, output);
        log_backtrace("encoding-encode");
    }
    SetLastError(error);
    return result;
}
static SRWLOCK g_encodingInstallLock = SRWLOCK_INIT;
static int g_encodingEncodeInstalled, g_encodingDecodeInstalled;
static DWORD g_encodingInstallLastTry;
static int g_encodingInstallTried;
static void install_encoding_guard_locked(void) {
    static const BYTE expected[] = {0xff,0x15,0xf2,0x96,0x28,0x02,
                                    0x83,0x7c,0x24,0x78,0x00,0x0f,0x85,0x8d,0,0,0};
    BYTE *base = (BYTE *)g_mainModule;
    if (!g_encodingGuard || !base || g_exeImageSize < 0x91869a0) return;
    if (g_encodingEncodeInstalled && g_encodingDecodeInstalled &&
        (!g_chatEncoding || (g_chatEncodingReady && g_eventTitleReady))) return;
    /* Failed unpack/signature checks are retried at most once per second. */
    DWORD now = GetTickCount();
    if (g_encodingInstallTried && (DWORD)(now - g_encodingInstallLastTry) < 1000) return;
    g_encodingInstallTried = 1;
    g_encodingInstallLastTry = now;
    if (!g_encodingEncodeInstalled) {
        if (!range_readable(base + 0x6efd2a0, sizeof(expected)) ||
            memcmp(base + 0x6efd2a0, expected, sizeof(expected))) {
            logf_("encoding_guard: rejected edit validation signature"); return;
        }
        void **slot = (void **)(base + 0x9186998);
        EncodingConvert original = (EncodingConvert)GetProcAddress(GetModuleHandleW(L"kernel32.dll"),
                                                                   "WideCharToMultiByte");
        if (!original || !range_readable(slot, sizeof(*slot)) || *slot != (void *)original) {
            logf_("encoding_guard: rejected conversion slot (unpacked/other hook)"); return;
        }
        DWORD protection, tmp;
        if (!VirtualProtect(slot, sizeof(*slot), PAGE_READWRITE, &protection)) return;
        r_encodingConvert = original;
        void *previous = InterlockedCompareExchangePointer(slot, (void *)h_encodingConvert, (void *)original);
        VirtualProtect(slot, sizeof(*slot), protection, &tmp);
        if (previous == (void *)original) {
            g_encodingEncodeInstalled = 1;
            logf_("encoding_guard: installed; only edit caller 0x6efd2a6, CP437 query, CJK fallback CP936");
        }
    }
    if (!g_encodingEncodeInstalled) return;
    /* The unpacker can make each site available at a different time. Retry
     * receive installation and each independent signature until ready. */
    if (g_encodingTrace || g_chatEncoding) {
        if (!g_encodingDecodeInstalled) {
            DWORD protection, tmp;
            void **decodeSlot = (void **)(base + 0x9186990);
            EncodingDecode decode = (EncodingDecode)GetProcAddress(GetModuleHandleW(L"kernel32.dll"),
                                                                    "MultiByteToWideChar");
            if (decode && range_readable(decodeSlot, sizeof(*decodeSlot)) &&
                *decodeSlot == (void *)decode &&
                VirtualProtect(decodeSlot, sizeof(*decodeSlot), PAGE_READWRITE, &protection)) {
                r_encodingDecode = decode;
                void *prior = InterlockedCompareExchangePointer(decodeSlot, (void *)h_encodingDecode, (void *)decode);
                VirtualProtect(decodeSlot, sizeof(*decodeSlot), protection, &tmp);
                logf_("encoding: decode wrapper %s (scoped conversions only)",
                      prior == (void *)decode ? "installed" : "skipped: slot changed");
                if (prior == (void *)decode) g_encodingDecodeInstalled = 1;
            } else logf_("encoding_trace: decode observer skipped: slot mismatch/protection");
        }
        if (g_encodingDecodeInstalled) {
            if (g_chatEncoding && !g_chatEncodingReady && chat_encoding_signatures(base)) {
                InterlockedExchange(&g_chatEncodingReady, 1);
                logf_("chat_encoding: ready; CP936 only for verified chat send/receive stacks; global codepage unchanged");
            }
            if (g_chatEncoding && !g_eventTitleReady && event_title_signatures(base)) {
                InterlockedExchange(&g_eventTitleReady, 1);
                logf_("event_title: ready; UTF8 only for allowlisted Boost title at 0x56990a9; other fields unchanged");
            }
        }
    }
}
static void install_encoding_guard(void) {
    /* Startup polling and the existing IME fallback may race. Never block the
     * UI thread or publish two partially initialized converter wrappers. */
    if (!TryAcquireSRWLockExclusive(&g_encodingInstallLock)) return;
    install_encoding_guard_locked();
    ReleaseSRWLockExclusive(&g_encodingInstallLock);
}
#include "chat-presentation.h"
/* Sogou closes its own UI but omits IMN_CLOSECANDIDATE on the game HWND.
 * Native Enter refuses confirmation while mgr+0x50/+0x58 is nonempty.
 * Use the game's verified notification handler, never edit its vector. */
static void close_finished_candidates(HWND h, WNDPROC orig) {
    static const BYTE closeCode[] = {0x48,0x8d,0x4b,0x50,0x33,0xd2,
                                    0xe8,0xb6,0xa9,0x26,0xf9};
    static const BYTE closeDispatch[] = {0xbf,0x36,0xf2,0x06};
    static const BYTE enterCode[] = {0x48,0x8b,0x41,0x58,0x48,0x39,0x41,0x50,0x75,0x15};
    BYTE *base = (BYTE *)g_mainModule;
    if (!g_closeCandidate || !orig || !base || g_exeImageSize < 0xdc6b5a8 ||
        !pImmGetContext || !pImmGetCompositionStringW || !pImmReleaseContext) return;
    if (!range_readable(base + 0x6f236bf, sizeof(closeCode)) ||
        !range_readable(base + 0x6f237c8, sizeof(closeDispatch)) ||
        !range_readable(base + 0x6f22d0d, sizeof(enterCode)) ||
        memcmp(base + 0x6f236bf, closeCode, sizeof(closeCode)) ||
        memcmp(base + 0x6f237c8, closeDispatch, sizeof(closeDispatch)) ||
        memcmp(base + 0x6f22d0d, enterCode, sizeof(enterCode))) {
        logf_("candidate_close: rejected native handler signature"); return;
    }
    if (GetForegroundWindow() != GetAncestor(h, GA_ROOT) || GetFocus() != h) return;
    HIMC_ himc = pImmGetContext(h);
    if (!himc) return;
    LONG composing = pImmGetCompositionStringW(himc, GCS_COMPSTR, NULL, 0);
    pImmReleaseContext(h, himc);
    if (composing != 0) {
        logf_("candidate_close: skipped composition length=%ld", (long)composing); return;
    }
    UINT_PTR *vector = (UINT_PTR *)(base + 0xdc6b590);
    if (!range_readable(vector, 3 * sizeof(*vector))) return;
    UINT_PTR begin = vector[0], end = vector[1], cap = vector[2];
    if (begin == end) return;
    if (!begin || end < begin || cap < end || cap - begin > 1024 * 1024) {
        logf_("candidate_close: rejected invalid candidate vector"); return;
    }
    CallWindowProcW(orig, h, WM_IME_NOTIFY, 4 /* IMN_CLOSECANDIDATE */, 1);
    logf_("candidate_close: END stale bytes=%llu -> %llu via native IMN_CLOSECANDIDATE",
          (unsigned long long)(end - begin),
          (unsigned long long)(vector[1] - vector[0]));
}

static int result_char_route_verified(void) {
    /* Checked against PID 13900 and the on-disk client; no code is written. */
    static const unsigned char result[] = {
        0xe8,0xbd,0xbe,0xb4,0x01,0xc6,0x05,0xe3,0x0a,0x2a,0x08,0x01,
        0x40,0x88,0x35,0xde,0x0a,0x2a,0x08
    };
    static const unsigned char append[] = {0x66,0x44,0x89,0x04,0x41};
    unsigned char *base = (unsigned char *)g_mainModule;
    return base && g_exeImageSize > 0x6f22f39 &&
        range_readable(base + 0x6f22f26, sizeof(result)) &&
        range_readable(base + 0x6f22cf2, sizeof(append)) &&
        !memcmp(base + 0x6f22f26, result, sizeof(result)) &&
        !memcmp(base + 0x6f22cf2, append, sizeof(append));
}

static LRESULT CALLBACK probe_proc(HWND h, UINT msg, WPARAM w, LPARAM l) {
    int resultMode = g_resultChar && hwnd_is_game(h);
    if (resultMode) {
        if (msg == WM_IME_STARTCOMPOSITION || msg == WM_KILLFOCUS ||
            msg == WM_INPUTLANGCHANGE || msg == WM_NCDESTROY) {
            result_char_reset(&g_resultTransaction);
            g_resultWindow = msg == WM_IME_STARTCOMPOSITION ? h : NULL;
        }
        if (msg == WM_IME_COMPOSITION && (l & GCS_RESULTSTR)) {
            install_encoding_guard();
            wchar_t text[260];
            if (g_resultWindow != h) {
                result_char_reset(&g_resultTransaction);
                g_resultWindow = h;
            }
            if (IsWindowUnicode(h) && result_char_route_verified()) {
                int n = read_result_now(h, text, 260);
                if (n > 0 && result_char_capture(&g_resultTransaction, text, (unsigned)n))
                    logf_("result_char: captured %d UTF-16 units hwnd=%p", n, (void *)h);
                else {
                    g_resultTransaction.conflict = 1;
                    logf_("result_char: rejected empty/ambiguous result hwnd=%p", (void *)h);
                }
            } else {
                g_resultTransaction.conflict = 1;
                logf_("result_char: rejected client signature/ANSI window hwnd=%p", (void *)h);
            }
        }
        if (msg == WM_CHAR && g_resultWindow == h)
            result_char_native(&g_resultTransaction, (wchar_t)w);
    }
    switch (msg) {
    case WM_CHAR:
    case WM_SYSCHAR:
    case WM_KEYDOWN:
    case WM_KEYUP:
    case WM_SYSKEYDOWN:
    case WM_SYSKEYUP:
    case WM_INPUTLANGCHANGE:
    case WM_INPUTLANGCHANGEREQUEST:
    case WM_SETFOCUS:
    case WM_KILLFOCUS:
    case WM_PASTE:
    case WM_IME_STARTCOMPOSITION:
    case WM_IME_ENDCOMPOSITION:
    case WM_IME_COMPOSITION:
    case WM_IME_SETCONTEXT:
    case WM_IME_NOTIFY:
    case WM_IME_CHAR:
    case WM_IME_SELECT:
    case WM_IME_REQUEST:
    case WM_IME_KEYDOWN:
    case WM_IME_KEYUP:
        log_window_msg(h, msg, w, l);
        break;
    default:
        break;
    }
    /* v2.0.3：输入法问"字符画在哪 / 候选窗摆哪"时自己回答，并跳过客户端那套处理。
     *
     * 实机证据（业主 2026-10-06 17:40 日志）：候选窗不出字、中文角色名检查时客户端卡住，
     * 而日志里恰好出现 `WM_IME_REQUEST wparam=0x6`（IMR_QUERYCHARPOSITION）。这条老路径
     * 只在"客户端认为有传统 IME"时才会走（正是我们打开的那条），它的实现要么缺失要么卡住：
     * 输入法拿不到坐标就摆不出候选窗，严重时就在等这个回答。
     * 这里用客户端自己通过 ImmSetCompositionWindow 给的位置回答，风险面最小（只答两个纯查询）。 */
    if (g_fixCharPos && msg == WM_IME_REQUEST && l) {
        POINT pt = g_compPoint;
        if (!g_compPointValid || (pt.x == 0 && pt.y == 0)) {
            RECT rc;
            GetClientRect(h, &rc);
            pt.x = rc.left + 24;
            pt.y = rc.top + 24;
        }
        ClientToScreen(h, &pt);
        /* >>> [115US-MOD:chinese-input] 中文输入探针 */
        /* v2.2.0：客户端在部分对话框（实机：直升115确认框）经 ImmSetCompositionWindow
         * 给出的组字坐标是屏幕外垃圾值（2026-10-19 日志 800+ 次应答 (-526,-820)/(13,-806)）。
         * 原样转答会让搜狗把候选窗开到屏幕外——用户看不到候选、无法选字，只能 ESC/回车
         * 盲提交裸字母。应答前校验：落在本窗口客户区（屏幕坐标）外则改用客户区中心点，
         * 保证候选窗可见即可选字（客户端自己读 GCS_RESULTSTR 上屏的链路已验证是通的）。 */
        {
            RECT wrc;
            GetClientRect(h, &wrc);
            MapWindowPoints(h, NULL, (POINT *)&wrc, 2);
            if (wrc.right > wrc.left && wrc.bottom > wrc.top &&
                (pt.x < wrc.left || pt.x >= wrc.right ||
                 pt.y < wrc.top || pt.y >= wrc.bottom)) {
                logf_("★ 候选窗坐标越界：(%ld,%ld) 不在客户区 (%ld,%ld)-(%ld,%ld)，改用中心点",
                      (long)pt.x, (long)pt.y, (long)wrc.left, (long)wrc.top,
                      (long)wrc.right, (long)wrc.bottom);
                pt.x = (wrc.left + wrc.right) / 2;
                pt.y = (wrc.top + wrc.bottom) / 2;
            }
        }
        /* <<< [115US-MOD:chinese-input] */
        if (w == IMR_QUERYCHARPOSITION) {
            probe_imecharposition *p = (probe_imecharposition *)l;
            DWORD size = p->dwSize ? p->dwSize : (DWORD)sizeof(*p);
            p->pt = pt;
            if (size > 12) {
                p->cLineHeight = p->cLineHeight ? p->cLineHeight : 18;
            }
            if (size >= (DWORD)sizeof(*p)) {
                GetClientRect(h, &p->rcDocument);
                MapWindowPoints(h, NULL, (POINT *)&p->rcDocument, 2);
            }
            logf_("★ 回 IME 字符位置询问：char=%u -> (%ld,%ld) size=%u 行高=%u",
                  (unsigned)p->dwCharPos, (long)pt.x, (long)pt.y, (unsigned)size,
                  (unsigned)p->cLineHeight);
            return TRUE;
        }
        if (w == IMR_CANDIDATEWINDOW) {
            probe_candidateform *p = (probe_candidateform *)l;
            p->ptCurrentPos = pt;
            p->dwStyle |= CFS_CANDIDATEPOS;
            logf_("★ 回 IME 候选窗位置询问：-> (%ld,%ld)", (long)pt.x, (long)pt.y);
            return TRUE;
        }
    }
    /* 先让客户端自己处理这条消息；它如果自己读了 GCS_RESULTSTR，我们就不插手
     * （避免同一串字被插两遍）。 */
    int bridge = (g_imeBridge && msg == WM_IME_COMPOSITION && (l & GCS_RESULTSTR)) ? 1 : 0;
    /* >>> [115US-MOD:chinese-input] 中文输入探针 */
    if (bridge) {
        InterlockedExchange(&g_clientReadResult, 0);
        /* v2.1.1-local：orig 处理**之前**抢读 himc 缓存上屏串（任意窗口都试，
         * 非空才覆盖）。搜狗 TSF 场景组字在 SoPY_UI 完成，等游戏窗口收到
         * 迁移通知时 himc 已读不到，只能靠这份先到的缓存。 */
        wchar_t tmp[260];
        int c = read_result_now(h, tmp, 260);
        if (c > 0) {
            memcpy(g_lastResult, tmp, (size_t)(c + 1) * sizeof(wchar_t));
            g_lastResultLen = c;
        }
    }
    /* <<< [115US-MOD:chinese-input] */
    WNDPROC orig = orig_of(h);
    LRESULT r = orig ? CallWindowProcW(orig, h, msg, w, l) : DefWindowProcW(h, msg, w, l);
    if (resultMode && msg == WM_IME_ENDCOMPOSITION && g_resultWindow == h) {
        wchar_t text[257];
        unsigned n = result_char_take(&g_resultTransaction, text);
        g_resultWindow = NULL;
        close_finished_candidates(h, orig);
        /* END must finish first: the native END handler clears the text buffer.
         * Direct calls stay on the UI thread and cannot run after a later focus
         * change as the old PostMessage(WM_IME_CHAR) bridge could. */
        if (orig && n && IsWindow(h) &&
            GetForegroundWindow() == GetAncestor(h, GA_ROOT) && GetFocus() == h) {
            for (unsigned i = 0; i < n; ++i)
                CallWindowProcW(orig, h, WM_CHAR, (WPARAM)text[i], 1);
            logf_("result_char: submitted %u UTF-16 units after END via synchronous WM_CHAR hwnd=%p",
                  n, (void *)h);
        } else if (n) {
            logf_("result_char: discarded result on focus change hwnd=%p", (void *)h);
        }
    }
    /* >>> [115US-MOD:chinese-input] 中文输入探针 */
    if (bridge && (!g_clientReadResult || g_bridgeForce)) {
        if (hwnd_is_game(h)) {
            /* 游戏窗口：优先投缓存全串；himc 全程读不到时退化为投 wparam
             * 单字符（TSF 迁移通知里 wparam 就是上屏字符本身）。
             * v2.1.1-local：默认改投 WM_IME_CHAR —— 2026-10-18 实机确认游戏
             * 的字符进入通道是传统 IME 的 WM_IME_CHAR（全日志 0 条 WM_IME_CHAR、
             * 中文 WM_CHAR 被丢弃、读串只是状态同步），韩文 IME 原生上屏即此消息。 */
            UINT msgChar = (g_bridgeMsg == 1) ? WM_IME_CHAR : WM_CHAR;
            const char *msgName = (g_bridgeMsg == 1) ? "WM_IME_CHAR" : "WM_CHAR";
            if (g_testHangul) {
                /* 诊断模式：CJK 表意文字统一替换为韩文音节 가(U+AC00)。
                 * 框里出现 가 → 游戏有字符集白名单（韩文放行中文拦）；
                 * 仍空白 → 窗口过程对 WM_IME_CHAR 的处理路径统一断。 */
                for (int i = 0; i < g_lastResultLen; i++) {
                    if (g_lastResult[i] >= 0x4E00 && g_lastResult[i] <= 0x9FFF)
                        g_lastResult[i] = 0xAC00;
                }
                if (w >= 0x4E00 && w <= 0x9FFF)
                    w = 0xAC00;
            }
            if (g_lastResultLen > 0) {
                char u8[512] = "";
                int k = 0;
                for (int i = 0; i < g_lastResultLen && k < (int)sizeof(u8) - 4; i++) {
                    PostMessageW(h, msgChar, (WPARAM)g_lastResult[i], 1);
                    k += WideCharToMultiByte(CP_UTF8, 0, &g_lastResult[i], 1, u8 + k, 4,
                                             NULL, NULL);
                }
                u8[k] = 0;
                logf_("★ ime_bridge：缓存上屏串「%s」（%d 字）逐字投 %s 给游戏窗口 %p",
                      u8, g_lastResultLen, msgName, (void *)h);
                g_lastResultLen = 0;
            } else if (w >= 0x20 && w <= 0xFFFD) {
                PostMessageW(h, msgChar, w, 1);
                logf_("★ ime_bridge：迁移通知单字符 U+%04X 投 %s 给游戏窗口 %p",
                      (unsigned)w, msgName, (void *)h);
            }
        }
        /* v2.2.0：非游戏窗口（SoPY_UI 等输入法窗口）不再桥投。旧版 else 分支调用
         * bridge_result_string 把上屏串原样投回搜狗自家窗口（2026-10-19 实机日志 6 次），
         * 等于把结果文本又喂给输入法，反向干扰后续组字。 */
    }
    /* <<< [115US-MOD:chinese-input] */
    return r;
}

static void consider_window(HWND h, const char *why) {
    if (!h || !IsWindow(h)) return;
    DWORD pid = 0;
    GetWindowThreadProcessId(h, &pid);
    if (pid != GetCurrentProcessId()) return;

    wchar_t wcls[128] = L"";
    GetClassNameW(h, wcls, 128);
    char cls[256];
    w2u(wcls, cls, sizeof(cls));
    if (class_skipped(cls)) return;

    EnterCriticalSection(&g_lock);
    for (int i = 0; i < g_winCount; i++) {
        if (g_wins[i].hwnd != h) continue;
        /* 客户端可能在窗口创建后又自己 SetWindowLongPtr 一次，把我们的钩子顶掉。
         * 巡检时发现过程已经不是 probe_proc，就按"当前的过程"重新挂一次。 */
        WNDPROC now = (WNDPROC)GetWindowLongPtrW(h, GWLP_WNDPROC);
        if (now != probe_proc) {
            WNDPROC got = (WNDPROC)SetWindowLongPtrW(h, GWLP_WNDPROC, (LONG_PTR)probe_proc);
            if (got) g_wins[i].orig = got;
            LeaveCriticalSection(&g_lock);
            logf_("窗口 %p 的过程被改回（%p），已重新挂钩", (void *)h, (void *)now);
            return;
        }
        LeaveCriticalSection(&g_lock);
        return;
    }
    if (g_winCount < MAX_WIN) {
        LONG_PTR style = GetWindowLongPtrW(h, GWL_STYLE);
        LONG_PTR exstyle = GetWindowLongPtrW(h, GWL_EXSTYLE);
        DWORD clsStyle = (DWORD)GetClassLongPtrW(h, GCL_STYLE);
        WNDPROC orig = (WNDPROC)SetWindowLongPtrW(h, GWLP_WNDPROC, (LONG_PTR)probe_proc);
        if (orig) {
            g_wins[g_winCount].hwnd = h;
            g_wins[g_winCount].orig = orig;
            strncpy_s(g_wins[g_winCount].cls, sizeof(g_wins[g_winCount].cls), cls, _TRUNCATE);
            g_winCount++;
            LeaveCriticalSection(&g_lock);
            char parent[300] = "";
            HWND ph = GetParent(h);
            if (ph) {
                wchar_t pcls[128] = L"";
                GetClassNameW(ph, pcls, 128);
                char pc[256];
                w2u(pcls, pc, sizeof(pc));
                _snprintf_s(parent, sizeof(parent), _TRUNCATE, " parent=%p(%s)", (void *)ph, pc);
            }
            logf_("窗口[%s] hwnd=%p class=\"%s\" style=%#llx ex=%#llx clsStyle=%#lx CS_IME=%d%s",
                  why, (void *)h, cls, (unsigned long long)style, (unsigned long long)exstyle,
                  (unsigned long)clsStyle, (clsStyle & CS_IME) ? 1 : 0, parent);
            /* 每个窗口的输入法上下文状态：聊天框那种"没有 HIMC 的窗口"是重点怀疑对象，
             * 转换模式则直接回答"用户以为在打中文、其实输入法在英文模式"这个可能。 */
            if (pImmGetContext && !class_skipped(cls)) {
                HIMC_ wc = pImmGetContext(h);
                if (wc) {
                    DWORD conv = 0, sent = 0;
                    int haveConv = r_ImmGetConversionStatus
                                       ? (int)r_ImmGetConversionStatus(wc, &conv, &sent) : 0;
                    logf_("    └ 输入法上下文：himc=%p 开启=%d 转换模式=%#lx（%s）", (void *)wc,
                          pImmGetOpenStatus ? (int)pImmGetOpenStatus(wc) : -1,
                          (unsigned long)(haveConv ? conv : 0),
                          !haveConv ? "取不到" : ((conv & 0x1) ? "中文/原生" : "英文/字母数字"));
                    if (pImmReleaseContext) pImmReleaseContext(h, wc);
                } else {
                    logf_("    └ 输入法上下文：himc=NULL（这个窗口没有输入法上下文）");
                }
            }
            /* WM_INPUTLANGCHANGE: wParam=charset, lParam=HKL.
             * Native 0x6F23800 keeps r9 (lParam) for setLayout at 0x6F239F2.
             * Sending the fake HKL in wParam left lParam=0 and made the game
             * call ImmIsIME(NULL). Use the owning UI thread's real layout so
             * DefWindowProc/TSF also receive a valid installed HKL; h_setLayout
             * performs the game-only legacy mapping. Never notify IME/helper
             * windows, whose original procedures belong to system modules. */
            if (g_postLayout && GetParent(h) == NULL && hwnd_is_game(h)) {
                DWORD tid = GetWindowThreadProcessId(h, NULL);
                HKL layout = r_GetKeyboardLayout ? r_GetKeyboardLayout(tid) : NULL;
                WORD lang = (WORD)((ULONG_PTR)layout & 0xFFFF);
                WPARAM charset = lang == 0x0804 ? GB2312_CHARSET :
                                 lang == 0x0404 ? CHINESEBIG5_CHARSET : DEFAULT_CHARSET;
                if (layout) {
                    BOOL posted = PostMessageW(h, WM_INPUTLANGCHANGE, charset, (LPARAM)layout);
                    logf_("layout_sync: hwnd=%p tid=%lu charset=%llu hkl=%p posted=%d",
                          (void *)h, (unsigned long)tid, (unsigned long long)charset,
                          (void *)layout, (int)posted);
                } else {
                    logf_("layout_sync: skipped NULL UI layout hwnd=%p tid=%lu",
                          (void *)h, (unsigned long)tid);
                }
            }
            return;
        }
    }
    LeaveCriticalSection(&g_lock);
}

static void log_window_msg(HWND h, UINT msg, WPARAM w, LPARAM l) {
    const char *name = "?";
    switch (msg) {
    case WM_CHAR: name = "WM_CHAR"; break;
    case WM_SYSCHAR: name = "WM_SYSCHAR"; break;
    case WM_KEYDOWN: name = "WM_KEYDOWN"; break;
    case WM_KEYUP: name = "WM_KEYUP"; break;
    case WM_SYSKEYDOWN: name = "WM_SYSKEYDOWN"; break;
    case WM_SYSKEYUP: name = "WM_SYSKEYUP"; break;
    case WM_INPUTLANGCHANGE: name = "WM_INPUTLANGCHANGE"; break;
    case WM_INPUTLANGCHANGEREQUEST: name = "WM_INPUTLANGCHANGEREQUEST"; break;
    case WM_SETFOCUS: name = "WM_SETFOCUS"; break;
    case WM_KILLFOCUS: name = "WM_KILLFOCUS"; break;
    case WM_PASTE: name = "WM_PASTE"; break;
    case WM_IME_STARTCOMPOSITION: name = "WM_IME_STARTCOMPOSITION"; break;
    case WM_IME_ENDCOMPOSITION: name = "WM_IME_ENDCOMPOSITION"; break;
    case WM_IME_COMPOSITION: name = "WM_IME_COMPOSITION"; break;
    case WM_IME_SETCONTEXT: name = "WM_IME_SETCONTEXT"; break;
    case WM_IME_NOTIFY: name = "WM_IME_NOTIFY"; break;
    case WM_IME_CHAR: name = "WM_IME_CHAR"; break;
    case WM_IME_SELECT: name = "WM_IME_SELECT"; break;
    case WM_IME_REQUEST: name = "WM_IME_REQUEST"; break;
    case WM_IME_KEYDOWN: name = "WM_IME_KEYDOWN"; break;
    case WM_IME_KEYUP: name = "WM_IME_KEYUP"; break;
    }
    WNDPROC orig = orig_of(h);
    char cls[256] = "";
    EnterCriticalSection(&g_lock);
    for (int i = 0; i < g_winCount; i++)
        if (g_wins[i].hwnd == h) { strncpy_s(cls, sizeof(cls), g_wins[i].cls, _TRUNCATE); break; }
    LeaveCriticalSection(&g_lock);

    char extra[512] = "";
    if (msg == WM_CHAR || msg == WM_SYSCHAR || msg == WM_IME_CHAR) {
        _snprintf_s(extra, sizeof(extra), _TRUNCATE, " char=U+%04llX(%s) rep=%d",
                    (unsigned long long)(w & 0xFFFF),
                    (w >= 0x20 && w < 0x7F) ? "ascii" : (w < 0x20 ? "ctrl" : "non-ascii"),
                    (int)(l & 0xFFFF));
    } else if (msg == WM_IME_COMPOSITION) {
        _snprintf_s(extra, sizeof(extra), _TRUNCATE, " flags=%#llx%s%s%s",
                    (unsigned long long)l, (l & GCS_COMPSTR) ? " COMPSTR" : "",
                    (l & GCS_RESULTSTR) ? " RESULTSTR" : "",
                    (l & GCS_CURSORPOS) ? " CURSOR" : "");
    } else if (msg == WM_IME_SETCONTEXT) {
        _snprintf_s(extra, sizeof(extra), _TRUNCATE, " active=%llu flags=%#llx",
                    (unsigned long long)w, (unsigned long long)l);
    }
    logf_("%s hwnd=%p[%s] wparam=%#llx lparam=%#llx orig=%p%s", name, (void *)h, cls,
          (unsigned long long)w, (unsigned long long)l, (void *)orig, extra);

    if (msg == WM_IME_COMPOSITION && pImmGetContext && pImmGetCompositionStringW) {
        HIMC_ c = pImmGetContext(h);
        if (c) {
            wchar_t buf[512];
            LONG n = pImmGetCompositionStringW(c, GCS_COMPSTR, buf, sizeof(buf) - 2);
            if (n > 0) {
                buf[n / 2] = 0;
                char u8[1024];
                w2u(buf, u8, sizeof(u8));
                logf_("    （探针自己读到的组字串：\"%s\"）", u8);
            }
            pImmReleaseContext(h, c);
        }
    }
}

static HWND WINAPI h_CreateWindowExW(DWORD ex, LPCWSTR cls, LPCWSTR title, DWORD style, int x,
                                     int y, int w, int h, HWND parent, HMENU menu, HINSTANCE inst,
                                     LPVOID param) {
    HWND r = r_CreateWindowExW ? r_CreateWindowExW(ex, cls, title, style, x, y, w, h, parent, menu,
                                                   inst, param)
                               : NULL;
    consider_window(r, "create-exW");
    return r;
}
static HWND WINAPI h_CreateWindowExA(DWORD ex, LPCSTR cls, LPCSTR title, DWORD style, int x, int y,
                                     int w, int h, HWND parent, HMENU menu, HINSTANCE inst,
                                     LPVOID param) {
    HWND r = r_CreateWindowExA ? r_CreateWindowExA(ex, cls, title, style, x, y, w, h, parent, menu,
                                                   inst, param)
                               : NULL;
    consider_window(r, "create-exA");
    return r;
}
static BOOL WINAPI h_DestroyWindow(HWND h) {
    logf_("DestroyWindow(hwnd=%p)", (void *)h);
    EnterCriticalSection(&g_lock);
    for (int i = 0; i < g_winCount; i++) {
        if (g_wins[i].hwnd == h) {
            g_wins[i] = g_wins[g_winCount - 1];
            g_winCount--;
            break;
        }
    }
    LeaveCriticalSection(&g_lock);
    return r_DestroyWindow ? r_DestroyWindow(h) : FALSE;
}

/* ------------------------------------------------------------------ */
/* 环境与巡检                                                          */
/* ------------------------------------------------------------------ */
static void log_layouts(void) {
    int n = GetKeyboardLayoutList(0, NULL);
    HKL *list = (HKL *)HeapAlloc(GetProcessHeap(), 0, sizeof(HKL) * (n > 0 ? n : 1));
    if (!list) return;
    n = GetKeyboardLayoutList(n, list);
    logf_("键盘布局共 %d 个：", n);
    for (int i = 0; i < n; i++) {
        char desc[512] = "", file[512] = "";
        wchar_t buf[512] = L"";
        UINT rd = 0, rf = 0;
        if (pImmGetDescriptionW) {
            rd = pImmGetDescriptionW(list[i], buf, 512);
            if (rd) { buf[rd < 511 ? rd : 511] = 0; w2u(buf, desc, sizeof(desc)); }
        }
        if (pImmGetIMEFileNameW) {
            rf = pImmGetIMEFileNameW(list[i], buf, 512);
            if (rf) { buf[rf < 511 ? rf : 511] = 0; w2u(buf, file, sizeof(file)); }
        }
        wchar_t name[64] = L"";
        GetKeyboardLayoutNameW(name);
        char n8[128];
        w2u(name, n8, sizeof(n8));
        logf_("  hkl=%p IsIME=%d 布局ID=%s desc(r=%u)=\"%s\" ime(r=%u)=\"%s\"", (void *)list[i],
              pImmIsIME ? (int)pImmIsIME(list[i]) : -1, n8, rd, desc, rf, file);
    }
    HeapFree(GetProcessHeap(), 0, list);
}

static void log_focus_state(void) {
    HWND fg = GetForegroundWindow();
    DWORD pid = 0;
    DWORD tid = GetWindowThreadProcessId(fg, &pid);
    HWND focus = NULL;
    if (tid) focus = GetFocus();
    wchar_t wcls[128] = L"";
    if (fg) GetClassNameW(fg, wcls, 128);
    char cls[256];
    w2u(wcls, cls, sizeof(cls));
    HKL hkl = tid ? GetKeyboardLayout(tid) : NULL;
    logf_("前台：hwnd=%p[%s] pid=%lu tid=%lu 焦点=%p hkl=%p IsIME=%d", (void *)fg, cls,
          (unsigned long)pid, (unsigned long)tid, (void *)focus, (void *)hkl,
          (pImmIsIME && hkl) ? (int)pImmIsIME(hkl) : -1);

    if (fg && pid == GetCurrentProcessId() && pImmGetContext) {
        HIMC_ c = pImmGetContext(fg);
        if (c) {
            int open = pImmGetOpenStatus ? (int)pImmGetOpenStatus(c) : -1;
            wchar_t buf[512] = L"";
            LONG n = pImmGetCompositionStringW ? pImmGetCompositionStringW(c, GCS_COMPSTR, buf,
                                                                          sizeof(buf) - 2)
                                               : 0;
            if (n > 0) buf[n / 2] = 0;
            char u8[1024];
            w2u(buf, u8, sizeof(u8));
            logf_("  该窗口 himc=%p 输入法开启=%d 组字串=\"%s\"", c, open, u8);
            pImmReleaseContext(fg, c);
        } else {
            logf_("  该窗口 ImmGetContext= NULL（窗口没有关联输入法上下文）");
        }
    }
}

/* ------------------------------------------------------------------ */
/* 配置：<DLL 目录>\chinese-input.ini（缺省全 0 = 只观察）                */
/* ------------------------------------------------------------------ */
static int ini_int(const char *text, const char *key, int dflt) {
    const char *p = text;
    size_t klen = strlen(key);
    while (p && *p) {
        const char *eol = strchr(p, '\n');
        size_t len = eol ? (size_t)(eol - p) : strlen(p);
        if (len > klen && _strnicmp(p, key, klen) == 0 && p[klen] == '=') {
            return atoi(p + klen + 1);
        }
        p = eol ? eol + 1 : NULL;
    }
    return dflt;
}

/* HKL 一类的值是十六进制（ini 里写 E00E0804），必须按 16 进制解析；
 * 解析成 0 会让 GetKeyboardLayout 返回 NULL，比不修还糟。 */
static DWORD ini_hex(const char *text, const char *key, DWORD dflt) {
    const char *p = text;
    size_t klen = strlen(key);
    while (p && *p) {
        const char *eol = strchr(p, '\n');
        size_t len = eol ? (size_t)(eol - p) : strlen(p);
        if (len > klen && _strnicmp(p, key, klen) == 0 && p[klen] == '=') {
            const char *v = p + klen + 1;
            while (*v == ' ' || *v == '\t') v++;
            char *end = NULL;
            unsigned long value = strtoul(v, &end, 16);
            if (end == v || value == 0) return dflt;
            return (DWORD)value;
        }
        p = eol ? eol + 1 : NULL;
    }
    return dflt;
}

static void ini_wstr(const char *text, const char *key, wchar_t *out, size_t cap, const wchar_t *dflt) {
    const char *p = text;
    size_t klen = strlen(key);
    wcscpy_s(out, cap, dflt);
    while (p && *p) {
        const char *eol = strchr(p, '\n');
        size_t len = eol ? (size_t)(eol - p) : strlen(p);
        if (len > klen && _strnicmp(p, key, klen) == 0 && p[klen] == '=') {
            char tmp[128];
            size_t n = len - klen - 1;
            if (n >= sizeof(tmp)) n = sizeof(tmp) - 1;
            memcpy(tmp, p + klen + 1, n);
            tmp[n] = 0;
            MultiByteToWideChar(CP_UTF8, 0, tmp, -1, out, (int)cap);
            return;
        }
        p = eol ? eol + 1 : NULL;
    }
}

/* ------------------------------------------------------------------ */
/* 客户端 C2S 发包追踪（可选，默认关）：trace_c2s = 0/1/2                */
/*                                                                     */
/* 客户端发包链（analysis/dumps/CLIENT-MECHANICS.md §2）：                */
/*   RVA 0x6D746E0(writer, opcode)   写 opcode + 13 字节前导             */
/*   RVA 0x6D75B10(writer, buf, len) 追加 body                          */
/*   RVA 0x6D75AF0()                 发送                               */
/* 前两个函数开头是**位置无关的完整指令**，可以安全地做 5/6 字节 inline   */
/* 跳转（跳板先执行被搬走的原指令再跳回）；发送函数首字节含 rel32 call，   */
/* 搬不动，所以不钩它。所有跳转前都先逐字节核对期望字节，对不上就不装。    */
/* ------------------------------------------------------------------ */
static int g_traceC2S = 0;
static unsigned short g_lastOpcode = 0;

static BYTE *alloc_near(HMODULE mod, SIZE_T size); /* 定义在后面（EAT 钩子那节） */

typedef struct {
    const char *name;
    unsigned char *target;
    const unsigned char *expect;
    size_t patchLen;
    void *hook;
    void *orig;
} InlineHook;

static void *r_writeOpcode;
static void *r_appendBody;

static void write_rel_jmp(unsigned char *at, const void *to) {
    at[0] = 0xE9;
    *(int *)(at + 1) = (int)((const unsigned char *)to - (at + 5));
}

static void write_abs_jmp(unsigned char *at, const void *to) {
    at[0] = 0xFF;
    at[1] = 0x25;
    *(DWORD *)(at + 2) = 0; /* jmp qword ptr [rip+0] */
    *(void **)(at + 6) = (void *)to;
}

/* 目标地址必须是**已提交且可读**的内存，否则连 memcmp 都会崩。
 * 换一个客户端构建时 RVA 可能根本不在镜像里，这一步是必须的保险。 */
static int range_readable(const void *addr, size_t len) {
    MEMORY_BASIC_INFORMATION mbi;
    if (VirtualQuery(addr, &mbi, sizeof(mbi)) != sizeof(mbi)) return 0;
    if (mbi.State != MEM_COMMIT) return 0;
    if (mbi.Protect & (PAGE_NOACCESS | PAGE_GUARD)) return 0;
    const unsigned char *end = (const unsigned char *)addr + len;
    const unsigned char *regionEnd = (const unsigned char *)mbi.BaseAddress + mbi.RegionSize;
    return end <= regionEnd;
}

static int install_inline(HMODULE mod, InlineHook *h) {
    unsigned char *p = (unsigned char *)mod + (h->target - (unsigned char *)mod);
    if (!range_readable(p, h->patchLen)) {
        logf_("inline 钩子[%s] 跳过：目标 %p 不在已提交内存里（客户端版本不同？）", h->name, p);
        return 0;
    }
    if (memcmp(p, h->expect, h->patchLen) != 0) {
        logf_("inline 钩子[%s] 跳过：期望字节对不上（现场 %02x %02x %02x %02x %02x %02x）", h->name,
              p[0], p[1], p[2], p[3], p[4], p[5]);
        return 0;
    }
    unsigned char *stub = alloc_near(mod, 0x1000);
    if (!stub) {
        logf_("inline 钩子[%s] 跳过：模块附近没有可分配内存", h->name);
        return 0;
    }
    unsigned char *tramp = stub;             /* 跳板 */
    unsigned char *bridge = stub + 0x40;     /* 补丁 → 包装 的桥 */
    /* 补丁处用的是 rel32（±2GB），桥必须离目标够近；不在范围内宁可跳过。 */
    LONG_PTR dist = (LONG_PTR)bridge - (LONG_PTR)p;
    if (dist > 0x7FF00000LL || dist < -0x7FF00000LL) {
        logf_("inline 钩子[%s] 跳过：桥离目标 %lld 字节，超出 rel32 范围", h->name,
              (long long)dist);
        return 0;
    }
    memcpy(tramp, p, h->patchLen);           /* 先执行被搬走的原指令 */
    write_rel_jmp(tramp + h->patchLen, p + h->patchLen);
    write_abs_jmp(bridge, h->hook);

    DWORD old = 0;
    if (!VirtualProtect(p, h->patchLen, PAGE_EXECUTE_READWRITE, &old)) {
        logf_("inline 钩子[%s] 跳过：无法改页面保护", h->name);
        return 0;
    }
    write_rel_jmp(p, bridge);
    for (size_t i = 5; i < h->patchLen; i++) p[i] = 0x90; /* 余下补 NOP */
    DWORD tmp = 0;
    VirtualProtect(p, h->patchLen, old, &tmp);
    FlushInstructionCache(GetCurrentProcess(), p, h->patchLen);
    h->orig = tramp;
    logf_("inline 钩子[%s] 已装：%p → 桥 %p，跳板 %p（覆盖 %zu 字节）", h->name, p, bridge, tramp,
          h->patchLen);
    return 1;
}

static void WINAPI h_writeOpcode(void *writer, int opcode) {
    g_lastOpcode = (unsigned short)opcode;
    logf_("C2S opcode=%d（writer=%p）", opcode, writer);
    ((void(WINAPI *)(void *, int))r_writeOpcode)(writer, opcode);
}

static void WINAPI h_appendBody(void *writer, const void *buf, int len) {
    if (g_traceC2S >= 2 || len <= 0) {
        char hex[3 * 48 + 4];
        int n = len > 48 ? 48 : len;
        for (int i = 0; i < n; i++) _snprintf_s(hex + i * 3, 4, _TRUNCATE, "%02x ",
                                                ((const unsigned char *)buf)[i]);
        hex[n * 3] = 0;
        logf_("C2S body(opcode=%u) len=%d 前 %d 字节：%s", g_lastOpcode, len, n, hex);
    }
    ((void(WINAPI *)(void *, const void *, int))r_appendBody)(writer, buf, len);
}

static void install_c2s_trace(HMODULE exe) {
    static const unsigned char expectOpcode[] = {0x40, 0x55, 0x56, 0x57, 0x41, 0x56};
    static const unsigned char expectAppend[] = {0x48, 0x89, 0x5C, 0x24, 0x08};
    InlineHook hooks[2] = {
        {"writeOpcode", (unsigned char *)exe + 0x6D746E0, expectOpcode, sizeof(expectOpcode),
         (void *)h_writeOpcode, NULL},
        {"appendBody", (unsigned char *)exe + 0x6D75B10, expectAppend, sizeof(expectAppend),
         (void *)h_appendBody, NULL},
    };
    if (install_inline(exe, &hooks[0])) r_writeOpcode = hooks[0].orig;
    if (install_inline(exe, &hooks[1])) r_appendBody = hooks[1].orig;
}

/* ------------------------------------------------------------------ */
/* Themida 导入槽修正（第 12 轮：第一次实机找到的真正拦路虎）              */
/* ------------------------------------------------------------------ */
/*
 * 客户端是 Themida 加壳的，它调用 user32/imm32 走的是**它自己的导入桩**：
 *       FF 25 <disp32>        →   jmp qword ptr [slot]
 * 桩表集中在 .rdata 的 RVA 0x9186160..0x9187988（静态扫出 297 个槽），
 * 槽里是提前解析好的**真实函数地址**。所以我们改导出表（EAT）对客户端毫无作用 ——
 * 第一次实机日志里，客户端一次都没进钩子，只有 MSCTF 之类的系统模块进来了。
 *
 * 修法：只在**精确匹配**（槽值 == 我们的原函数地址）时把槽换成我们的包装。
 * 槽是 Themida 解包时才填的，所以周期性重扫；扫完就什么都不剩（幂等）。
 */
#define SLOT_LO 0x9186100
#define SLOT_HI 0x9187A00

/* 钩子表副本：主循环里要周期性重扫槽（Themida 解包后才填值），
 * 而 spec 是 worker 里的局部数组。 */
static HookSpec g_specUser32[8];
static int g_nUser32;
static HookSpec g_specImm32[32];
static int g_nImm32;
/* [115US-DEL:chinese-input] 删除上游代码: static unsigned g_exeImageSize; /* 主模块镜像大小（PE Opti… */

static int fixup_import_slots(HMODULE exe, HookSpec *spec, int n) {
    int fixed = 0;
    /* 只在主模块镜像范围内扫：换一个小 EXE（自测宿主）时这段 RVA 根本不存在，
     * 免得跑到别的模块映射区里去改东西。 */
    if (!g_exeImageSize || SLOT_HI > g_exeImageSize) return 0;
    for (size_t off = SLOT_LO; off + sizeof(void *) <= SLOT_HI; off += sizeof(void *)) {
        void **slot = (void **)((unsigned char *)exe + off);
        if (!range_readable(slot, sizeof(void *))) continue;
        void *cur = *slot;
        if (!cur) continue;
        for (int i = 0; i < n; i++) {
            if (!spec[i].orig || cur != spec[i].orig) continue;
            DWORD old = 0, tmp = 0;
            if (!VirtualProtect(slot, sizeof(void *), PAGE_READWRITE, &old)) break;
            *slot = spec[i].hook;
            VirtualProtect(slot, sizeof(void *), old, &tmp);
            logf_("    Themida 槽 rva %#llx ← %s：原 %p → 包装 %p", (unsigned long long)off,
                  spec[i].name, cur, spec[i].hook);
            fixed++;
            break;
        }
    }
    return fixed;
}

/* ------------------------------------------------------------------ */
/* 门禁本体：RVA 0x6F22400  __fastcall gate(Mgr *mgr)                   */
/* ------------------------------------------------------------------ */
/*
 * 反出来的完整逻辑（.pdata 边界 0x6F22400..0x6F226C6）：
 *
 *     mgr->[0x88] = 0;
 *     hkl = mgr->[0x68];
 *     if (hkl != E0080404 && hkl != E0090404 && hkl != E00E0804) goto REJECT;
 *     if (ImmGetIMEFileNameW(hkl, buf, 0x3FF) == 0)              goto REJECT;
 *     if (mgr->[0x98] != 0) goto ACCEPT;              // 已经拿过 IME 对象
 *     for (白名单 5 个名字) if (strcmp(buf, name) == 0) goto ACCEPT;
 *   REJECT: 直接返回（IME 通路不启用）
 *   ACCEPT: 转换文件名、建立 IME 对象…
 *
 * 所以只要在入口把 mgr->[0x68] 换成传统 IME 的 HKL，第一条就过了；
 * 文件名那条由 ImmGetIMEFileNameW 钩子负责（槽修正后客户端会走我们的包装）。
 */
typedef void(WINAPI *GateFn)(void *mgr);
static GateFn r_gate;
static int g_gateInstalled;

static void WINAPI h_gate(void *mgr) {
    if (mgr && range_readable((char *)mgr + 0x68, sizeof(unsigned long long))) {
        unsigned long long *hkl = (unsigned long long *)((char *)mgr + 0x68);
        unsigned long long ext = 0;
        if (range_readable((char *)mgr + 0x98, sizeof(unsigned long long)))
            ext = *(unsigned long long *)((char *)mgr + 0x98);
        if (*hkl != 0xE0080404ULL && *hkl != 0xE0090404ULL && *hkl != 0xE00E0804ULL) {
            logf_("★ 门禁[gate] mgr=%p：mgr+0x68 从 %#llx 改成 0xE00E0804（+0x98=%#llx）", mgr,
                  *hkl, ext);
            *hkl = 0xE00E0804ULL;
        } else {
            logf_("门禁[gate] mgr=%p：mgr+0x68 已是 %#llx（+0x98=%#llx），直接通过", mgr, *hkl,
                  ext);
        }
    }
    ((GateFn)r_gate)(mgr);
}

static int try_install_gate(HMODULE exe) {
    static const unsigned char expect[] = {0x40, 0x55, 0x48, 0x81, 0xEC,
                                           0x50, 0x04, 0x00, 0x00};
    unsigned char *p = (unsigned char *)exe + 0x6F22400;
    /* Themida 还没解包到这儿时字节对不上：静默等下一轮，不刷日志 */
    if (!range_readable(p, sizeof(expect))) return 0;
    if (memcmp(p, expect, sizeof(expect)) != 0) return 0;
    InlineHook h = {"imeGate", p, expect, sizeof(expect), (void *)h_gate, NULL};
    if (!install_inline(exe, &h)) return 0;
    r_gate = (GateFn)h.orig;
    g_gateInstalled = 1;
    return 1;
}

/* ------------------------------------------------------------------ */
/* 布局写入点：RVA 0x6F23070                                            */
/* ------------------------------------------------------------------ */
/*
 * 反出来的原始逻辑（.pdata 边界 0x6F23070..0x6F2336B）：
 *
 *     rbx = r9;                    // 第 4 个参数 = HKL
 *     rdi = rcx;                   // 第 1 个参数 = IME 管理器
 *     *(u64 *)(rcx + 0x68) = rbx;  // ★ 布局字段就是在这里被写进去的
 *     *(u16 *)(rcx + 0x70) = (u16)rbx;
 *     call 0x6F222F0(lang);        // 按语言 ID 分发
 *     switch (…) { … }
 *
 * 也就是说：门禁读的 `mgr+0x68` 来自这里。客户端拿 HKL 的路子（GetKeyboardLayout
 * 或 WM_INPUTLANGCHANGE 的 lParam）不管走哪条，最后都落在这个函数上。
 * 所以在这一层把**中文布局**换成传统 IME HKL，是最贴近源头的一道保险：
 * 只要它在插件装上之后被调用过一次，管理器的字段就是对的。
 */
typedef void(WINAPI *SetLayoutFn)(void *mgr, void *a2, void *a3, unsigned long long hkl);
static SetLayoutFn r_setLayout;
static int g_setLayoutInstalled;

static void WINAPI h_setLayout(void *mgr, void *a2, void *a3, unsigned long long hkl) {
    unsigned short lang = (unsigned short)(hkl & 0xFFFF);
    if (lang == 0x0804 || lang == 0x0404) {
        unsigned long long fake = (lang == 0x0404) ? (unsigned long long)g_layoutZhTW
                                                  : (unsigned long long)g_layoutZhCN;
        if (hkl != fake) {
            logf_("★ 布局写入[mgr=%p]：%#llx → %#llx（语言 %#x）", mgr, hkl, fake, lang);
            hkl = fake;
        }
    }
    ((SetLayoutFn)r_setLayout)(mgr, a2, a3, hkl);
}

static int try_install_setter(HMODULE exe) {
    static const unsigned char expect[] = {0x48, 0x89, 0x5C, 0x24, 0x18};
    unsigned char *p = (unsigned char *)exe + 0x6F23070;
    if (!range_readable(p, sizeof(expect))) return 0;
    if (memcmp(p, expect, sizeof(expect)) != 0) return 0;
    InlineHook h = {"imeSetLayout", p, expect, sizeof(expect), (void *)h_setLayout, NULL};
    if (!install_inline(exe, &h)) return 0;
    r_setLayout = (SetLayoutFn)h.orig;
    g_setLayoutInstalled = 1;
    return 1;
}


/* ------------------------------------------------------------------ */
/* B-1：线路文本码页钉成 UTF-8 与角色名字符审查门                        */
/* ------------------------------------------------------------------ */
/*
 * 取证（docs/todo/name-utf8-wire-b1-plan-20261026.md，全部按 client/DFO.exe 现场字节复核）：
 *
 *   RVA 0xF0FC530 = VA 0x14F0FC530 是全客户端唯一的「线路文本码页」全局。
 *   .text 里只有 16 处引用，全部落在 0x146e90130..0x146e90e1d 这组转换器里：
 *   发包 writeString 0x146D76080→0x146E90780、收包 readString 0x146D78070→0x146E90CF0
 *   都读它；唯一写点 0x146e906a6 所在的 setter 静态没有调用者。
 *   实机观测到过 437 / 936 / 65001 三种值 ⇒ 中文文本时好时坏是宿主码页决定的，
 *   不是包结构问题。钉住这一个数据单元，14 个读点一次全覆盖（比逐点改 .text 干净）。
 *
 *   RVA 0x2232F0 = VA 0x1402232F0 是角色名字符审查门（0x141733C7A 调用后 test al,al，
 *   返回非 0 时创角按钮**根本不发** CMD684/CMD5，所以纯服务端改法无效）。门内三条拒绝规则：
 *     P1 0x22337E  jne  —— WideCharToMultiByte 置了 lpUsedDefaultChar（当前码页表示不了）
 *     P2 0x223388  jbe  —— 窄字节落在 0x81..0xFE（UTF-8 汉字的字节全在这里，必关）
 *     P3 0x223136  je   —— 0x1402230f0 的语言/字体谓词（运行期对象 [vtable+0x80]）
 *   另有两张运行期生成的禁止字节表（精确集 0xE634320、区间集 0xE634338，std::vector 的
 *   begin/end），静态取不到内容 ⇒ 由 name_diag 实机回报。
 *
 * 节奏沿用 try_install_gate：Themida 还没解包时字节对不上就静等下一轮，绝不盲写。
 */
#define B1_RVA_CODEPAGE   0xF0FC530u
#define B1_RVA_NAMEGATE   0x2232F0u
#define B1_RVA_P1         0x223379u
#define B1_RVA_P2         0x223380u
#define B1_RVA_P3         0x22312Du
#define B1_RVA_5CHAR      0x222FF0u
#define B1_RVA_PRED       0x2230F0u
#define B1_RVA_VEC_EXACT  0xE634320u
#define B1_RVA_VEC_RANGE  0xE634338u
/* name_diag 每个挂钩点的日志预算（2026-10-27 复测教训：16 次被普通 ASCII 名检查
 * 耗尽，中文名被拒的那一刻没有读数；提到 64 并在用尽时补一条明确日志）。 */
#define B1_DIAG_BUDGET    64

static int patch_guarded(const char *tag, unsigned rva, const BYTE *expect, size_t expectLen,
                         size_t off, const BYTE *repl, size_t replLen, int *applied) {
    if (!g_mainModule || g_exeImageSize < rva + expectLen || *applied) return 0;
    BYTE *at = (BYTE *)g_mainModule + rva;
    if (!range_readable(at, expectLen)) return 0;
    if (memcmp(at, expect, expectLen) != 0) return 0; /* 未解包或版本不同：不动 */
    BYTE orig0 = at[off], orig1 = replLen > 1 ? at[off + 1] : 0;
    DWORD old = 0, tmp = 0;
    if (!VirtualProtect(at + off, replLen, PAGE_EXECUTE_READWRITE, &old)) {
        logf_("%s: 跳过，无法改页面保护（rva %#x）", tag, rva);
        return 0;
    }
    memcpy(at + off, repl, replLen);
    VirtualProtect(at + off, replLen, old, &tmp);
    FlushInstructionCache(GetCurrentProcess(), at + off, replLen);
    *applied = 1;
    logf_("%s: 已生效 rva %#x +%u（%u 字节，原 %02x %02x）", tag, rva, (unsigned)off,
          (unsigned)replLen, orig0, orig1);
    return 1;
}

static void apply_wire_codepage(void) {
    if (!g_wireCodepage || !g_mainModule || g_exeImageSize < B1_RVA_CODEPAGE + 4) return;
    unsigned *cell = (unsigned *)((BYTE *)g_mainModule + B1_RVA_CODEPAGE);
    if (!range_readable(cell, sizeof(*cell))) return;
    unsigned cur = *cell;
    if (!g_codepageWritten) {
        logf_("wire_codepage: 现场 0x%X 原值=%u，钉成 %d（线路文本统一 UTF-8）",
              B1_RVA_CODEPAGE, cur, g_wireCodepage);
    } else if ((int)cur != g_wireCodepage) {
        LONG n = InterlockedIncrement(&g_codepageRewrites);
        if (n <= 8)
            logf_("wire_codepage: 运行期被改回 %u，第 %ld 次复核重新钉成 %d", cur, (long)n,
                  g_wireCodepage);
    }
    if ((int)cur == g_wireCodepage) {
        g_codepageWritten = 1;
        return;
    }
    DWORD old = 0, tmp = 0;
    if (!VirtualProtect(cell, sizeof(*cell), PAGE_READWRITE, &old)) {
        logf_("wire_codepage: 跳过，无法改页面保护");
        return;
    }
    *cell = (unsigned)g_wireCodepage;
    VirtualProtect(cell, sizeof(*cell), old, &tmp);
    g_codepageWritten = 1;
}

static void apply_charset_gate_patches(void) {
    static const BYTE p1Expect[] = {0x44, 0x39, 0x74, 0x24, 0x70, 0x75, 0x76};
    static const BYTE p2Expect[] = {0x0f, 0xb6, 0x17, 0x8d, 0x42, 0x7f, 0x3c, 0x7d, 0x76, 0x6c};
    static const BYTE p3Expect[] = {0x41, 0xff, 0x90, 0x80, 0x00, 0x00, 0x00, 0x84, 0xc0, 0x74, 0x1c};
    static const BYTE p4Expect[] = {0x48, 0x89, 0x5c, 0x24, 0x20, 0x55, 0x56, 0x41, 0x56, 0x48, 0x83,
                                    0xec, 0x40};
    static const BYTE nops[] = {0x90, 0x90};
    /* 30 c0 c3 = xor al,al; ret —— al==0 才是「合法」，13 处调用点全按 al==0 放行。
     * 2026-10-27 复测更正：原写 34 c0 c3（xor al,0xC0）会恒返非 0，中文名必被拒；
     * P4 此前默认关所以没暴露。改为 0x30。 */
    static const BYTE p4Repl[] = {0x30, 0xc0, 0xc3};
    if (g_allowCjkName) {
        patch_guarded("P1 码页不可用即非法", B1_RVA_P1, p1Expect, sizeof(p1Expect), 5, nops, 2,
                      &g_p1Applied);
        patch_guarded("P2 窄字节 0x81..0xFE 即非法", B1_RVA_P2, p2Expect, sizeof(p2Expect), 8, nops,
                      2, &g_p2Applied);
    }
    if (g_allowLocaleRejectedName)
        patch_guarded("P3 语言/字体谓词", B1_RVA_P3, p3Expect, sizeof(p3Expect), 9, nops, 2,
                      &g_p3Applied);
    if (g_neutralizeCharsetGate)
        patch_guarded("P4 整门放行（降级态）", B1_RVA_NAMEGATE, p4Expect, sizeof(p4Expect), 0, p4Repl,
                      3, &g_p4Applied);
}

/* 有界转储 std::vector<u8> 的 [begin,end) —— 只如实回报，不在插件里解释语义。 */
static void b1_vector_hex(unsigned rva, char *out, size_t cap) {
    BYTE **slot;
    out[0] = 0;
    if (!g_mainModule || g_exeImageSize < rva + 16) { _snprintf_s(out, cap, _TRUNCATE, "<越界>"); return; }
    slot = (BYTE **)((BYTE *)g_mainModule + rva);
    if (!range_readable(slot, 16)) { _snprintf_s(out, cap, _TRUNCATE, "<槽不可读>"); return; }
    BYTE *begin = slot[0], *end = slot[1];
    if (!begin || end <= begin || (size_t)(end - begin) > 48 || !range_readable(begin, (size_t)(end - begin))) {
        _snprintf_s(out, cap, _TRUNCATE, "<begin=%p end=%p 空/越界/不可读>", (void *)begin, (void *)end);
        return;
    }
    size_t n = (size_t)(end - begin);
    for (size_t i = 0; i < n; i++) _snprintf_s(out + i * 2, cap - i * 2, _TRUNCATE, "%02x", begin[i]);
}

typedef unsigned char(WINAPI *NameGateFn)(void *, void *, void *, void *);
static NameGateFn r_nameGate;

static unsigned char WINAPI h_nameGate(void *a1, void *a2, void *a3, void *a4) {
    void *ra = _ReturnAddress();
    unsigned cur = 0;
    if (g_mainModule && range_readable((BYTE *)g_mainModule + B1_RVA_CODEPAGE, 4))
        cur = *(unsigned *)((BYTE *)g_mainModule + B1_RVA_CODEPAGE);
    unsigned char ret = r_nameGate(a1, a2, a3, a4);
    LONG n = InterlockedIncrement(&g_nameDiagHits);
    if (n == B1_DIAG_BUDGET + 1)
        logf_("name_diag: 审查门日志预算用尽（%d 次），之后只计数不再逐条记录", B1_DIAG_BUDGET);
    if (n <= B1_DIAG_BUDGET) {
        char exact[120], range[120], who[300];
        char a1hex[4 * 12 + 1];
        a1hex[0] = 0;
        if (a1 && range_readable(a1, 24))
            for (int i = 0; i < 24; i++) _snprintf_s(a1hex + i * 2, sizeof(a1hex) - i * 2, _TRUNCATE,
                                                     "%02x", ((const BYTE *)a1)[i]);
        else
            _snprintf_s(a1hex, sizeof(a1hex), _TRUNCATE, "<a1 不可读>");
        b1_vector_hex(B1_RVA_VEC_EXACT, exact, sizeof(exact));
        b1_vector_hex(B1_RVA_VEC_RANGE, range, sizeof(range));
        mod_off(ra, who, sizeof(who));
        logf_("name_diag #%ld caller=%s 审查门返回=%u 线路码页=%u 补丁 P1=%d P2=%d P3=%d P4=%d "
              "a1=%p[%s] a2=%p a3=%p a4=%p",
              (long)n, who, ret, cur, g_p1Applied, g_p2Applied, g_p3Applied, g_p4Applied, a1, a1hex,
              a2, a3, a4);
        logf_("name_diag #%ld 禁止字节表 精确集=%s 区间集=%s", (long)n, exact, range);
    }
    return ret;
}

static void try_install_name_diag(HMODULE exe) {
    static const unsigned char expect[] = {0x48, 0x89, 0x5c, 0x24, 0x20, 0x55, 0x56, 0x41, 0x56,
                                           0x48, 0x83, 0xec, 0x40};
    unsigned char *p = (unsigned char *)exe + B1_RVA_NAMEGATE;
    if (g_exeImageSize < B1_RVA_NAMEGATE + sizeof(expect)) return;
    if (!range_readable(p, sizeof(expect))) return;
    if (memcmp(p, expect, sizeof(expect)) != 0) return; /* 未解包，或 P4 已经改成 xor al,al; ret */
    InlineHook h = {"nameGate", p, expect, 6, (void *)h_nameGate, NULL};
    if (install_inline(exe, &h)) {
        r_nameGate = (NameGateFn)h.orig;
        g_diagApplied = 1;
    }
}

/* —— name_diag 加装：5 字符黑名单（0x222FF0）与语言/字体谓词（0x2230F0）只读回报 ——
 * 2026-10-27 复测教训：按钮流程是 5CHAR→PRED→GATE 三道，任一道非 0 都报「含有无法使用的
 * 特殊字符或空格」；原 16 次预算被普通 ASCII 名检查耗尽，中文名被拒的那次没有读数。
 * 追加这两个钩，实机一次即可定出卡在哪一道。两个函数都取宽名指针、返回 al==0 为合法。 */
typedef unsigned char(WINAPI *NameCheckFn)(const void *);
static NameCheckFn r_5char, r_pred;

/* 宽名转 UTF-8（最多 64 个 wchar，逐字符检查可读性）——只回报，不解释。 */
static void diag_name_utf8(const void *wp, char *out, size_t cap) {
    const WCHAR *w = (const WCHAR *)wp;
    WCHAR tmp[65];
    int n = 0, m;
    out[0] = 0;
    if (!w) { _snprintf_s(out, cap, _TRUNCATE, "<null>"); return; }
    for (; n < 64; n++) {
        if (!range_readable((const BYTE *)w + n * 2, sizeof(WCHAR))) {
            _snprintf_s(out, cap, _TRUNCATE, "<不可读@%d>", n);
            return;
        }
        tmp[n] = w[n];
        if (tmp[n] == 0) break;
    }
    if (n >= 64) { _snprintf_s(out, cap, _TRUNCATE, "<前 64 宽字符未终止，略>"); return; }
    m = WideCharToMultiByte(CP_UTF8, 0, tmp, n, out, (int)cap - 1, NULL, NULL);
    if (m <= 0) _snprintf_s(out, cap, _TRUNCATE, "<UTF-8 转换失败 len=%d>", n);
    else out[m] = 0;
}

static unsigned char WINAPI h_5char(const void *name) {
    void *ra = _ReturnAddress();
    unsigned char ret = r_5char(name);
    LONG n = InterlockedIncrement(&g_diag5Hits);
    if (n == B1_DIAG_BUDGET + 1)
        logf_("name_diag 5字符黑名单: 日志预算用尽（%d 次），之后只计数", B1_DIAG_BUDGET);
    if (n <= B1_DIAG_BUDGET) {
        char who[300], text[300];
        mod_off(ra, who, sizeof(who));
        diag_name_utf8(name, text, sizeof(text));
        logf_("name_diag 5字符黑名单 #%ld caller=%s 返回=%u 名[%s]", (long)n, who, ret, text);
    }
    return ret;
}

static unsigned char WINAPI h_pred(const void *name) {
    void *ra = _ReturnAddress();
    unsigned char ret = r_pred(name);
    LONG n = InterlockedIncrement(&g_diagPredHits);
    if (n == B1_DIAG_BUDGET + 1)
        logf_("name_diag 谓词: 日志预算用尽（%d 次），之后只计数", B1_DIAG_BUDGET);
    if (n <= B1_DIAG_BUDGET) {
        char who[300], text[300];
        mod_off(ra, who, sizeof(who));
        diag_name_utf8(name, text, sizeof(text));
        logf_("name_diag 谓词 #%ld caller=%s 返回=%u 名[%s]", (long)n, who, ret, text);
    }
    return ret;
}

/* 只读诊断钩：现场序言不符就静默跳过、随复扫重试；不参与 pending 汇总。 */
static void try_install_extra_diag(HMODULE exe) {
    static const unsigned char fiveExp[] = {0x48, 0x89, 0x5c, 0x24, 0x08, 0x57};
    static const unsigned char predExp[] = {0x48, 0x89, 0x5c, 0x24, 0x08, 0x48, 0x89, 0x74, 0x24, 0x10};
    if (!g_diag5Applied) {
        unsigned char *p = (unsigned char *)exe + B1_RVA_5CHAR;
        if (g_exeImageSize >= B1_RVA_5CHAR + sizeof(fiveExp) && range_readable(p, sizeof(fiveExp)) &&
            memcmp(p, fiveExp, sizeof(fiveExp)) == 0) {
            InlineHook h = {"5charDiag", p, fiveExp, 6, (void *)h_5char, NULL};
            if (install_inline(exe, &h)) {
                r_5char = (NameCheckFn)h.orig;
                g_diag5Applied = 1;
            }
        }
    }
    if (!g_diagPredApplied) {
        unsigned char *p = (unsigned char *)exe + B1_RVA_PRED;
        if (g_exeImageSize >= B1_RVA_PRED + sizeof(predExp) && range_readable(p, sizeof(predExp)) &&
            memcmp(p, predExp, sizeof(predExp)) == 0) {
            InlineHook h = {"predDiag", p, predExp, 10, (void *)h_pred, NULL};
            if (install_inline(exe, &h)) {
                r_pred = (NameCheckFn)h.orig;
                g_diagPredApplied = 1;
            }
        }
    }
}

static void try_install_b1(HMODULE exe) {
    if (!exe) return;
    DWORD now = GetTickCount();
    if (g_b1LastTry && (DWORD)(now - g_b1LastTry) < 500) return;
    g_b1LastTry = now;
    apply_wire_codepage();
    apply_charset_gate_patches();
    if (g_nameDiag) {
        if (!g_neutralizeCharsetGate && !g_diagApplied) try_install_name_diag(exe);
        if (!g_diag5Applied || !g_diagPredApplied) try_install_extra_diag(exe);
    }

    int pending = 0;
    if (g_allowCjkName && (!g_p1Applied || !g_p2Applied)) pending = 1;
    if (g_allowLocaleRejectedName && !g_p3Applied) pending = 1;
    if (g_neutralizeCharsetGate && !g_p4Applied) pending = 1;
    if (g_wireCodepage && !g_codepageWritten) pending = 1;
    if (pending && (!g_b1LastNote || (DWORD)(now - g_b1LastNote) > 30000)) {
        g_b1LastNote = now;
        logf_("B-1 还没全装上：码页已钉=%d P1=%d P2=%d P3=%d P4=%d（Themida 未解包或客户端版本不同，继续等）",
              g_codepageWritten, g_p1Applied, g_p2Applied, g_p3Applied, g_p4Applied);
    }
}

static const char *kDefaultIni =
    "# chinese-input.ini —— 中文输入插件开关（本文件由插件在缺失时自动生成，只生成一次）\n"
    "#\n"
    "# 背景：客户端的 IME 通路只在两个门禁都过时才启用——\n"
    "#   1) 键盘布局 HKL 属于 { E0080404, E0090404, E00E0804 }（XP 时代传统 IME）；\n"
    "#   2) ImmGetIMEFileNameW 返回 { TINTLGNT.IME, CINTLGNT.IME, MSTCIPHA.IME,\n"
    "#      PINTLGNT.IME, MSSCIPYA.IME } 之一。\n"
    "# 现代 Windows 的 TSF 输入法两个都不满足（本机 HKL=08040804、文件名取不到），\n"
    "# 于是中文输入整条链路不会被启用。下面两个开关就是把门禁喂过去。\n"
    "#\n"
    "# 只对游戏主模块生效；MSCTF 等系统模块照实回答，否则会把输入法框架本身搞坏。\n"
    "# 想退回纯观察：把所有开关改成 0，重启游戏即可（不需要重装）。\n"
    "\n"
    "# 中文布局改报传统 IME HKL（0x0804→E00E0804、0x0404→E0080404）\n"
    "fix_layout=1\n"
    "\n"
    "# ImmGetIMEFileNameW 返回白名单里的名字\n"
    "fix_ime_name=1\n"
    "\n"
    "# 给每个新建的顶层窗口补一条 WM_INPUTLANGCHANGE（覆盖「从消息取 HKL」那条路径）\n"
    "post_layout=1\n"
    "\n"
    "# 修正 Themida 导入槽：客户端是加壳的，它调 user32/imm32 走自己的导入桩\n"
    "# （FF 25 → 槽里存着提前解析好的真实地址），改导出表对它无效。\n"
    "# 打开后：精确匹配到我们的原函数地址就把槽换成我们的包装。\n"
    "fix_slots=1\n"
    "\n"
    "# 钩住客户端门禁本体（RVA 0x6F22400），入口直接把 mgr+0x68 改成传统 IME 的 HKL。\n"
    "# 这是「喂门禁」的最后一道保险：不管客户端从哪拿到真实 HKL，门禁都会过。\n"
    "fix_gate=1\n"
    "\n"
    "# —— 下面两个是备用手段，默认关，只在日志证明「客户端自己不处理组字」时才打开 ——\n"
    "#\n"
    "# 吞掉客户端主动取消组字（ImmNotifyIME：NI_COMPOSITIONSTR + CPS_CANCEL）。\n"
    "# 2026-10-06 实机：不打开它，客户端每打一个字就取消组字，拼音永远只有单个字母。\n"
    "# 如果日志里看到客户端一直在取消组字、导致组字串永远只有单个字母，就打开它。\n"
        "# ImmIsIME 对“传统布局”改报“是输入法”：实机 16:32 日志里客户端问 ImmIsIME(0xE00E0804) 得到 0，于是把拼音当普通字母上屏（kuang）。\n"
    "fix_isime=1\n"
"# 自己回答 IME 的位置询问（候选窗摆位）。实机若出现「候选字不显示 / 中文角色名检查卡住」，\n"
"# 先把它改成 0 对照一次：关掉就退回客户端自己处理那条老路径。\n"
"fix_charpos=1\n"
"fix_cancel=1\n"
    "\n"
    "# 客户端不处理组字时，把已上屏的结果串（GCS_RESULTSTR）逐字当 WM_CHAR 投给它。\n"
    "# 注意：如果客户端自己也会处理组字，两边都插一遍、字会重复 —— 所以默认关。\n"
    /* >>> [115US-MOD:chinese-input] 中文输入探针 */
    "# 2026-10-21 实机回归：桥接（含 bridge_force=1 强投）会让客户端在上屏后卡住，\n"
    "# 回车/ESC/聊天框全部失效、切输入法无效；关掉即恢复。不要再默认打开。\n"
    "ime_bridge=0\n"
    /* <<< [115US-MOD:chinese-input] */
    "\n"
    "# 客户端 C2S 发包追踪：0=关 1=只记 opcode 2=连 body 前 48 字节\n"
    "# （用 inline 跳转改客户端代码，装之前逐字节核对现场，对不上就不装；默认关）\n"
    "trace_c2s=0\n"
    "\n"
    "# 冒充哪个输入法文件名（必须是上面 5 个之一）\n"
    "ime_name=CINTLGNT.IME\n"
    "\n"
    "# 两个冒充用的 HKL\n"
    "layout_zhcn=E00E0804\n"
    "layout_zhtw=E0080404\n"
    "\n"
    "# —— B-1：线路文本统一 UTF-8 与中文角色名（2026-10-26 候选批次）——\n"
    "# 线路文本码页：0=不动（跟随宿主码页，实机观测过 437/936/65001 三种，中文名会塌成 ?）\n"
    "#              65001=钉死 UTF-8。必须与服务端 DFO_WIRE_TEXT_UTF8=1 同批使用，\n"
    "#              只翻一侧会同时打坏公会名、誓约记录、频道脚本、装扮提示、好友与备注。\n"
    "wire_codepage=65001\n"
    "\n"
    "# 取消角色名审查门的两条字节规则（RVA 0x22337E/0x223388，原子生效）。\n"
    "# 关掉它，中文即使编码正确仍会被「窄字节 0x81..0xFE」规则拒绝，且创角按钮不发任何包。\n"
    "allow_cjk_name=1\n"
    "\n"
    "# 备用：取消 0x1402230f0 的语言/字体谓词（RVA 0x223136）。\n"
    "# 只在 name_diag 日志显示「P1/P2 已生效但审查门仍返回非 0」时才打开。\n"
    "allow_locale_rejected_name=0\n"
    "\n"
    "# 兜底：整个审查门恒判合法（RVA 0x2232F0 改 xor al,al; ret），字符审查完全交服务端。\n"
    "# 打开即降级态，须记台账；打开时 name_diag 无法再挂钩同一个函数入口。\n"
    "neutralize_charset_gate=0\n"
    "\n"
    "# 诊断：只在审查门被调用时回报码页现值、补丁命中情况和两张禁止字节表，不改行为。\n"
    "name_diag=1\n"
    "\n"
    "# —— 聊天字号表回退（独立修复，默认开）——\n"
    "# 客户端 145FE4B40 用同一个码页全局选聊天字号表：949/936/932/437 各有一张完整的八档表，\n"
    "# 其他值命中的那张不写字号字段，八档全停在函数入口默认值 11 —— wire_codepage=65001 正好落进这里，\n"
    "# 表现就是聊天窗字体大小下拉框每一行都显示「11点.」。\n"
    "# 1=未知码页改用 US 表（11/13/15/16/22/30/40/50）；0=退回客户端原生行为（字号只剩 11）。\n"
    "chat_font_fallback=1\n";

/* >>> [115US-MOD:chinese-input] 中文输入探针 */
static void write_default_ini(const wchar_t *wpath) {
    /* v2.1.1-local：路径含中文（如"天青整合"）时，UTF-8 字节流喂给 ANSI fopen
     * 在 GBK（936）系统上必失败 —— 全程改用宽字符路径。 */
    FILE *f = _wfopen(wpath, L"wb");
/* <<< [115US-MOD:chinese-input] */
    if (!f) return;
    fputs(kDefaultIni, f);
    fclose(f);
}

/* B-1 开关补写：老 ini 文件里没有这几个键时，把注释块追加到文件末尾一次。
 * 只追加、不改写既有行，所以使用者手工调过的开关一定活下来。
 * 追加失败也不影响：编译期默认值就是本批候选的目标态。 */
static const char *kB1IniBlock =
    "\n"
    "# —— B-1：线路文本统一 UTF-8 与中文角色名（本段由插件补写一次，值可自行改回 0）——\n"
    "# 线路文本码页：0=不动（跟随宿主码页）；65001=钉死 UTF-8。\n"
    "# 必须与服务端 DFO_WIRE_TEXT_UTF8=1 同批使用，只翻一侧会打坏公会名/誓约记录/频道脚本/装扮提示/好友备注。\n"
    "wire_codepage=65001\n"
    "# 取消角色名审查门的两条字节规则（RVA 0x22337E/0x223388）\n"
    "allow_cjk_name=1\n"
    "# 备用：取消 0x1402230f0 的语言/字体谓词（RVA 0x223136），仅在 name_diag 证明它拒中文时打开\n"
    "allow_locale_rejected_name=0\n"
    "# 兜底：整门恒判合法（RVA 0x2232F0 → xor al,al; ret），打开即降级态，须记台账\n"
    "neutralize_charset_gate=0\n"
    "# 诊断：回报码页现值、补丁命中情况与两张禁止字节表，不改行为\n"
    "name_diag=1\n";

static void ensure_b1_ini_keys(const wchar_t *wpath) {
    FILE *f = _wfopen(wpath, L"ab");
    if (!f) {
        logf_("B-1: 开关块无法追加进 ini（只读或占用？）——改用编译期默认值继续");
        return;
    }
    fputs(kB1IniBlock, f);
    fclose(f);
    logf_("B-1: 已向 chinese-input.ini 追加本批新开关（wire_codepage/allow_cjk_name/name_diag）");
}

static void load_config(void) {
    char path[MAX_PATH * 2];
    char dir8[MAX_PATH * 2];
    /* >>> [115US-MOD:chinese-input] 中文输入探针 */
    wchar_t wpath[MAX_PATH * 2];
    /* <<< [115US-MOD:chinese-input] */
    w2u(g_dir, dir8, sizeof(dir8));
    _snprintf_s(path, sizeof(path), _TRUNCATE, "%s\\chinese-input.ini", dir8);
    /* >>> [115US-MOD:chinese-input] 中文输入探针 */
    _snwprintf_s(wpath, MAX_PATH * 2, _TRUNCATE, L"%s\\chinese-input.ini", g_dir);
    FILE *f = _wfopen(wpath, L"rb");
    /* <<< [115US-MOD:chinese-input] */
    if (!f) {
        /* 自己生成一份：这样 mod 只落位 DLL，升级时不会撞上 "file.add 不能覆盖"。
         * 生成之后就不再动它——使用者改过的开关必须活下来。 */
        /* >>> [115US-MOD:chinese-input] 中文输入探针 */
        write_default_ini(wpath);
        /* <<< [115US-MOD:chinese-input] */
        logf_("没有 %s → 已生成默认开关（fix_layout=%d fix_ime_name=%d trace_c2s=%d）", path,
              g_fixLayout, g_fixImeName, g_traceC2S);
        return;
    }
    char text[16384];
    size_t n = fread(text, 1, sizeof(text) - 1, f);
    text[n] = 0;
    fclose(f);
    if (!strstr(text, "wire_codepage")) {
        /* 老开关文件里没有本批新键：补写一次并重新读，缺省值与补写内容一致。 */
        ensure_b1_ini_keys(wpath);
        FILE *again = _wfopen(wpath, L"rb");
        if (again) {
            size_t m = fread(text, 1, sizeof(text) - 1, again);
            text[m] = 0;
            fclose(again);
        }
    }
    g_fixLayout = ini_int(text, "fix_layout", 1);
    g_fixImeName = ini_int(text, "fix_ime_name", 1);
    g_postLayout = ini_int(text, "post_layout", 1);
    g_fixSlots = ini_int(text, "fix_slots", 1);
    g_fixGate = ini_int(text, "fix_gate", 1);
    g_fixCancel = ini_int(text, "fix_cancel", 1);
    g_fixCharPos = ini_int(text, "fix_charpos", 1);
    g_fixIsIme = ini_int(text, "fix_isime", 1);
    g_imeBridge = ini_int(text, "ime_bridge", 0);
    g_resultChar = ini_int(text, "result_char", 0);
    g_encodingGuard = ini_int(text, "encoding_guard", 0);
    g_encodingTrace = ini_int(text, "encoding_trace", 0);
    g_chatEncoding = ini_int(text, "chat_encoding", 0);
    g_chatHistory = ini_int(text, "chat_history", g_chatEncoding);
    g_chatFontCN = ini_int(text, "chat_font_cn", g_chatEncoding);
    g_chatFontFallback = ini_int(text, "chat_font_fallback", 1);
    logf_("chat_presentation: history=%d font_cn=%d (default follows chat_encoding) "
          "font_fallback=%d (default on: unknown codepage keeps the native US size table)",
          g_chatHistory, g_chatFontCN, g_chatFontFallback);
    logf_("chat_encoding=%d (verified chat body conversion only)", g_chatEncoding);
    logf_("encoding_trace=%d (diagnostic only, 64 origins/direction, 2 samples/origin, 60s after CJK edit)", g_encodingTrace);
    g_closeCandidate = ini_int(text, "candidate_close", 0);
    logf_("candidate_close=%d (native close notification after END)", g_closeCandidate);
    logf_("encoding_guard=%d (candidate edit validation fallback)", g_encodingGuard);
    /* >>> [115US-MOD:chinese-input] 中文输入探针 */
    /* v2.1.1-local：客户端对 WM_IME_COMPOSITION 会"礼貌性"调一次
     * ImmGetCompositionStringW(GCS_RESULTSTR)（读了但消费环节丢弃、字不进框），
     * g_clientReadResult 因此恒置位、桥接永不触发。bridge_force=1 无视该标志强投。 */
    g_bridgeForce = ini_int(text, "bridge_force", 0);
    g_feedResult = ini_int(text, "feed_result", 0);
    g_bridgeMsg = ini_int(text, "bridge_msg", 1);
    g_testHangul = ini_int(text, "test_hangul", 0);
    if (g_resultChar) {
        g_imeBridge = 0;
        g_bridgeForce = 0;
        g_feedResult = 0;
        g_testHangul = 0;
        logf_("result_char=1: synchronous candidate enabled; legacy bridge/feed disabled");
    }
    /* <<< [115US-MOD:chinese-input] */
    /* —— B-1：线路码页与角色名审查门（含与 936 补丁的互斥）—— */
    g_wireCodepage = ini_int(text, "wire_codepage", 65001);
    g_allowCjkName = ini_int(text, "allow_cjk_name", 1);
    g_allowLocaleRejectedName = ini_int(text, "allow_locale_rejected_name", 0);
    g_neutralizeCharsetGate = ini_int(text, "neutralize_charset_gate", 0);
    g_nameDiag = ini_int(text, "name_diag", 1);
    if (g_wireCodepage < 0) g_wireCodepage = 0;
    if (g_wireCodepage != 0 && g_wireCodepage != 65001)
        logf_("wire_codepage=%d：非 UTF-8，仅诊断用；线路文本必须与 DFO_WIRE_TEXT_UTF8 的口径一致才叫 B-1",
              g_wireCodepage);
    if (g_wireCodepage != 0) {
        /* 钉住线路码页后，任何"按 CP437 收、再按 936 转"的限定补丁都会二次编码。 */
        if (g_encodingGuard) {
            logf_("encoding_guard suppressed by wire_codepage=%d（统一 UTF-8 后无需 936 兜底）",
                  g_wireCodepage);
            g_encodingGuard = 0;
        }
        if (g_chatEncoding) {
            logf_("chat_encoding 与 event_title suppressed by wire_codepage=%d："
                  "聊天改走原生 UTF-8 通路（属已验收基线的变更面，须重测）", g_wireCodepage);
            g_chatEncoding = 0;
        }
        if (!g_allowCjkName)
            logf_("警告：wire_codepage=%d 但 allow_cjk_name=0，中文角色名仍会被 0x81..0xFE 规则拒绝，"
                  "且创角按钮不会发包", g_wireCodepage);
    } else if (g_allowCjkName) {
        logf_("警告：allow_cjk_name=1 但 wire_codepage=0，线路码页仍跟随宿主（437/936/65001 不确定），"
              "中文名可能被塌成 ? 后按问号入库；服务端也不会跟着翻转", g_wireCodepage);
    }
    if (g_neutralizeCharsetGate)
        logf_("neutralize_charset_gate=1：角色名字符审查整门放行（降级态），脏词与黑名单仍在，"
              "字符合法性完全依赖服务端 parseName；本状态须记台账");
    logf_("B-1: wire_codepage=%d allow_cjk_name=%d allow_locale_rejected_name=%d "
          "neutralize_charset_gate=%d name_diag=%d", g_wireCodepage, g_allowCjkName,
          g_allowLocaleRejectedName, g_neutralizeCharsetGate, g_nameDiag);
    g_traceC2S = ini_int(text, "trace_c2s", 0);
    ini_wstr(text, "ime_name", g_imeName, 64, L"CINTLGNT.IME");
    g_layoutZhCN = ini_hex(text, "layout_zhcn", 0xE00E0804);
    g_layoutZhTW = ini_hex(text, "layout_zhtw", 0xE0080404);
    char name8[128];
    w2u(g_imeName, name8, sizeof(name8));
    logf_("配置 %s：fix_layout=%d fix_ime_name=%d post_layout=%d fix_slots=%d fix_gate=%d fix_isime=%d "
          "fix_cancel=%d fix_charpos=%d ime_bridge=%d trace_c2s=%d ime_name=%s zhcn=%#lx zhtw=%#lx",
          path, g_fixLayout, g_fixImeName, g_postLayout, g_fixSlots, g_fixGate, g_fixIsIme,
          g_fixCancel, g_fixCharPos, g_imeBridge, g_traceC2S, name8, (unsigned long)g_layoutZhCN,
          (unsigned long)g_layoutZhTW);
}

static BOOL CALLBACK enum_child_cb(HWND h, LPARAM l) {
    (void)l;
    consider_window(h, "scan-child");
    return TRUE;
}

static BOOL CALLBACK enum_top_cb(HWND h, LPARAM l) {
    (void)l;
    DWORD pid = 0;
    GetWindowThreadProcessId(h, &pid);
    if (pid == GetCurrentProcessId()) {
        consider_window(h, "scan-top");
        EnumChildWindows(h, enum_child_cb, 0);
    }
    return TRUE;
}

static DWORD WINAPI probe_thread(LPVOID param) {    (void)param;
    /* [115US-DEL:chinese-input] 删除上游代码: char path[MAX_PATH * 2]; */
    char dir8[MAX_PATH * 2];
    /* >>> [115US-MOD:chinese-input] 中文输入探针 */
    wchar_t wpath[MAX_PATH * 2];
    /* <<< [115US-MOD:chinese-input] */
    w2u(g_dir, dir8, sizeof(dir8));
    /* >>> [115US-MOD:chinese-input] 中文输入探针 */
    /* v2.1.1-local：宽字符开日志。中文安装路径下 ANSI fopen(UTF-8 字节流)
     * 在 GBK 系统上必败，线程随即 return 1 静默退出 —— 表现为 ModStart 返回 0
     * 但探针全程无任何输出（2026-10-18 实机踩坑）。 */
    _snwprintf_s(wpath, MAX_PATH * 2, _TRUNCATE, L"%s\\chinese-input-probe.log", g_dir);
    g_log = _wfopen(wpath, L"wb");
    /* <<< [115US-MOD:chinese-input] */
    if (!g_log) return 1;

    char exe[MAX_PATH * 2] = "";
    wchar_t wexe[MAX_PATH];
    if (GetModuleFileNameW(NULL, wexe, MAX_PATH)) w2u(wexe, exe, sizeof(exe));
    /* >>> [115US-MOD:chinese-input] 中文输入探针 */
    logf_("==== 中文输入探针启动（2.4.3-candidate：B-1 线路文本统一 UTF-8、中文角色名审查门、聊天分页恢复、聊天字号表回退） ====");
    /* <<< [115US-MOD:chinese-input] */
    logf_("pid=%lu dll目录=%s", (unsigned long)GetCurrentProcessId(), dir8);
    logf_("客户端 EXE=%s", exe);
    logf_("说明：本探针只观察。请在游戏里用中文输入法在聊天框打字，然后退出游戏把日志发回。");
    /* 我们自己是什么时候进场的：用来判断客户端的门禁是不是"在我们来之前就跑过了" */
    {
        FILETIME ftCreate, ftExit, ftKernel, ftUser, ftNow;
        if (GetProcessTimes(GetCurrentProcess(), &ftCreate, &ftExit, &ftKernel, &ftUser)) {
            ULARGE_INTEGER a, b;
            GetSystemTimeAsFileTime(&ftNow);
            a.LowPart = ftCreate.dwLowDateTime;
            a.HighPart = ftCreate.dwHighDateTime;
            b.LowPart = ftNow.dwLowDateTime;
            b.HighPart = ftNow.dwHighDateTime;
            logf_("插件进场时，客户端进程已运行 %.2f 秒", (double)(b.QuadPart - a.QuadPart) / 1e7);
        }
    }
    load_config();

    /* 主模块镜像大小：用来判断某个 RVA 是不是真的在这个模块里 */
    if (g_mainModule) {
        unsigned char *b = (unsigned char *)g_mainModule;
        int e_lfanew = *(int *)(b + 0x3C);
        /* PE32 与 PE32+ 的 SizeOfImage 都在（OptionalHeader + 56）处 */
        g_exeImageSize = *(unsigned *)(b + e_lfanew + 24 + 56);
        logf_("主模块基址=%p 镜像大小=%#x（门禁 RVA 0x6F22400、Themida 槽 0x9186100 都在里面？%s）",
              (void *)g_mainModule, g_exeImageSize,
              (0x6F22400u < g_exeImageSize && SLOT_HI < g_exeImageSize) ? "是" : "否");
    }

    /* Activity titles arrive before the first IME result. Install as soon as
     * the verified image/slots exist; the worker retries unpacking below. */
    install_encoding_guard();
    install_chat_presentation();
    try_install_b1(g_mainModule);

    /* user32 钩子先装（窗口创建时就要能看到） */
    HMODULE u32 = GetModuleHandleW(L"user32.dll");
    if (u32) {
        r_GetProcAddress = (PFN_GPA)GetProcAddress(GetModuleHandleW(L"kernel32.dll"),
                                                   "GetProcAddress");
        HookSpec spec[] = {
            {"CreateWindowExW", (void *)h_CreateWindowExW, NULL},
            {"CreateWindowExA", (void *)h_CreateWindowExA, NULL},
            {"DestroyWindow", (void *)h_DestroyWindow, NULL},
            {"GetKeyboardLayout", (void *)h_GetKeyboardLayout, NULL},
        };
        hook_exports(u32, spec, 4, "user32");
        memcpy(g_specUser32, spec, sizeof(spec));
        g_nUser32 = 4;
        if (g_fixSlots) {
            int n = fixup_import_slots(g_mainModule, g_specUser32, g_nUser32);
            logf_("  Themida 槽修正[user32]：%d 处（槽由 Themida 解包时才填，之后每 200ms 重扫）", n);
        }
        r_CreateWindowExW = (HWND(WINAPI *)(DWORD, LPCWSTR, LPCWSTR, DWORD, int, int, int, int, HWND,
                                            HMENU, HINSTANCE, LPVOID))spec[0].orig;
        r_CreateWindowExA = (HWND(WINAPI *)(DWORD, LPCSTR, LPCSTR, DWORD, int, int, int, int, HWND,
                                            HMENU, HINSTANCE, LPVOID))spec[1].orig;
        r_DestroyWindow = (BOOL(WINAPI *)(HWND))spec[2].orig;
        r_GetKeyboardLayout = (HKL(WINAPI *)(DWORD))spec[3].orig;
    }

    /* 等 imm32 装载（它可能比 dinput8 晚） */
    HMODULE imm = NULL;
    for (int i = 0; i < 600 && !imm; i++) {
        imm = GetModuleHandleW(L"imm32.dll");
        if (!imm) Sleep(50);
    }
    logf_("imm32.dll 基址=%p", (void *)imm);
    if (imm) {
        pImmGetContext = (PFN_ImmGetContext)GetProcAddress(imm, "ImmGetContext");
        pImmReleaseContext = (PFN_ImmReleaseContext)GetProcAddress(imm, "ImmReleaseContext");
        pImmGetCompositionStringW =
            (PFN_ImmGetCompositionStringW)GetProcAddress(imm, "ImmGetCompositionStringW");
        pImmGetOpenStatus = (PFN_ImmGetOpenStatus)GetProcAddress(imm, "ImmGetOpenStatus");
        pImmGetDescriptionW = (PFN_ImmGetDescriptionW)GetProcAddress(imm, "ImmGetDescriptionW");
        pImmIsIME = (PFN_ImmIsIME)GetProcAddress(imm, "ImmIsIME");
        pImmGetIMEFileNameW =
            (PFN_ImmGetIMEFileNameW)GetProcAddress(imm, "ImmGetIMEFileNameW");

        HookSpec spec[] = {
            {"ImmGetContext", (void *)h_ImmGetContext, NULL},
            {"ImmReleaseContext", (void *)h_ImmReleaseContext, NULL},
            {"ImmAssociateContext", (void *)h_ImmAssociateContext, NULL},
            {"ImmAssociateContextEx", (void *)h_ImmAssociateContextEx, NULL},
            {"ImmCreateContext", (void *)h_ImmCreateContext, NULL},
            {"ImmDestroyContext", (void *)h_ImmDestroyContext, NULL},
            {"ImmGetCompositionStringW", (void *)h_ImmGetCompositionStringW, NULL},
            {"ImmSetCompositionStringW", (void *)h_ImmSetCompositionStringW, NULL},
            {"ImmSetCompositionWindow", (void *)h_ImmSetCompositionWindow, NULL},
            {"ImmSetCandidateWindow", (void *)h_ImmSetCandidateWindow, NULL},
            {"ImmNotifyIME", (void *)h_ImmNotifyIME, NULL},
            {"ImmGetOpenStatus", (void *)h_ImmGetOpenStatus, NULL},
            {"ImmSetOpenStatus", (void *)h_ImmSetOpenStatus, NULL},
            {"ImmGetConversionStatus", (void *)h_ImmGetConversionStatus, NULL},
            {"ImmSetConversionStatus", (void *)h_ImmSetConversionStatus, NULL},
            {"ImmLockIMC", (void *)h_ImmLockIMC, NULL},
            {"ImmUnlockIMC", (void *)h_ImmUnlockIMC, NULL},
            {"ImmLockIMCC", (void *)h_ImmLockIMCC, NULL},
            {"ImmUnlockIMCC", (void *)h_ImmUnlockIMCC, NULL},
            {"ImmGetDefaultIMEWnd", (void *)h_ImmGetDefaultIMEWnd, NULL},
            {"ImmIsIME", (void *)h_ImmIsIME, NULL},
            {"ImmGetDescriptionW", (void *)h_ImmGetDescriptionW, NULL},
            {"ImmGetIMEFileNameW", (void *)h_ImmGetIMEFileNameW, NULL},
        };
        const int nspec = (int)(sizeof(spec) / sizeof(spec[0]));
        hook_exports(imm, spec, nspec, "imm32");
        if (nspec <= (int)(sizeof(g_specImm32) / sizeof(g_specImm32[0]))) {
            memcpy(g_specImm32, spec, sizeof(HookSpec) * nspec);
            g_nImm32 = nspec;
        }
        if (g_fixSlots) {
            int n = fixup_import_slots(g_mainModule, g_specImm32, g_nImm32);
            logf_("  Themida 槽修正[imm32]：%d 处（同上，周期性重扫）", n);
        }
        r_ImmGetContext = (PFN_ImmGetContext)spec[0].orig;
        r_ImmReleaseContext = (PFN_ImmReleaseContext)spec[1].orig;
        r_ImmAssociateContext = (PFN_ImmAssociateContext)spec[2].orig;
        r_ImmAssociateContextEx = (PFN_ImmAssociateContextEx)spec[3].orig;
        r_ImmCreateContext = (PFN_ImmCreateContext)spec[4].orig;
        r_ImmDestroyContext = (PFN_ImmDestroyContext)spec[5].orig;
        r_ImmGetCompositionStringW = (PFN_ImmGetCompositionStringW)spec[6].orig;
        r_ImmSetCompositionStringW = (PFN_ImmSetCompositionStringW)spec[7].orig;
        r_ImmSetCompositionWindow = (PFN_ImmSetCompositionWindow)spec[8].orig;
        r_ImmSetCandidateWindow = (PFN_ImmSetCandidateWindow)spec[9].orig;
        r_ImmNotifyIME = (PFN_ImmNotifyIME)spec[10].orig;
        r_ImmGetOpenStatus = (PFN_ImmGetOpenStatus)spec[11].orig;
        r_ImmSetOpenStatus = (PFN_ImmSetOpenStatus)spec[12].orig;
        r_ImmGetConversionStatus = (PFN_ImmGetConversionStatus)spec[13].orig;
        r_ImmSetConversionStatus = (PFN_ImmSetConversionStatus)spec[14].orig;
        r_ImmLockIMC = (PFN_ImmLockIMC)spec[15].orig;
        r_ImmUnlockIMC = (PFN_ImmUnlockIMC)spec[16].orig;
        r_ImmLockIMCC = (PFN_ImmLockIMCC)spec[17].orig;
        r_ImmUnlockIMCC = (PFN_ImmUnlockIMCC)spec[18].orig;
        r_ImmGetDefaultIMEWnd = (PFN_ImmGetDefaultIMEWnd)spec[19].orig;
        r_ImmIsIME = (PFN_ImmIsIME)spec[20].orig;
        r_ImmGetDescriptionW = (PFN_ImmGetDescriptionW)spec[21].orig;
        r_ImmGetIMEFileNameW = (PFN_ImmGetIMEFileNameW)spec[22].orig;
    }

    /* 顺带记录客户端从哪里解析 IME API（只记 imm32 的 Imm*） */
    if (r_GetProcAddress) {
        HMODULE k32 = GetModuleHandleW(L"kernel32.dll");
        HookSpec spec[] = {{"GetProcAddress", (void *)h_GetProcAddress, NULL}};
        hook_exports(k32, spec, 1, "kernel32");
    }

    log_layouts();

    if (g_traceC2S && g_mainModule) {
        /* 只观察客户端自己要发的包；不动内容。 */
        install_c2s_trace(g_mainModule);
    }

    DWORD start = GetTickCount();
    HWND lastFg = NULL;
    char lastComp[512] = "";
    int lastOpen = -1;
    int lastConv = -1;
    DWORD lastSlotScan = 0, lastGateTry = 0, lastGateNote = 0;
    while (GetTickCount() - start < 30 * 60 * 1000) {
        install_encoding_guard();
        install_chat_presentation();
        try_install_b1(g_mainModule);
        EnumWindows(enum_top_cb, 0);

        /* Themida 槽是解包时才填值的，所以周期性重扫；匹配完就没了（幂等）。 */
        if (g_fixSlots && g_mainModule && GetTickCount() - lastSlotScan > 200) {
            lastSlotScan = GetTickCount();
            int a = fixup_import_slots(g_mainModule, g_specUser32, g_nUser32);
            int b = fixup_import_slots(g_mainModule, g_specImm32, g_nImm32);
            if (a + b) logf_("★ Themida 导入槽修正：user32 %d 处、imm32 %d 处", a, b);
        }
        /* 门禁钩子：等客户端解包到那段代码（字节对得上）才装；最多试 10 分钟。 */
        if (g_fixGate && g_mainModule && !g_gateInstalled && GetTickCount() - lastGateTry > 500) {
            lastGateTry = GetTickCount();
            if (try_install_gate(g_mainModule)) {
                logf_("★ 门禁钩子已装（客户端代码已解包）");
            } else if (GetTickCount() - lastGateNote > 30000) {
                lastGateNote = GetTickCount();
                logf_("门禁钩子还没装上：0x6F22400 处的字节还不是期望值（Themida 未解包？）");
            }
        }
        /* 布局写入点钩子（门禁读的那个字段就是它写的） */
        if (g_fixGate && g_mainModule && !g_setLayoutInstalled &&
            GetTickCount() - lastSlotScan > 500) {
            if (try_install_setter(g_mainModule)) logf_("★ 布局写入钩子已装（0x6F23070）");
        }

        HWND fg = GetForegroundWindow();
        if (fg != lastFg) {
            lastFg = fg;
            log_focus_state();
            lastComp[0] = 0;
            lastOpen = -1;
        }
        /* 轮询前台窗口的输入法状态：组字串/开启状态一变就记一行。
         * 这是"操作系统侧明明在组字、客户端却什么都没发生"的关键证据。 */
        if (fg && pImmGetContext) {
            DWORD pid = 0;
            GetWindowThreadProcessId(fg, &pid);
            if (pid == GetCurrentProcessId()) {
                HIMC_ c = pImmGetContext(fg);
                if (c) {
                    int open = pImmGetOpenStatus ? (int)pImmGetOpenStatus(c) : -1;
                    DWORD conv = 0, sent = 0;
                    int haveConv = r_ImmGetConversionStatus
                                       ? (int)r_ImmGetConversionStatus(c, &conv, &sent) : 0;
                    wchar_t buf[512] = L"";
                    LONG n = pImmGetCompositionStringW
                                 ? pImmGetCompositionStringW(c, GCS_COMPSTR, buf, sizeof(buf) - 2)
                                 : 0;
                    if (n > 0) buf[n / 2] = 0;
                    char u8[1024];
                    w2u(buf, u8, sizeof(u8));
                    if (open != lastOpen || strcmp(u8, lastComp) != 0 ||
                        (haveConv && (int)conv != lastConv)) {
                        /* 转换模式 bit0（IME_CMODE_NATIVE）就是"中文/英文"开关：
                         * 用户以为在打中文、其实是英文模式的话，这里会显示"英文/字母数字"。 */
                        logf_("输入法状态变化：hwnd=%p 开启=%d 组字串=\"%s\" 转换模式=%#lx（%s）",
                              (void *)fg, open, u8, (unsigned long)(haveConv ? conv : 0),
                              !haveConv ? "取不到" : ((conv & 0x1) ? "中文/原生" : "英文/字母数字"));
                        lastOpen = open;
                        lastConv = haveConv ? (int)conv : -1;
                        strncpy_s(lastComp, sizeof(lastComp), u8, _TRUNCATE);
                    }
                    if (pImmReleaseContext) pImmReleaseContext(fg, c);
                }
            }
        }
        Sleep(200);
    }
    logf_("探针巡检结束");
    return 0;
}

/* ------------------------------------------------------------------ */
/* 入口                                                                */
/* ------------------------------------------------------------------ */
extern __declspec(dllexport) DWORD WINAPI StartLocalization(void);

__declspec(dllexport) DWORD WINAPI StartLocalization(void) {
    InitializeCriticalSection(&g_lock);
    g_t0 = GetTickCount();
    g_mainModule = GetModuleHandleW(NULL);
    wchar_t path[MAX_PATH];
    DWORD n = GetModuleFileNameW(g_self, path, MAX_PATH);
    if (n) {
        wcscpy_s(g_dir, MAX_PATH, path);
        for (DWORD i = n; i > 0; i--) {
            if (g_dir[i - 1] == L'\\') { g_dir[i - 1] = 0; break; }
        }
    }
    HANDLE t = CreateThread(NULL, 0, probe_thread, NULL, 0, NULL);
    if (t) CloseHandle(t);
    return 0;
}

/* 插件 ABI（见 client-patchs/client-host）：宿主 qol.client-host 用这两个导出加载本探针。
 * 同时保留 StartLocalization，因此本 DLL 也能直接占用 dinput8 代理那个唯一槽位。 */
__declspec(dllexport) DWORD WINAPI ModStart(void) { return StartLocalization(); }

__declspec(dllexport) const char *WINAPI ModName(void) { return "chinese-input-probe"; }

BOOL WINAPI DllMain(HINSTANCE inst, DWORD reason, LPVOID reserved) {
    (void)reserved;
    if (reason == DLL_PROCESS_ATTACH) {
        g_self = inst;
        DisableThreadLibraryCalls(inst);
    }
    return TRUE;
}
