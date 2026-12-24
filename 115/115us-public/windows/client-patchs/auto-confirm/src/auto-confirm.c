/*
 /* >>> [115US-MOD:auto-confirm] 确认框绕过插件 */
 * AutoConfirmDelete.dll —— 去掉「手打确认短语」这一步（v1.3.0）
 /* <<< [115US-MOD:auto-confirm] */
 *
 /* >>> [115US-MOD:auto-confirm] 确认框绕过插件 */
 * 功能一（v1.0.0）：删角色免打字。
 *   静态取证（analysis/tasks/chinese-input-probe-20261006.md §6）：
 *   删角色通知窗 CharacterDeleteNotiWindow 的编辑框 edit_delete（窗口成员 +0x690）。
 *   点"确定"时客户端跑 RVA 0x11F7C90：
 /* <<< [115US-MOD:auto-confirm] */
 *     ctrl = *(void**)(window + 0x690);
 *     typed = ctrl->vtable[0x2A8/8](ctrl);          // 取编辑框文本
 *     phrase = *(0x14723C170)(0x5F73224);           // 取本地化确认短语
 *     if (typed != phrase) 不发送;
 /* >>> [115US-MOD:auto-confirm] 确认框绕过插件 */
 *   插件钩窗口 init（RVA 0x11F3EC0）抓控件，把该实例 vtable+0x2A8 换成包装：
 *   只对它返回运行时取到的确认短语，其它实例原样转发。玩家仍需点一次"确定"。
 /* <<< [115US-MOD:auto-confirm] */
 *
 /* >>> [115US-MOD:auto-confirm] 确认框绕过插件 */
 * 功能二（v1.2.0，部署修复 v1.2.1）：确认短语快捷化 —— 全族确认框统一「打 1 即过」。
 *   2026-10-19 调用点扫描（tools\scan_lookup_callsites.py + tools\classify_callsites.py）实证：
 *   「输入固定短语才放行」的确认框是一大家族，校验链最后一环都是
 *     typed == *(0x14723C170)(phrase_id)   // 逐字符比较点亮"确定"
 *   本功能钩住这个本地化查表函数（RVA 0x723C170）：白名单 id 直接返回固定串
 *   （默认 L"1"），其余 id 原样转发。效果：
 *     - 直升胶囊确认框（id 0x605B2F3 "Use on this character"）打 1 即点亮；
 *     - 删角色（id 0x5F73224）打 1 即过（与功能一叠加不冲突）；
 *     - Delete Now 类（id 0x1DC5，两个调用点经实证都是比对现场）打 1 即过。
 *   输入是纯 ASCII，完全不依赖 IME/中文输入链；汉化是否覆盖这些 id 都无所谓。
 *   ★ 白名单纪律：只收「全部调用点都是确认比对现场」的 id；
 *     Leave 这类「比对+标签混用」的 id 不收（会把按钮文字变成 1）。
 *   ★ 挂钩链感知：若入口已被汉化等先行 hook（E9/FF25 跳转），把旧目标当"原函数"
 *     继续转发，链不断；三种形态都不认识就放弃本功能（只记日志，不影响功能一）。
 /* <<< [115US-MOD:auto-confirm] */
 *
 /* >>> [115US-MOD:auto-confirm] 确认框绕过插件 */
 *   v1.3.0（2026-10-20）：
 *   - 全族深挖（tools\deep_phrase_scan.py 邻域分析 + dstr_map.tsv 文本比对）后
 *     白名单扩到 13 个 id，覆盖：删角色 / 直升胶囊 / Delete Now / 删除强化·增幅 /
 *     变换属性 Change Stats / 高值确认 Continue / 星群激活 / 雾核罐 / Leave /
 *     强化·增幅失败销毁 Proceed×2 / 附魔覆盖 / 装备晋升 Promote。
 *     明确不收：Reinforce/Amplify 单词 id（20+ 调用点，是到处复用的标签）、
 *     100089331 Proceed（4 处散用）、动态 %s 串、反外挂字母验证。
 *   - 新增 log_strings=1 捕获模式：把每个被查的 id 及其原文记进日志（每 id 一次），
 *     用来给「静态查不到调用点」的对话框（无保护强化、do it now、Transfer Now 等）
 *     运行时取 id——取到后加进 shortcut_ids 即生效。
 *   - shortcut_extend=1（默认）：内置白名单与 ini 的 shortcut_ids 取并集，
 *     旧版 ini 不用手改也能吃到新增 id；设 0 则完全以 ini 为准。
 /* <<< [115US-MOD:auto-confirm] */
 *
 * 不改 EXE、不改报文、不自己发包；卸载即删除本 DLL。
 * 日志写本 DLL 自己所在目录（AGENTS §0 第 9 条）。
 */

