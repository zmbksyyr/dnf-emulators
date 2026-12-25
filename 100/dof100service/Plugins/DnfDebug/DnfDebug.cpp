// DNF100 local playtest helper for the fixed x64 WeGame client
// (DNF.exe SHA-256 F8AAF5D9...BE60). Local test server only. All features start OFF.
//
// Loading (either way works, the DLL starts itself once):
//   * S9A1 console / login launcher: put this DLL at <client>\DnfDebug\DnfDebug.dll.
//     After the game connects, the launcher installs a one-shot WH_GETMESSAGE
//     hook on the game window thread; DllMain pins the module and starts.
//   * Legacy DNF100CN.plugins ABI: GetDnf100ModuleAbi / StartDnf100Module.
//
// v20: 游戏左上角常驻“内辅”按钮，面板跟随游戏窗口。
// v19: 面板改用客户端自带的原版界面图（Skin.h）。
// v18: 旧的独立面板、托盘和写死的按键全部去掉，换成 Panel.h 的内辅面板；新增一键拾取、出售、
// 分解和顺图（请求本机服务端执行）。键位、品质都存在 dnfdebug.ini。功能代码与 v17 相同。
//
// Flag files in the DLL folder (consumed): dnfdebug-toggle/knife/dmg/ghost/speed/nocd/reload.flag
//
// v16 = v13.3 + 刀刀秒杀 (from the v15 delivery): Insert keeps the direct HP -> 0 kill;
// F8 only drops high-HP targets (> 1,000,000) to 1 HP and remembers them, so the
// player's next real hit kills through the normal client path and the raid server
// accepts the clear (HP -> 0 on a raid boss only vanishes locally; doors stay shut).
// The two kill modes are mutually exclusive.
//
// v17 = v16 + 第三个秒杀 "伤害秒杀" [F10]. The two v16 kills both rewrite HP
// through the actor HP setter; monsters that the native setter refuses (HP-lock
// phases, some proxy classes) or that the old 6-id type whitelist never saw
// could not be killed. F10 hooks the native HP setter base implementations
// (same idea as 110cn QuickTest110's 100x damage boost) and amplifies the HP
// loss of every real hit by [Damage] Multiplier (default 100). The engine still
// runs its normal hit/death/raid-settlement flow, so phase locks are respected.
// v17 also identifies actor vtables by their native method signatures (all 479
// actor vtables in this build share the same getter/team/enemy methods) instead
// of the incomplete numeric type whitelist, so Insert/F8 now recognise every
// monster class of this client.
//
// v13 vs v12 (stutter fixes):
//   * Native HP setter / ghost calls run on the game window thread (posted tick),
//     not concurrently from a helper thread.
//   * Monster list comes from the current room's native actor vector when its
//     layout verifies; otherwise a low-priority read-only discovery thread feeds
//     candidates. No more 10ms-per-40ms memory sweeps beside the game loop.
//   * Panel never takes focus (clicking it no longer backgrounds the game).
//   * Hotkeys are polled; flag files are checked twice a second, not ~170x/s.
#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <stdint.h>
#include <stdio.h>
#include <stdarg.h>
#include <stdlib.h>
#include <string.h>
#include <math.h>
#include <tlhelp32.h>
#include <string>
#include <algorithm>
#include "dnf100_plugin_api.h"

#define DNFDEBUG_VERSION "v24"
#define DNFDEBUG_VERSION_W L"v24"
// 同一份源码编两个 DLL：DnfAssist.dll（DNF_ASSIST，内辅：拾取/出售/分解/顺图，人人可用）和
// DnfDebug.dll（秒杀等调试功能，客户端里有这个文件就加载）。各有自己的按钮、面板、ini 和日志。
#ifdef DNF_ASSIST
#define APP_NAME L"内辅"
#define APP_FILE L"dnfassist"
static const bool ASSIST = true;
#else
#define APP_NAME L"秒杀"
#define APP_FILE L"dnfdebug"
static const bool ASSIST = false;
#endif

enum : uint32_t {
    O_TYPE = 0x10C,
    O_KEY = 0x114,
    O_CAMP = 0xCF8,
    O_HP_SETTER_SLOT = 0xA18,
    O_HP_GETTER_SLOT = 0xA20,
    MIN_ACTOR_BYTES = 0xCFC,
    SMALL_REGION = 0x100000,
    O_ATTACK_SPEED = 0x34D0,
    O_CAST_SPEED = 0x34E0,
    O_MOVE_SPEED = 0x34F0
};
static const uint64_t R_PLAYER = 0x14A51DDD0ULL - 0x140000000ULL;
static const uint64_t R_DECRYPT_ROOT = 0x14A577DA0ULL - 0x140000000ULL;
static const uint64_t R_GHOST_CALL = 0x144FE8610ULL - 0x140000000ULL;
static const uint32_t R_NOCD_SITE = 0x3DE1AF5;
// Verified against the runtime image dump of this exact DNF.exe build
// (SHA-256 F8AAF5D9...BE60). Every one of the 479 actor vtables in the dump has
// these four virtual methods at the same slots; the 35 distinct HP-setter
// entries all tail-call/call one of the five base implementations below.
static const uint32_t R_CHECK_TYPE = 0x3BF2D30;     // vtable + 0x80
static const uint32_t R_HP_GETTER_ALL = 0x3C933D0;  // vtable + 0xA20 (all actor classes)
static const uint32_t R_TEAM_GETTER = 0x3E03440;    // vtable + 0x8C0 (mov eax,[rcx+0xCF8]; ret)
static const uint32_t R_IS_ENEMY = 0x3E04AF0;       // vtable + 0x8F0
static const uint32_t R_GETSELF = 0x3C992E0;        // vtable + 0x4E8 (mov rax,rcx; ret)
static const uint32_t R_HP_BASE_MAIN = 0x3E6AA90;   // 249 vtables (+ wrappers)
static const uint32_t R_HP_BASE_ALT = 0x47435A0;    // 173 vtables
static const uint32_t R_HP_CORE = 0x3CB8A80;        // shared core, called by main / alt paths
static const uint32_t R_HP_BASE_3 = 0x3D010C0;      // 14 vtables + start of player-class setter
static const uint32_t R_HP_BASE_PLAYER = 0x473D3E0; // player-class vtable
// Room actor vector (same layout as Plugins/QuickTest100 read_bootstrap_identity).
static const uint32_t R_ROOM_SCENE = 0xA236BF0;
static const uint32_t R_ROOM_SCENE_VT = 0x871FC00;
enum : uint32_t { TYPE_PLAYER = 273 };

struct SpeedConfig { double target[3]; };
static const uint32_t g_speed_offsets[3] = { O_ATTACK_SPEED, O_CAST_SPEED, O_MOVE_SPEED };
static const wchar_t* const g_speed_keys[3] = { L"Attack", L"Cast", L"Move" };

static HMODULE g_module;
static volatile LONG g_started;
static const Dnf100PluginHost* g_host;
static uint8_t* g_base;
static uint64_t g_image_end;
static HANDLE g_log = INVALID_HANDLE_VALUE;
static SRWLOCK g_log_lock = SRWLOCK_INIT;
static volatile LONG g_stop;
static wchar_t g_dir[MAX_PATH * 2];
static wchar_t g_kill_flag[MAX_PATH * 2], g_knife_flag[MAX_PATH * 2], g_dmg_flag[MAX_PATH * 2], g_ghost_flag[MAX_PATH * 2], g_speed_flag[MAX_PATH * 2];
static wchar_t g_reload_flag[MAX_PATH * 2], g_nocd_flag[MAX_PATH * 2], g_ini_path[MAX_PATH * 2];

static volatile LONG g_kill_enabled, g_knife_enabled, g_dmg_enabled, g_ghost_enabled, g_speed_enabled, g_nocd_enabled;
static volatile LONG g_toggle_kill, g_toggle_knife, g_toggle_dmg, g_toggle_ghost, g_toggle_speed, g_toggle_nocd, g_toggle_reload;

// game-thread tick
static HWND g_game_hwnd;
static DWORD g_game_thread;
static HHOOK g_tick_hook;
static UINT g_tick_msg;
static volatile LONG g_tick_pending;
static volatile LONG g_ghost_toggle_req; // 1 = turn on, 2 = turn off (executed on game thread)

static HWND g_gui_hwnd; // 内辅面板（Panel.h）

static SpeedConfig g_cfg = { { 2.0, 2.0, 2.0 } };
static float g_orig_speed[3];
static bool g_have_orig, g_cfg_loaded;
static uint64_t g_speed_player, g_cfg_size;
static FILETIME g_cfg_write_time;
static SRWLOCK g_speed_lock = SRWLOCK_INIT;

static void log_line(const char* fmt, ...) {
    char b[1400]; SYSTEMTIME t; GetLocalTime(&t);
    int n = snprintf(b, sizeof(b), "%02u:%02u:%02u.%03u [DnfDebug] ", t.wHour, t.wMinute, t.wSecond, t.wMilliseconds);
    va_list ap; va_start(ap, fmt); vsnprintf(b + n, sizeof(b) - n - 2, fmt, ap); va_end(ap);
    int len = (int)strlen(b); b[len++] = '\r'; b[len++] = '\n'; b[len] = 0;
    AcquireSRWLockExclusive(&g_log_lock);
    if (g_log != INVALID_HANDLE_VALUE) { DWORD w; WriteFile(g_log, b, (DWORD)len, &w, nullptr); }
    ReleaseSRWLockExclusive(&g_log_lock);
    if (g_host && g_host->log) g_host->log(b);
}
static const char* to_utf8(const wchar_t* w) {
    static thread_local char out[MAX_PATH * 6];
    if (!WideCharToMultiByte(CP_UTF8, 0, w, -1, out, (int)sizeof(out), nullptr, nullptr)) out[0] = 0;
    return out;
}
static bool game_foreground(void) {
    HWND h = GetForegroundWindow(); if (!h) return false;
    DWORD pid = 0; GetWindowThreadProcessId(h, &pid);
    return pid == GetCurrentProcessId();
}
static bool consume_flag(const wchar_t* path) {
    if (!path[0] || GetFileAttributesW(path) == INVALID_FILE_ATTRIBUTES) return false;
    DeleteFileW(path);
    return true;
}
static inline bool in_image(uint64_t p) { return p >= (uint64_t)(uintptr_t)g_base + 0x100000 && p < g_image_end && !(p & 7); }
static uint64_t read_player(void) {
    __try {
        uint64_t p = *(volatile uint64_t*)(g_base + R_PLAYER);
        if (!p || (p & 7)) return 0;
        if (!in_image(*(volatile uint64_t*)p)) return 0;
        if (*(volatile uint32_t*)(p + O_TYPE) != TYPE_PLAYER) return 0;
        if (*(volatile uint64_t*)(p + 0x18) != p) return 0;
        return p;
    } __except (EXCEPTION_EXECUTE_HANDLER) { return 0; }
}
static uint32_t read_u32(uint64_t addr) { __try { return *(volatile uint32_t*)(uintptr_t)addr; } __except (EXCEPTION_EXECUTE_HANDLER) { return 0; } }
static uint64_t read_u64(uint64_t addr) { __try { return *(volatile uint64_t*)(uintptr_t)addr; } __except (EXCEPTION_EXECUTE_HANDLER) { return 0; } }

// ---- encrypted 32-bit actor attributes (unchanged from v12) -------------------
static uint32_t attr_checksum(uint32_t value, uint32_t key_low, uint32_t mod) {
    uint32_t vh = value >> 16, vl = value & 0xffff;
    if (mod == 0) return (((vh - key_low) + vl) & 0xffff) ^ key_low;
    if (mod == 4) return ((vl - vh) & 0xffff) ^ key_low;
    if (mod == 8) return ((vh * vl) & 0xffff) ^ key_low;
    if (mod == 12) return ((vh + vl + key_low) & 0xffff) ^ key_low;
    return ((vh + vl) & 0xffff) ^ key_low;
}
static bool attr_decode(uint64_t addr, uint32_t* out) {
    uint32_t key = read_u32(addr), data = read_u32(addr + 4);
    if (!key || !data) return false;
    uint64_t root = read_u64((uint64_t)(uintptr_t)g_base + R_DECRYPT_ROOT); if (!root) return false;
    uint64_t table = read_u64(root + (key >> 16) * 8 + 0x38); if (!table) return false;
    uint32_t ks = read_u32(table + (key & 0xffff) * 4 + 0x211c), k = ks & 0xffff;
    uint32_t value = ((k << 16) | k) ^ data;
    if (attr_checksum(value, k, (uint32_t)(addr & 0xf)) != (ks >> 16)) return false;
    *out = value;
    return true;
}
static bool attr_encode(uint64_t addr, uint32_t value) {
    uint32_t key = read_u32(addr); if (!key) return false;
    uint64_t root = read_u64((uint64_t)(uintptr_t)g_base + R_DECRYPT_ROOT); if (!root) return false;
    uint64_t table = read_u64(root + (key >> 16) * 8 + 0x38); if (!table) return false;
    uint64_t slot = table + (key & 0xffff) * 4 + 0x211c;
    uint32_t k = read_u32(slot) & 0xffff; if (!k) return false;
    uint32_t check = attr_checksum(value, k, (uint32_t)(addr & 0xf));
    __try {
        *(volatile uint32_t*)(uintptr_t)slot = (check << 16) | k;
        *(volatile uint32_t*)(uintptr_t)(addr + 4) = value ^ ((k << 16) | k);
    } __except (EXCEPTION_EXECUTE_HANDLER) { return false; }
    return true;
}
static bool read_speed(uint64_t player, int i, float* out) {
    uint32_t bits = 0;
    if (!attr_decode(player + g_speed_offsets[i], &bits)) return false;
    float f; memcpy(&f, &bits, 4);
    if (!isfinite(f) || f < 0.05f || f > 1000.0f) return false;
    *out = f;
    return true;
}

