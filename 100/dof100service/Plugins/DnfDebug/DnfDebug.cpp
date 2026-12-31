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

#define DNFDEBUG_VERSION "v32"
#define DNFDEBUG_VERSION_W L"v32"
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
// 房间对象表：对象 +0x138 是所在地图，地图 +0x130/+0x138 是全部对象的指针数组（引擎按下标取对象的函数就读这里）。
static const uint32_t R_MAP_OBJECT_AT = 0x3E89890;
static const uint32_t O_MAP = 0x138, O_MAP_BEGIN = 0x130, O_MAP_END = 0x138;
// 死亡相关：479 个对象类共用同一个“是否已死”，死亡入口在虚表 +0x1160，参数 1 表示死亡。
static const uint32_t R_IS_DEAD = 0x3C9B050;
enum : uint32_t { O_DIE_SLOT = 0x1160, O_HP_FLOOR = 0x1444, O_HP_LOCK = 0x4D20 };
enum : uint32_t { TYPE_PLAYER = 273 };

struct SpeedConfig { double target[3]; };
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
static bool g_cfg_loaded;
static uint64_t g_cfg_size;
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
static inline bool in_code(uint64_t p) { return p >= (uint64_t)(uintptr_t)g_base + 0x1000 && p < g_image_end; } // 函数入口不要求 8 字节对齐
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