#define WIN32_LEAN_AND_MEAN
#define _CRT_SECURE_NO_WARNINGS
#include <windows.h>
#include <stdio.h>
#include <stdarg.h>
#include <stdlib.h>
#include <string.h>

/* ---- 客户端地址（RVA）与偏移 ---- */
#define RVA_INIT 0x11F3EC0   /* CharacterDeleteNotiWindow 的初始化（绑定 edit_delete） */
#define RVA_CONFIRM 0x11F7C90 /* 校验 + 发送（本插件不调用，仅用于日志） */
#define RVA_UITEXT 0x723C170  /* 本地化 UI 文本查找：const wchar_t*(unsigned id) */
#define EXPECT_ID 0x5F73224u  /* DSTR 100086308 = "delete character" */
#define OFF_WINDOW_EDIT 0x690 /* 窗口里的编辑框成员 */
#define OFF_VT_GETTEXT 0x2A8  /* 控件虚表里"取文本"的槽 */

static HMODULE g_self;
static HMODULE g_exe;
static wchar_t g_dir[MAX_PATH];
static FILE *g_log;
static CRITICAL_SECTION g_lock;
static DWORD g_t0;
static int g_enable = 1;      /* auto_confirm_delete：0 关、1 打补丁（默认） */
static unsigned g_phraseId = EXPECT_ID;
/* >>> [115US-MOD:auto-confirm] 确认框绕过插件 */

/* 功能二：确认短语快捷化 */
#define MAX_IDS 32
static int g_shortcut = 1;             /* confirm_shortcut：0 关、1 开（默认） */
static wchar_t g_shortcutText[32] = L"1"; /* shortcut_text：白名单短语统一改成它 */
static unsigned g_ids[MAX_IDS];        /* 生效白名单 = 内置 ∪ ini（shortcut_extend=1 时） */
static int g_nIds = 0;
static unsigned g_shownMask;           /* 每个白名单 id 只记一次拦截日志（位掩码，最多 32 个） */
static int g_extend = 1;               /* shortcut_extend：1=内置与 ini 取并集（默认） */
static int g_logStrings = 0;           /* log_strings：1=把每个被查 id 及原文记日志（每 id 一次） */
static unsigned g_seen[4096];          /* log_strings 去重集 */
static int g_nSeen = 0;
/* <<< [115US-MOD:auto-confirm] */

static void w2u(const wchar_t *src, char *dst, size_t cap) {
    if (!src) { dst[0] = 0; return; }
    int n = WideCharToMultiByte(CP_UTF8, 0, src, -1, dst, (int)cap - 1, NULL, NULL);
    dst[n > 0 ? n : 0] = 0;
}

static void logf_(const char *fmt, ...) {
    char buf[2048];
    va_list ap;
    if (!g_log) return;
    va_start(ap, fmt);
    _vsnprintf_s(buf, sizeof(buf), _TRUNCATE, fmt, ap);
    va_end(ap);
    EnterCriticalSection(&g_lock);
    fprintf(g_log, "[+%6lums][t%5lu] %s\n", (unsigned long)(GetTickCount() - g_t0),
            (unsigned long)GetCurrentThreadId(), buf);
    fflush(g_log);
    LeaveCriticalSection(&g_lock);
/* >>> [115US-MOD:auto-confirm] 确认框绕过插件 */
}

/* 在插件目录下打开文件。系统 ACP=936（GBK），ANSI fopen 吃 UTF-8 字节路径必挂
 * （v1.2.0 首次部署即栽在这里：日志打不开 → 提前返回 → 钩子全没装、无任何痕迹）。
 * 路径含中文一律走宽字符 API —— 与中文输入探针 v2.1.1 的修复同一课。 */
static FILE *open_mod_file(const wchar_t *name, const wchar_t *mode) {
    wchar_t path[MAX_PATH * 2];
    _snwprintf_s(path, MAX_PATH * 2, _TRUNCATE, L"%s\\%s", g_dir, name);
    return _wfopen(path, mode);
/* <<< [115US-MOD:auto-confirm] */
}