// ---- hostile actor validation -------------------------------------------------
typedef void (__fastcall *HpSetterFn)(void*, int64_t, void*, uint8_t);
typedef int64_t (__fastcall *HpGetterFn)(void*);
static __declspec(thread) int t_setter_bypass; // >0 while the plugin calls a setter or a hooked setter calls its original
// Pure memory check, safe from any thread. The v16 numeric type whitelist only
// knew the handful of types observed that evening and skipped every other
// monster class. Match the engine's own actor virtual methods instead: a dump
// of this client has 479 actor vtables backed by 35 distinct HP-setter
// implementations, and all of them carry these four methods.
// A random UI/drop object can never satisfy four exact code pointers plus the
// self pointer at +0x18, so this is also strictly safer than a type number.
static bool actor_shape_ok(uint64_t a, uint64_t* getter, uint64_t* setter) {
    __try {
        uint64_t vt = *(volatile uint64_t*)a;
        if (!in_image(vt)) return false;
        if (*(volatile uint64_t*)(a + 0x18) != a) return false;
        if (*(volatile uint64_t*)(vt + 0x80) != (uint64_t)(uintptr_t)(g_base + R_CHECK_TYPE)) return false;
        if (*(volatile uint64_t*)(vt + 0x8C0) != (uint64_t)(uintptr_t)(g_base + R_TEAM_GETTER)) return false;
        if (*(volatile uint64_t*)(vt + 0x8F0) != (uint64_t)(uintptr_t)(g_base + R_IS_ENEMY)) return false;
        uint64_t g = *(volatile uint64_t*)(vt + O_HP_GETTER_SLOT);
        uint64_t s = *(volatile uint64_t*)(vt + O_HP_SETTER_SLOT);
        if (g != (uint64_t)(uintptr_t)(g_base + R_HP_GETTER_ALL)) return false;
        if (!in_image(s)) return false;
        uint32_t camp = *(volatile uint32_t*)(a + O_CAMP);
        if (camp == 0 || camp > 0x1000) return false;
        *getter = g; *setter = s;
        return true;
    } __except (EXCEPTION_EXECUTE_HANDLER) { return false; }
}

// ---- candidate set (shared between discovery thread and game thread) ---------
static const int MAX_CAND = 1024;
static uint64_t g_cand[MAX_CAND];
static int g_cand_count;
static SRWLOCK g_cand_lock = SRWLOCK_INIT;
static void cand_add(uint64_t a) {
    AcquireSRWLockExclusive(&g_cand_lock);
    bool have = false;
    for (int i = 0; i < g_cand_count; ++i) if (g_cand[i] == a) { have = true; break; }
    if (!have && g_cand_count < MAX_CAND) g_cand[g_cand_count++] = a;
    ReleaseSRWLockExclusive(&g_cand_lock);
}

// Room vector: scene -> wrapper(+0xA8) -> group(+0x128) -> [begin,end) of actor pointers.
static volatile LONG g_room_mode = -1; // -1 unknown, 0 unavailable, 1 active
static bool room_vector_signature(void) {
    __try {
        static const uint8_t getter_a8[] = { 0x48, 0x8B, 0x81, 0xA8, 0x00, 0x00, 0x00, 0xC3 };
        return memcmp(g_base + 0x2FA47A0, getter_a8, sizeof(getter_a8)) == 0;
    } __except (EXCEPTION_EXECUTE_HANDLER) { return false; }
}
// Returns number of actor pointers copied, -1 if the layout does not verify.
static int read_room_actors(uint64_t* out, int cap) {
    __try {
        uint64_t scene = *(volatile uint64_t*)(g_base + R_ROOM_SCENE);
        if (!scene) return 0;
        if (*(volatile uint64_t*)scene != (uint64_t)(uintptr_t)(g_base + R_ROOM_SCENE_VT)) return -1;
        uint64_t wrapper = *(volatile uint64_t*)(scene + 0xA8); if (!wrapper) return 0;
        uint64_t group = *(volatile uint64_t*)(wrapper + 0x128); if (!group) return 0;
        if (*(volatile uint64_t*)(group + 0x198) != wrapper) return -1;
        uint64_t begin = *(volatile uint64_t*)(group + 0x10), end = *(volatile uint64_t*)(group + 0x18);
        if (!begin || end < begin || ((end - begin) & 7) || end - begin > 0x10000) return -1;
        int n = 0;
        for (uint64_t p = begin; p < end && n < cap; p += 8) {
            uint64_t a = *(volatile uint64_t*)p;
            if (a && !(a & 7)) out[n++] = a;
        }
        return n;
    } __except (EXCEPTION_EXECUTE_HANDLER) { return -1; }
}

// Fallback discovery: low-priority, read-only, small private regions only.
struct ScanRegion { uint64_t base, size, last_seen; };
static ScanRegion g_regions[4096];
static int g_region_count;
static void collect_scan_regions(void) {
    static uint64_t old_base[4096], old_seen[4096];
    int old_count = g_region_count;
    for (int i = 0; i < old_count; ++i) { old_base[i] = g_regions[i].base; old_seen[i] = g_regions[i].last_seen; }
    g_region_count = 0;
    SYSTEM_INFO si; GetSystemInfo(&si);
    uint64_t pos = (uint64_t)si.lpMinimumApplicationAddress, maxpos = (uint64_t)si.lpMaximumApplicationAddress;
    while (pos < maxpos && g_region_count < 4096) {
        MEMORY_BASIC_INFORMATION mbi{};
        if (!VirtualQuery((LPCVOID)pos, &mbi, sizeof(mbi))) break;
        uint64_t base = (uint64_t)mbi.BaseAddress, size = (uint64_t)mbi.RegionSize;
        if (mbi.State == MEM_COMMIT && mbi.Type == MEM_PRIVATE && !(mbi.Protect & (PAGE_NOACCESS | PAGE_GUARD)) &&
            (mbi.Protect & (PAGE_READWRITE | PAGE_WRITECOPY)) && size > MIN_ACTOR_BYTES && size <= SMALL_REGION) {
            uint64_t seen = 0;
            for (int j = 0; j < old_count; ++j) if (old_base[j] == base) { seen = old_seen[j]; break; }
            g_regions[g_region_count++] = { base, size, seen };
        }
        uint64_t next = base + size; if (next <= pos) break; pos = next;
    }
}
static bool scan_region_readonly(uint64_t base, uint64_t size) {
    bool found = false;
    uint64_t end = base + size - MIN_ACTOR_BYTES;
    for (uint64_t a = (base + 7) & ~7ULL; a <= end; a += 8) {
        uint64_t vt;
        __try {
            vt = *(volatile uint64_t*)a;
            if (vt < (uint64_t)(uintptr_t)g_base + 0x100000 || vt >= g_image_end || (vt & 7)) continue;
            if (*(volatile uint64_t*)(a + 0x18) != a) continue;
        } __except (EXCEPTION_EXECUTE_HANDLER) { return found; } // region went away
        uint64_t g, s;
        if (actor_shape_ok(a, &g, &s)) { cand_add(a); found = true; }
    }
    return found;
}
static DWORD WINAPI discovery_worker(void*) {
    SetThreadPriority(GetCurrentThread(), THREAD_PRIORITY_LOWEST);
    uint64_t refresh = 0; int cursor = 0;
    while (!g_stop) {
        if ((!g_kill_enabled && !g_knife_enabled) || g_room_mode == 1 || !read_player()) { Sleep(200); continue; }
        uint64_t now = GetTickCount64();
        if (now >= refresh || !g_region_count) { collect_scan_regions(); cursor = 0; refresh = now + 5000; }
        // hot regions first
        for (int i = 0; i < g_region_count; ++i)
            if (g_regions[i].last_seen && now - g_regions[i].last_seen < 20000 && scan_region_readonly(g_regions[i].base, g_regions[i].size))
                g_regions[i].last_seen = now;
        // then ~2 MiB of cold regions, then yield
        uint64_t budget = 2 * 1024 * 1024;
        while (cursor < g_region_count && budget) {
            ScanRegion& r = g_regions[cursor++];
            if (scan_region_readonly(r.base, r.size)) r.last_seen = now;
            budget = r.size >= budget ? 0 : budget - r.size;
        }
        if (cursor >= g_region_count) cursor = 0;
        Sleep(30);
    }
    return 0;
}

// Game thread: validate candidates and call the native HP setter.
static unsigned g_kill_total;
static uint64_t g_kill_report_tick;

// 刀刀秒杀 (game thread only). Actors already dropped to 1 HP stay in this sticky
// list: afterwards the getter reports 1 HP, which must never be mistaken for a
// low-HP mob and set to 0 — the kill has to come from the player's real hit.
static const int64_t KNIFE_HP_THRESHOLD = 1000000LL;
static const int64_t KNIFE_HP_TARGET = 1LL;
static const uint64_t KNIFE_TTL_MS = 300000;
struct SoftActor { uint64_t addr, tick; };
static SoftActor g_soft[256];
static int g_soft_count;
static int soft_find(uint64_t a, uint64_t now) {
    for (int i = 0; i < g_soft_count; ++i)
        if (g_soft[i].addr == a) return now - g_soft[i].tick > KNIFE_TTL_MS ? -1 : i;
    return -1;
}
static void soft_mark(uint64_t a, uint64_t now) {
    int i = soft_find(a, now);
    if (i >= 0) { g_soft[i].tick = now; return; }
    for (i = 0; i < g_soft_count; ++i)
        if (g_soft[i].addr == a || now - g_soft[i].tick > KNIFE_TTL_MS) { g_soft[i] = { a, now }; return; }
    if (g_soft_count < 256) g_soft[g_soft_count++] = { a, now };
}

