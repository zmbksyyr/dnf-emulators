// DnfWide — 37.9.13 自研宽屏（v0.0.2：核心宽度 + 相机 + 新增 UI/动画钩子）
// 不依赖成品 ClientEnhancement 的 WIDE 代码；参考 38.9.12 的 us100 源码算法，
// 37.9.13 的锚点来自脱壳 IDB 与运行态模块 slot 表（见 笔记/交接记录）。
#include <windows.h>
#include <cstdint>
#include <cstdio>
#include <cstdarg>
#include <initializer_list>

static HMODULE g_self;
static uint8_t* g_base;
static wchar_t g_dir[MAX_PATH];
static HANDLE g_log = INVALID_HANDLE_VALUE;
static volatile LONG g_started;

// ---- log -------------------------------------------------------------------------
static void Log(const char* fmt, ...) {
    if (g_log == INVALID_HANDLE_VALUE) return;
    char buf[2048];
    int n = 0;
    SYSTEMTIME st; GetLocalTime(&st);
    n += sprintf_s(buf + n, sizeof(buf) - n, "%02u:%02u:%02u.%03u ", st.wHour, st.wMinute, st.wSecond, st.wMilliseconds);
    va_list ap; va_start(ap, fmt);
    n += vsnprintf(buf + n, sizeof(buf) - n, fmt, ap);
    va_end(ap);
    if (n < (int)sizeof(buf) - 3) { buf[n++] = '\r'; buf[n++] = '\n'; }
    DWORD w; WriteFile(g_log, buf, (DWORD)n, &w, nullptr);
}

// ---- anchors (37.9.13, RVA from DNF.exe base) --------------------------------------
static constexpr uintptr_t RVA_UPDATE_SCENE_DIMS = 0x023D3570; // retyped below from slot 0xB0260
static constexpr uintptr_t RVA_SCENE_WIDTH        = 0x0A0CBEC0;
static constexpr uintptr_t RVA_SCENE_RES_W        = 0x0A0CBEB8;
static constexpr uintptr_t RVA_SCENE_RES_H        = 0x0A0CBEBC;
static constexpr uintptr_t RVA_RATIO              = 0x0B120F68;

static inline int ReadI32(uintptr_t rva) { return *(volatile int*)(g_base + rva); }
static inline void WriteI32(uintptr_t rva, int v) { *(volatile int*)(g_base + rva) = v; }

// ---- tiny call-site hook plumber --------------------------------------------------
struct Trampoline { uint8_t* stub; void* hook; void* original; };
static uint8_t* g_tramp;
static size_t g_trampUsed;

static uint8_t* AllocNearDnf() {
    const uintptr_t lo = 0x13F000000ULL, hi = 0x150000000ULL;
    for (uintptr_t p = lo; p < hi; p += 0x10000) {
        MEMORY_BASIC_INFORMATION mbi{};
        if (VirtualQuery((void*)p, &mbi, sizeof(mbi)) == 0) continue;
        if (mbi.State == MEM_FREE && mbi.RegionSize >= 0x1000) {
            void* r = VirtualAlloc((void*)p, 0x1000, MEM_RESERVE | MEM_COMMIT, PAGE_EXECUTE_READWRITE);
            if (r) return (uint8_t*)r;
        }
    }
    return nullptr;
}

static bool InstallSite(uint32_t siteRva, void* hook, void* original) {
    uint8_t* site = g_base + siteRva;
    if (site[0] != 0xE8) { Log("site 0x%X not E8 (got %02X), skip", siteRva, site[0]); return false; }
    if (!g_tramp) { g_tramp = AllocNearDnf(); if (!g_tramp) { Log("no trampoline page"); return false; } }
    uint8_t* stub = g_tramp + g_trampUsed;
    g_trampUsed += 16;
    // FF 25 00000000 <abs64>
    stub[0] = 0xFF; stub[1] = 0x25; *(uint32_t*)(stub + 2) = 0; *(uint64_t*)(stub + 6) = (uint64_t)(uintptr_t)hook;
    int64_t rel = (int64_t)(uintptr_t)stub - ((int64_t)(uintptr_t)site + 5);
    if (rel < INT32_MIN || rel > INT32_MAX) { Log("rel out of range site 0x%X", siteRva); return false; }
    int32_t r32 = (int32_t)rel;
    DWORD old;
    if (!VirtualProtect(site, 5, PAGE_EXECUTE_READWRITE, &old)) { Log("VirtualProtect failed site 0x%X err %lu", siteRva, GetLastError()); return false; }
    memcpy(site + 1, &r32, 4);
    FlushInstructionCache(GetCurrentProcess(), site, 5);
    VirtualProtect(site, 5, old, &old);
    Log("hooked site 0x%X -> stub %p hook %p orig %p", siteRva, stub, hook, original);
    return true;
}