/* ------------------------------------------------------------------ */
/* 近地址分配 + inline 跳转（与中文输入插件同一套，已被独立自测验证过）      */
/* ------------------------------------------------------------------ */
static unsigned char *alloc_near(HMODULE mod, SIZE_T size) {
    SYSTEM_INFO si;
    GetSystemInfo(&si);
    unsigned char *base = (unsigned char *)mod;
    ULONG_PTR gran = si.dwAllocationGranularity ? si.dwAllocationGranularity : 0x10000;
    for (ULONG_PTR delta = gran; delta < 0x70000000ULL; delta += gran) {
        unsigned char *cand = base + delta;
        MEMORY_BASIC_INFORMATION mbi;
        if (VirtualQuery(cand, &mbi, sizeof(mbi)) != sizeof(mbi)) break;
        if (mbi.State != MEM_FREE) continue;
        unsigned char *p =
            (unsigned char *)VirtualAlloc(cand, size, MEM_COMMIT | MEM_RESERVE,
                                          PAGE_EXECUTE_READWRITE);
        if (!p) continue;
        ULONG_PTR off = (ULONG_PTR)p - (ULONG_PTR)base;
        if (off > 0 && off < 0x7FFF0000ULL) return p;
        VirtualFree(p, 0, MEM_RELEASE);
    }
    return NULL;
}

static void write_rel_jmp(unsigned char *at, const void *to) {
    at[0] = 0xE9;
    *(int *)(at + 1) = (int)((const unsigned char *)to - (at + 5));
}

static void write_abs_jmp(unsigned char *at, const void *to) {
    at[0] = 0xFF;
    at[1] = 0x25;
    *(DWORD *)(at + 2) = 0;
    *(void **)(at + 6) = (void *)to;
}

static int range_readable(const void *addr, size_t len) {
    MEMORY_BASIC_INFORMATION mbi;
    if (VirtualQuery(addr, &mbi, sizeof(mbi)) != sizeof(mbi)) return 0;
    if (mbi.State != MEM_COMMIT) return 0;
    if (mbi.Protect & (PAGE_NOACCESS | PAGE_GUARD)) return 0;
    return (const unsigned char *)addr + len <=
           (const unsigned char *)mbi.BaseAddress + mbi.RegionSize;
}

static void *install_inline(const char *name, unsigned char *p, const unsigned char *expect,
                            size_t patchLen, void *hook) {
    if (!range_readable(p, patchLen)) {
        logf_("inline 钩子[%s] 跳过：%p 不在已提交内存里（客户端版本不同？）", name, p);
        return NULL;
    }
    if (memcmp(p, expect, patchLen) != 0) {
        logf_("inline 钩子[%s] 跳过：期望字节对不上", name);
        return NULL;
    }
    unsigned char *stub = alloc_near(g_exe, 0x1000);
    if (!stub) {
        logf_("inline 钩子[%s] 跳过：模块附近没有可分配内存", name);
        return NULL;
    }
    LONG_PTR dist = (LONG_PTR)(stub + 0x40) - (LONG_PTR)p;
    if (dist > 0x7FF00000LL || dist < -0x7FF00000LL) {
        logf_("inline 钩子[%s] 跳过：桥离目标 %lld 字节，超出 rel32 范围", name, (long long)dist);
        return NULL;
    }
    memcpy(stub, p, patchLen);
    write_rel_jmp(stub + patchLen, p + patchLen);
    write_abs_jmp(stub + 0x40, hook);

    DWORD old = 0;
    if (!VirtualProtect(p, patchLen, PAGE_EXECUTE_READWRITE, &old)) {
        logf_("inline 钩子[%s] 跳过：无法改页面保护", name);
        return NULL;
    }
    write_rel_jmp(p, stub + 0x40);
    for (size_t i = 5; i < patchLen; i++) p[i] = 0x90;
    DWORD tmp = 0;
    VirtualProtect(p, patchLen, old, &tmp);
    FlushInstructionCache(GetCurrentProcess(), p, patchLen);
    logf_("inline 钩子[%s] 已装：%p（覆盖 %zu 字节，跳板 %p）", name, p, patchLen, stub);
    return stub;
}

/* ------------------------------------------------------------------ */
/* >>> [115US-MOD:auto-confirm] 确认框绕过插件 */
/* 功能一：删角色免打字                                                  */
/* <<< [115US-MOD:auto-confirm] */
/* ------------------------------------------------------------------ */
typedef void *(WINAPI *GetTextFn)(void *control);      /* 控件取文本（宽串） */
typedef const wchar_t *(WINAPI *UiTextFn)(unsigned int); /* 本地化文本查找 */