static bool kill_one(uint64_t a, uint64_t player, bool knife) {
    uint64_t getter, setter;
    if (!actor_shape_ok(a, &getter, &setter)) return false;
    int64_t hp = -1;
    __try { hp = ((HpGetterFn)getter)((void*)(uintptr_t)a); } __except (EXCEPTION_EXECUTE_HANDLER) { return false; }
    uint64_t now = GetTickCount64();
    if (hp <= 0) {
        int i = soft_find(a, now);
        if (i >= 0) g_soft[i].tick = 0; // died for real; the slot can be reused
        return false;
    }
    if (hp > 1000000000000000LL) return false;
    int64_t target = 0;
    if (knife) {
        if (soft_find(a, now) >= 0) {
            soft_mark(a, now);
            if (hp <= KNIFE_HP_TARGET) return false; // waiting for the player's hit
        } else if (hp > KNIFE_HP_THRESHOLD) {
            soft_mark(a, now);
        } else {
            return false; // ordinary low-HP mob: knife mode leaves it alone
        }
        target = KNIFE_HP_TARGET;
    }
    // Never let the F10 damage multiplier amplify the plugin's own HP writes:
    // 1 HP (knife) would otherwise become a direct kill and skip the raid flow.
    ++t_setter_bypass;
    bool raised = false;
    __try { ((HpSetterFn)setter)((void*)(uintptr_t)a, target, (void*)(uintptr_t)player, 1); }
    __except (EXCEPTION_EXECUTE_HANDLER) { raised = true; }
    --t_setter_bypass;
    if (raised) { log_line("HP setter raised an exception actor=0x%llX", (unsigned long long)a); return false; }
    if (knife) {
        uint16_t key = 0; __try { key = *(volatile uint16_t*)(a + O_KEY); } __except (EXCEPTION_EXECUTE_HANDLER) {}
        log_line("KNIFE HP setter(1) actor=0x%llX type=%u key=%u hp=%lld", (unsigned long long)a, read_u32(a + O_TYPE), key, (long long)hp);
    }
    return true;
}
static void kill_tick(uint64_t player) {
    bool knife = g_knife_enabled != 0;
    unsigned killed = 0;
    if (g_room_mode == -1 && !room_vector_signature()) {
        InterlockedExchange(&g_room_mode, 0);
        log_line("kill source: room vector signature differs, using low-priority discovery");
    }
    if (g_room_mode != 0) {
        static uint64_t room[512];
        int n = read_room_actors(room, 512);
        for (int i = 0; i < n; ++i) {
            // Trust the room vector only after it produced a verified hostile actor.
            if (g_room_mode == -1) {
                uint64_t g, s;
                if (!actor_shape_ok(room[i], &g, &s)) continue;
                InterlockedExchange(&g_room_mode, 1);
                log_line("kill source: room actor vector verified (no memory scan)");
            }
            if (kill_one(room[i], player, knife)) ++killed;
        }
    }
    if (g_room_mode != 1) {
        uint64_t local[MAX_CAND]; int n;
        AcquireSRWLockExclusive(&g_cand_lock);
        n = g_cand_count; memcpy(local, g_cand, n * sizeof(uint64_t)); g_cand_count = 0;
        ReleaseSRWLockExclusive(&g_cand_lock);
        for (int i = 0; i < n; ++i) if (kill_one(local[i], player, knife)) ++killed;
    }
    g_kill_total += killed;
    uint64_t now = GetTickCount64();
    if (g_kill_total && now - g_kill_report_tick >= 2000) {
        log_line(knife ? "KNIFE softened %u high-HP actor(s) to 1 HP; finish with a real hit" : "killed %u hostile actor(s)", g_kill_total);
        g_kill_total = 0; g_kill_report_tick = now;
    }
}

// ---- third kill: damage multiplier [F10] -----------------------------------------
// The HP setter of v16 (Insert/F8) is rejected by some monsters (HP-lock phase,
// special proxy classes) and v16's numeric whitelist skipped every class not
// seen on 2026-12-21. This third mode follows 110cn's QuickTest110 "伤害提升
// 100 倍": hook the game's own HP setter and only make a real hit take more HP.
// The engine then executes its normal hit -> death -> raid settlement flow and
// still honours its own phase/HP locks.
//
// RVAs below were verified in the runtime image dump of this client:
//   249 vtables -> 0x3E6AA90, 173 -> 0x47435A0, 14 -> 0x3D010C0,
//   1 -> 0x3CB8A80, 1 player-class -> 0x473D3E0; the remaining setters are
//   no-ops or wrappers that call one of these bases. Hook the five bases.
static volatile LONG g_dmg_multiplier = 100;
static volatile LONG g_dmg_logged, g_dmg_boost_total;
static volatile LONG g_dh_tried, g_dh_mask;
typedef int32_t (*TeamGetterFn)(void*);
typedef uint8_t (*IsEnemyFn)(void*, void*);

static int64_t damage_boost_hp(int64_t old_hp, int64_t new_hp, int64_t multiplier) {
    // Same saturating formula as qt110_boost_hp: heal / zero old HP / <=1x is
    // untouched; a delta large enough to kill drops straight to 0; overflow is
    // clamped instead of wrapping.
    if (multiplier <= 1 || old_hp <= 0 || new_hp >= old_hp) return new_hp;
    int64_t clamped_new = new_hp < 0 ? 0 : new_hp;
    int64_t delta = old_hp - clamped_new;
    if (delta <= 0) return new_hp;
    int64_t boosted = delta > INT64_MAX / multiplier ? INT64_MAX : delta * multiplier;
    if (boosted >= old_hp) return 0;
    return old_hp - boosted;
}

static bool attacker_is_friendly(uint64_t player, uint64_t actor, uint64_t attacker) {
    if (attacker == player) return true;
    if (!attacker || attacker == actor) return false;
    uint64_t pvt = read_u64(player);
    if (!in_image(pvt)) return false;
    if (read_u64(pvt + 0x8C0) != (uint64_t)(uintptr_t)(g_base + R_TEAM_GETTER)) return false;
    if (read_u64(pvt + 0x8F0) != (uint64_t)(uintptr_t)(g_base + R_IS_ENEMY)) return false;
    if (((TeamGetterFn)(g_base + R_TEAM_GETTER))((void*)(uintptr_t)player) != 0) return false;
    uint64_t avt = read_u64(attacker);
    if (in_image(avt) &&
        read_u64(avt + 0x4E8) == (uint64_t)(uintptr_t)(g_base + R_GETSELF) &&
        read_u64(avt + 0x8C0) == (uint64_t)(uintptr_t)(g_base + R_TEAM_GETTER) &&
        read_u64(avt + 0x8F0) == (uint64_t)(uintptr_t)(g_base + R_IS_ENEMY)) {
        // Known actor class (player, summon, ally, enemy): only same-team,
        // non-enemy sources are friendly. Enemy-vs-enemy damage is not boosted.
        if (((TeamGetterFn)(g_base + R_TEAM_GETTER))((void*)(uintptr_t)attacker) != 0) return false;
        if (((IsEnemyFn)(g_base + R_IS_ENEMY))((void*)(uintptr_t)player, (void*)(uintptr_t)attacker) != 0) return false;
        return true;
    }
    // Skill effect / projectile objects are not actor-shaped. The target has
    // already been verified as a live enemy and the game itself called the HP
    // setter with this attacker, so accept this source.
    return true;
}

static int64_t damage_boost_for_hit(void* actor_p, int64_t new_hp, void* attacker_p) {
    uint64_t a = (uint64_t)(uintptr_t)actor_p, attacker = (uint64_t)(uintptr_t)attacker_p;
    uint64_t player = read_player();
    if (!player || !a || a == player || !attacker || attacker == a) return new_hp;
    int64_t mult = (int64_t)g_dmg_multiplier;
    if (mult <= 1) return new_hp;
    uint64_t avt = read_u64(a);
    if (!in_image(avt)) return new_hp;
    if (read_u64(avt + O_HP_GETTER_SLOT) != (uint64_t)(uintptr_t)(g_base + R_HP_GETTER_ALL)) return new_hp;
    if (read_u64(avt + 0x8C0) != (uint64_t)(uintptr_t)(g_base + R_TEAM_GETTER)) return new_hp;
    if (read_u64(avt + 0x8F0) != (uint64_t)(uintptr_t)(g_base + R_IS_ENEMY)) return new_hp;
    // Same faction contract as the 110 reference: local player team 0, hostile
    // target team in [100,200), and the native IsEnemy(player, target) == 1.
    if (((TeamGetterFn)(g_base + R_TEAM_GETTER))((void*)(uintptr_t)a) < 100 ||
        ((TeamGetterFn)(g_base + R_TEAM_GETTER))((void*)(uintptr_t)a) >= 200) return new_hp;
    uint64_t pvt = read_u64(player);
    if (!in_image(pvt) || read_u64(pvt + 0x8F0) != (uint64_t)(uintptr_t)(g_base + R_IS_ENEMY)) return new_hp;
    if (((IsEnemyFn)(g_base + R_IS_ENEMY))((void*)(uintptr_t)player, (void*)(uintptr_t)a) == 0) return new_hp;
    if (!attacker_is_friendly(player, a, attacker)) return new_hp;
    int64_t old_hp = ((HpGetterFn)(g_base + R_HP_GETTER_ALL))((void*)(uintptr_t)a);
    if (old_hp <= 0 || new_hp >= old_hp) return new_hp; // heal, neutral hit, already dead
    int64_t out = damage_boost_hp(old_hp, new_hp, mult);
    if (out != new_hp) {
        LONG n = InterlockedIncrement(&g_dmg_logged);
        if (n <= 8) {
            log_line("DMG x%lld actor=0x%llX type=%u hp=%lld incoming=%lld -> %lld",
                (long long)mult, (unsigned long long)a, read_u32(a + O_TYPE),
                (long long)old_hp, (long long)new_hp, (long long)out);
        }
        InterlockedIncrement(&g_dmg_boost_total);
    }
    return out;
}

// Five entry points are hooked (see g_dh below). When one original calls a
// deeper hooked base (0x3E6AA90 -> 0x3CB8A80 etc.), t_setter_bypass makes the
// inner hook pass through, so one real hit is amplified exactly once.
static void __fastcall dmg_hook_common(int idx, void* actor, int64_t new_hp, void* attacker, uint8_t flag);
static void __fastcall dmg_hook0(void* a, int64_t h, void* t, uint8_t f) { dmg_hook_common(0, a, h, t, f); }
static void __fastcall dmg_hook1(void* a, int64_t h, void* t, uint8_t f) { dmg_hook_common(1, a, h, t, f); }
static void __fastcall dmg_hook2(void* a, int64_t h, void* t, uint8_t f) { dmg_hook_common(2, a, h, t, f); }
static void __fastcall dmg_hook3(void* a, int64_t h, void* t, uint8_t f) { dmg_hook_common(3, a, h, t, f); }
static void __fastcall dmg_hook4(void* a, int64_t h, void* t, uint8_t f) { dmg_hook_common(4, a, h, t, f); }

static const uint8_t DH_MAIN[] = { 0x40, 0x55, 0x53, 0x56, 0x57, 0x41, 0x54 };       // 3E6AA90: push rbp; push rbx; push rsi; push rdi; push r12
static const uint8_t DH_ALT[] = { 0x48, 0x89, 0x5C, 0x24, 0x18 };                   // 47435A0: mov [rsp+0x18], rbx
static const uint8_t DH_CORE[] = { 0x40, 0x55, 0x53, 0x56, 0x57, 0x41, 0x54 };       // 3CB8A80: push rbp; push rbx; push rsi; push rdi; push r12
static const uint8_t DH_BASE3[] = { 0x48, 0x89, 0x5C, 0x24, 0x10 };                 // 3D010C0: mov [rsp+0x10], rbx
static const uint8_t DH_PLAYER[] = { 0x48, 0x89, 0x5C, 0x24, 0x08 };                // 473D3E0: mov [rsp+8], rbx
struct DamageHookDef { uint32_t rva; const uint8_t* head; uint8_t len; };
static const DamageHookDef g_dh[5] = {
    { R_HP_BASE_MAIN, DH_MAIN, 7 },
    { R_HP_BASE_ALT, DH_ALT, 5 },
    { R_HP_CORE, DH_CORE, 7 },
    { R_HP_BASE_3, DH_BASE3, 5 },
    { R_HP_BASE_PLAYER, DH_PLAYER, 5 },
};
static HpSetterFn g_dh_orig[5];
static uint8_t* g_dh_page[5];
static void* const g_dh_handler[5] = { (void*)&dmg_hook0, (void*)&dmg_hook1, (void*)&dmg_hook2, (void*)&dmg_hook3, (void*)&dmg_hook4 };

static void dmg_hook_common(int idx, void* actor, int64_t new_hp, void* attacker, uint8_t flag) {
    HpSetterFn orig = g_dh_orig[idx];
    if (!orig) return;
    int64_t out = new_hp;
    if (g_dmg_enabled && !t_setter_bypass) {
        __try { out = damage_boost_for_hit(actor, new_hp, attacker); }
        __except (EXCEPTION_EXECUTE_HANDLER) {
            static volatile LONG faulted = 0;
            if (!InterlockedExchange(&faulted, 1))
                log_line("damage-kill: boost check raised 0x%08lX; disabling", (unsigned long)GetExceptionCode());
            InterlockedExchange(&g_dmg_enabled, 0);
            out = new_hp;
        }
    }
    ++t_setter_bypass;
    orig(actor, out, attacker, flag);
    --t_setter_bypass;
}

static void dmg_write_abs_jmp(uint8_t* p, void* dst) {
    p[0] = 0xFF; p[1] = 0x25; p[2] = 0; p[3] = 0; p[4] = 0; p[5] = 0;
    uint64_t d = (uint64_t)(uintptr_t)dst;
    memcpy(p + 6, &d, 8);
}

static uint8_t* dmg_alloc_near(uint8_t* target) {
    SYSTEM_INFO si{}; GetSystemInfo(&si);
    uintptr_t step = si.dwAllocationGranularity;
    uintptr_t here = (uintptr_t)target & ~(step - 1), maxaddr = (uintptr_t)si.lpMaximumApplicationAddress;
    for (uintptr_t dist = step; dist < 0x70000000ULL; dist += step) {
        for (int dir = 0; dir < 2; ++dir) {
            uintptr_t a = dir ? (here > dist ? here - dist : 0) : here + dist;
            if (a < 0x10000 || a > maxaddr - 0x20000) continue;
            void* p = VirtualAlloc((void*)a, 0x1000, MEM_COMMIT | MEM_RESERVE, PAGE_READWRITE);
            if (p) return (uint8_t*)p;
        }
    }
    return nullptr;
}