// ---- 0xD570 HookUpdateSceneDims(pre) ----------------------------------------------
// Original: 0x1423D3570 (slot 0xB0260). Decomp: void sub_1423D3570(a1, a2, a3, a4)
typedef void(__fastcall* UpdateSceneDimsFn)(void*, unsigned, unsigned, unsigned);
static UpdateSceneDimsFn g_origUpdateSceneDims;

static void __fastcall HookUpdateSceneDims(void* a1, unsigned a2, unsigned a3, unsigned a4) {
    Log("D570 pre a1=%p a2=%u a3=%u a4=%u ratio=%d sceneW=%d res=%dx%d", a1, a2, a3, a4, ReadI32(RVA_RATIO), ReadI32(RVA_SCENE_WIDTH), ReadI32(RVA_SCENE_RES_W), ReadI32(RVA_SCENE_RES_H));
    g_origUpdateSceneDims(a1, a2, a3, a4);
}

// ---- 37.9.13 engine anchors (slots from running module .data) ----------------------
typedef uintptr_t(__fastcall* GetCameraFn)(uintptr_t manager, int index);
typedef uintptr_t(__fastcall* FindRoomFn)(uintptr_t camera);
typedef int(__fastcall* RoomWidthFn)(uintptr_t room);
static constexpr uintptr_t RVA_CAMERA_MANAGER_GLOBAL = 0x0A240188;
static constexpr uintptr_t RVA_FIND_ROOM = 0x01829440;
static constexpr uintptr_t RVA_ROOM_WIDTH = 0x02D95800;
static constexpr uintptr_t RVA_GET_CAMERA = 0x023D3420;

static int DesiredWidth() {
    int ratio = ReadI32(RVA_RATIO);
    int uiW = ReadI32(RVA_SCENE_WIDTH + 8);
    if (ratio == 1) return (uiW >= 960 && uiW <= 1280) ? uiW : 1067;
    if (ratio == 2) return (uiW >= 900 && uiW <= 1280) ? uiW : 960;
    return 800;
}

static volatile uintptr_t g_dbgManager, g_dbgCamera, g_dbgRoom, g_dbgV2, g_dbgTagged, g_dbgFallback, g_dbgRawFR, g_dbgRawRG;
static volatile int g_dbgWidth;
static inline bool PtrOk(uintptr_t p) { return p >= 0x10000 && p <= 0x7FFFFFFEFFFFULL; }
static int MapWidthNow(uintptr_t* outRoom = nullptr) {
    auto getCamera = (GetCameraFn)(g_base + RVA_GET_CAMERA);
    auto findRoom = (FindRoomFn)(g_base + RVA_FIND_ROOM);
    auto roomWidth = (RoomWidthFn)(g_base + RVA_ROOM_WIDTH);
    // 复刻成品 helper 0x16FCF0 的两条路径：cameraManager→camera→room，失败再用 q2102C0(q2102B0()) 标记过的 room→q2102C8()
    auto gameObj = (uintptr_t(__fastcall*)())(g_base + 0x03395A00);
    auto roomFromGame = (uintptr_t(__fastcall*)(uintptr_t))(g_base + 0x03A69160);
    auto fallbackRoom = (uintptr_t(__fastcall*)())(g_base + 0x03F38750);
    uintptr_t tagged = 0, rawRG = 0;
    uintptr_t v2 = gameObj();
    g_dbgV2 = v2;
    if (PtrOk(v2)) { uintptr_t v3 = roomFromGame(v2); rawRG = v3; if (PtrOk(v3)) tagged = v3; }
    g_dbgTagged = tagged; g_dbgRawRG = rawRG;
    uintptr_t manager = *(volatile uintptr_t*)(g_base + RVA_CAMERA_MANAGER_GLOBAL);
    g_dbgManager = manager;
    uintptr_t camera = 0, room = 0, rawFR = 0;
    if (PtrOk(manager)) {
        camera = getCamera(manager, -1);
        g_dbgCamera = camera;
        if (PtrOk(camera)) { room = findRoom(camera); rawFR = room; }
    }
    g_dbgRawFR = rawFR;
    g_dbgRoom = room;
    if (!PtrOk(room) && tagged) {
        uintptr_t r = fallbackRoom();
        g_dbgFallback = r;
        if (PtrOk(r)) room = r;
    }
    if (!PtrOk(room)) return 0;
    if (outRoom) *outRoom = room;
    int w = roomWidth(room);
    g_dbgWidth = w;
    return (w > 0 && w <= 0xFFFF) ? w : 0;
}