static GetTextFn g_origGetText;
static void *g_control;         /* 我们盯住的那个编辑框实例 */
static const wchar_t *g_phrase; /* 运行时取到的确认短语（客户端自己给的，汉化后是中文） */

static const wchar_t *WINAPI h_getText(void *control) {
    if (g_control && control == g_control && g_phrase) {
        static LONG once;
        if (InterlockedIncrement(&once) == 1) {
            char u8[256];
            w2u(g_phrase, u8, sizeof(u8));
            logf_("★ 已把编辑框文本替换为确认短语 \"%s\"（玩家不需要打字）", u8);
        }
        return g_phrase;
    }
    return g_origGetText(control);
}

static void patch_control(void *control) {
    if (!control || !range_readable(control, sizeof(void *))) return;
    void **vt = *(void ***)control;
    if (!vt || !range_readable(vt, OFF_VT_GETTEXT + sizeof(void *))) {
        logf_("控件 %p 的虚表读不到，放弃", control);
        return;
    }
    void *cur = vt[OFF_VT_GETTEXT / sizeof(void *)];
    if (cur == (void *)h_getText) return; /* 已经打过 */
    g_control = control;
    g_origGetText = (GetTextFn)cur;
    DWORD old = 0;
    if (!VirtualProtect(&vt[OFF_VT_GETTEXT / sizeof(void *)], sizeof(void *), PAGE_READWRITE,
                        &old)) {
        logf_("控件虚表不可写，放弃：%p", (void *)&vt[OFF_VT_GETTEXT / sizeof(void *)]);
        return;
    }
    vt[OFF_VT_GETTEXT / sizeof(void *)] = (void *)h_getText;
    DWORD tmp = 0;
    VirtualProtect(&vt[OFF_VT_GETTEXT / sizeof(void *)], sizeof(void *), old, &tmp);
    logf_("★ 控件 %p 的取文本槽（vtable+%#x）已换成包装：原 %p → 包装 %p", control,
          OFF_VT_GETTEXT, cur, (void *)h_getText);
}

/* 窗口 init 钩子：进入时 rcx = window；返回后 [window+0x690] 已绑定编辑框 */
static void *(WINAPI *g_origInit)(void *self);

static void *WINAPI h_init(void *self) {
    void *ret = g_origInit(self);
    if (g_enable && self && range_readable((char *)self + OFF_WINDOW_EDIT, sizeof(void *))) {
        void *ctrl = *(void **)((char *)self + OFF_WINDOW_EDIT);
        if (ctrl) {
            if (!g_phrase) {
                UiTextFn lookup = (UiTextFn)((unsigned char *)g_exe + RVA_UITEXT);
                g_phrase = lookup(g_phraseId);
                char u8[256] = "";
                if (g_phrase) w2u(g_phrase, u8, sizeof(u8));
                logf_("确认短语（id %#x）= \"%s\"", g_phraseId, u8);
            }
            patch_control(ctrl);
        } else {
            logf_("窗口 %p 的 +%#x 还没有编辑框（init 时机不对？）", self, OFF_WINDOW_EDIT);
        }
    }
    return ret;
}

/* ------------------------------------------------------------------ */
/* >>> [115US-MOD:auto-confirm] 确认框绕过插件 */
/* 功能二：确认短语快捷化（查表函数白名单拦截）                              */
/* ------------------------------------------------------------------ */
static UiTextFn g_origUiText;

static const wchar_t *WINAPI h_uiText(unsigned int id) {
    if (g_shortcut) {
        for (int i = 0; i < g_nIds; i++) {
            if (g_ids[i] == id) {
                if (!(g_shownMask & (1u << i))) {
                    char u8[64];
                    g_shownMask |= (1u << i);
                    w2u(g_shortcutText, u8, sizeof(u8));
                    logf_("★ 确认短语快捷化生效：id %#x → 返回 \"%s\"（玩家打这个即点亮确定）",
                          id, u8);
                }
                return g_shortcutText;
            }
        }
    }
    {
        const wchar_t *ret = g_origUiText(id);
        /* 捕获模式：每个 id 记一次「id = 原文」，给静态查不到调用点的对话框取 id */
        if (g_logStrings && ret && g_nSeen < 4096) {
            int seen = 0;
            for (int i = 0; i < g_nSeen; i++)
                if (g_seen[i] == id) { seen = 1; break; }
            if (!seen) {
                size_t len = wcsnlen(ret, 200);
                if (len >= 1 && len <= 80) {
                    char u8[260];
                    g_seen[g_nSeen++] = id;
                    w2u(ret, u8, sizeof(u8));
                    logf_("⇒ 字符串捕获：id %#x(%u) = \"%s\"", id, id, u8);
                }
            }
        }
        return ret;
    }
}