struct DmgPausedThread { HANDLE h; DWORD tid; };
static int dmg_suspend_others(DmgPausedThread* th, int cap, bool* conflict) {
    *conflict = false;
    HANDLE snap = CreateToolhelp32Snapshot(TH32CS_SNAPTHREAD, 0);
    if (snap == INVALID_HANDLE_VALUE) return -1;
    THREADENTRY32 te{}; te.dwSize = sizeof(te);
    DWORD self_pid = GetCurrentProcessId(), self_tid = GetCurrentThreadId();
    int n = 0;
    if (Thread32First(snap, &te)) {
        do {
            if (te.th32OwnerProcessID != self_pid || te.th32ThreadID == self_tid) continue;
            if (n >= cap) { *conflict = true; break; }
            HANDLE h = OpenThread(THREAD_SUSPEND_RESUME | THREAD_GET_CONTEXT | THREAD_QUERY_INFORMATION, FALSE, te.th32ThreadID);
            if (!h) continue;
            if (SuspendThread(h) == (DWORD)-1) { CloseHandle(h); continue; }
            alignas(16) CONTEXT ctx{}; ctx.ContextFlags = CONTEXT_CONTROL;
            BOOL got = GetThreadContext(h, &ctx);
            th[n].h = h; th[n].tid = te.th32ThreadID; ++n;
            if (!got) { *conflict = true; continue; }
            uint64_t rip = (uint64_t)ctx.Rip;
            for (int i = 0; i < 5; ++i) {
                uint64_t begin = (uint64_t)(uintptr_t)(g_base + g_dh[i].rva);
                if (rip >= begin && rip < begin + g_dh[i].len) { *conflict = true; break; }
            }
        } while (Thread32Next(snap, &te));
    }
    CloseHandle(snap);
    return n;
}
static void dmg_resume_threads(DmgPausedThread* th, int n) {
    for (int i = 0; i < n; ++i) { ResumeThread(th[i].h); CloseHandle(th[i].h); }
}

// Install the five base hooks once, lazily on the first F10 enable. Other
// threads are suspended while the 5-7 byte entry patches are written, and a
// thread whose RIP is inside one of those prologues aborts this attempt
// (retried a few ms later) so no thread executes a half-written instruction.
static bool damage_hooks_ensure(void) {
    if (InterlockedCompareExchange(&g_dh_tried, 1, 0)) return (g_dh_mask & 7) != 0;
    bool prepared[5] = {};
    for (int i = 0; i < 5; ++i) {
        uint8_t* site = g_base + g_dh[i].rva;
        bool match = false;
        __try { match = memcmp(site, g_dh[i].head, g_dh[i].len) == 0; } __except (EXCEPTION_EXECUTE_HANDLER) { match = false; }
        if (!match) { log_line("damage-kill: prologue mismatch at +0x%X; that base is skipped", g_dh[i].rva); continue; }
        uint8_t* page = dmg_alloc_near(site);
        if (!page) { log_line("damage-kill: no near page for +0x%X; skipped", g_dh[i].rva); continue; }
        dmg_write_abs_jmp(page, g_dh_handler[i]);
        uint8_t* tramp = page + 0x20;
        memcpy(tramp, site, g_dh[i].len);
        dmg_write_abs_jmp(tramp + g_dh[i].len, site + g_dh[i].len);
        DWORD oldp = 0;
        if (!VirtualProtect(page, 0x1000, PAGE_EXECUTE_READ, &oldp)) {
            log_line("damage-kill: VirtualProtect(page) failed err=%lu", (unsigned long)GetLastError());
            VirtualFree(page, 0, MEM_RELEASE); continue;
        }
        FlushInstructionCache(GetCurrentProcess(), page, 0x1000);
        g_dh_page[i] = page; g_dh_orig[i] = (HpSetterFn)(uintptr_t)tramp; prepared[i] = true;
    }
    bool any = false; for (int i = 0; i < 5; ++i) any |= prepared[i];
    if (!any) { log_line("damage-kill: no verified HP setter base could be hooked"); return false; }
    for (int attempt = 0; attempt < 60; ++attempt) {
        DmgPausedThread th[512];
        bool conflict = false;
        int n = dmg_suspend_others(th, 512, &conflict);
        if (n < 0) { log_line("damage-kill: thread snapshot failed err=%lu", (unsigned long)GetLastError()); return false; }
        if (conflict) { dmg_resume_threads(th, n); Sleep(1); continue; }
        bool changed = false;
        for (int i = 0; i < 5; ++i) {
            if (!prepared[i] || (g_dh_mask & (1L << i))) continue;
            uint8_t* site = g_base + g_dh[i].rva;
            bool ok = false;
            __try { ok = memcmp(site, g_dh[i].head, g_dh[i].len) == 0; } __except (EXCEPTION_EXECUTE_HANDLER) { ok = false; }
            if (!ok) continue;
            intptr_t delta = (intptr_t)(g_dh_page[i] - (site + 5));
            if (delta < INT32_MIN || delta > INT32_MAX) continue;
            DWORD prot = 0;
            if (!VirtualProtect(site, g_dh[i].len, PAGE_EXECUTE_READWRITE, &prot)) continue;
            site[0] = 0xE9;
            *(volatile int32_t*)(site + 1) = (int32_t)delta;
            for (int k = 5; k < g_dh[i].len; ++k) site[k] = 0x90;
            FlushInstructionCache(GetCurrentProcess(), site, g_dh[i].len);
            DWORD ignored = 0; VirtualProtect(site, g_dh[i].len, prot, &ignored);
            InterlockedOr(&g_dh_mask, 1L << i);
            changed = true;
        }
        dmg_resume_threads(th, n);
        if (g_dh_mask & 7) break;
        if (!changed) Sleep(1);
    }
    if (g_dh_mask & 7) {
        log_line("damage-kill: HP setter hooks installed mask=0x%lX (main=1 alt=2 core=4 base3=8 player=16)", (unsigned long)g_dh_mask);
        return true;
    }
    log_line("damage-kill: hook install failed (mask=0x%lX)", (unsigned long)g_dh_mask);
    return false;
}

static void load_damage_config(void) {
    LONG v = (LONG)GetPrivateProfileIntW(L"Damage", L"Multiplier", 100, g_ini_path);
    if (v < 2 || v > 1000000) v = 100;
    LONG old = InterlockedExchange(&g_dmg_multiplier, v);
    if (old != v) log_line("damage config: [Damage] Multiplier=%ld", v);
}
static void damage_toggle(void) {
    LONG now = !g_dmg_enabled;
    if (now) {
        load_damage_config();
        if (!damage_hooks_ensure()) {
            log_line("damage-kill ENABLE failed: no HP setter hook available");
            MessageBeep(MB_ICONHAND);
            return;
        }
        InterlockedExchange(&g_dmg_logged, 0);
        InterlockedExchange(&g_dmg_boost_total, 0);
        InterlockedExchange(&g_dmg_enabled, 1);
        log_line("ENABLED: DAMAGE-KILL (伤害秒杀) real-hit HP loss x%ld; normal hit/death/raid flow", g_dmg_multiplier);
        MessageBeep(MB_OK);
    } else {
        InterlockedExchange(&g_dmg_enabled, 0);
        log_line("DISABLED: DAMAGE-KILL (伤害秒杀)");
        MessageBeep(MB_ICONASTERISK);
    }
}

// ---- transparency + invincibility ----------------------------------------------
static uint64_t g_ghost_next_tick;
static bool call_ghost(uint64_t player, uint32_t on) {
    if (!player) return false;
    typedef void (__fastcall *GhostFn)(void*, uint32_t, uint32_t, uint32_t, int64_t);
    __try { ((GhostFn)(g_base + R_GHOST_CALL))((void*)(uintptr_t)player, 1, on, 1, -1); return true; }
    __except (EXCEPTION_EXECUTE_HANDLER) { return false; }
}
static void ghost_game_tick(uint64_t player) {
    LONG req = InterlockedExchange(&g_ghost_toggle_req, 0);
    if (req == 1) {
        bool ok = call_ghost(player, 1);
        InterlockedExchange(&g_ghost_enabled, ok ? 1 : 0);
        g_ghost_next_tick = GetTickCount64() + 1500;
        log_line(ok ? "ENABLED: transparency + invincibility" : "ENABLE failed: no character or ghost call faulted");
        MessageBeep(ok ? MB_OK : MB_ICONHAND);
    } else if (req == 2) {
        call_ghost(player, 0);
        InterlockedExchange(&g_ghost_enabled, 0);
        log_line("DISABLED: transparency + invincibility");
        MessageBeep(MB_ICONASTERISK);
    }
    if (!g_ghost_enabled || !player) return;
    uint64_t now = GetTickCount64();
    if (now < g_ghost_next_tick) return;
    g_ghost_next_tick = now + 1500;
    if (!call_ghost(player, 1)) { log_line("ghost refresh failed; disabled"); InterlockedExchange(&g_ghost_enabled, 0); }
}

#include <vector>
#include "GameLink.h"
static void show_tip(const wchar_t* text, bool warn);
#include "ShopWindow.h"

// ---- game-thread tick dispatch -----------------------------------------------------
static void game_tick(void) {
    InterlockedExchange(&g_tick_pending, 0);
    uint64_t player = read_player();
    ghost_game_tick(player);
    shop_game_tick();
    if ((g_kill_enabled || g_knife_enabled) && player) kill_tick(player);
}
static void rapid_sniff_msg(UINT msg, WPARAM wp);
static bool ui_esc_wanted(void);
static void ui_esc_close(void);
static volatile LONG g_esc_down_swallowed;
static LRESULT CALLBACK tick_hook(int code, WPARAM wp, LPARAM lp) {
    if (code == HC_ACTION && wp == PM_REMOVE) {
        MSG* m = (MSG*)lp;
        if (m && (m->message == WM_KEYDOWN || m->message == WM_SYSKEYDOWN) && m->wParam == VK_ESCAPE) {
            if (ui_esc_wanted()) { InterlockedExchange(&g_esc_down_swallowed, 1); m->message = WM_NULL; ui_esc_close(); } // 面板/连发设置开着时 Esc 只关自己的界面，不触发游戏菜单
        } else if (m && (m->message == WM_KEYUP || m->message == WM_SYSKEYUP) && m->wParam == VK_ESCAPE) {
            if (InterlockedExchange(&g_esc_down_swallowed, 0)) m->message = WM_NULL;
        }
        if (m && m->message == g_tick_msg && g_tick_msg) { m->message = WM_NULL; game_tick(); }
    }
    return CallNextHookEx(nullptr, code, wp, lp);
}
static BOOL CALLBACK find_game_window(HWND hwnd, LPARAM lp) {
    DWORD pid = 0; GetWindowThreadProcessId(hwnd, &pid);
    if (pid != GetCurrentProcessId() || !IsWindowVisible(hwnd) || GetWindow(hwnd, GW_OWNER) || hwnd == g_gui_hwnd || (GetWindowLongW(hwnd, GWL_EXSTYLE) & WS_EX_TOOLWINDOW)) return TRUE;
    wchar_t title[64] = {}; GetWindowTextW(hwnd, title, 63);
    if (wcsstr(title, L"地下城与勇士")) { *(HWND*)lp = hwnd; return FALSE; }
    return TRUE;
}
static bool ensure_tick_hook(void) {
    if (g_tick_hook && g_game_hwnd && IsWindow(g_game_hwnd)) return true;
    HWND w = nullptr; EnumWindows(find_game_window, (LPARAM)&w);
    if (!w) return false;
    if (g_tick_hook) { UnhookWindowsHookEx(g_tick_hook); g_tick_hook = nullptr; }
    g_game_hwnd = w;
    g_game_thread = GetWindowThreadProcessId(w, nullptr);
    g_tick_hook = SetWindowsHookExW(WH_GETMESSAGE, tick_hook, g_module, g_game_thread);
    if (g_tick_hook) log_line("game-thread tick installed (window thread %lu)", (unsigned long)g_game_thread);
    else log_line("tick hook failed err=%lu; falling back to helper-thread calls", (unsigned long)GetLastError());
    return g_tick_hook != nullptr;
}
static void request_game_tick(void) {
    if (ensure_tick_hook()) {
        if (!InterlockedExchange(&g_tick_pending, 1)) PostMessageW(g_game_hwnd, g_tick_msg, 0, 0);
    } else {
        game_tick(); // fallback (v12 behaviour)
    }
}

