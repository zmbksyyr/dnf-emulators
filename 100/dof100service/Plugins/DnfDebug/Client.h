#pragma once
// 内辅的快捷操作和世界地图瞬移使用当前游戏连接。本机调试版清房仍由管道认领窗口。
// 发包和调用客户端函数只在游戏主线程做；地址先核对开头字节，不符就停用这一项。

static volatile LONG g_warp_on;

static bool client_send(std::initializer_list<uint32_t> values) {
    __try {
        void* m = g_link.manager();
        if (!m || g_link.begin(m, LINK_OPCODE) != 1) return false;
        for (const uint32_t* v = values.begin(); v != values.end(); ++v) g_link.u32(m, *v);
        g_link.send();
        return true;
    } __except (EXCEPTION_EXECUTE_HANDLER) { return false; }
}
#ifndef DNF_ASSIST
static const uint32_t CLIENT_BIND = 0x31424C53; // SLB1
static volatile LONG g_bind_req, g_bind_done;
static bool client_bind(void) {
    if (!link_locate() || !ensure_tick_hook()) return false;
    InterlockedExchange(&g_bind_done, 0); InterlockedExchange(&g_bind_req, 1);
    request_game_tick();
    for (int i = 0; i < 50 && !g_bind_done; ++i) Sleep(10);
    InterlockedExchange(&g_bind_req, 0);
    return g_bind_done == 1;
}
#else
static const uint32_t CLIENT_SHORTCUT = 0x31414C53, CLIENT_WARP = 0x31574C53; // SLA1 SLW1
static volatile LONG g_shortcut_req;

// 工作线程保留一个待处理动作，主线程取走后才允许下一次提交。
// 超时只撤销尚未被主线程取走的请求。已经取走的请求不重发，也不改走管道。
static void client_shortcut(uint32_t action, uint32_t mask, uint32_t pet_mask) {
    if (!link_locate() || !ensure_tick_hook()) { show_tip(L"游戏连接还未就绪，快捷操作未发送。"); return; }
    LONG request = (LONG)(action | (mask << 8) | (pet_mask << 16));
    InterlockedExchange(&g_shortcut_req, request);
    request_game_tick();
    for (int i = 0; i < 50 && g_shortcut_req; ++i) Sleep(10);
    if (InterlockedCompareExchange(&g_shortcut_req, 0, request) == request)
        show_tip(L"游戏没有及时响应，快捷操作未发送。");
}