/* 链感知挂钩：原版序言 / E9 相对跳（疑为汉化包装）/ FF25 绝对跳 三种现场 */
static void *install_uitext_hook(void) {
    static const unsigned char expectPro[] =
        {0x48, 0x8B, 0xC4, 0x57, 0x48, 0x81, 0xEC, 0x70, 0x02, 0x00, 0x00};
    unsigned char *p = (unsigned char *)g_exe + RVA_UITEXT;
    if (!range_readable(p, 32)) {
        logf_("uiText 挂钩放弃：%p 不可读（客户端版本不同？）", p);
        return NULL;
    }
    char hex[3 * 32 + 1] = "";
    for (int i = 0; i < 32; i++) _snprintf_s(hex + i * 3, 4, _TRUNCATE, "%02x ", p[i]);
    logf_("uiText 入口现场：%s", hex);

    if (memcmp(p, expectPro, sizeof(expectPro)) == 0) {
        return install_inline("uiText", p, expectPro, sizeof(expectPro), (void *)h_uiText);
    }

    unsigned char *oldTarget = NULL;
    size_t cover = 0;
    if (p[0] == 0xE9) { /* 已被人用相对跳 hook：旧目标 = p+5+rel */
        oldTarget = p + 5 + *(int *)(p + 1);
        cover = 5;
    } else if (p[0] == 0xFF && p[1] == 0x25) { /* 已被人用绝对跳 hook */
        oldTarget = *(unsigned char **)(p + 6);
        cover = 14;
    }
    if (!oldTarget) {
        logf_("uiText 挂钩放弃：入口既非原版序言也非已知跳转形态（不影响功能一）");
        return NULL;
    }
    unsigned char *stub = alloc_near(g_exe, 0x1000);
    if (!stub) {
        logf_("uiText 挂钩放弃：模块附近没有可分配内存");
        return NULL;
    }
    write_abs_jmp(stub, oldTarget);          /* 可调用的"原函数"（旧钩子包装，链不断） */
    write_abs_jmp(stub + 0x40, (void *)h_uiText);
    DWORD old = 0;
    if (!VirtualProtect(p, cover, PAGE_EXECUTE_READWRITE, &old)) {
        logf_("uiText 挂钩放弃：无法改页面保护");
        return NULL;
    }
    write_rel_jmp(p, stub + 0x40);
    for (size_t i = 5; i < cover; i++) p[i] = 0x90;
    DWORD tmp = 0;
    VirtualProtect(p, cover, old, &tmp);
    FlushInstructionCache(GetCurrentProcess(), p, cover);
    logf_("uiText 挂钩已装（链式）：%p 旧目标 %p，跳板 %p", p, oldTarget, stub);
    return stub;
}