// ---- skill no-cooldown -----------------------------------------------------------
static void dump_code_once(void) {
    wchar_t path[MAX_PATH * 2]; swprintf_s(path, L"%ls\\dnfdebug-code-%X.bin", g_dir, R_NOCD_SITE - 0x1000);
    if (GetFileAttributesW(path) != INVALID_FILE_ATTRIBUTES) return;
    static uint8_t buf[0x2000];
    __try { memcpy(buf, g_base + R_NOCD_SITE - 0x1000, sizeof(buf)); } __except (EXCEPTION_EXECUTE_HANDLER) { return; }
    HANDLE h = CreateFileW(path, GENERIC_WRITE, 0, nullptr, CREATE_NEW, FILE_ATTRIBUTE_NORMAL, nullptr);
    if (h == INVALID_HANDLE_VALUE) return;
    DWORD w; WriteFile(h, buf, sizeof(buf), &w, nullptr); CloseHandle(h);
    log_line("code dump written for no-CD analysis: %s", to_utf8(path));
}
// The site is the final gate of the skill-use routine:
//     test bl, bl            ; bl = every usability check passed (cooldown, MP, state...)
//     je   skip_execution    ; 0F 84 34 0B 00 00
//     ...execute the skill...
// v12 turned JE into JNO, which ALWAYS jumps (OF=0 after TEST), i.e. it always skipped
// execution: that is why "no-CD" misbehaved. v13 NOPs the JE so the execution block
// always runs; turning it off restores the original 6 bytes (also repairs a v12 JNO).
static const uint8_t NOCD_ORIG[6] = { 0x0F, 0x84, 0x34, 0x0B, 0x00, 0x00 };
static const uint8_t NOCD_V12[6] = { 0x0F, 0x81, 0x34, 0x0B, 0x00, 0x00 };
static const uint8_t NOCD_NOP[6] = { 0x90, 0x90, 0x90, 0x90, 0x90, 0x90 };
static bool nocd_apply(bool on) {
    uint8_t* site = g_base + R_NOCD_SITE;
    uint8_t cur[6];
    __try { memcpy(cur, site, 6); } __except (EXCEPTION_EXECUTE_HANDLER) { return false; }
    const uint8_t* want = on ? NOCD_NOP : NOCD_ORIG;
    if (!memcmp(cur, want, 6)) return true;
    if (memcmp(cur, NOCD_ORIG, 6) && memcmp(cur, NOCD_NOP, 6) && memcmp(cur, NOCD_V12, 6)) {
        log_line("no-CD: unexpected bytes at +0x%X: %02X %02X %02X %02X %02X %02X; refusing", R_NOCD_SITE,
            cur[0], cur[1], cur[2], cur[3], cur[4], cur[5]);
        return false;
    }
    DWORD old_protect = 0;
    if (!VirtualProtect(site, 6, PAGE_EXECUTE_READWRITE, &old_protect)) { log_line("no-CD VirtualProtect err=%lu", GetLastError()); return false; }
    // Head becomes "jmp short +4" (skips the 4-byte tail) while the tail is rewritten,
    // so the game thread never executes a half-written instruction.
    *(volatile uint16_t*)site = 0x04EB;
    FlushInstructionCache(GetCurrentProcess(), site, 6);
    memcpy(site + 2, (on ? NOCD_NOP : NOCD_ORIG) + 2, 4);
    FlushInstructionCache(GetCurrentProcess(), site, 6);
    *(volatile uint16_t*)site = on ? 0x9090 : 0x840F;
    FlushInstructionCache(GetCurrentProcess(), site, 6);
    DWORD ignored = 0; VirtualProtect(site, 6, old_protect, &ignored);
    return !memcmp(site, want, 6);
}
static void nocd_toggle(void) {
    LONG now = !g_nocd_enabled;
    bool ok = nocd_apply(now != 0);
    if (ok) InterlockedExchange(&g_nocd_enabled, now);
    log_line(ok ? (now ? "ENABLED: skill no-cooldown" : "DISABLED: skill no-cooldown") : "no-CD toggle failed");
    MessageBeep(ok ? (now ? MB_OK : MB_ICONASTERISK) : MB_ICONHAND);
}

// ---- four base stats (力量/智力/体力/精神) ----------------------------------------
// Offsets are not hard-coded: they come from dnfdebug.ini [Stats] *Offset (hex, in the
// player object). dnfdebug-attrdump.flag writes every decodable encrypted
// attribute of the player to dnfdebug-attrs-<pid>.txt so the offsets can be matched
// against the in-game character panel, then filled into the ini (no rebuild needed).
static const wchar_t* const g_stat_keys[4] = { L"Str", L"Int", L"Vit", L"Spr" };
static const char* const g_stat_names[4] = { "str", "int", "vit", "spr" };
// Each stat may list several fields: "StrOffset=3290,2330,2AE0". The first is the
// displayed (final) value and is pinned to the target; the others are base copies the
// client recomputes the final value from. They are written as target - (orig_final -
// orig_base) so a client recompute lands on the target too (no flicker).
static const int MAX_STAT_COPIES = 4;
static uint32_t g_stat_off[4][MAX_STAT_COPIES]; // 0 = unused
static int g_stat_n[4];
static int64_t g_stat_target[4];        // 0 = leave untouched
static bool g_stat_float;               // false = int32, true = float
static uint32_t g_stat_orig[4][MAX_STAT_COPIES];
static bool g_stat_have_orig;
static uint64_t g_stat_player;
static volatile LONG g_stats_enabled, g_toggle_stats, g_toggle_attrdump;
static wchar_t g_stats_flag[MAX_PATH * 2], g_attrdump_flag[MAX_PATH * 2];

static void load_stats_config(void) {
    wchar_t buf[128];
    for (int i = 0; i < 4; ++i) {
        g_stat_target[i] = GetPrivateProfileIntW(L"Stats", g_stat_keys[i], 9999, g_ini_path);
        wchar_t key[32]; swprintf_s(key, L"%lsOffset", g_stat_keys[i]);
        GetPrivateProfileStringW(L"Stats", key, L"", buf, 127, g_ini_path);
        g_stat_n[i] = 0;
        for (wchar_t* q = buf; *q && g_stat_n[i] < MAX_STAT_COPIES;) {
            wchar_t* end = nullptr; unsigned long v = wcstoul(q, &end, 16);
            if (end == q) { ++q; continue; }
            if (v >= 0x100 && v <= 0x10000 && !(v & 7)) g_stat_off[i][g_stat_n[i]++] = (uint32_t)v;
            q = end;
        }
    }
    GetPrivateProfileStringW(L"Stats", L"Type", L"int", buf, 63, g_ini_path);
    g_stat_float = _wcsicmp(buf, L"float") == 0;
    log_line("stats config: str=%lld(%d fields) int=%lld(%d) vit=%lld(%d) spr=%lld(%d) type=%s",
        g_stat_target[0], g_stat_n[0], g_stat_target[1], g_stat_n[1], g_stat_target[2], g_stat_n[2],
        g_stat_target[3], g_stat_n[3], g_stat_float ? "float" : "int");
}
static uint32_t stat_bits(int64_t v) {
    if (g_stat_float) { float f = (float)v; uint32_t b; memcpy(&b, &f, 4); return b; }
    return (uint32_t)(int32_t)v;
}
static bool stats_configured(void) {
    for (int i = 0; i < 4; ++i) if (g_stat_n[i] && g_stat_target[i] > 0) return true;
    return false;
}
static void attr_dump(void) {
    uint64_t p = read_player();
    if (!p) { log_line("attr dump: no character yet"); MessageBeep(MB_ICONHAND); return; }
    wchar_t path[MAX_PATH * 2]; swprintf_s(path, L"%ls\\dnfdebug-attrs-%lu.txt", g_dir, (unsigned long)GetCurrentProcessId());
    HANDLE h = CreateFileW(path, FILE_APPEND_DATA, FILE_SHARE_READ, nullptr, OPEN_ALWAYS, FILE_ATTRIBUTE_NORMAL, nullptr);
    if (h == INVALID_HANDLE_VALUE) return;
    char line[160]; DWORD w; unsigned n = 0;
    SYSTEMTIME t; GetLocalTime(&t);
    int len = snprintf(line, sizeof(line), "==== %02u:%02u:%02u player=0x%llX ====\r\n", t.wHour, t.wMinute, t.wSecond, (unsigned long long)p);
    WriteFile(h, line, len, &w, nullptr);
    for (uint32_t off = 0x100; off < 0x8000; off += 8) {
        uint32_t v;
        if (!attr_decode(p + off, &v)) continue;
        float f; memcpy(&f, &v, 4);
        len = snprintf(line, sizeof(line), "+0x%04X int=%d float=%g\r\n", off, (int32_t)v, isfinite(f) ? f : 0.0f);
        WriteFile(h, line, len, &w, nullptr); ++n;
    }
    CloseHandle(h);
    log_line("attr dump: %u encrypted fields -> %s", n, to_utf8(path));
    MessageBeep(MB_OK);
}
static void stats_restore(uint64_t player) {
    if (!g_stat_have_orig || !player || player != g_stat_player) return;
    for (int i = 0; i < 4; ++i)
        if (g_stat_target[i] > 0)
            for (int j = 0; j < g_stat_n[i]; ++j) attr_encode(player + g_stat_off[i][j], g_stat_orig[i][j]);
}
static void stats_toggle(void) {
    AcquireSRWLockExclusive(&g_speed_lock);
    if (!g_stats_enabled) {
        load_stats_config();
        if (!stats_configured()) {
            log_line("stats ON skipped: fill [Stats] StrOffset/IntOffset/VitOffset/SprOffset in dnfdebug.ini (see attr dump)");
            MessageBeep(MB_ICONHAND);
        } else {
            g_stat_have_orig = false; g_stat_player = 0; InterlockedExchange(&g_stats_enabled, 1);
            log_line("ENABLED: stats override"); MessageBeep(MB_OK);
        }
    } else {
        InterlockedExchange(&g_stats_enabled, 0);
        stats_restore(read_player()); g_stat_have_orig = false;
        log_line("DISABLED: stats override (originals restored)"); MessageBeep(MB_ICONASTERISK);
    }
    ReleaseSRWLockExclusive(&g_speed_lock);
}
static int64_t stat_value(uint32_t bits) {
    if (g_stat_float) { float f; memcpy(&f, &bits, 4); return (int64_t)f; }
    return (int32_t)bits;
}
// called from the guard thread with g_speed_lock held
static void stats_guard(uint64_t player) {
    if (!g_stats_enabled) return;
    if (player != g_stat_player) { g_stat_player = player; g_stat_have_orig = false; }
    if (!g_stat_have_orig) {
        for (int i = 0; i < 4; ++i)
            if (g_stat_target[i] > 0)
                for (int j = 0; j < g_stat_n[i]; ++j)
                    if (!attr_decode(player + g_stat_off[i][j], &g_stat_orig[i][j])) return;
        g_stat_have_orig = true;
        log_line("stats baseline (displayed) str=%lld int=%lld vit=%lld spr=%lld",
            stat_value(g_stat_orig[0][0]), stat_value(g_stat_orig[1][0]), stat_value(g_stat_orig[2][0]), stat_value(g_stat_orig[3][0]));
    }
    for (int i = 0; i < 4; ++i) {
        if (!g_stat_n[i] || g_stat_target[i] <= 0) continue;
        int64_t final0 = stat_value(g_stat_orig[i][0]);
        for (int j = 0; j < g_stat_n[i]; ++j) {
            int64_t v = j == 0 ? g_stat_target[i] : g_stat_target[i] - (final0 - stat_value(g_stat_orig[i][j]));
            if (v < 1) v = 1;
            uint32_t cur, want = stat_bits(v);
            if (attr_decode(player + g_stat_off[i][j], &cur) && cur != want) attr_encode(player + g_stat_off[i][j], want);
        }
    }
}

// ---- speed (unchanged logic; guard thread only does 3 decodes per pass) --------
static const char* const DEFAULT_INI =
    "; DNF100 DnfDebug settings. Speed: 1.0 = 100%, 0 = leave this stat untouched.\r\n"
    "; Edit while the game is running and save; it reloads within a second.\r\n"
    "[Speed]\r\nAttack=2.0\r\nCast=2.0\r\nMove=2.0\r\n"
    "\r\n; Stats: target values, 0 = leave untouched. *Offset = hex field offset in the player\r\n"
    "; object (fill after dnfdebug-attrdump.flag). Type = int or float.\r\n"
    "[Stats]\r\nStr=9999\r\nInt=9999\r\nVit=9999\r\nSpr=9999\r\nStrOffset=3290,2330,2AE0\r\nIntOffset=32B0,2350,2B00\r\nVitOffset=32A0,2340,2AF0\r\nSprOffset=32C0,2360,2B10\r\nType=int\r\n"
    "\r\n; Damage-kill [F10]: multiplies the HP loss of every REAL hit on a hostile\r\n"
    "; monster by this value (2..1000000). 100 = the QuickTest110-style 100x boost.\r\n"
    "[Damage]\r\nMultiplier=100\r\n";