static volatile LONG g_room_mode = -1; // -1 还没确认 0 布局不符 1 可用
static volatile LONG64 g_clear_until;  // 一键清房：到这个时间为止按全怪秒杀处理
static bool killing(void) { return g_kill_enabled || (uint64_t)g_clear_until > GetTickCount64(); }
static bool room_vector_signature(void) {
    __try {
        static const uint8_t head[] = { 0x48, 0x83, 0xEC, 0x28, 0x4C, 0x8B, 0x81, 0x30, 0x01, 0x00, 0x00, 0x48, 0x8B, 0x81, 0x38, 0x01 };
        return memcmp(g_base + R_MAP_OBJECT_AT, head, sizeof(head)) == 0;
    } __except (EXCEPTION_EXECUTE_HANDLER) { return false; }
}
// 返回复制出来的对象个数；has_player 表示玩家自己也在表里，用来确认读的就是当前房间。
static int read_room_actors(uint64_t player, uint64_t* out, int cap, bool* has_player) {
    *has_player = false;
    __try {
        uint64_t map = *(volatile uint64_t*)(player + O_MAP);
        if (!map || (map & 7)) return 0;
        uint64_t begin = *(volatile uint64_t*)(map + O_MAP_BEGIN), end = *(volatile uint64_t*)(map + O_MAP_END);
        if (!begin || end < begin || ((end - begin) & 7) || end - begin > 0x10000) return 0;
        int n = 0;
        for (uint64_t p = begin; p < end && n < cap; p += 8) {
            uint64_t a = *(volatile uint64_t*)p;
            if (a == player) *has_player = true;
            else if (a && !(a & 7)) out[n++] = a;
        }
        return n;
    } __except (EXCEPTION_EXECUTE_HANDLER) { return 0; }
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
        if ((!killing() && !g_knife_enabled) || g_room_mode == 1 || !read_player()) { Sleep(200); continue; }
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

// 写 0 血杀不死的怪：血量下限和锁血会把血弹回去，或者血到 0 却不进死亡流程。
// 记下每个目标从什么时候开始打不死，超时就解锁并走引擎自己的死亡入口。
typedef int32_t (*TeamGetterFn)(void*);
typedef uint8_t (*IsEnemyFn)(void*, void*);
typedef bool (__fastcall *IsDeadFn)(void*);
typedef void (__fastcall *DieFn)(void*, uint8_t);
struct Stubborn { uint64_t addr, since, seen; };
static Stubborn g_stubborn[256];
static Stubborn* stubborn_touch(uint64_t a, uint64_t now) {
    Stubborn* oldest = &g_stubborn[0];
    for (Stubborn& s : g_stubborn) {
        if (s.addr == a) { if (now - s.seen > 3000) s.since = now; s.seen = now; return &s; }
        if (s.seen < oldest->seen) oldest = &s;
    }
    *oldest = { a, now, now };
    return oldest;
}
static bool is_dead(uint64_t a) { return ((IsDeadFn)(g_base + R_IS_DEAD))((void*)(uintptr_t)a); }
static bool is_hostile(uint64_t a, uint64_t player) {
    int32_t team = ((TeamGetterFn)(g_base + R_TEAM_GETTER))((void*)(uintptr_t)a);
    return team >= 100 && team < 200 && ((IsEnemyFn)(g_base + R_IS_ENEMY))((void*)(uintptr_t)player, (void*)(uintptr_t)a);
}
static bool force_kill(uint64_t a, uint64_t player, uint64_t setter, int64_t hp) {
    uint64_t die = read_u64(read_u64(a) + O_DIE_SLOT);
    if (!in_code(die)) return false;
    uint8_t lock = 0; uint32_t floor = 0xFFFF; bool native = false, ok = false;
    ++t_setter_bypass;
    __try {
        lock = *(volatile uint8_t*)(a + O_HP_LOCK); floor = *(volatile uint32_t*)(a + O_HP_FLOOR);
        *(volatile uint8_t*)(a + O_HP_LOCK) = 0;
        *(volatile uint32_t*)(a + O_HP_FLOOR) = 0xFFFF; // 0xFFFF = 没有血量下限
        ((HpSetterFn)setter)((void*)(uintptr_t)a, 0, (void*)(uintptr_t)player, 1);
        native = is_dead(a);
        if (!native) ((DieFn)die)((void*)(uintptr_t)a, 1);
        ok = is_dead(a);
    } __except (EXCEPTION_EXECUTE_HANDLER) {}
    --t_setter_bypass;
    static int logged;
    if (logged < 200) { ++logged; log_line("FORCE actor=0x%llX type=%u hp=%lld lock=%u floor=%X via=%s dead=%d", (unsigned long long)a, read_u32(a + O_TYPE), (long long)hp, lock, floor, native ? "setter" : "die", (int)ok); }
    return ok;
}
static bool kill_one(uint64_t a, uint64_t player, bool knife, uint64_t force_ms) {
    uint64_t getter, setter;
    if (!actor_shape_ok(a, &getter, &setter)) return false;
    uint64_t now = GetTickCount64();
    int64_t hp = -1; bool dead = false, hostile = false;
    __try {
        dead = is_dead(a); hostile = is_hostile(a, player);
        hp = ((HpGetterFn)getter)((void*)(uintptr_t)a);
    } __except (EXCEPTION_EXECUTE_HANDLER) { return false; }
    if (dead || (knife && hp <= 0)) {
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
    } else if (hostile) {
        Stubborn* s = stubborn_touch(a, now);
        if (now - s->since >= force_ms) { s->since = now; return force_kill(a, player, setter, hp); }
    }
    if (hp <= 0) return false;
    // Never let the damage multiplier amplify the plugin's own HP writes:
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
    bool clearing = (uint64_t)g_clear_until > GetTickCount64(), knife = g_knife_enabled != 0 && !clearing;
    uint64_t force_ms = clearing ? 300 : 1200;
    unsigned killed = 0;
    if (g_room_mode == -1 && !room_vector_signature()) {
        InterlockedExchange(&g_room_mode, 0);
        log_line("kill source: room vector signature differs, using low-priority discovery");
    }
    if (g_room_mode != 0) {
        static uint64_t room[1024]; bool here = false;
        int n = read_room_actors(player, room, 1024, &here);
        if (here) {
            if (g_room_mode == -1) { InterlockedExchange(&g_room_mode, 1); log_line("kill source: room object list verified, %d object(s), no memory scan", n); }
            for (int i = 0; i < n; ++i) if (kill_one(room[i], player, knife, force_ms)) ++killed;
        }
    }
    if (g_room_mode != 1) {
        uint64_t local[MAX_CAND]; int n;
        AcquireSRWLockExclusive(&g_cand_lock);
        n = g_cand_count; memcpy(local, g_cand, n * sizeof(uint64_t)); g_cand_count = 0;
        ReleaseSRWLockExclusive(&g_cand_lock);
        for (int i = 0; i < n; ++i) if (kill_one(local[i], player, knife, force_ms)) ++killed;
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
    if (v < 1) v = 100;
    LONG old = InterlockedExchange(&g_dmg_multiplier, v);
    if (old != v) log_line("damage config: [Damage] Multiplier=%ld", v);
}
static void damage_toggle(void) {
    LONG now = !g_dmg_enabled;
    if (now) {
        load_damage_config();
        if (!damage_hooks_ensure()) {
            log_line("damage-kill ENABLE failed: no HP setter hook available");

            return;
        }
        InterlockedExchange(&g_dmg_logged, 0);
        InterlockedExchange(&g_dmg_boost_total, 0);
        InterlockedExchange(&g_dmg_enabled, 1);
        log_line("ENABLED: DAMAGE-KILL (伤害秒杀) real-hit HP loss x%ld; normal hit/death/raid flow", g_dmg_multiplier);

    } else {
        InterlockedExchange(&g_dmg_enabled, 0);
        log_line("DISABLED: DAMAGE-KILL (伤害秒杀)");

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

    } else if (req == 2) {
        call_ghost(player, 0);
        InterlockedExchange(&g_ghost_enabled, 0);
        log_line("DISABLED: transparency + invincibility");

    }
    if (!g_ghost_enabled || !player) return;
    uint64_t now = GetTickCount64();
    if (now < g_ghost_next_tick) return;
    g_ghost_next_tick = now + 1500;
    if (!call_ghost(player, 1)) { log_line("ghost refresh failed; disabled"); InterlockedExchange(&g_ghost_enabled, 0); }
}

#include <vector>
#include "GameLink.h"
static void show_tip(const wchar_t* text);
static void tip_tick(void);
#include "ShopWindow.h"

static bool ensure_tick_hook(void);
static void request_game_tick(void);
#include "Client.h"
static void pins_tick(uint64_t player);
// ---- game-thread tick dispatch -----------------------------------------------------
static void game_tick(void) {
    InterlockedExchange(&g_tick_pending, 0);
    uint64_t player = read_player();
    ghost_game_tick(player);
    shop_game_tick();
    client_tick();
    tip_tick();
    pins_tick(player);
    if ((killing() || g_knife_enabled) && player) kill_tick(player);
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
    else log_line("tick hook failed err=%lu", (unsigned long)GetLastError());
    return g_tick_hook != nullptr;
}
static void request_game_tick(void) {
    // 只在游戏主线程执行：别的线程和游戏抢着读写同一批对象会崩溃。
    if (ensure_tick_hook() && !InterlockedExchange(&g_tick_pending, 1)) PostMessageW(g_game_hwnd, g_tick_msg, 0, 0);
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

}

// ---- 面板属性和速度 ---------------------------------------------------------------
// 每个属性有三份：最终值（面板显示）和两份基础值，客户端随时用基础值重算最终值。三份都写，
// 基础值写成“目标 -（原最终值 - 原基础值）”，重算后正好等于目标，面板不会来回跳。
// 三份在对象里的基址是 0x3210 / 0x22B0 / 0x2A60，结构相同，同一个属性的偏移一样。
// 加密字段的键表是和游戏共用的，读写分两步，所以只能在游戏主线程写，否则游戏会读到写了一半的值。
static const int STAT_COUNT = 5;
static const wchar_t* const g_stat_keys[STAT_COUNT] = { L"Str", L"Int", L"Vit", L"Spr", L"Element" };
static volatile LONG g_stat_target[STAT_COUNT]; // 0 = 不改
static volatile LONG g_stats_enabled, g_toggle_stats, g_toggle_attrdump;
static wchar_t g_stats_flag[MAX_PATH * 2], g_attrdump_flag[MAX_PATH * 2];
struct Pin { int stat, speed; uint32_t field; bool touched; uint32_t orig[3]; }; // stat / speed 二选一，另一个为 -1
static Pin g_pins[] = {
    { 0, -1, 0x80 }, { 1, -1, 0xA0 }, { 2, -1, 0x90 }, { 3, -1, 0xB0 },
    { 4, -1, 0x100 }, { 4, -1, 0x108 }, { 4, -1, 0x110 }, { 4, -1, 0x118 }, // 四种属性强化
    { -1, 0, O_ATTACK_SPEED - 0x3210 }, { -1, 1, O_CAST_SPEED - 0x3210 }, { -1, 2, O_MOVE_SPEED - 0x3210 },
};
static const uint32_t PIN_BASE[3] = { 0x3210, 0x22B0, 0x2A60 };
static uint64_t g_pin_player;
static bool pins_touched(void) { for (const Pin& p : g_pins) if (p.touched) return true; return false; }
static void pins_tick(uint64_t player) {
    if (!player) return;
    AcquireSRWLockExclusive(&g_speed_lock);
    if (player != g_pin_player) { g_pin_player = player; for (Pin& p : g_pins) p.touched = false; }
    for (Pin& p : g_pins) {
        const int n = p.stat >= 0 ? 3 : 1; // 速度只写最终值
        const double target = p.stat >= 0 ? (g_stats_enabled ? g_stat_target[p.stat] : 0) : (g_speed_enabled ? g_cfg.target[p.speed] : 0);
        const uint64_t at = player + p.field;
        if (target <= 0) {
            if (p.touched) for (int j = 0; j < n; ++j) attr_encode(at + PIN_BASE[j], p.orig[j]);
            p.touched = false; continue;
        }
        if (!p.touched) {
            bool ok = true; for (int j = 0; j < n; ++j) ok &= attr_decode(at + PIN_BASE[j], &p.orig[j]);
            if (!ok) continue;
            p.touched = true;
        }
        for (int j = 0; j < n; ++j) {
            uint32_t cur, want;
            if (p.speed >= 0) { float f = (float)target; memcpy(&want, &f, 4); }
            else { int64_t v = (int64_t)target - (j ? (int64_t)(int32_t)p.orig[0] - (int32_t)p.orig[j] : 0); want = (uint32_t)(int32_t)(v < 1 ? 1 : v); }
            if (attr_decode(at + PIN_BASE[j], &cur) && cur != want) attr_encode(at + PIN_BASE[j], want);
        }
    }
    ReleaseSRWLockExclusive(&g_speed_lock);
}
// 面板上显示的“当前值”：改动中的显示原值。
static bool stat_original(int stat, int* out) {
    uint64_t player = read_player();
    for (const Pin& p : g_pins) {
        if (p.stat != stat || !player) continue;
        uint32_t v; if (p.touched) v = p.orig[0]; else if (!attr_decode(player + p.field + PIN_BASE[0], &v)) return false;
        *out = (int32_t)v; return true;
    }
    return false;
}
static void load_stats_config(void) {
    for (int i = 0; i < STAT_COUNT; ++i) g_stat_target[i] = (LONG)GetPrivateProfileIntW(L"Stats", g_stat_keys[i], i < 4 ? 9999 : 0, g_ini_path);
    log_line("stats config: str=%ld int=%ld vit=%ld spr=%ld element=%ld", g_stat_target[0], g_stat_target[1], g_stat_target[2], g_stat_target[3], g_stat_target[4]);
}
static void stats_toggle(void) {
    LONG on = !g_stats_enabled; InterlockedExchange(&g_stats_enabled, on);
    log_line(on ? "ENABLED: stats override" : "DISABLED: stats override (originals restored on the next game tick)");
}
static void attr_dump(void) {
    uint64_t p = read_player();
    if (!p) { log_line("attr dump: no character yet"); return; }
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

}
// ---- 设置文件 ---------------------------------------------------------------------
static const char* const DEFAULT_INI =
    "[Debug]\r\nSelected=2\r\n"
    "[Speed]\r\nAttack=2.0\r\nCast=2.0\r\nMove=2.0\r\n"
    "[Stats]\r\nStr=9999\r\nInt=9999\r\nVit=9999\r\nSpr=9999\r\nElement=0\r\n"
    "[Damage]\r\nMultiplier=100\r\n";
static void ensure_default_ini(void) {
    HANDLE h = CreateFileW(g_ini_path, GENERIC_WRITE, 0, nullptr, CREATE_NEW, FILE_ATTRIBUTE_NORMAL, nullptr);
    if (h != INVALID_HANDLE_VALUE) { DWORD w = 0; WriteFile(h, DEFAULT_INI, (DWORD)strlen(DEFAULT_INI), &w, nullptr); CloseHandle(h); }
}
static double parse_speed_value(const wchar_t* text, double fallback) {
    if (!text || !*text) return fallback;
    wchar_t* end = nullptr; double v = wcstod(text, &end);
    if (end == text || !isfinite(v)) return fallback;
    return v <= 0.0 ? 0.0 : v;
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
static void speed_toggle(void) {
    LONG on = !g_speed_enabled; InterlockedExchange(&g_speed_enabled, on);
    log_line(on ? "ENABLED: speed override" : "DISABLED: speed override");
}
static void reload_config(void) {
    AcquireSRWLockExclusive(&g_speed_lock);
    load_speed_config();
    load_stats_config();
    load_damage_config();
    ReleaseSRWLockExclusive(&g_speed_lock);
}

#include "Skin.h"
#include "Tip.h"
#include "Panel.h"
static bool ui_esc_wanted(void) { return ui::opened; }
// 辅助程序在线时由 rapid_poll_shared 关闭面板；秒杀 DLL 没有辅助程序，内辅的也可能缺失，这时在这里关。
static void ui_esc_close(void) { if (!g_raw_ready) PostMessageW(g_gui_hwnd, WM_CLOSE, 0, 0); }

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
    LONG cur = g_rapid_shared->seq;
    // 刚启动时序号 0 是有效基线。只在首次连接时跳过旧事件，不能再丢掉下一次按下。
    if (!InterlockedExchange(&g_raw_ready, 1)) {
        g_rapid_seq_seen = cur;
        log_line("rapid shared input ready");
        return;
    }
    LONG n = cur - g_rapid_seq_seen;
    if (n <= 0) return;
    if (n > 256) n = 256;
    for (LONG k = 0; k < n; ++k) {
        LONG s = cur - n + k + 1;
        LONG ev = g_rapid_shared->events[(s - 1) & 255];
        unsigned vk = (unsigned)(ev & 0xff);
        bool down = (ev & 0x100) != 0;
        if (rapid_is_synth_echo(vk, down)) continue;
        LONG held = InterlockedExchange(&g_phys[vk], down ? 1 : 0);
        if (down && !held && g_game_hwnd && GetForegroundWindow() == g_game_hwnd) {
            if (vk == VK_RETURN) InterlockedExchange(&g_chat_suspend, g_chat_suspend ? 0 : 1);
            else if (vk == VK_ESCAPE) {
                if (g_chat_suspend) InterlockedExchange(&g_chat_suspend, 0);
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
static bool rapid_send_key(int vk, bool down) {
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
    return SendInput(1, &in, sizeof(in)) == 1;
}
// ---- 游戏内输入界面：成交/搜索等已知弹窗打开时暂停连发；其余输入框由文本框标志（+0xE37）和输入法组合判断 ----
static const uint32_t RAPID_UI_FAST_IDS[] = { 325, 722, 1377, 1787, 1864 }; // 325 商店/数量框、722 拍卖行、其余为搜索等临时弹窗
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
    // 每次启动仅报告第一段持续连发的合成事件计数，不记录键名、键值或输入内容。
    struct Burst { unsigned pressed, released, failed; };
    static Burst bursts[256];
    static bool reported;
    bool fg = game_foreground();
    bool op = ui::opened != 0;
    bool in_game = read_player() != 0;
    // 选角用的回车不代表打开聊天，离开角色后也不保留上一个角色的聊天开关。
    if (!in_game && g_chat_suspend) InterlockedExchange(&g_chat_suspend, 0);
    bool cs = g_chat_suspend != 0;
    bool pause_ui = false;
    if (any && in_game && fg) { // 没启用任何键时不扫描内存和窗口
        rapid_ime_watch();
        if (!g_kbd_obj) rapid_locate_keyboard();
        static int last_tf = -1;
        bool tf = rapid_text_input_focus();
        if ((int)tf != last_tf) { last_tf = (int)tf; log_line("text input focus=%d -> rapid %s", (int)tf, tf ? "paused" : "resumed"); }
        // 只按已知输入弹窗和文本输入框标志暂停；不再全量扫描所有窗口。
        // 城镇和副本的常驻 HUD 窗口编号不同（城镇 3,800；副本 4,743 等），按“出现非常驻窗口”判断会在副本里一直误判暂停。
        pause_ui = rapid_ui_fast() != 0 || tf;
    }
    bool live = fg && !op && !cs && in_game && !pause_ui && !g_rapid_ime_comp;
    DWORD now = GetTickCount();
    for (int vk = 8; vk < 255; ++vk) {
        bool phys = g_raw_ready && (g_phys[vk] != 0);
        if (!phys) seen_up[vk] = true;
        bool firing = false;
        auto& burst = bursts[vk];
        auto emit = [&](bool down) {
            if (!rapid_send_key(vk, down)) ++burst.failed;
            else if (down) ++burst.pressed;
            else ++burst.released;
            synth_down[vk] = down;
        };
        if (!keys[vk] || !live || !phys) {
            if (synth_down[vk]) emit(false);
            next_at[vk] = 0; hold_since[vk] = 0;
        } else if (!seen_up[vk]) {
            if (synth_down[vk]) emit(false);
            next_at[vk] = 0;
        } else {
            if (!hold_since[vk]) { hold_since[vk] = now ? now : 1; was_firing[vk] = false; }
            if ((DWORD)(now - hold_since[vk]) > 60000 && !synth_down[vk]) {
                seen_up[vk] = false; next_at[vk] = 0; hold_since[vk] = 0;
            } else {
                firing = true;
                if (synth_down[vk]) {
                    if ((LONG)(now - release_at[vk]) >= 0) emit(false);
                } else if (!next_at[vk]) {
                    next_at[vk] = now + 40;
                } else if ((LONG)(now - next_at[vk]) >= 0) {
                    emit(true);
                    release_at[vk] = now + 20; next_at[vk] = now + 40;
                }
            }
        }
        if (was_firing[vk] && !firing) {
            if (!reported && burst.pressed + burst.released + burst.failed >= 20) {
                log_line("rapid burst ended: down=%u up=%u failed=%u", burst.pressed, burst.released, burst.failed);
                reported = true;
            }
            burst = {};
        }
        was_firing[vk] = firing;
    }
}

// ---- input + housekeeping worker ----------------------------------------------------
static void request_ghost_toggle(void) { InterlockedExchange(&g_ghost_toggle_req, g_ghost_enabled ? 2 : 1); }
#ifdef DNF_ASSIST
static DWORD WINAPI assist_worker(void*) { // 内辅只管按键和 ini
    remember_cfg_timestamp();
    log_line("ready " DNFDEBUG_VERSION " assist pid=%lu", (unsigned long)GetCurrentProcessId());
    for (uint64_t next = 0; !g_stop; Sleep(10)) {
        poll_hotkeys();
        rapid_tick();
        result_tick();
        static uint64_t next_map; static bool greeted;
        if (g_warp_on && greeted && GetTickCount64() >= next_map) { next_map = GetTickCount64() + 50; request_game_tick(); }
        if (GetTickCount64() < next) continue;
        next = GetTickCount64() + 500;
        if (!greeted && g_gui_hwnd && read_player()) {
            greeted = true; shop_locate(); link_locate(); warp_ready();
            tip_keys();
        }
        if (cfg_timestamp_changed()) { remember_cfg_timestamp(); load_hotkeys(); if (g_gui_hwnd) PostMessageW(g_gui_hwnd, UM_CONFIG, 0, 0); }
    }
    return 0;
}
#endif
static DWORD WINAPI worker(void*) {
    Sleep(800);
    ensure_default_ini();
    reload_config();
    log_line("ready " DNFDEBUG_VERSION " pid=%lu base=%p; all features OFF", (unsigned long)GetCurrentProcessId(), g_base);
    Sleep(2000);
    dump_code_once();
    uint64_t next_files = 0, next_tick = 0, next_switch = 0;
    LONG applied = 0; // 已经按勾选处理过的功能
    while (!g_stop) {
        uint64_t now = GetTickCount64();
        // 一键激活：逐项打开勾选的功能，每项隔一小会儿，不让所有改动挤在同一刻。
        static LONG was_active, shown; static uint64_t quiet;
        if (was_active != g_active) { was_active = g_active; quiet = now + 2500; } // 一键激活和停用只提示一次
        LONG want = g_active ? g_selected : 0, diff = want ^ applied;
        if (diff && now >= next_switch && read_player()) {
            int a = A_KILL; while (!(diff >> a & 1)) ++a;
            applied ^= 1L << a; next_switch = now + 150;
            if ((*feature_state(a) != 0) != ((want >> a & 1) != 0)) run_action(a);
        }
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
        if (InterlockedExchange(&g_toggle_reload, 0)) { reload_config(); if (g_gui_hwnd) PostMessageW(g_gui_hwnd, UM_CONFIG, 0, 0); }
        if (InterlockedExchange(&g_toggle_kill, 0)) {
            LONG on = !g_kill_enabled; InterlockedExchange(&g_kill_enabled, on);
            if (on && InterlockedExchange(&g_knife_enabled, 0)) log_line("DISABLED: KNIFE-KILL (刀刀秒杀) [switched to KILL-ALL]");
            log_line(on ? "ENABLED: KILL-ALL (全怪秒杀) direct HP=0" : "DISABLED: KILL-ALL (全怪秒杀)");

        }
        if (InterlockedExchange(&g_toggle_knife, 0)) {
            LONG on = !g_knife_enabled; InterlockedExchange(&g_knife_enabled, on);
            if (on && InterlockedExchange(&g_kill_enabled, 0)) log_line("DISABLED: KILL-ALL (全怪秒杀) [switched to KNIFE-KILL]");
            log_line(on ? "ENABLED: KNIFE-KILL (刀刀秒杀) high HP -> 1 sticky; next real hit finishes" : "DISABLED: KNIFE-KILL (刀刀秒杀)");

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
        if (InterlockedExchange(&g_toggle_ghost, 0)) request_ghost_toggle();
        if (InterlockedExchange(&g_toggle_speed, 0)) speed_toggle();
        if (InterlockedExchange(&g_toggle_nocd, 0)) nocd_toggle();
        if (InterlockedExchange(&g_toggle_stats, 0)) stats_toggle();
        if (InterlockedExchange(&g_toggle_attrdump, 0)) attr_dump();

        for (int a = A_KILL; a <= A_STATS; ++a) {
            LONG on = *feature_state(a) != 0; if ((shown >> a & 1) == on) continue;
            shown ^= 1L << a;
            if (now >= quiet) show_tip((std::wstring(g_actions[a].label) + (on ? L" 已开启" : L" 已关闭")).c_str());
        }
        bool pins = g_speed_enabled || g_stats_enabled || pins_touched();
        bool need_tick = killing() || g_knife_enabled || g_ghost_enabled || g_ghost_toggle_req || pins;
        if (need_tick && now >= next_tick) { next_tick = now + (pins ? 20 : 60); request_game_tick(); }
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
    wchar_t logPath[MAX_PATH * 2]; swprintf_s(logPath, L"%ls\\" APP_FILE L".log", g_dir); // 单文件日志，每次启动覆盖；控制台读日志里的 pid= 确认本进程已加载
    g_log = CreateFileW(logPath, FILE_APPEND_DATA, FILE_SHARE_READ | FILE_SHARE_WRITE | FILE_SHARE_DELETE, nullptr, CREATE_ALWAYS, FILE_ATTRIBUTE_NORMAL, nullptr);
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
    upgrade_hotkeys();
    load_hotkeys();
#ifdef DNF_ASSIST
    LPTHREAD_START_ROUTINE threads[] = { assist_worker, shortcut_worker, gui_worker };
#else
    LPTHREAD_START_ROUTINE threads[] = { worker, shortcut_worker, discovery_worker, gui_worker };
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