/* ------------------------------------------------------------------ */
/* <<< [115US-MOD:auto-confirm] */
/* 配置（缺失时自生成）                                                 */
/* ------------------------------------------------------------------ */
static const char *kDefaultIni =
    "# auto-confirm.ini —— 自动确认插件开关（缺失时由插件生成，只生成一次）\n"
    "#\n"
    /* >>> [115US-MOD:auto-confirm] 确认框绕过插件 */
    "# 背景：一类确认框要点\"确定\"前必须先手打一句固定短语（删角色、直升胶囊、\n"
    "# Delete Now 等）。要发的数据是客户端自己存的，跟输入框无关，所以把校验\n"
    "# 喂过去即可。\n"
    /* <<< [115US-MOD:auto-confirm] */
    "#\n"
    "# 0 = 关（什么都不做）\n"
    /* >>> [115US-MOD:auto-confirm] 确认框绕过插件 */
    "# 1 = 打补丁：让删角色编辑框校验直接通过（默认；仍需点一次\"确定\"）\n"
    /* <<< [115US-MOD:auto-confirm] */
    "auto_confirm_delete=1\n"
    "\n"
    /* >>> [115US-MOD:auto-confirm] 确认框绕过插件 */
    "# 删角色确认短语的 DSTR id（换客户端版本时可能要改）\n"
    "phrase_id=5F73224\n"
    "\n"
    "# —— 确认短语快捷化（v1.2.0）：白名单短语的确认框统一「打 shortcut_text 即过」——\n"
    "# 原理：这些框的校验都是 文本 == 查表函数(phrase_id)，钩住查表函数对白名单 id\n"
    "# 直接返回 shortcut_text。输入是纯 ASCII，不依赖输入法；汉化覆盖与否都无所谓。\n"
    "# 0 = 关、1 = 开（默认）\n"
    "confirm_shortcut=1\n"
    "\n"
    "# 统一要打的串（默认 1；改成别的也行，别用中文——那就本末倒置了）\n"
    "shortcut_text=1\n"
    "\n"
    "# shortcut_extend=1（默认）：下面 shortcut_ids 与内置白名单取并集，升级自动吃新 id；\n"
    "# 设 0 则完全以下面列表为准（内置失效）。\n"
    "shortcut_extend=1\n"
    "\n"
    "# 追加白名单 phrase_id（十六进制，逗号分隔）。内置已含（v1.3.0，勿重复）：\n"
    "#   5F73224 删角色 / 605B2F3 直升胶囊 / 1DC5 Delete Now / 605A432 删除强化·增幅\n"
    "#   605ADCA 变换属性 / 605AE5E 高值确认Continue / 605AC40 星群激活 / 605AD52 雾核罐\n"
    "#   4A67 Leave / 605A965+605A964 强化·增幅失败销毁Proceed / 605ADDE 附魔覆盖\n"
    "#   17D79075 装备晋升Promote\n"
    "# 纪律：只收「全部调用点都是确认比对现场」的 id；标签混用的不收。\n"
    "shortcut_ids=\n"
    "\n"
    "# 【诊断】log_strings=1：把每个被查的 id 及其原文记进日志（每 id 一次，重启清空）。\n"
    "# 用途：遇到不在白名单的确认框（如无保护强化、do it now、Transfer Now），打开该框\n"
    "# 一次后看日志「⇒ 字符串捕获」行，把短语 id 加进 shortcut_ids，重启游戏即生效。\n"
    "# 用完改回 0（否则日志会一直涨）。\n"
    "log_strings=0\n";
    /* <<< [115US-MOD:auto-confirm] */

static int ini_int(const char *text, const char *key, int dflt) {
    const char *p = text;
    size_t klen = strlen(key);
    while (p && *p) {
        const char *eol = strchr(p, '\n');
        size_t len = eol ? (size_t)(eol - p) : strlen(p);
        if (len > klen && _strnicmp(p, key, klen) == 0 && p[klen] == '=') return atoi(p + klen + 1);
        p = eol ? eol + 1 : NULL;
    }
    return dflt;
}

static unsigned ini_hex(const char *text, const char *key, unsigned dflt) {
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
            return (unsigned)value;
        }
        p = eol ? eol + 1 : NULL;
    }
    return dflt;
}

/* >>> [115US-MOD:auto-confirm] 确认框绕过插件 */
/* 取一行的值（去掉行尾注释与空白），写进 out（原始字节，调用方自解释） */
static int ini_str(const char *text, const char *key, char *out, size_t cap) {
    const char *p = text;
    size_t klen = strlen(key);
    while (p && *p) {
        const char *eol = strchr(p, '\n');
        size_t len = eol ? (size_t)(eol - p) : strlen(p);
        if (len > klen && _strnicmp(p, key, klen) == 0 && p[klen] == '=') {
            const char *v = p + klen + 1;
            const char *end = p + len;
            while (v < end && (*v == ' ' || *v == '\t')) v++;
            while (end > v && (end[-1] == '\r' || end[-1] == ' ' || end[-1] == '\t')) end--;
            size_t n = (size_t)(end - v);
            if (n >= cap) n = cap - 1;
            memcpy(out, v, n);
            out[n] = 0;
            return 1;
        }
        p = eol ? eol + 1 : NULL;
    }
    return 0;
}