static void ensure_default_ini(void) {
    HANDLE h = CreateFileW(g_ini_path, GENERIC_WRITE, 0, nullptr, CREATE_NEW, FILE_ATTRIBUTE_NORMAL, nullptr);
    if (h != INVALID_HANDLE_VALUE) { DWORD w = 0; WriteFile(h, DEFAULT_INI, (DWORD)strlen(DEFAULT_INI), &w, nullptr); CloseHandle(h); }
}
static double parse_speed_value(const wchar_t* text, double fallback) {
    if (!text || !*text) return fallback;
    wchar_t* end = nullptr; double v = wcstod(text, &end);
    if (end == text || !isfinite(v)) return fallback;
    return v <= 0.0 ? 0.0 : v > 100.0 ? 100.0 : v;
}
static void remember_cfg_timestamp(void) {
    WIN32_FILE_ATTRIBUTE_DATA fad{};
    if (GetFileAttributesExW(g_ini_path, GetFileExInfoStandard, &fad)) {
        g_cfg_write_time = fad.ftLastWriteTime; g_cfg_size = ((uint64_t)fad.nFileSizeHigh << 32) | fad.nFileSizeLow;
    }
}
static bool cfg_timestamp_changed(void) {
    WIN32_FILE_ATTRIBUTE_DATA fad{};
    if (!GetFileAttributesExW(g_ini_path, GetFileExInfoStandard, &fad)) return false;
    uint64_t size = ((uint64_t)fad.nFileSizeHigh << 32) | fad.nFileSizeLow;
    return size != g_cfg_size || CompareFileTime(&fad.ftLastWriteTime, &g_cfg_write_time) != 0;
}
static void load_speed_config(void) {
    for (int i = 0; i < 3; ++i) {
        wchar_t buf[64] = {};
        GetPrivateProfileStringW(L"Speed", g_speed_keys[i], L"2.0", buf, 63, g_ini_path);
        g_cfg.target[i] = parse_speed_value(buf, 2.0);
    }
    remember_cfg_timestamp(); g_cfg_loaded = true;
    log_line("speed config: attack=%.3g cast=%.3g move=%.3g (0=keep original)", g_cfg.target[0], g_cfg.target[1], g_cfg.target[2]);
}
static bool apply_speed_targets(uint64_t player, bool restore_unconfigured) {
    bool ok = true;
    for (int i = 0; i < 3; ++i) {
        if (g_cfg.target[i] > 0.0) { float v = (float)g_cfg.target[i]; uint32_t b; memcpy(&b, &v, 4); ok &= attr_encode(player + g_speed_offsets[i], b); }
        else if (restore_unconfigured && g_have_orig) { uint32_t b; memcpy(&b, &g_orig_speed[i], 4); ok &= attr_encode(player + g_speed_offsets[i], b); }
    }
    return ok;
}
static void speed_restore_and_stop(void) {
    uint64_t player = read_player();
    if (g_have_orig && player && player == g_speed_player) {
        bool ok = true;
        for (int i = 0; i < 3; ++i) { uint32_t b; memcpy(&b, &g_orig_speed[i], 4); ok &= attr_encode(player + g_speed_offsets[i], b); }
        log_line("speed OFF: restore %s", ok ? "ok" : "partly failed");
    } else log_line("speed OFF");
    g_have_orig = false; g_speed_player = 0;
}
static void speed_toggle(void) {
    AcquireSRWLockExclusive(&g_speed_lock);
    if (!g_speed_enabled) {
        load_speed_config();
        if (g_cfg.target[0] <= 0 && g_cfg.target[1] <= 0 && g_cfg.target[2] <= 0) {
            log_line("speed ON skipped: all [Speed] values are 0"); MessageBeep(MB_ICONHAND);
        } else {
            g_have_orig = false; g_speed_player = 0; InterlockedExchange(&g_speed_enabled, 1);
            log_line("ENABLED: speed override"); MessageBeep(MB_OK);
        }
    } else {
        InterlockedExchange(&g_speed_enabled, 0); speed_restore_and_stop(); MessageBeep(MB_ICONASTERISK);
    }
    ReleaseSRWLockExclusive(&g_speed_lock);
}
static void reload_speed_config(void) {
    AcquireSRWLockExclusive(&g_speed_lock);
    load_speed_config();
    load_stats_config();
    load_damage_config();
    uint64_t p = read_player();
    if (g_speed_enabled && p) apply_speed_targets(p, true);
    ReleaseSRWLockExclusive(&g_speed_lock);
}
// The client recomputes these fields during play; keep them pinned. Idle when off.
static DWORD WINAPI speed_guard_worker(void*) {
    while (!g_stop) {
        if (!g_speed_enabled && !g_stats_enabled) { Sleep(100); continue; }
        Sleep(5);
        uint64_t player = read_player(); if (!player) continue;
        AcquireSRWLockExclusive(&g_speed_lock);
        stats_guard(player);
        if (g_speed_enabled) {
            if (player != g_speed_player) { g_speed_player = player; g_have_orig = false; }
            if (!g_have_orig) {
                bool cap = true;
                for (int i = 0; i < 3; ++i) cap &= read_speed(player, i, &g_orig_speed[i]);
                if (cap) {
                    g_have_orig = true;
                    log_line("speed baseline attack=%.4g cast=%.4g move=%.4g", g_orig_speed[0], g_orig_speed[1], g_orig_speed[2]);
                    apply_speed_targets(player, false);
                }
            } else {
                for (int i = 0; i < 3; ++i) {
                    if (g_cfg.target[i] <= 0.0) continue;
                    float cur = 0.0f, want = (float)g_cfg.target[i];
                    if (read_speed(player, i, &cur) && fabsf(cur - want) > fabsf(want) * 0.0005f + 1e-6f) {
                        uint32_t b; memcpy(&b, &want, 4); attr_encode(player + g_speed_offsets[i], b);
                    }
                }
            }
        }
        ReleaseSRWLockExclusive(&g_speed_lock);
    }
    return 0;
}

#include "Skin.h"
#include "Tip.h"
#include "Panel.h"
static bool ui_esc_wanted(void) { return ui::opened || g_rapid_window_open; }
// 辅助程序在线时由 rapid_poll_shared 关闭窗口；秒杀 DLL 没有辅助程序，内辅的也可能缺失，这时在这里关。
static void ui_esc_close(void) {
    if (g_raw_ready) return;
    PostMessageW(g_rapid_window_open ? ui::g_rapid_hwnd : g_gui_hwnd, WM_CLOSE, 0, 0);
}

// ---- 按键连发引擎：物理键由低级键盘钩子跟踪，合成事件带 LLKHF_INJECTED 被忽略 ----
#ifndef GCS_COMPSTR
#define GCS_COMPSTR 0x0008
#endif
typedef void* RapidHimc;
typedef RapidHimc (WINAPI* RapidImmGetContext)(HWND);
typedef LONG (WINAPI* RapidImmGetCompositionStringW)(RapidHimc, DWORD, LPVOID, DWORD);
typedef BOOL (WINAPI* RapidImmReleaseContext)(HWND, RapidHimc);
static RapidImmGetContext p_imm_get_context;
static RapidImmGetCompositionStringW p_imm_get_comp;
static RapidImmReleaseContext p_imm_release;
struct SynthTok { DWORD tick; unsigned char vk; unsigned char down; };
static SynthTok g_tok[128];
static int g_tok_head, g_tok_tail;
static SRWLOCK g_tok_lock = SRWLOCK_INIT;

static bool rapid_is_synth_echo(unsigned vk, bool down) {
    DWORD now = GetTickCount();
    bool echo = false;
    AcquireSRWLockExclusive(&g_tok_lock);
    while (g_tok_head != g_tok_tail) {
        const SynthTok& t = g_tok[g_tok_head & 127];
        if ((DWORD)(now - t.tick) > 100) { ++g_tok_head; continue; }
        if (t.vk == vk && t.down == (unsigned char)(down ? 1 : 0)) { ++g_tok_head; echo = true; }
        break;
    }
    ReleaseSRWLockExclusive(&g_tok_lock);
    return echo;
}

static void rapid_sniff_msg(UINT msg, WPARAM wp) {
    if (msg != WM_KEYDOWN && msg != WM_SYSKEYDOWN && msg != WM_KEYUP && msg != WM_SYSKEYUP) return;
    unsigned vk = (unsigned)wp;
    if (vk >= 256) return;
    bool down = (msg == WM_KEYDOWN || msg == WM_SYSKEYDOWN);
    if (rapid_is_synth_echo(vk, down)) return;
    InterlockedExchange(&g_phys[vk], down ? 1 : 0);
    if (down && g_game_hwnd && GetForegroundWindow() == g_game_hwnd) {
        if (vk == VK_RETURN) InterlockedExchange(&g_chat_suspend, g_chat_suspend ? 0 : 1);
        else if (vk == VK_ESCAPE) {
            if (g_chat_suspend) InterlockedExchange(&g_chat_suspend, 0);
        }
    }
}
#pragma pack(push, 1)
struct RapidShared {
    volatile LONG magic;
    volatile LONG seq;
    volatile LONG heartbeat;
    volatile LONG state[256];
    volatile LONG events[256];
};
#pragma pack(pop)
static const LONG RAPID_SHARED_MAGIC = 0x52494431;
static RapidShared* g_rapid_shared;
static HANDLE g_rapid_map;
static LONG g_rapid_seq_seen;