static int g_lastLoggedW = -1;
static int g_frames;
static volatile LONG g_syncCalls;
static void LogCameraStatus(LONG call);
static void SyncSceneWidth() {
    LONG call = InterlockedIncrement(&g_syncCalls);
    int cur = ReadI32(RVA_SCENE_WIDTH);
    int desired = DesiredWidth();
    uintptr_t room = 0;
    int mapW = MapWidthNow(&room);
    int target = cur;
    if (mapW > 850) target = desired;          // 先跑通 16:9 全宽；补边随后再做
    else if (desired > 850) target = 850;      // non-gameplay menu only
    if (target != cur) {
        WriteI32(RVA_SCENE_WIDTH, target);
        Log("frame sync mapW=%d desired=%d sceneW %d->%d room=%p", mapW, desired, cur, target, (void*)room);
    } else if (mapW != g_lastLoggedW) {
        Log("frame sync mapW=%d desired=%d sceneW=%d room=%p (same)", mapW, desired, cur, (void*)room);
    }
    if ((call % 4000) == 0) {
        Log("sync alive calls=%ld mapW=%d desired=%d sceneW=%d mgr=%p cam=%p rawFR=%p room=%p w=%d v2=%p tagged=%p rawRG=%p fb=%p", call, mapW, desired, ReadI32(RVA_SCENE_WIDTH), (void*)g_dbgManager, (void*)g_dbgCamera, (void*)g_dbgRawFR, (void*)g_dbgRoom, g_dbgWidth, (void*)g_dbgV2, (void*)g_dbgTagged, (void*)g_dbgRawRG, (void*)g_dbgFallback);
        LogCameraStatus(call);
    }
    g_lastLoggedW = mapW;
}

// 0xC670 original 0x1439194A0 (slot 0xB0288); 0xC6A0 original 0x14363D7A0 (slot 0xB0280).
typedef void(__fastcall* C670Fn)(void*, unsigned char);
typedef void(__fastcall* C6A0Fn)();
static C670Fn g_origC670;
static C6A0Fn g_origC6A0;

static volatile LONG g_hookCalls;
static void __fastcall HookC670(void* a1, unsigned char a2) {
    LONG c = InterlockedIncrement(&g_hookCalls);
    if ((c % 2000) == 0) Log("hook calls=%ld (C670) sceneW=%d", c, ReadI32(RVA_SCENE_WIDTH));
    SyncSceneWidth();
    g_origC670(a1, a2);
}
static void __fastcall HookC6A0() {
    LONG c = InterlockedIncrement(&g_hookCalls);
    if ((c % 2000) == 0) Log("hook calls=%ld (C6A0) sceneW=%d", c, ReadI32(RVA_SCENE_WIDTH));
    SyncSceneWidth();
    g_origC6A0();
}