/* <<< [115US-MOD:auto-confirm] */
static void load_config(void) {
    /* >>> [115US-MOD:auto-confirm] 确认框绕过插件 */
    FILE *f = open_mod_file(L"auto-confirm.ini", L"rb");
    char text[4096] = "";
    /* <<< [115US-MOD:auto-confirm] */
    if (!f) {
        /* >>> [115US-MOD:auto-confirm] 确认框绕过插件 */
        FILE *w = open_mod_file(L"auto-confirm.ini", L"wb");
        /* <<< [115US-MOD:auto-confirm] */
        if (w) { fputs(kDefaultIni, w); fclose(w); }
        /* >>> [115US-MOD:auto-confirm] 确认框绕过插件 */
        logf_("没有 auto-confirm.ini → 已生成默认开关");
        strcpy_s(text, sizeof(text), kDefaultIni);
    } else {
        size_t n = fread(text, 1, sizeof(text) - 1, f);
        text[n] = 0;
        fclose(f);
    }
        /* <<< [115US-MOD:auto-confirm] */
    g_enable = ini_int(text, "auto_confirm_delete", 1);
    g_phraseId = ini_hex(text, "phrase_id", EXPECT_ID);
    /* >>> [115US-MOD:auto-confirm] 确认框绕过插件 */
    g_shortcut = ini_int(text, "confirm_shortcut", 1);
    g_extend = ini_int(text, "shortcut_extend", 1);
    g_logStrings = ini_int(text, "log_strings", 0);

    char val[256];
    if (ini_str(text, "shortcut_text", val, sizeof(val)) && val[0]) {
        int n = MultiByteToWideChar(CP_UTF8, 0, val, -1, g_shortcutText,
                                    (int)(sizeof(g_shortcutText) / sizeof(wchar_t)));
        if (n <= 0) wcscpy_s(g_shortcutText, 32, L"1");
    }

    /* 生效白名单 = ini 追加 ∪ 内置（extend=1 时；extend=0 则只用 ini） */
    static const unsigned kDefIds[] = {
        0x5F73224u,  /* 删角色 delete character */
        0x605B2F3u,  /* 直升胶囊/危险道具 Use on this character */
        0x1DC5u,     /* Delete Now（公会解散/驻地删除） */
        0x605A432u,  /* 删除强化/增幅 Delete reinforce/amplify */
        0x605ADCAu,  /* 变换属性 Change Stats */
        0x605AE5Eu,  /* 高值装备确认 Continue */
        0x605AC40u,  /* 星群激活 Activate Starfield */
        0x605AD52u,  /* 雾核罐 Use Mist Gear Pot */
        0x4A67u,     /* Leave（2 个调用点同在确认窗函数内，已甄别安全） */
        0x605A965u,  /* 强化失败销毁 Proceed（1 个调用点） */
        0x605A964u,  /* 增幅失败销毁 Proceed（静态 0 调用点，备着无害） */
        0x605ADDEu,  /* 附魔覆盖 Enchantment（2 个调用点同函数） */
        0x17D79075u, /* 装备晋升 Promote（1 个调用点） */
    };
    g_nIds = 0;
    if (ini_str(text, "shortcut_ids", val, sizeof(val)) && val[0]) {
        char *ctx = NULL;
        for (char *tok = strtok_s(val, ",; ", &ctx); tok && g_nIds < MAX_IDS;
             tok = strtok_s(NULL, ",; ", &ctx)) {
            char *end = NULL;
            unsigned long v = strtoul(tok, &end, 16);
            if (end != tok && v) g_ids[g_nIds++] = (unsigned)v;
        }
    }
    if (g_extend) {
        for (int k = 0; k < (int)(sizeof(kDefIds) / sizeof(kDefIds[0])) && g_nIds < MAX_IDS; k++) {
            int have = 0;
            for (int i = 0; i < g_nIds; i++)
                if (g_ids[i] == kDefIds[k]) { have = 1; break; }
            if (!have) g_ids[g_nIds++] = kDefIds[k];
        }
    }

    char ids8[256] = "";
    for (int i = 0; i < g_nIds; i++) {
        char one[16];
        _snprintf_s(one, sizeof(one), _TRUNCATE, "%s%X", i ? "," : "", g_ids[i]);
        strcat_s(ids8, sizeof(ids8), one);
    }
    char sc8[64];
    w2u(g_shortcutText, sc8, sizeof(sc8));
    logf_("配置 auto-confirm.ini：auto_confirm_delete=%d phrase_id=%#x confirm_shortcut=%d "
          "shortcut_text=\"%s\" shortcut_ids=%s extend=%d log_strings=%d",
          g_enable, g_phraseId, g_shortcut, sc8, ids8, g_extend, g_logStrings);
    /* <<< [115US-MOD:auto-confirm] */
}