// 每个客户端各用一个辅助程序和一块共享内存，多开时互不影响。
static HANDLE rapid_open_map(void) {
    wchar_t name[64]; swprintf_s(name, L"Local\\DNF100RapidInputV1-%lu", (unsigned long)GetCurrentProcessId());
    return OpenFileMappingW(FILE_MAP_READ, FALSE, name);
}
static void rapid_install_helper(void) {
    static bool tried; if (tried) return; tried = true;
    HANDLE map = rapid_open_map();
    if (!map) {
        wchar_t exe[MAX_PATH * 2];
        swprintf_s(exe, L"%ls\\RapidInputHelper.exe", g_dir);
        if (GetFileAttributesW(exe) != INVALID_FILE_ATTRIBUTES) {
            wchar_t cmd[MAX_PATH * 2 + 64];
            swprintf_s(cmd, L"\"%ls\" --parent %lu", exe, (unsigned long)GetCurrentProcessId());
            STARTUPINFOW si{}; si.cb = sizeof(si);
            PROCESS_INFORMATION pi{};
            if (CreateProcessW(exe, cmd, nullptr, nullptr, FALSE, CREATE_NO_WINDOW, nullptr, g_dir, &si, &pi)) {
                CloseHandle(pi.hThread); CloseHandle(pi.hProcess);
                log_line("rapid helper launched: %ls", exe);
            } else {
                log_line("rapid helper launch FAILED err=%lu", (unsigned long)GetLastError());
            }
        } else {
            log_line("rapid helper missing: %ls", exe);
        }
        map = rapid_open_map();
    }
    if (map) {
        g_rapid_map = map;
        g_rapid_shared = (RapidShared*)MapViewOfFile(map, FILE_MAP_READ, 0, 0, sizeof(RapidShared));
    }
    log_line("rapid shared input %s", g_rapid_shared ? "mapped" : "not ready yet");
}
static void rapid_poll_shared(void) {
    if (!g_rapid_shared) {
        static DWORD last_try;
        DWORD now = GetTickCount();
        if (!last_try || now - last_try >= 500) {
            last_try = now;
            HANDLE map = rapid_open_map();
            if (map) {
                g_rapid_map = map;
                g_rapid_shared = (RapidShared*)MapViewOfFile(map, FILE_MAP_READ, 0, 0, sizeof(RapidShared));
            }
        }
        if (!g_rapid_shared) return;
    }
    if (g_rapid_shared->magic != RAPID_SHARED_MAGIC) return;
    InterlockedExchange(&g_raw_ready, 1);
    LONG cur = g_rapid_shared->seq;
    if (g_rapid_seq_seen == 0) { g_rapid_seq_seen = cur; return; }
    LONG n = cur - g_rapid_seq_seen;
    if (n <= 0) return;
    if (n > 256) n = 256;
    for (LONG k = 0; k < n; ++k) {
        LONG s = cur - n + k + 1;
        LONG ev = g_rapid_shared->events[(s - 1) & 255];
        unsigned vk = (unsigned)(ev & 0xff);
        bool down = (ev & 0x100) != 0;
        if (rapid_is_synth_echo(vk, down)) continue;
        InterlockedExchange(&g_phys[vk], down ? 1 : 0);
        if (down && g_game_hwnd && GetForegroundWindow() == g_game_hwnd) {
            if (vk == VK_RETURN) InterlockedExchange(&g_chat_suspend, g_chat_suspend ? 0 : 1);
            else if (vk == VK_ESCAPE) {
                if (g_chat_suspend) InterlockedExchange(&g_chat_suspend, 0);
                else if (g_rapid_window_open) PostMessageW(ui::g_rapid_hwnd, WM_CLOSE, 0, 0); // Esc 关闭连发设置窗口
                else if (ui::opened) PostMessageW(g_gui_hwnd, WM_CLOSE, 0, 0);            // Esc 关闭内辅面板
            }
        }
    }
    g_rapid_seq_seen = cur;
}
static bool rapid_ext_key(int vk) {
    switch (vk) {
    case VK_LEFT: case VK_RIGHT: case VK_UP: case VK_DOWN: case VK_PRIOR: case VK_NEXT:
    case VK_HOME: case VK_END: case VK_INSERT: case VK_DELETE: case VK_DIVIDE: case VK_NUMLOCK:
        return true;
    }
    return false;
}
static void rapid_send_key(int vk, bool down) {
    AcquireSRWLockExclusive(&g_tok_lock);
    SynthTok& t = g_tok[g_tok_tail & 127];
    t.tick = GetTickCount(); t.vk = (unsigned char)vk; t.down = down ? 1 : 0;
    ++g_tok_tail;
    ReleaseSRWLockExclusive(&g_tok_lock);
    INPUT in{}; in.type = INPUT_KEYBOARD;
    in.ki.wVk = (WORD)vk;
    in.ki.wScan = (WORD)MapVirtualKeyW((UINT)vk, MAPVK_VK_TO_VSC);
    DWORD f = down ? 0 : KEYEVENTF_KEYUP;
    if (in.ki.wScan && rapid_ext_key(vk)) f |= KEYEVENTF_EXTENDEDKEY;
    in.ki.dwFlags = f;
    SendInput(1, &in, sizeof(in));
}
// ---- 游戏内界面：只要不是常驻 HUD 的窗口开着，就暂停连发（商店/数量框/拍卖行/搜索框/弹窗等）----
static const uint32_t RAPID_UI_ALLOW_IDS[] = { 3, 800 };               // 始终常驻的 HUD 窗口，不拦截连发
static const uint32_t RAPID_UI_FAST_IDS[] = { 325, 722, 1377, 1787, 1864 }; // 已知输入界面：每个 tick 立即检查
static uint32_t g_rapid_scan_block;                                     // 100ms 全量扫描得到的新增窗口
static bool rapid_ui_allowed(uint32_t id) { for (uint32_t a : RAPID_UI_ALLOW_IDS) if (a == id) return true; return false; }
static uint32_t rapid_ui_fast(void) {
    if (!g_shop.state) shop_locate();
    if (g_shop.state <= 0 || !g_shop.ui || !g_shop.is_open) return 0;
    __try {
        void* ui = *g_shop.ui;
        if (!ui) return 0;
        for (uint32_t id : RAPID_UI_FAST_IDS) if (g_shop.is_open(ui, id)) return id;
    } __except (EXCEPTION_EXECUTE_HANDLER) {}
    return 0;
}
// 兜底：每 100ms 枚举 1..6000 号窗口，只要出现非常驻 HUD 的窗口就暂停连发（商店/上架等已登记窗口）。
static void rapid_ui_scan(void) {
    if (!g_shop.state) shop_locate();
    if (g_shop.state <= 0 || !g_shop.ui || !g_shop.is_open) return;
    static DWORD next; DWORD now = GetTickCount();
    if ((int)(now - next) < 0) return;
    next = now + 100;
    uint32_t block = 0;
    __try {
        void* ui = *g_shop.ui;
        if (!ui) return;
        for (uint32_t id = 1; id <= 6000; ++id) {
            if (!g_shop.is_open(ui, id)) continue;
            if (!block && !rapid_ui_allowed(id)) block = id;
        }
    } __except (EXCEPTION_EXECUTE_HANDLER) { return; }
    g_rapid_scan_block = block;
}
static volatile LONG g_rapid_ime_comp; // 输入法正在组合（文本框里打拼音/候选）时暂停连发
struct KRange { uint64_t lo, hi; };
static KRange g_kr[4096];
static int g_krn;
static bool k_range_ok(uint64_t v, uint64_t need) {
    int lo = 0, hi = g_krn - 1;
    while (lo <= hi) {
        int mid = (lo + hi) >> 1;
        if (v < g_kr[mid].lo) hi = mid - 1;
        else if (v >= g_kr[mid].hi) lo = mid + 1;
        else return v + need <= g_kr[mid].hi;
    }
    return false;
}
// ---- 文本框激活检测 ----
// 在游戏数据区里找到键盘对象：对象 +0x115 起是 256 字节 DirectInput 按键表（0x00/0x80，按扫描码索引），
// 对象 +0xE37 是“文本输入框激活”（exclusive text input）标志，相当于 90 版键盘对象的 +0x1310。
// 搜索栏、聊天、邮箱、数量框聚焦时该字节为 1，退出输入框为 0。
static uint64_t g_kbd_obj;
static DWORD g_kbd_try_tick;
static uint64_t rapid_locate_keyboard(void) {
    if (g_kbd_obj) return g_kbd_obj;
    DWORD now = GetTickCount();
    if (g_kbd_try_tick && (int)(now - g_kbd_try_tick) < 800) return 0;
    unsigned sc = 0;
    for (int vk = 8; vk < 255; ++vk) if (g_phys[vk]) { sc = (unsigned)MapVirtualKeyW((UINT)vk, MAPVK_VK_TO_VSC); if (sc) break; }
    if (!sc) return 0;
    g_kbd_try_tick = now;
    g_krn = 0;
    uint64_t a = 0x10000;
    while (a < 0x7FFFFFFF0000ull && g_krn < 4096) {
        MEMORY_BASIC_INFORMATION m;
        if (!VirtualQuery((void*)(uintptr_t)a, &m, sizeof(m))) break;
        uint64_t b = (uint64_t)(uintptr_t)m.BaseAddress + m.RegionSize;
        if (m.State == MEM_COMMIT && (m.Protect & (PAGE_READWRITE | PAGE_WRITECOPY | PAGE_EXECUTE_READWRITE)) && !(m.Protect & PAGE_GUARD)) {
            g_kr[g_krn].lo = (uint64_t)(uintptr_t)m.BaseAddress; g_kr[g_krn].hi = b; ++g_krn;
        }
        if (b <= a) break;
        a = b;
    }
    static uint8_t buf[0xE40];
    uint8_t* p = g_base; MEMORY_BASIC_INFORMATION m;
    while (p < (uint8_t*)(uintptr_t)g_image_end && VirtualQuery(p, &m, sizeof(m))) {
        uint8_t* next = (uint8_t*)m.BaseAddress + m.RegionSize;
        bool writable = m.State == MEM_COMMIT && (m.Protect & (PAGE_READWRITE | PAGE_WRITECOPY | PAGE_EXECUTE_READWRITE)) && !(m.Protect & PAGE_GUARD);
        if (writable) {
            uint64_t* q = (uint64_t*)m.BaseAddress;
            uint64_t* qe = (uint64_t*)next;
            for (; q < qe; ++q) {
                uint64_t v;
                __try { v = *q; } __except (EXCEPTION_EXECUTE_HANDLER) { break; }
                if (!v || (v & 7) || v < 0x10000) continue;
                if (!k_range_ok(v, sizeof(buf))) continue;
                bool copied = false;
                __try { memcpy(buf, (void*)(uintptr_t)v, sizeof(buf)); copied = true; } __except (EXCEPTION_EXECUTE_HANDLER) { copied = false; }
                if (!copied) continue;
                if (buf[0xE37] != 0) continue; // 城镇无输入框时该标志必须是 0，过滤掉长驻为 1 的对象
                const uint8_t* arr = buf + 0x115;
                int nz = 0; bool ok = true;
                for (int i = 0; i < 256; ++i) {
                    uint8_t b = arr[i];
                    if (!b) continue;
                    if (b != 0x80) { ok = false; break; }
                    if (++nz > 12) { ok = false; break; }
                }
                if (!ok || nz < 1 || arr[sc] != 0x80) continue;
                g_kbd_obj = v;
                log_line("text-input watch ready: kbdobj=0x%llX ptr_rva=+0x%llX nz=%d sc=%u", (unsigned long long)v,
                    (unsigned long long)((uint8_t*)q - g_base), nz, sc);
                return v;
            }
        }
        if (next <= p) break;
        p = next;
    }
    return 0;
}
static bool rapid_text_input_focus(void) {
    if (!g_kbd_obj) return false;
    uint8_t f = 0;
    __try { f = *(volatile uint8_t*)(g_kbd_obj + 0xE37); } __except (EXCEPTION_EXECUTE_HANDLER) { f = 0; }
    return f != 0;
}
// 输入法组合状态（拼音候选）轻量监视：comp=1 时暂停连发。
static void rapid_ime_watch(void) {
    static DWORD next; DWORD now = GetTickCount();
    if ((int)(now - next) < 0) return;
    next = now + 100;
    if (!p_imm_get_context) {
        HMODULE imm = GetModuleHandleW(L"imm32.dll"); if (!imm) imm = LoadLibraryW(L"imm32.dll");
        if (imm) {
            p_imm_get_context = (RapidImmGetContext)GetProcAddress(imm, "ImmGetContext");
            p_imm_get_comp = (RapidImmGetCompositionStringW)GetProcAddress(imm, "ImmGetCompositionStringW");
            p_imm_release = (RapidImmReleaseContext)GetProcAddress(imm, "ImmReleaseContext");
        }
    }
    int comp = 0;
    if (g_game_hwnd && p_imm_get_context && p_imm_get_comp && p_imm_release) {
        __try {
            RapidHimc h = p_imm_get_context(g_game_hwnd);
            if (h) { comp = p_imm_get_comp(h, GCS_COMPSTR, nullptr, 0) > 0 ? 1 : 0; p_imm_release(g_game_hwnd, h); }
        } __except (EXCEPTION_EXECUTE_HANDLER) { comp = 0; }
    }
    if (comp != g_rapid_ime_comp) InterlockedExchange(&g_rapid_ime_comp, comp);
}

static void rapid_tick(void) {
    unsigned char keys[256];
    AcquireSRWLockShared(&g_rapid_lock); memcpy(keys, g_rapid, sizeof(keys)); ReleaseSRWLockShared(&g_rapid_lock);
    rapid_poll_shared();
    // 辅助程序停了就收不到松开事件，按全部松开处理，避免一直连发。
    if (g_rapid_shared && (LONG)(GetTickCount() - (DWORD)g_rapid_shared->heartbeat) > 3000)
        for (int vk = 0; vk < 256; ++vk) InterlockedExchange(&g_phys[vk], 0);
    bool any = false;
    for (int vk = 8; vk < 255 && !any; ++vk) any = keys[vk] != 0;
    static DWORD next_at[256], release_at[256], hold_since[256];
    static bool synth_down[256], seen_up[256], was_firing[256];
    bool fg = game_foreground();
    bool op = ui::opened != 0;
    bool wo = g_rapid_window_open != 0;
    bool cs = g_chat_suspend != 0;
    bool ti = false;
    bool in_game = read_player() != 0;
    bool pause_ui = false;
    if (any && in_game && fg) { // 没启用任何键时不扫描内存和窗口
        rapid_ime_watch();
        if (!g_kbd_obj) rapid_locate_keyboard();
        static int last_tf = -1;
        bool tf = rapid_text_input_focus();
        if ((int)tf != last_tf) { last_tf = (int)tf; log_line("text input focus=%d -> rapid %s", (int)tf, tf ? "paused" : "resumed"); }
        rapid_ui_scan();
        uint32_t fast = rapid_ui_fast();
        uint32_t blocker = fast ? fast : g_rapid_scan_block;
        pause_ui = blocker != 0 || tf;
    }
    bool live = fg && !op && !wo && !cs && in_game && !pause_ui && !g_rapid_ime_comp;
    DWORD now = GetTickCount();
    for (int vk = 8; vk < 255; ++vk) {
        bool phys = g_raw_ready && (g_phys[vk] != 0);
        if (!phys) seen_up[vk] = true;
        bool firing = false;
        if (!keys[vk]) {
            if (synth_down[vk]) { rapid_send_key(vk, false); synth_down[vk] = false; }
            next_at[vk] = 0; hold_since[vk] = 0;
        } else if (!live || !phys) {
            if (synth_down[vk]) { rapid_send_key(vk, false); synth_down[vk] = false; }
            next_at[vk] = 0; hold_since[vk] = 0;
        } else if (!seen_up[vk]) {
            if (synth_down[vk]) { rapid_send_key(vk, false); synth_down[vk] = false; }
            next_at[vk] = 0;
        } else {
            if (!hold_since[vk]) { hold_since[vk] = now ? now : 1; was_firing[vk] = false; }
            if ((DWORD)(now - hold_since[vk]) > 60000 && !synth_down[vk]) {
                seen_up[vk] = false; next_at[vk] = 0; hold_since[vk] = 0;
            } else {
                firing = true;
                if (synth_down[vk]) {
                    if ((LONG)(now - release_at[vk]) >= 0) { rapid_send_key(vk, false); synth_down[vk] = false; }
                } else if (!next_at[vk]) {
                    next_at[vk] = now + 40;
                } else if ((LONG)(now - next_at[vk]) >= 0) {
                    rapid_send_key(vk, true);
                    synth_down[vk] = true; release_at[vk] = now + 20; next_at[vk] = now + 40;
                }
            }
        }
        was_firing[vk] = firing;
    }
}

