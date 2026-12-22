// DNF100 local playtest helper (v13) for the fixed x64 WeGame client
// (DNF.exe SHA-256 F8AAF5D9...BE60). Local test server only. All features start OFF.
//
// Loading (either way works, the DLL starts itself once):
//   * S9A1 console / login launcher: put this DLL at <client>\DnfDebug\DnfDebug.dll.
//     After the game connects, the launcher installs a one-shot WH_GETMESSAGE
//     hook on the game window thread; DllMain pins the module and starts.
//   * Legacy DNF100CN.plugins ABI: GetDnf100ModuleAbi / StartDnf100Module.
//
// Keys (only while DNF is foreground; polled, never registered globally):
//   Insert kill-all · F8 knife-kill · Delete ghost/invincible · Home speed · F9 no-CD · End reload ini
// Flag files in the DLL folder (consumed): dnfdebug-toggle/knife/ghost/speed/nocd/reload.flag
//
// v16 = v13.3 + 刀刀秒杀 (from the v15 delivery): Insert keeps the direct HP -> 0 kill;
// F8 only drops high-HP targets (> 1,000,000) to 1 HP and remembers them, so the
// player's next real hit kills through the normal client path and the raid server
// accepts the clear (HP -> 0 on a raid boss only vanishes locally; doors stay shut).
// The two kill modes are mutually exclusive.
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
#include <shellapi.h>
#include "dnf100_plugin_api.h"

#define DNFDEBUG_VERSION "v16"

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
static wchar_t g_kill_flag[MAX_PATH * 2], g_knife_flag[MAX_PATH * 2], g_ghost_flag[MAX_PATH * 2], g_speed_flag[MAX_PATH * 2];
static wchar_t g_reload_flag[MAX_PATH * 2], g_nocd_flag[MAX_PATH * 2], g_ini_path[MAX_PATH * 2];

static volatile LONG g_kill_enabled, g_knife_enabled, g_ghost_enabled, g_speed_enabled, g_nocd_enabled;
static volatile LONG g_toggle_kill, g_toggle_knife, g_toggle_ghost, g_toggle_speed, g_toggle_nocd, g_toggle_reload;

// game-thread tick
static HWND g_game_hwnd;
static DWORD g_game_thread;
static HHOOK g_tick_hook;
static UINT g_tick_msg;
static volatile LONG g_tick_pending;
static volatile LONG g_ghost_toggle_req; // 1 = turn on, 2 = turn off (executed on game thread)