/* ------------------------------------------------------------------ */
static DWORD WINAPI worker(LPVOID unused) {
    /* >>> [115US-MOD:auto-confirm] 确认框绕过插件 */
    char dir8[MAX_PATH * 2];
    /* <<< [115US-MOD:auto-confirm] */
    (void)unused;
    /* [115US-DEL:auto-confirm] 删除上游代码: char path[MAX_PATH * 2], dir8[MAX_PATH * 2]; */
    w2u(g_dir, dir8, sizeof(dir8));
    /* >>> [115US-MOD:auto-confirm] 确认框绕过插件 */
    /* 日志打不开也不阻断挂钩安装：功能优先于日志（v1.2.0 教训）。 */
    g_log = open_mod_file(L"auto-confirm.log", L"ab");
    if (!g_log) {
        MessageBoxW(NULL, L"自动确认插件：日志文件打不开（钩子照常安装）",
                    L"AutoConfirmDelete", MB_OK | MB_ICONWARNING);
    }

    logf_("==== 自动确认插件 v1.3.0 启动 ====");
    /* <<< [115US-MOD:auto-confirm] */
    logf_("pid=%lu 目录=%s", (unsigned long)GetCurrentProcessId(), dir8);
    load_config();
    /* >>> [115US-MOD:auto-confirm] 确认框绕过插件 */

    /* 功能二先行：查表挂钩装上后，功能一取到的短语也会是快捷串，两边自洽 */
    if (g_shortcut && g_nIds > 0) {
        g_origUiText = (UiTextFn)install_uitext_hook();
        if (!g_origUiText) logf_("确认短语快捷化未生效（功能一不受影响）");
    } else {
        logf_("confirm_shortcut=0 → 只做删角色免打字");
    }

    /* <<< [115US-MOD:auto-confirm] */
    if (!g_enable) {
        /* >>> [115US-MOD:auto-confirm] 确认框绕过插件 */
        logf_("auto_confirm_delete=0 → 删角色免打字关闭");
        /* <<< [115US-MOD:auto-confirm] */
        return 0;
    }
    /* [115US-DEL:auto-confirm] 删除上游代码: （空行） */
    static const unsigned char expectInit[] = {0x48, 0x8B, 0xC4, 0x55, 0x57};
    g_origInit = (void *(WINAPI *)(void *))install_inline("delNotiInit",
                                                          (unsigned char *)g_exe + RVA_INIT,
                                                          expectInit, sizeof(expectInit),
                                                          (void *)h_init);
    /* >>> [115US-MOD:auto-confirm] 确认框绕过插件 */
    if (!g_origInit) logf_("初始化钩子没装上：删角色免打字不会生效（客户端版本不同？）");
    /* <<< [115US-MOD:auto-confirm] */
    logf_("（发确定包的是 RVA %#x；本插件不调用它，只让它的校验通过）", RVA_CONFIRM);
    return 0;
}

extern __declspec(dllexport) DWORD WINAPI StartLocalization(void);
extern __declspec(dllexport) DWORD WINAPI ModStart(void);
extern __declspec(dllexport) const char *WINAPI ModName(void);

__declspec(dllexport) DWORD WINAPI StartLocalization(void) {
    InitializeCriticalSection(&g_lock);
    g_t0 = GetTickCount();
    g_exe = GetModuleHandleW(NULL);
    wchar_t path[MAX_PATH];
    DWORD n = GetModuleFileNameW(g_self, path, MAX_PATH);
    if (n) {
        wcscpy_s(g_dir, MAX_PATH, path);
        for (DWORD i = n; i > 0; i--)
            if (g_dir[i - 1] == L'\\') { g_dir[i - 1] = 0; break; }
    }
    HANDLE t = CreateThread(NULL, 0, worker, NULL, 0, NULL);
    if (t) CloseHandle(t);
    return 0;
}

__declspec(dllexport) DWORD WINAPI ModStart(void) { return StartLocalization(); }
__declspec(dllexport) const char *WINAPI ModName(void) { return "auto-confirm-delete"; }

BOOL WINAPI DllMain(HINSTANCE inst, DWORD reason, LPVOID reserved) {
    (void)reserved;
    if (reason == DLL_PROCESS_ATTACH) {
        g_self = inst;
        DisableThreadLibraryCalls(inst);
    }
    return TRUE;
}