// ---- 世界地图点击瞬移 ----
// 客户端自带“在世界地图上点选目的地”的模式（瞬间移动药剂用的就是它）。模式号填一个原版没用的值，
// 点击后客户端照常检查等级和任务、记下目的地，但不弹确认框，由这里取走发给服务端。
struct WarpCode { uint32_t rva; uint8_t head[12]; };
static const WarpCode WARP_CODE[] = {
    { 0x498DFE0, { 0x48,0x8B,0x81,0x80,0x14,0x02,0x00,0xC3,0xCC,0xCC,0xCC,0xCC } },  // 取地图窗口
    { 0x3335B40, { 0x48,0x8B,0x49,0x38,0x48,0x85,0xC9,0x0F,0x85,0xB3,0x71,0xD6 } },  // 地图是否开着
    { 0x3338730, { 0x40,0x53,0x48,0x83,0xEC,0x20,0x85,0xD2,0x89,0x91,0xC8,0x03 } },  // 设置点选模式
    { 0x3338160, { 0x48,0xC7,0x81,0xCC,0x03,0x00,0x00,0xFF,0xFF,0xFF,0xFF,0x48 } },  // 清空选中的位置
    { 0x3338770, { 0x48,0x89,0x5C,0x24,0x08,0x48,0x89,0x6C,0x24,0x10,0x48,0x89 } },  // 显示或关闭地图
};
static const uint32_t WARP_UI = 0xA2710F8, WARP_FIELD = 0x3C8, WARP_MODE = 8;
static int g_warp_state; // 0 未核对 1 可用 -1 停用
static bool warp_ready(void) {
    if (g_warp_state) return g_warp_state > 0;
    g_warp_state = 1;
    for (const WarpCode& c : WARP_CODE) {
        bool ok = false;
        __try { ok = !memcmp(g_base + c.rva, c.head, sizeof(c.head)); } __except (EXCEPTION_EXECUTE_HANDLER) {}
        if (!ok) { g_warp_state = -1; log_line("map warp disabled: code mismatch at +0x%X", c.rva); return false; }
    }
    log_line("map warp ready");
    return true;
}
static void warp_tick(void) {
    static bool ours; // 地图当前的点选模式是我们设的
    if (!g_warp_on && !ours) return;
    __try {
        void* ui = *(void**)(g_base + WARP_UI); if (!ui) return;
        uint8_t* map = ((uint8_t* (__fastcall*)(void*))(g_base + WARP_CODE[0].rva))(ui);
        if (!map) return;
        auto set_mode = (void (__fastcall*)(void*, int))(g_base + WARP_CODE[2].rva);
        auto clear = (void (__fastcall*)(void*))(g_base + WARP_CODE[3].rva);
        int32_t* at = (int32_t*)(map + WARP_FIELD); // 模式、城镇、区域、横、纵
        bool open = ((bool (__fastcall*)(void*))(g_base + WARP_CODE[1].rva))(map);
        if (!open) { if (at[0] == (int32_t)WARP_MODE) { set_mode(map, 0); clear(map); } ours = false; return; }
        if (!g_warp_on) { if (at[0] == (int32_t)WARP_MODE) { set_mode(map, 0); clear(map); } ours = false; return; }
        if (!at[0]) { clear(map); set_mode(map, (int)WARP_MODE); ours = true; return; } // 正在用药剂等原版传送时不插手
        if (at[0] != (int32_t)WARP_MODE || at[1] < 0 || at[3] < 0 || at[4] < 0) return;
        uint32_t town = at[1], area = at[2], x = at[3], y = at[4];
        ((void (__fastcall*)(void*, int))(g_base + WARP_CODE[4].rva))(map, 0);
        set_mode(map, 0); clear(map); ours = false;
        bool sent = client_send({ CLIENT_WARP, town, area, x, y });
        log_line("map warp town=%u area=%u x=%u y=%u sent=%d", town, area, x, y, (int)sent);
    } __except (EXCEPTION_EXECUTE_HANDLER) { g_warp_state = -1; InterlockedExchange(&g_warp_on, 0); log_line("map warp disabled: exception"); }
}
#endif