// ---- camera helpers (ported from 37.9.13 WIDE helper 0x16FF80 / 0x170EC0) ----------
static constexpr int SENTINEL_X = (int)0x80000000;
static inline int FindRoomWidth(uintptr_t camera, uintptr_t* outRoom = nullptr) {
    auto findRoom = (FindRoomFn)(g_base + RVA_FIND_ROOM);
    auto roomWidth = (RoomWidthFn)(g_base + RVA_ROOM_WIDTH);
    if (!PtrOk(camera)) return 0;
    uintptr_t room = findRoom(camera);
    if (!PtrOk(room)) return 0;
    if (outRoom) *outRoom = room;
    int w = roomWidth(room);
    return (w > 0 && w <= 0xFFFF) ? w : 0;
}
// 0x16FF80: 当 roomW < sceneW（sceneW>850）且视角缩放>=1 时，给出居中的 camera X；否则 sentinel。
static int NarrowCameraX(uintptr_t camera) {
    int sceneW = ReadI32(RVA_SCENE_WIDTH);
    if (sceneW <= 850) return SENTINEL_X;
    uintptr_t room = 0;
    int roomW = FindRoomWidth(camera, &room);
    if (roomW <= 0) return SENTINEL_X;
    uintptr_t mgr = *(volatile uintptr_t*)(g_base + RVA_CAMERA_MANAGER_GLOBAL);
    if (!PtrOk(mgr)) return SENTINEL_X;
    auto getScale = (float(__fastcall*)(uintptr_t))(g_base + 0x023D3E30);
    float scale = getScale(mgr);
    if (roomW >= sceneW || !(scale >= 1.0f)) return SENTINEL_X;
    return roomW / 2 - sceneW / 2;
}

// 0xC450 GetMapWideCamVertCorr: original 0x142D96C80(rcx=layout?) 返回 wide9/wide10.
// 0x170EC0: sceneW<=850 或 <desired 时保留原值；sceneW>=desired 返回 0；中间按 (desired-sceneW)/(desired-850) 缩放。
typedef int(__fastcall* VertCorrFn)(uintptr_t);
static VertCorrFn g_origC450;
static volatile LONG g_c450Calls, g_c450NonZero;
static volatile int g_c450LastIn, g_c450LastOut;
static int __fastcall HookC450(uintptr_t a1) {
    int v = g_origC450(a1);
    LONG c = InterlockedIncrement(&g_c450Calls);
    int out = v;
    if (v != 0) {
        InterlockedIncrement(&g_c450NonZero);
        int desired = DesiredWidth();
        int sceneW = ReadI32(RVA_SCENE_WIDTH);
        if (desired > 850 && sceneW > 850) {
            if (sceneW >= desired) {
                out = 0;
            } else {
                int64_t num = (int64_t)v * (desired - sceneW);
                int64_t half = (desired - 850) / 2;
                int64_t d = desired - 850;
                out = (int)(num >= 0 ? (num + half) / d : (num - half) / d);
            }
        }
    }
    g_c450LastIn = v; g_c450LastOut = out;
    if ((c % 5000) == 0) Log("C450 calls=%ld nz=%ld last=%d->%d sceneW=%d desired=%d", c, g_c450NonZero, v, out, ReadI32(RVA_SCENE_WIDTH), DesiredWidth());
    return out;
}

// 0xC4D0 IsWideModeForMinCamY: 原函数 0x1450F6F00() → bool。
// 原返回值 && (!enabled || fuse || !fullyWide)（fullyWide 时压制成 false）。
typedef unsigned char(__fastcall* IsWideFn)();
static IsWideFn g_origC4D0;
static volatile LONG g_c4d0Calls, g_c4d0OrigTrue, g_c4d0Suppressed;
static bool FullyWide() {
    int desired = DesiredWidth();
    return desired > 850 && ReadI32(RVA_SCENE_WIDTH) >= desired;
}
static unsigned char __fastcall HookC4D0() {
    unsigned char r = g_origC4D0();
    LONG c = InterlockedIncrement(&g_c4d0Calls);
    if (r) InterlockedIncrement(&g_c4d0OrigTrue);
    if (!r) return 0;
    if (FullyWide()) {
        InterlockedIncrement(&g_c4d0Suppressed);
        if ((c % 5000) == 0) Log("C4D0 calls=%ld origTrue=%ld suppressed=%ld sceneW=%d desired=%d -> 0", c, g_c4d0OrigTrue, g_c4d0Suppressed, ReadI32(RVA_SCENE_WIDTH), DesiredWidth());
        return 0;
    }
    if ((c % 5000) == 0) Log("C4D0 calls=%ld origTrue=%ld suppressed=%ld -> %u", c, g_c4d0OrigTrue, g_c4d0Suppressed, (unsigned)r);
    return r;
}