// GUI
static HWND g_gui_hwnd, g_gui_status, g_gui_cfg, g_gui_buttons[8];
static HFONT g_gui_font;
static bool g_gui_last[6], g_gui_tray_added, g_gui_last_ready;
static uint64_t g_gui_last_full_refresh;
static const UINT WM_TRAYICON = WM_APP + 71;
enum { GUI_ID_KILL = 101, GUI_ID_GHOST = 102, GUI_ID_SPEED = 103, GUI_ID_RELOAD = 104, GUI_ID_HIDE = 105, GUI_ID_NOCD = 106, GUI_ID_STATS = 107, GUI_ID_KNIFE = 108, GUI_ID_SHOW = 201 };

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
// Verified actor classes: 529 monsters/bosses, 33/289/1057/4129 other monster
// classes, 273 hostile APC. Type 0 / 34 (drops, UI) must never reach a setter.
static inline bool hostile_type(uint32_t t) { return t == 33 || t == 273 || t == 289 || t == 529 || t == 1057 || t == 4129; }
// Pure memory check, safe from any thread.
static bool actor_shape_ok(uint64_t a, uint64_t* getter, uint64_t* setter) {
    __try {
        uint64_t vt = *(volatile uint64_t*)a;
        if (!in_image(vt)) return false;
        if (*(volatile uint64_t*)(a + 0x18) != a) return false;
        if (!hostile_type(*(volatile uint32_t*)(a + O_TYPE))) return false;
        uint32_t camp = *(volatile uint32_t*)(a + O_CAMP);
        if (camp == 0 || camp > 0x1000) return false;
        uint64_t g = *(volatile uint64_t*)(vt + O_HP_GETTER_SLOT), s = *(volatile uint64_t*)(vt + O_HP_SETTER_SLOT);
        if (!in_image(g) || !in_image(s)) return false;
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
    __try { ((HpSetterFn)setter)((void*)(uintptr_t)a, target, (void*)(uintptr_t)player, 1); }
    __except (EXCEPTION_EXECUTE_HANDLER) { log_line("HP setter raised an exception actor=0x%llX", (unsigned long long)a); return false; }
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

// ---- game-thread tick dispatch -----------------------------------------------------
static void game_tick(void) {
    InterlockedExchange(&g_tick_pending, 0);
    uint64_t player = read_player();
    ghost_game_tick(player);
    if ((g_kill_enabled || g_knife_enabled) && player) kill_tick(player);
}
static LRESULT CALLBACK tick_hook(int code, WPARAM wp, LPARAM lp) {
    if (code == HC_ACTION && wp == PM_REMOVE) {
        MSG* m = (MSG*)lp;
        if (m && m->message == g_tick_msg && g_tick_msg) { m->message = WM_NULL; game_tick(); }
    }
    return CallNextHookEx(nullptr, code, wp, lp);
}
static BOOL CALLBACK find_game_window(HWND hwnd, LPARAM lp) {
    DWORD pid = 0; GetWindowThreadProcessId(hwnd, &pid);
    if (pid != GetCurrentProcessId() || !IsWindowVisible(hwnd) || GetWindow(hwnd, GW_OWNER) || hwnd == g_gui_hwnd) return TRUE;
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
// player object). dnfdebug-attrdump.flag (or PageDown) writes every decodable encrypted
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
    "; Edit while the game is running and save; it reloads within a second (or press End).\r\n"
    "[Speed]\r\nAttack=2.0\r\nCast=2.0\r\nMove=2.0\r\n"
    "\r\n; Stats (PageUp): target values, 0 = leave untouched. *Offset = hex field offset in the player\r\n"
    "; object (fill after PageDown attr dump). Type = int or float.\r\n"
    "[Stats]\r\nStr=9999\r\nInt=9999\r\nVit=9999\r\nSpr=9999\r\nStrOffset=3290,2330,2AE0\r\nIntOffset=32B0,2350,2B00\r\nVitOffset=32A0,2340,2AF0\r\nSprOffset=32C0,2360,2B10\r\nType=int\r\n";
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

// ---- input + housekeeping worker ----------------------------------------------------
static void request_ghost_toggle(void) { InterlockedExchange(&g_ghost_toggle_req, g_ghost_enabled ? 2 : 1); }
static DWORD WINAPI worker(void*) {
    Sleep(800);
    ensure_default_ini();
    load_speed_config();
    log_line("ready " DNFDEBUG_VERSION " pid=%lu base=%p; Insert=kill-all F8=knife-kill(刀刀秒杀) Delete=ghost Home=speed F9=noCD End=reload PageUp=stats PageDown=attr-dump; all OFF",
        (unsigned long)GetCurrentProcessId(), g_base);
    Sleep(2000);
    dump_code_once();
    const UINT keys[8] = { VK_INSERT, VK_DELETE, VK_HOME, VK_F9, VK_END, VK_PRIOR, VK_NEXT, VK_F8 };
    bool down[8] = {};
    uint64_t next_files = 0, next_tick = 0;
    while (!g_stop) {
        uint64_t now = GetTickCount64();
        // hotkeys: edge-triggered, only while the game (or our panel) is foreground
        bool fg = game_foreground();
        for (int i = 0; i < 8; ++i) {
            bool d = fg && (GetAsyncKeyState(keys[i]) & 0x8000) != 0;
            bool mods = (GetAsyncKeyState(VK_CONTROL) | GetAsyncKeyState(VK_SHIFT) | GetAsyncKeyState(VK_MENU)) & 0x8000;
            if (d && !down[i] && !mods) {
                if (i == 0) InterlockedExchange(&g_toggle_kill, 1);
                else if (i == 1) InterlockedExchange(&g_toggle_ghost, 1);
                else if (i == 2) InterlockedExchange(&g_toggle_speed, 1);
                else if (i == 3) InterlockedExchange(&g_toggle_nocd, 1);
                else if (i == 4) InterlockedExchange(&g_toggle_reload, 1);
                else if (i == 5) InterlockedExchange(&g_toggle_stats, 1);
                else if (i == 6) InterlockedExchange(&g_toggle_attrdump, 1);
                else InterlockedExchange(&g_toggle_knife, 1);
            }
            down[i] = d;
        }
        if (now >= next_files) {
            next_files = now + 500;
            if (consume_flag(g_kill_flag)) InterlockedExchange(&g_toggle_kill, 1);
            if (consume_flag(g_knife_flag)) InterlockedExchange(&g_toggle_knife, 1);
            if (consume_flag(g_ghost_flag)) InterlockedExchange(&g_toggle_ghost, 1);
            if (consume_flag(g_speed_flag)) InterlockedExchange(&g_toggle_speed, 1);
            if (consume_flag(g_nocd_flag)) InterlockedExchange(&g_toggle_nocd, 1);
            if (consume_flag(g_reload_flag)) InterlockedExchange(&g_toggle_reload, 1);
            if (consume_flag(g_stats_flag)) InterlockedExchange(&g_toggle_stats, 1);
            if (consume_flag(g_attrdump_flag)) InterlockedExchange(&g_toggle_attrdump, 1);
            if (g_cfg_loaded && cfg_timestamp_changed()) { log_line("dnfdebug.ini changed on disk"); InterlockedExchange(&g_toggle_reload, 1); }
        }
        if (InterlockedExchange(&g_toggle_reload, 0)) reload_speed_config();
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
        if (InterlockedExchange(&g_toggle_ghost, 0)) { request_ghost_toggle(); next_tick = 0; }
        if (InterlockedExchange(&g_toggle_speed, 0)) speed_toggle();
        if (InterlockedExchange(&g_toggle_nocd, 0)) nocd_toggle();
        if (InterlockedExchange(&g_toggle_stats, 0)) stats_toggle();
        if (InterlockedExchange(&g_toggle_attrdump, 0)) attr_dump();

        bool need_tick = g_kill_enabled || g_knife_enabled || g_ghost_enabled || g_ghost_toggle_req;
        if (need_tick && now >= next_tick) { next_tick = now + 60; request_game_tick(); }
        Sleep(20);
    }
    return 0;
}

// ---- Win32 control panel (never activates; clicking it keeps DNF focused) ----------
static bool gui_tray_add(HWND hwnd) {
    NOTIFYICONDATAW nid{}; nid.cbSize = sizeof(nid); nid.hWnd = hwnd; nid.uID = 1;
    nid.uFlags = NIF_MESSAGE | NIF_ICON | NIF_TIP; nid.uCallbackMessage = WM_TRAYICON;
    nid.hIcon = LoadIconW(nullptr, IDI_APPLICATION);
    wcscpy_s(nid.szTip, L"DNF100 调试助手");
    g_gui_tray_added = Shell_NotifyIconW(NIM_ADD, &nid) != FALSE;
    return g_gui_tray_added;
}
static void gui_tray_remove(HWND hwnd) {
    if (!g_gui_tray_added) return;
    NOTIFYICONDATAW nid{}; nid.cbSize = sizeof(nid); nid.hWnd = hwnd; nid.uID = 1;
    Shell_NotifyIconW(NIM_DELETE, &nid); g_gui_tray_added = false;
}
static void gui_tray_tip(HWND hwnd) {
    if (!g_gui_tray_added) return;
    NOTIFYICONDATAW nid{}; nid.cbSize = sizeof(nid); nid.hWnd = hwnd; nid.uID = 1; nid.uFlags = NIF_TIP;
    swprintf_s(nid.szTip, L"DNF100 | 全怪:%ls 刀刀:%ls 无敌:%ls 速度:%ls 无CD:%ls 四维:%ls",
        g_kill_enabled ? L"开" : L"关", g_knife_enabled ? L"开" : L"关", g_ghost_enabled ? L"开" : L"关", g_speed_enabled ? L"开" : L"关", g_nocd_enabled ? L"开" : L"关", g_stats_enabled ? L"开" : L"关");
    Shell_NotifyIconW(NIM_MODIFY, &nid);
}
static void gui_update_controls(void) {
    if (!g_gui_status) return;
    bool k = g_kill_enabled != 0, g = g_ghost_enabled != 0, s = g_speed_enabled != 0, n = g_nocd_enabled != 0;
    SetWindowTextW(g_gui_buttons[0], k ? L"● 全怪秒杀：开启   [Insert]" : L"○ 全怪秒杀：关闭   [Insert]");
    SetWindowTextW(g_gui_buttons[1], g ? L"● 透明无敌：开启   [Delete]" : L"○ 透明无敌：关闭   [Delete]");
    SetWindowTextW(g_gui_buttons[2], s ? L"● 速度修改：开启   [Home]" : L"○ 速度修改：关闭   [Home]");
    SetWindowTextW(g_gui_buttons[3], n ? L"● 技能无CD：开启   [F9]" : L"○ 技能无CD：关闭   [F9]");
    bool f = g_knife_enabled != 0;
    SetWindowTextW(g_gui_buttons[7], f ? L"● 刀刀秒杀：开启   [F8]  团本Boss压1血补刀" : L"○ 刀刀秒杀：关闭   [F8]  团本Boss压1血补刀");
    bool st = g_stats_enabled != 0;
    SetWindowTextW(g_gui_buttons[6], st ? L"● 四维修改：开启   [PageUp]" : L"○ 四维修改：关闭   [PageUp]");
    wchar_t status[160];
    if (read_player()) swprintf_s(status, L"角色已就绪 · 已开启 %d / 6 项（全怪/刀刀互斥） · " DNFDEBUG_VERSION L"", (int)k + f + g + s + n + st);
    else wcscpy_s(status, L"等待进入角色 · 所有功能默认关闭");
    SetWindowTextW(g_gui_status, status);
    wchar_t sa[24], sc[24], sm[24], cfg[220];
    if (g_cfg.target[0] > 0.0) swprintf_s(sa, L"%.3gx", g_cfg.target[0]); else wcscpy_s(sa, L"不改");
    if (g_cfg.target[1] > 0.0) swprintf_s(sc, L"%.3gx", g_cfg.target[1]); else wcscpy_s(sc, L"不改");
    if (g_cfg.target[2] > 0.0) swprintf_s(sm, L"%.3gx", g_cfg.target[2]); else wcscpy_s(sm, L"不改");
    swprintf_s(cfg, L"速度目标：攻 %ls · 施 %ls · 移 %ls（改 dnfdebug.ini 自动生效）", sa, sc, sm);
    SetWindowTextW(g_gui_cfg, cfg);
}
static void gui_execute_command(HWND hwnd, UINT id) {
    switch (id) {
    case GUI_ID_KILL: InterlockedExchange(&g_toggle_kill, 1); break;
    case GUI_ID_KNIFE: InterlockedExchange(&g_toggle_knife, 1); break;
    case GUI_ID_GHOST: InterlockedExchange(&g_toggle_ghost, 1); break;
    case GUI_ID_SPEED: InterlockedExchange(&g_toggle_speed, 1); break;
    case GUI_ID_NOCD: InterlockedExchange(&g_toggle_nocd, 1); break;
    case GUI_ID_STATS: InterlockedExchange(&g_toggle_stats, 1); break;
    case GUI_ID_RELOAD: InterlockedExchange(&g_toggle_reload, 1); break;
    case GUI_ID_HIDE: ShowWindow(hwnd, SW_HIDE); break;
    case GUI_ID_SHOW: ShowWindow(hwnd, SW_SHOWNOACTIVATE); break;
    default: break;
    }
}
static void gui_tray_menu(HWND hwnd) {
    HMENU m = CreatePopupMenu(); if (!m) return;
    AppendMenuW(m, MF_STRING | (g_kill_enabled ? MF_CHECKED : 0), GUI_ID_KILL, L"全怪秒杀");
    AppendMenuW(m, MF_STRING | (g_knife_enabled ? MF_CHECKED : 0), GUI_ID_KNIFE, L"刀刀秒杀");
    AppendMenuW(m, MF_STRING | (g_ghost_enabled ? MF_CHECKED : 0), GUI_ID_GHOST, L"透明无敌");
    AppendMenuW(m, MF_STRING | (g_speed_enabled ? MF_CHECKED : 0), GUI_ID_SPEED, L"速度修改");
    AppendMenuW(m, MF_STRING | (g_nocd_enabled ? MF_CHECKED : 0), GUI_ID_NOCD, L"技能无CD");
    AppendMenuW(m, MF_STRING | (g_stats_enabled ? MF_CHECKED : 0), GUI_ID_STATS, L"四维修改");
    AppendMenuW(m, MF_SEPARATOR, 0, nullptr);
    AppendMenuW(m, MF_STRING, GUI_ID_SHOW, L"显示控制面板");
    AppendMenuW(m, MF_STRING, GUI_ID_HIDE, L"隐藏控制面板");
    POINT pt{}; GetCursorPos(&pt);
    SetForegroundWindow(hwnd);
    UINT cmd = (UINT)TrackPopupMenu(m, TPM_RIGHTBUTTON | TPM_RETURNCMD | TPM_NONOTIFY, pt.x, pt.y, 0, hwnd, nullptr);
    DestroyMenu(m);
    if (cmd) gui_execute_command(hwnd, cmd);
    PostMessageW(hwnd, WM_NULL, 0, 0);
}
static HWND gui_child(const wchar_t* cls, const wchar_t* text, DWORD style, int x, int y, int w, int h, HWND parent, int id) {
    HWND c = CreateWindowExW(0, cls, text, WS_CHILD | WS_VISIBLE | style, x, y, w, h, parent, (HMENU)(INT_PTR)id, (HINSTANCE)g_module, nullptr);
    if (c) SendMessageW(c, WM_SETFONT, (WPARAM)(g_gui_font ? g_gui_font : GetStockObject(DEFAULT_GUI_FONT)), TRUE);
    return c;
}
static LRESULT CALLBACK gui_wndproc(HWND hwnd, UINT msg, WPARAM wp, LPARAM lp) {
    switch (msg) {
    case WM_CREATE:
        g_gui_hwnd = hwnd;
        g_gui_font = CreateFontW(-15, 0, 0, 0, FW_NORMAL, FALSE, FALSE, FALSE, DEFAULT_CHARSET, OUT_DEFAULT_PRECIS, CLIP_DEFAULT_PRECIS,
            CLEARTYPE_QUALITY, DEFAULT_PITCH, L"Microsoft YaHei UI");
        g_gui_status = gui_child(L"STATIC", L"等待进入角色", SS_LEFT, 14, 10, 402, 22, hwnd, 0);
        g_gui_cfg = gui_child(L"STATIC", L"", SS_LEFT, 14, 32, 402, 22, hwnd, 0);
        g_gui_buttons[0] = gui_child(L"BUTTON", L"", BS_PUSHBUTTON, 14, 60, 402, 30, hwnd, GUI_ID_KILL);
        g_gui_buttons[7] = gui_child(L"BUTTON", L"", BS_PUSHBUTTON, 14, 94, 402, 30, hwnd, GUI_ID_KNIFE);
        g_gui_buttons[1] = gui_child(L"BUTTON", L"", BS_PUSHBUTTON, 14, 128, 402, 30, hwnd, GUI_ID_GHOST);
        g_gui_buttons[2] = gui_child(L"BUTTON", L"", BS_PUSHBUTTON, 14, 162, 402, 30, hwnd, GUI_ID_SPEED);
        g_gui_buttons[3] = gui_child(L"BUTTON", L"", BS_PUSHBUTTON, 14, 196, 402, 30, hwnd, GUI_ID_NOCD);
        g_gui_buttons[6] = gui_child(L"BUTTON", L"", BS_PUSHBUTTON, 14, 230, 402, 30, hwnd, GUI_ID_STATS);
        g_gui_buttons[4] = gui_child(L"BUTTON", L"重载配置   [End]", BS_PUSHBUTTON, 14, 268, 196, 28, hwnd, GUI_ID_RELOAD);
        g_gui_buttons[5] = gui_child(L"BUTTON", L"隐藏到托盘", BS_PUSHBUTTON, 220, 268, 196, 28, hwnd, GUI_ID_HIDE);
        gui_update_controls();
        gui_tray_add(hwnd);
        SetTimer(hwnd, 1, 300, nullptr);
        return 0;
    case WM_MOUSEACTIVATE:
        return MA_NOACTIVATE; // clicks work, but DNF stays the foreground window
    case WM_TIMER: {
        bool state[6] = { g_kill_enabled != 0, g_ghost_enabled != 0, g_speed_enabled != 0, g_nocd_enabled != 0, g_stats_enabled != 0, g_knife_enabled != 0 };
        bool dirty = false;
        for (int i = 0; i < 6; ++i) if (state[i] != g_gui_last[i]) { g_gui_last[i] = state[i]; dirty = true; }
        bool ready = read_player() != 0;
        uint64_t now = GetTickCount64();
        if (dirty || ready != g_gui_last_ready || now - g_gui_last_full_refresh >= 3000) {
            g_gui_last_ready = ready; g_gui_last_full_refresh = now;
            gui_update_controls(); gui_tray_tip(hwnd);
        }
        return 0;
    }
    case WM_COMMAND:
        if (HIWORD(wp) == BN_CLICKED || HIWORD(wp) == 0) gui_execute_command(hwnd, LOWORD(wp));
        return 0;
    case WM_CLOSE: ShowWindow(hwnd, SW_HIDE); return 0;
    case WM_TRAYICON:
        if (lp == WM_LBUTTONUP || lp == WM_LBUTTONDBLCLK) gui_execute_command(hwnd, IsWindowVisible(hwnd) ? GUI_ID_HIDE : GUI_ID_SHOW);
        else if (lp == WM_RBUTTONUP || lp == WM_CONTEXTMENU) gui_tray_menu(hwnd);
        return 0;
    case WM_DESTROY:
        KillTimer(hwnd, 1); gui_tray_remove(hwnd);
        if (g_gui_font) { DeleteObject(g_gui_font); g_gui_font = nullptr; }
        g_gui_hwnd = nullptr; PostQuitMessage(0);
        return 0;
    default: break;
    }
    return DefWindowProcW(hwnd, msg, wp, lp);
}
static DWORD WINAPI gui_worker(void*) {
    WNDCLASSW wc{};
    wc.lpfnWndProc = gui_wndproc; wc.hInstance = (HINSTANCE)g_module;
    wc.hCursor = LoadCursorW(nullptr, IDC_ARROW); wc.hbrBackground = (HBRUSH)(COLOR_BTNFACE + 1);
    wc.lpszClassName = L"DnfDebugPanel";
    RegisterClassW(&wc);
    RECT wa{}; SystemParametersInfoW(SPI_GETWORKAREA, 0, &wa, 0);
    RECT r = { 0, 0, 430, 310 };
    AdjustWindowRectEx(&r, WS_POPUP | WS_CAPTION | WS_SYSMENU, FALSE, WS_EX_TOPMOST | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE);
    int w = r.right - r.left, h = r.bottom - r.top;
    HWND hwnd = CreateWindowExW(WS_EX_TOPMOST | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE, L"DnfDebugPanel", L"DNF100 调试助手 " DNFDEBUG_VERSION,
        WS_POPUP | WS_CAPTION | WS_SYSMENU, wa.right - w - 16, wa.top + 16, w, h, nullptr, nullptr, (HINSTANCE)g_module, nullptr);
    if (!hwnd) { log_line("GUI CreateWindow failed err=%lu", GetLastError()); return 0; }
    ShowWindow(hwnd, SW_SHOWNOACTIVATE);
    MSG msg;
    while (GetMessageW(&msg, nullptr, 0, 0) > 0) { TranslateMessage(&msg); DispatchMessageW(&msg); }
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
    wchar_t logPath[MAX_PATH * 2]; swprintf_s(logPath, L"%ls\\dnfdebug-%lu.log", g_dir, (unsigned long)GetCurrentProcessId());
    g_log = CreateFileW(logPath, GENERIC_WRITE, FILE_SHARE_READ | FILE_SHARE_WRITE | FILE_SHARE_DELETE, nullptr, CREATE_ALWAYS, FILE_ATTRIBUTE_NORMAL, nullptr);
    swprintf_s(g_kill_flag, L"%ls\\dnfdebug-toggle.flag", g_dir);
    swprintf_s(g_knife_flag, L"%ls\\dnfdebug-knife.flag", g_dir);
    swprintf_s(g_ghost_flag, L"%ls\\dnfdebug-ghost.flag", g_dir);
    swprintf_s(g_speed_flag, L"%ls\\dnfdebug-speed.flag", g_dir);
    swprintf_s(g_reload_flag, L"%ls\\dnfdebug-reload.flag", g_dir);
    swprintf_s(g_nocd_flag, L"%ls\\dnfdebug-nocd.flag", g_dir);
    swprintf_s(g_ini_path, L"%ls\\dnfdebug.ini", g_dir);
    swprintf_s(g_stats_flag, L"%ls\\dnfdebug-stats.flag", g_dir);
    swprintf_s(g_attrdump_flag, L"%ls\\dnfdebug-attrdump.flag", g_dir);
    g_tick_msg = RegisterWindowMessageW(L"DnfDebug.GameTick.v13");
    log_line("loaded " DNFDEBUG_VERSION " into pid=%lu (%s)", (unsigned long)GetCurrentProcessId(), to_utf8(g_dir));

    LPTHREAD_START_ROUTINE threads[] = { worker, speed_guard_worker, discovery_worker, gui_worker };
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