// ---- input + housekeeping worker ----------------------------------------------------
static void request_ghost_toggle(void) { InterlockedExchange(&g_ghost_toggle_req, g_ghost_enabled ? 2 : 1); }
static DWORD WINAPI assist_worker(void*) { // 内辅只管按键和 ini
    remember_cfg_timestamp();
    log_line("ready " DNFDEBUG_VERSION " assist pid=%lu", (unsigned long)GetCurrentProcessId());
    for (uint64_t next = 0; !g_stop; Sleep(10)) {
        poll_hotkeys();
        rapid_tick();
        if (GetTickCount64() < next) continue;
        next = GetTickCount64() + 500;
        if (cfg_timestamp_changed()) { remember_cfg_timestamp(); load_hotkeys(); if (g_gui_hwnd) PostMessageW(g_gui_hwnd, UM_CONFIG, 0, 0); }
    }
    return 0;
}
static DWORD WINAPI worker(void*) {
    Sleep(800);
    ensure_default_ini();
    load_speed_config();
    load_damage_config();
    log_line("ready " DNFDEBUG_VERSION " pid=%lu base=%p; all features OFF", (unsigned long)GetCurrentProcessId(), g_base);
    Sleep(2000);
    dump_code_once();
    uint64_t next_files = 0, next_tick = 0;
    bool shown[A_COUNT] = {};
    while (!g_stop) {
        uint64_t now = GetTickCount64();
        poll_hotkeys();
        if (now >= next_files) {
            next_files = now + 500;
            if (consume_flag(g_kill_flag)) InterlockedExchange(&g_toggle_kill, 1);
            if (consume_flag(g_knife_flag)) InterlockedExchange(&g_toggle_knife, 1);
            if (consume_flag(g_dmg_flag)) InterlockedExchange(&g_toggle_dmg, 1);
            if (consume_flag(g_ghost_flag)) InterlockedExchange(&g_toggle_ghost, 1);
            if (consume_flag(g_speed_flag)) InterlockedExchange(&g_toggle_speed, 1);
            if (consume_flag(g_nocd_flag)) InterlockedExchange(&g_toggle_nocd, 1);
            if (consume_flag(g_reload_flag)) InterlockedExchange(&g_toggle_reload, 1);
            if (consume_flag(g_stats_flag)) InterlockedExchange(&g_toggle_stats, 1);
            if (consume_flag(g_attrdump_flag)) InterlockedExchange(&g_toggle_attrdump, 1);
            if (g_cfg_loaded && cfg_timestamp_changed()) { log_line("dnfdebug.ini changed on disk"); InterlockedExchange(&g_toggle_reload, 1); }
        }
        if (InterlockedExchange(&g_toggle_reload, 0)) { reload_speed_config(); load_hotkeys(); if (g_gui_hwnd) PostMessageW(g_gui_hwnd, UM_CONFIG, 0, 0); }
        if (InterlockedExchange(&g_toggle_kill, 0)) {
            LONG on = !g_kill_enabled; InterlockedExchange(&g_kill_enabled, on);
            if (on && InterlockedExchange(&g_knife_enabled, 0)) log_line("DISABLED: KNIFE-KILL (刀刀秒杀) [switched to KILL-ALL]");
            log_line(on ? "ENABLED: KILL-ALL (全怪秒杀) direct HP=0" : "DISABLED: KILL-ALL (全怪秒杀)");
            MessageBeep(on ? MB_OK : MB_ICONASTERISK);
        }
        if (InterlockedExchange(&g_toggle_knife, 0)) {
            LONG on = !g_knife_enabled; InterlockedExchange(&g_knife_enabled, on);
            if (on && InterlockedExchange(&g_kill_enabled, 0)) log_line("DISABLED: KILL-ALL (全怪秒杀) [switched to KNIFE-KILL]");
            log_line(on ? "ENABLED: KNIFE-KILL (刀刀秒杀) high HP -> 1 sticky; next real hit finishes" : "DISABLED: KNIFE-KILL (刀刀秒杀)");
            MessageBeep(on ? MB_OK : MB_ICONASTERISK);
        }
        if (InterlockedExchange(&g_toggle_dmg, 0)) damage_toggle();
        if (g_dmg_enabled) {
            static uint64_t next_dmg_report;
            if (now >= next_dmg_report) {
                next_dmg_report = now + 3000;
                LONG hits = InterlockedExchange(&g_dmg_boost_total, 0);
                if (hits) log_line("damage-kill: amplified %ld hit(s) in the last interval (x%ld)", hits, g_dmg_multiplier);
            }
        }
        if (InterlockedExchange(&g_toggle_ghost, 0)) { request_ghost_toggle(); next_tick = 0; }
        if (InterlockedExchange(&g_toggle_speed, 0)) speed_toggle();
        if (InterlockedExchange(&g_toggle_nocd, 0)) nocd_toggle();
        if (InterlockedExchange(&g_toggle_stats, 0)) stats_toggle();
        if (InterlockedExchange(&g_toggle_attrdump, 0)) attr_dump();

        for (int a = A_KILL; a <= A_STATS; ++a) {
            bool on = *feature_state(a) != 0;
            if (on != shown[a]) { shown[a] = on; show_tip((std::wstring(g_actions[a].label) + (on ? L" 已开启" : L" 已关闭")).c_str(), false); }
        }

        bool need_tick = g_kill_enabled || g_knife_enabled || g_ghost_enabled || g_ghost_toggle_req;
        if (need_tick && now >= next_tick) { next_tick = now + 60; request_game_tick(); }
        Sleep(20);
    }
    return 0;
}

// ---- start-up ----------------------------------------------------------------------
static DWORD start_internal(const Dnf100PluginHost* host) {
    if (host) g_host = host;
    if (InterlockedCompareExchange(&g_started, 1, 0)) return 0;
    g_base = (uint8_t*)GetModuleHandleW(nullptr);
    IMAGE_DOS_HEADER* dos = (IMAGE_DOS_HEADER*)g_base;
    if (!dos || dos->e_magic != IMAGE_DOS_SIGNATURE) return ERROR_BAD_EXE_FORMAT;
    IMAGE_NT_HEADERS64* nt = (IMAGE_NT_HEADERS64*)(g_base + dos->e_lfanew);
    if (nt->Signature != IMAGE_NT_SIGNATURE) return ERROR_BAD_EXE_FORMAT;
    g_image_end = (uint64_t)(uintptr_t)g_base + nt->OptionalHeader.SizeOfImage;

    // Everything (ini, flags, logs) lives next to this DLL.
    GetModuleFileNameW(g_module, g_dir, (DWORD)(sizeof(g_dir) / sizeof(g_dir[0])));
    wchar_t* slash = wcsrchr(g_dir, L'\\'); if (slash) *slash = 0;
    wchar_t logPath[MAX_PATH * 2]; swprintf_s(logPath, L"%ls\\" APP_FILE L"-%lu.log", g_dir, (unsigned long)GetCurrentProcessId()); // 控制台按这个文件名判断是否加载成功，多开也靠它区分
    g_log = CreateFileW(logPath, GENERIC_WRITE, FILE_SHARE_READ | FILE_SHARE_WRITE | FILE_SHARE_DELETE, nullptr, CREATE_ALWAYS, FILE_ATTRIBUTE_NORMAL, nullptr);
    swprintf_s(g_kill_flag, L"%ls\\dnfdebug-toggle.flag", g_dir);
    swprintf_s(g_knife_flag, L"%ls\\dnfdebug-knife.flag", g_dir);
    swprintf_s(g_dmg_flag, L"%ls\\dnfdebug-dmg.flag", g_dir);
    swprintf_s(g_ghost_flag, L"%ls\\dnfdebug-ghost.flag", g_dir);
    swprintf_s(g_speed_flag, L"%ls\\dnfdebug-speed.flag", g_dir);
    swprintf_s(g_reload_flag, L"%ls\\dnfdebug-reload.flag", g_dir);
    swprintf_s(g_nocd_flag, L"%ls\\dnfdebug-nocd.flag", g_dir);
    swprintf_s(g_ini_path, L"%ls\\" APP_FILE L".ini", g_dir);
    swprintf_s(g_stats_flag, L"%ls\\dnfdebug-stats.flag", g_dir);
    swprintf_s(g_attrdump_flag, L"%ls\\dnfdebug-attrdump.flag", g_dir);
    // 两个 DLL 会同时加载，消息名必须不同，否则先收到的一方会吞掉另一方的消息。
    g_tick_msg = RegisterWindowMessageW(L"DnfDebug.GameTick." APP_FILE);
    log_line("loaded " DNFDEBUG_VERSION " into pid=%lu (%s)", (unsigned long)GetCurrentProcessId(), to_utf8(g_dir));

    g_sc_event = CreateEventW(nullptr, FALSE, FALSE, nullptr);
    load_hotkeys();
#ifdef DNF_ASSIST
    LPTHREAD_START_ROUTINE threads[] = { assist_worker, shortcut_worker, gui_worker };
#else
    LPTHREAD_START_ROUTINE threads[] = { worker, speed_guard_worker, discovery_worker, gui_worker };
#endif
    for (auto fn : threads) { HANDLE th = CreateThread(nullptr, 0, fn, nullptr, 0, nullptr); if (th) CloseHandle(th); }
    return 0;
}
static DWORD WINAPI boot_thread(void*) { start_internal(nullptr); return 0; }

extern "C" __declspec(dllexport) DWORD WINAPI GetDnf100ModuleAbi(void) { return DNF100_PLUGIN_ABI; }
extern "C" __declspec(dllexport) DWORD WINAPI StartDnf100Module(const Dnf100PluginHost* host) {
    if (!host || host->size < sizeof(Dnf100PluginHost) || host->abi != DNF100_PLUGIN_ABI) return ERROR_INVALID_PARAMETER;
    return start_internal(host);
}
// Launcher entry: one-shot WH_GETMESSAGE hook. Loading the DLL is the whole job.
extern "C" __declspec(dllexport) LRESULT CALLBACK DnfDebugGetMsgHook(int code, WPARAM wp, LPARAM lp) {
    return CallNextHookEx(nullptr, code, wp, lp);
}
static bool host_is_dnf(void) {
    wchar_t exe[MAX_PATH * 2]; GetModuleFileNameW(nullptr, exe, (DWORD)(sizeof(exe) / sizeof(exe[0])));
    const wchar_t* name = wcsrchr(exe, L'\\'); name = name ? name + 1 : exe;
    return _wcsicmp(name, L"DNF.exe") == 0;
}
BOOL WINAPI DllMain(HINSTANCE inst, DWORD reason, LPVOID) {
    if (reason == DLL_PROCESS_ATTACH) {
        g_module = inst;
        DisableThreadLibraryCalls(inst);
        if (host_is_dnf()) {
            HMODULE pinned = nullptr; // stay loaded after the launcher removes its hook
            GetModuleHandleExW(GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS | GET_MODULE_HANDLE_EX_FLAG_PIN, (LPCWSTR)(void*)&DllMain, &pinned);
            HANDLE th = CreateThread(nullptr, 0, boot_thread, nullptr, 0, nullptr);
            if (th) CloseHandle(th);
        }
    }
    return TRUE;
}