// 0xD2E0 StageCamSetPosition: 原函数 0x14182A3F0(a1=camera, a2=x, a3=y)。
typedef void(__fastcall* StageCamFn)(void*, unsigned, unsigned);
static StageCamFn g_origD2E0;
static volatile LONG g_d2e0Calls, g_d2e0Overrides;
static void __fastcall HookD2E0(void* camera, unsigned x, unsigned y) {
    LONG c = InterlockedIncrement(&g_d2e0Calls);
    int over = NarrowCameraX((uintptr_t)camera);
    if (over != SENTINEL_X) {
        unsigned oldx = x;
        x = (unsigned)over;
        LONG o = InterlockedIncrement(&g_d2e0Overrides);
        if ((o % 2000) == 0) Log("D2E0 override #%ld calls=%ld cam=%p x=%d->%d y=%u sceneW=%d", o, c, camera, (int)oldx, over, y, ReadI32(RVA_SCENE_WIDTH));
    }
    g_origD2E0(camera, x, y);
}

// 0xBE50 CameraUpdate: 原函数 0x14182B230(a1=camera)。
typedef void(__fastcall* CameraUpdateFn)(void*);
static CameraUpdateFn g_origBE50;
static volatile LONG g_be50Calls, g_be50Overrides;
static void __fastcall HookBE50(void* camera) {
    LONG c = InterlockedIncrement(&g_be50Calls);
    g_origBE50(camera);
    int over = NarrowCameraX((uintptr_t)camera);
    if (over != SENTINEL_X) {
        *(volatile int*)camera = over;
        LONG o = InterlockedIncrement(&g_be50Overrides);
        if ((o % 2000) == 0) Log("BE50 override #%ld calls=%ld cam=%p x->%d sceneW=%d", o, c, camera, over, ReadI32(RVA_SCENE_WIDTH));
    }
}

// ---- new in v0.0.2: BCB0 / C040 / CD20 / D5F0 -------------------------------------
static volatile LONG g_bcb0Calls, g_bcb0Temps, g_c040Calls, g_c040Adjusted;
static volatile LONG g_cd20Calls, g_cd20Clamped, g_d5f0Calls, g_d5f0Applied;

// 0xBCB0 (original 0x1450D7410): XUI/scene dimension query seen while sceneW is not yet allocW.
typedef __int64(__fastcall* Bcb0Fn)(void*, unsigned);
static Bcb0Fn g_origBCB0;
static __int64 __fastcall HookBCB0(void* a1, unsigned a2) {
    LONG c = InterlockedIncrement(&g_bcb0Calls);
    int cur = ReadI32(RVA_SCENE_WIDTH);
    int desired = DesiredWidth();
    if (a2 == 1 && desired > 850 && cur > 0 && cur != desired) {
        WriteI32(RVA_SCENE_WIDTH, desired);
        LONG t = InterlockedIncrement(&g_bcb0Temps);
        __int64 r = g_origBCB0(a1, a2);
        WriteI32(RVA_SCENE_WIDTH, cur);
        if ((t % 500) == 0) Log("BCB0 temp sceneW %d->%d restored (calls=%ld temps=%ld)", cur, desired, c, t);
        return r;
    }
    return g_origBCB0(a1, a2);
}

// 0xC040 (original 0x144DE9D50): cut-in anim render; 400 -> sceneW/2 when fully wide.
typedef void(__fastcall* CutInFn)(void*, void*, unsigned, unsigned, char, int, char, int, int, int, char, char);
static CutInFn g_origC040;
static void __fastcall HookC040(void* a1, void* a2, unsigned a3, unsigned a4, char a5, int a6, char a7, int a8, int a9, int a10, char a11, char a12) {
    LONG c = InterlockedIncrement(&g_c040Calls);
    unsigned na3 = a3;
    int cur = ReadI32(RVA_SCENE_WIDTH);
    int desired = DesiredWidth();
    if (a3 == 400 && desired > 850 && cur >= desired) {
        na3 = (unsigned)(cur / 2);
        LONG adj = InterlockedIncrement(&g_c040Adjusted);
        if ((adj % 200) == 0) Log("C040 cutin x %u->%u (calls=%ld adjusted=%ld sceneW=%d)", a3, na3, c, adj, cur);
    }
    g_origC040(a1, a2, na3, a4, a5, a6, a7, a8, a9, a10, a11, a12);
}

