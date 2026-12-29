#pragma once
// 和自家服务端配合的三件事：认领窗口（多开时知道是哪个角色按的键）、右上角提示、世界地图点击瞬移。
// 发包和调用客户端函数只在游戏主线程做；地址先核对开头字节，不符就停用这一项。

static const uint32_t CLIENT_BIND = 0x31424C53, CLIENT_WARP = 0x31574C53, CLIENT_TIP = 0x314E4C53; // SLB1 SLW1 SLN1
static volatile LONG g_bind_req, g_bind_done, g_warp_on;

static bool client_send(std::initializer_list<uint32_t> values) {
    __try {
        void* m = g_link.manager();
        if (!m || g_link.begin(m, LINK_OPCODE) != 1) return false;
        for (const uint32_t* v = values.begin(); v != values.end(); ++v) g_link.u32(m, *v);
        g_link.send();
        return true;
    } __except (EXCEPTION_EXECUTE_HANDLER) { return false; }
}
// 两个 DLL 在同一个进程里，用进程号当编号，谁发都一样。
static bool client_bind(void) {
    if (!link_locate() || !ensure_tick_hook()) return false;
    InterlockedExchange(&g_bind_done, 0); InterlockedExchange(&g_bind_req, 1);
    request_game_tick();
    for (int i = 0; i < 50 && !g_bind_done; ++i) Sleep(10);
    InterlockedExchange(&g_bind_req, 0);
    return g_bind_done == 1;
}

#ifdef DNF_ASSIST
static bool client_take_tip(void) {
    const uint8_t* p = *g_shop.cursor;
    if (!p || p[0] != SHELF_MODE || memcmp(p + 1, &CLIENT_TIP, 4)) return false;
    uint32_t size; memcpy(&size, p + 5, 4);
    wchar_t text[256] = {}; memcpy(text, p + 9, min(size, (uint32_t)sizeof(text) - 2));
    show_tip(text, false);
    return true;
}
static int64_t (__fastcall *g_notice_next)(void*, void*, void*, void*);
static int64_t __fastcall client_notice_hook(void* a, void* b, void* c, void* d) { return client_take_tip() ? 0 : g_notice_next(a, b, c, d); }
static void client_notice_attach(void) {
    static bool tried; if (tried || g_shop.state <= 0 || !g_shop.notice) return;
    tried = true;
    g_notice_next = (decltype(g_notice_next))*g_shop.notice;
    *g_shop.notice = (void*)&client_notice_hook;
    log_line("top-right notices attached");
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

static void client_tick(void) {
    if (GetCurrentThreadId() != g_game_thread) return;
    if (g_link.state > 0 && InterlockedExchange(&g_bind_req, 0)) InterlockedExchange(&g_bind_done, client_send({ CLIENT_BIND, (uint32_t)GetCurrentProcessId() }) ? 1 : 2);
#ifdef DNF_ASSIST
    client_notice_attach();
    if (g_link.state > 0 && g_warp_state > 0) warp_tick();
#endif
}