#ifdef DNF_ASSIST
// ---- 快捷分解用原生的分解结果弹窗 ----
// 分解回执 1/26 总会打开 630 号结果窗，但它每帧检查分解机窗口（908）是否开着，没开就关掉自己。
// 快捷分解没有分解机窗口，所以按键前把这处检查改成一直保留，几秒后还原，客户端随即自己关闭弹窗。
static const uint32_t RESULT_KEEP = 0x4B03F2F, RESULT_JUMP = 19;
static const uint8_t RESULT_CODE[] = { 0x48,0x8B,0x0D,0xC2,0xD1,0x76,0x05,0xBA,0x8C,0x03,0x00,0x00,0xE8,0x80,0xC2,0xE8,0xFF,0x84,0xC0,0x75,0x12,0x48,0x8B,0x03 };
static const ULONGLONG RESULT_SHOWN = 5000;
static SRWLOCK g_result_lock = SRWLOCK_INIT;
static ULONGLONG g_result_until; // 0 = 没有放开
static bool result_write(uint8_t from, uint8_t to) {
    __try {
        uint8_t* code = g_base + RESULT_KEEP; uint8_t want[sizeof(RESULT_CODE)];
        memcpy(want, RESULT_CODE, sizeof(want)); want[RESULT_JUMP] = from;
        if (memcmp(code, want, sizeof(want))) return false;
        DWORD old = 0;
        if (!VirtualProtect(code + RESULT_JUMP, 1, PAGE_EXECUTE_READWRITE, &old)) return false;
        *(volatile uint8_t*)(code + RESULT_JUMP) = to; // 只有一个字节，游戏线程不会读到半条指令
        FlushInstructionCache(GetCurrentProcess(), code + RESULT_JUMP, 1);
        DWORD ignored = 0; VirtualProtect(code + RESULT_JUMP, 1, old, &ignored);
        return true;
    } __except (EXCEPTION_EXECUTE_HANDLER) { return false; }
}
static void result_keep(void) {
    AcquireSRWLockExclusive(&g_result_lock);
    if (g_result_until || result_write(0x75, 0xEB)) g_result_until = GetTickCount64() + RESULT_SHOWN;
    else log_line("disjoint result window: code mismatch, popup unavailable");
    ReleaseSRWLockExclusive(&g_result_lock);
}
// 结果窗的位置照抄分解机窗口；那个窗口没开时坐标无效，弹窗会落在屏幕外，所以改放到屏幕中间。
static const uint32_t RESULT_UI = 0xA2710F8, RESULT_LIST = 496, RESULT_ID = 630, MACHINE_ID = 908, RESULT_VTABLE = 0x86FB070, RESULT_MOVE = 0x509E1D0, RESULT_SCREEN = 0xA0CBEB8;
static const uint8_t RESULT_MOVE_CODE[] = { 0x40,0x53,0x48,0x83,0xEC,0x20,0x89,0x54,0x24,0x30,0x48,0x8B,0xD9,0x44,0x89,0x44,0x24,0x34 };
static uint8_t* volatile g_result_shown;
static void result_place(void) { // 游戏线程
    static ULONGLONG since;
    if (!g_result_until && !g_result_shown) return;
    __try {
        uint8_t* ui = *(uint8_t**)(g_base + RESULT_UI); if (!ui) return;
        auto opened = [ui](uint32_t id) -> uint8_t* {
            uint8_t** list = (uint8_t**)(ui + RESULT_LIST + 32ull * id);
            return list[0] != list[1] ? *(uint8_t**)list[0] : nullptr;
        };
        uint8_t* win = opened(RESULT_ID);
        if (win == g_result_shown) return;
        if (!win) { log_line("disjoint result window closed after %llu ms", GetTickCount64() - since); g_result_shown = nullptr; return; }
        g_result_shown = win; since = GetTickCount64();
        uint8_t* frame = *(uint64_t*)win == (uint64_t)(uintptr_t)g_base + RESULT_VTABLE ? *(uint8_t**)(win + 136) : nullptr;
        if (!frame || memcmp(g_base + RESULT_MOVE, RESULT_MOVE_CODE, sizeof(RESULT_MOVE_CODE))) { log_line("disjoint result window: layout mismatch"); return; }
        int* at = (int*)(frame + 0x8C); int* screen = (int*)(g_base + RESULT_SCREEN); // 横、纵、宽、高
        bool machine = opened(MACHINE_ID) != nullptr; int x = at[0], y = at[1];
        if (!machine) ((void (__fastcall*)(void*, int, int))(g_base + RESULT_MOVE))(frame, (screen[0] - at[2]) / 2, (screen[1] - at[3]) / 3);
        log_line("disjoint result window opened at %d,%d size %dx%d screen %dx%d machine=%d now %d,%d visible=%d", x, y, at[2], at[3], screen[0], screen[1], (int)machine, at[0], at[1], (int)frame[0x88]);
    } __except (EXCEPTION_EXECUTE_HANDLER) { g_result_shown = nullptr; }
}
static void result_tick(void) {
    if (g_result_until || g_result_shown) request_game_tick();
    AcquireSRWLockExclusive(&g_result_lock);
    if (g_result_until && GetTickCount64() >= g_result_until) { result_write(0xEB, 0x75); g_result_until = 0; }
    ReleaseSRWLockExclusive(&g_result_lock);
}
#endif

static void client_tick(void) {
    if (GetCurrentThreadId() != g_game_thread) return;
#ifndef DNF_ASSIST
    if (g_link.state > 0 && InterlockedExchange(&g_bind_req, 0)) InterlockedExchange(&g_bind_done, client_send({ CLIENT_BIND, (uint32_t)GetCurrentProcessId() }) ? 1 : 2);
#else
    if (LONG request = InterlockedExchange(&g_shortcut_req, 0)) {
        static uint32_t id;
        ++id;
        bool sent = g_link.state > 0 && read_player() && client_send({ CLIENT_SHORTCUT, id, (uint32_t)request });
        log_line("SLA1 request=%u action=%ld sent=%d", id, request & 255, (int)sent);
        if (!sent) show_tip(L"未能发送快捷操作，请检查角色和游戏连接。");
    }
    result_place();
    if (g_link.state > 0 && g_warp_state > 0) warp_tick();
#endif
}