// 0xCD20 (original 0x14509E1D0): center popup when its x would leave the output width.
typedef __int64(__fastcall* PopupClampFn)(void*, unsigned, unsigned);
static PopupClampFn g_origCD20;
static __int64 __fastcall HookCD20(void* a1, unsigned a2, unsigned a3) {
    LONG c = InterlockedIncrement(&g_cd20Calls);
    unsigned na2 = a2;
    if (PtrOk((uintptr_t)a1)) {
        unsigned char flag = *(volatile unsigned char*)((uint8_t*)a1 + 0x121);
        int mode = *(volatile int*)((uint8_t*)a1 + 0x124);
        int elemW = *(volatile int*)((uint8_t*)a1 + 0x94);
        int resW = ReadI32(RVA_SCENE_RES_W);
        if (flag != 0 && mode == 8 && elemW > 0 && elemW <= resW) {
            int span = resW - elemW;
            if ((int)a2 < 0 || (int)a2 > span) {
                na2 = (unsigned)(span / 2);
                LONG cl = InterlockedIncrement(&g_cd20Clamped);
                if ((cl % 200) == 0) Log("CD20 clamp x %d->%u elemW=%d resW=%d calls=%ld clamped=%ld", (int)a2, na2, elemW, resW, c, cl);
            }
        }
    }
    return g_origCD20(a1, na2, a3);
}

// 0xD5F0 (original 0x14510EF70): UpdateSceneDims + SetRtOffset; pre-apply target sceneW.
typedef __int64(__fastcall* SetRtOffsetFn)(void*, void*, int);
static SetRtOffsetFn g_origD5F0;
static __int64 __fastcall HookD5F0(void* a1, void* a2, int a3) {
    LONG c = InterlockedIncrement(&g_d5f0Calls);
    int cur = ReadI32(RVA_SCENE_WIDTH);
    int desired = DesiredWidth();
    if (desired > 850 && cur > 0 && cur != desired) {
        WriteI32(RVA_SCENE_WIDTH, desired);
        LONG ap = InterlockedIncrement(&g_d5f0Applied);
        Log("D5F0 pre-sync sceneW %d->%d calls=%ld applied=%ld ratio=%d res=%dx%d", cur, desired, c, ap, ReadI32(RVA_RATIO), ReadI32(RVA_SCENE_RES_W), ReadI32(RVA_SCENE_RES_H));
    } else if ((c % 200) == 0) {
        Log("D5F0 calls=%ld sceneW=%d desired=%d ratio=%d res=%dx%d", c, cur, desired, ReadI32(RVA_RATIO), ReadI32(RVA_SCENE_RES_W), ReadI32(RVA_SCENE_RES_H));
    }
    return g_origD5F0(a1, a2, a3);
}

static void LogCameraStatus(LONG call) {
    Log("camera syncCall=%ld c450=%ld nz=%ld last=%d->%d c4d0=%ld true=%ld supp=%ld d2e0=%ld ov=%ld be50=%ld ov=%ld",
        call, g_c450Calls, g_c450NonZero, g_c450LastIn, g_c450LastOut,
        g_c4d0Calls, g_c4d0OrigTrue, g_c4d0Suppressed,
        g_d2e0Calls, g_d2e0Overrides, g_be50Calls, g_be50Overrides);
    Log("newhooks bcb0=%ld/%ld c040=%ld/%ld cd20=%ld/%ld d5f0=%ld/%ld",
        g_bcb0Calls, g_bcb0Temps, g_c040Calls, g_c040Adjusted,
        g_cd20Calls, g_cd20Clamped, g_d5f0Calls, g_d5f0Applied);
}

