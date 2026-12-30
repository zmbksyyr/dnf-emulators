#pragma once
// 提示写进聊天框的系统消息栏，与客户端自己的“获得[…]”是同一个函数、同一个位置。
// 任何线程都可以排队，只在游戏主线程写；地址先核对开头字节，不符就停用。
static HWND g_ui_owner;
// 只开速度、无CD时不会装主线程钩子，这里自己找一次游戏窗口。
static HWND game_window(void) {
    if (!g_game_hwnd || !IsWindow(g_game_hwnd)) { HWND w = nullptr; EnumWindows(find_game_window, (LPARAM)&w); g_game_hwnd = w; }
    return g_game_hwnd;
}
// 游戏文字的样子：12 号宋体加一圈黑边。
static void outlined(HDC dc, RECT r, const wchar_t* s, int n, COLORREF c, UINT flags) {
    SetTextColor(dc, 0);
    static const POINT around[4] = { { -1, 0 }, { 1, 0 }, { 0, -1 }, { 0, 1 } };
    for (POINT p : around) { RECT q = r; OffsetRect(&q, p.x, p.y); DrawTextW(dc, s, n, &q, flags); }
    SetTextColor(dc, c); DrawTextW(dc, s, n, &r, flags);
}
struct TipCode { uint32_t rva; uint8_t head[12]; };
static const TipCode TIP_CODE[] = {
    { 0x498CC30, { 0x48,0x8B,0x81,0x90,0x00,0x00,0x00,0xC3,0xCC,0xCC,0xCC,0xCC } }, // 取聊天窗
    { 0x40709F0, { 0x48,0x89,0x5C,0x24,0x08,0x57,0x48,0x81,0xEC,0xA0,0x00,0x00 } }, // 写一行系统消息
};
static const uint32_t TIP_UI = 0xA2710F8;
static const size_t TIP_ROWS = 16;
static SRWLOCK g_tip_lock = SRWLOCK_INIT;
static std::vector<std::wstring> g_tips;
static int g_tip_state; // 0 未核对 1 可用 -1 停用
static bool tip_ready(void) {
    if (g_tip_state) return g_tip_state > 0;
    g_tip_state = 1;
    for (const TipCode& c : TIP_CODE) {
        bool ok = false;
        __try { ok = !memcmp(g_base + c.rva, c.head, sizeof(c.head)); } __except (EXCEPTION_EXECUTE_HANDLER) {}
        if (!ok) { g_tip_state = -1; log_line("system messages disabled: code mismatch at +0x%X", c.rva); return false; }
    }
    log_line("system messages ready");
    return true;
}
static void* tip_chat(void) {
    __try {
        void* ui = *(void**)(g_base + TIP_UI);
        return ui ? ((void* (__fastcall*)(void*))(g_base + TIP_CODE[0].rva))(ui) : nullptr;
    } __except (EXCEPTION_EXECUTE_HANDLER) { return nullptr; }
}
static bool tip_write(void* chat, const wchar_t* text) {
    __try { ((void (__fastcall*)(void*, const wchar_t*))(g_base + TIP_CODE[1].rva))(chat, text); return true; }
    __except (EXCEPTION_EXECUTE_HANDLER) { g_tip_state = -1; log_line("system messages disabled: exception"); return false; }
}
static void tip_tick(void) {
    if (GetCurrentThreadId() != g_game_thread || !tip_ready()) return;
    void* chat = tip_chat(); if (!chat) return; // 聊天框还没建好，留到下次
    std::vector<std::wstring> lines;
    AcquireSRWLockExclusive(&g_tip_lock); lines.swap(g_tips); ReleaseSRWLockExclusive(&g_tip_lock);
    for (const std::wstring& line : lines) if (!tip_write(chat, line.c_str())) return;
}
static void show_tip(const wchar_t* text) {
    AcquireSRWLockExclusive(&g_tip_lock);
    if (g_tips.size() < TIP_ROWS && (g_tips.empty() || g_tips.back() != text)) g_tips.push_back(text);
    ReleaseSRWLockExclusive(&g_tip_lock);
    request_game_tick();
}