// ---- startup ----------------------------------------------------------------------
static void Start() {
    g_base = (uint8_t*)GetModuleHandleW(nullptr);
    GetModuleFileNameW(g_self, g_dir, MAX_PATH);
    if (wchar_t* s = wcsrchr(g_dir, L'\\')) *s = 0;
    wchar_t logPath[MAX_PATH + 64];
    swprintf_s(logPath, L"%s\\dnfwide-%lu.log", g_dir, (unsigned long)GetCurrentProcessId());
    g_log = CreateFileW(logPath, GENERIC_WRITE, FILE_SHARE_READ | FILE_SHARE_WRITE | FILE_SHARE_DELETE, nullptr, CREATE_ALWAYS, FILE_ATTRIBUTE_NORMAL, nullptr);
    Log("DnfWide v0.0.2 pid=%lu base=%p", (unsigned long)GetCurrentProcessId(), g_base);
    if (g_base != (uint8_t*)0x140000000ULL) { Log("unexpected DNF base %p; abort", g_base); return; }

    g_origUpdateSceneDims = (UpdateSceneDimsFn)(g_base + RVA_UPDATE_SCENE_DIMS);
    InstallSite(0x3A6855D, (void*)&HookUpdateSceneDims, (void*)g_origUpdateSceneDims);
    g_origC670 = (C670Fn)(g_base + 0x039194A0);
    g_origC6A0 = (C6A0Fn)(g_base + 0x0363D7A0);
    InstallSite(0x39175BE, (void*)&HookC670, (void*)g_origC670);
    InstallSite(0x39174A5, (void*)&HookC6A0, (void*)g_origC6A0);

    g_origC450 = (VertCorrFn)(g_base + 0x02D96C80);
    for (uint32_t site : {0x18296E7u, 0x182ADA8u, 0x182ADB3u, 0x182AE1Fu, 0x182AE2Au, 0x3F440DAu, 0x3F44205u})
        InstallSite(site, (void*)&HookC450, (void*)g_origC450);

    g_origC4D0 = (IsWideFn)(g_base + 0x050F6F00);
    for (uint32_t site : {0x182ACD2u, 0x3F446DAu})
        InstallSite(site, (void*)&HookC4D0, (void*)g_origC4D0);

    g_origD2E0 = (StageCamFn)(g_base + 0x0182A3F0);
    for (uint32_t site : {0xA94C87u, 0x34CA3C9u, 0x3F447BAu, 0x3F49294u})
        InstallSite(site, (void*)&HookD2E0, (void*)g_origD2E0);

    g_origBE50 = (CameraUpdateFn)(g_base + 0x0182B230);
    InstallSite(0x23D3521, (void*)&HookBE50, (void*)g_origBE50);

    g_origBCB0 = (Bcb0Fn)(g_base + 0x050D7410);
    InstallSite(0x391A01E, (void*)&HookBCB0, (void*)g_origBCB0);
    g_origC040 = (CutInFn)(g_base + 0x04DE9D50);
    InstallSite(0x9D8E3B, (void*)&HookC040, (void*)g_origC040);
    InstallSite(0x9D8F1B, (void*)&HookC040, (void*)g_origC040);
    g_origCD20 = (PopupClampFn)(g_base + 0x0509E1D0);
    InstallSite(0x4A8B77B, (void*)&HookCD20, (void*)g_origCD20);
    g_origD5F0 = (SetRtOffsetFn)(g_base + 0x0510EF70);
    InstallSite(0x23D376C, (void*)&HookD5F0, (void*)g_origD5F0);

    Log("install done ratio=%d sceneW=%d res=%dx%d mgr=%p", ReadI32(RVA_RATIO), ReadI32(RVA_SCENE_WIDTH), ReadI32(RVA_SCENE_RES_W), ReadI32(RVA_SCENE_RES_H), *(void**)(g_base + RVA_CAMERA_MANAGER_GLOBAL));
}

static DWORD WINAPI BootThread(void*) {
    Start();
    return 0;
}

extern "C" __declspec(dllexport) LRESULT CALLBACK DnfDebugGetMsgHook(int code, WPARAM wp, LPARAM lp) {
    return CallNextHookEx(nullptr, code, wp, lp);
}

static bool HostIsDnf() {
    wchar_t exe[MAX_PATH * 2];
    GetModuleFileNameW(nullptr, exe, MAX_PATH * 2);
    const wchar_t* name = wcsrchr(exe, L'\\'); name = name ? name + 1 : exe;
    return _wcsicmp(name, L"DNF.exe") == 0;
}

BOOL WINAPI DllMain(HINSTANCE inst, DWORD reason, LPVOID) {
    if (reason == DLL_PROCESS_ATTACH) {
        g_self = inst;
        DisableThreadLibraryCalls(inst);
        if (HostIsDnf()) {
            HMODULE pinned = nullptr;
            GetModuleHandleExW(GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS | GET_MODULE_HANDLE_EX_FLAG_PIN, (LPCWSTR)(void*)&DllMain, &pinned);
            HANDLE th = CreateThread(nullptr, 0, BootThread, nullptr, 0, nullptr);
            if (th) CloseHandle(th);
        }
    }
    return TRUE;
}
