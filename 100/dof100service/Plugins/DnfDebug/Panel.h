#pragma once
// 内辅和秒杀界面：键位、提示条、便利功能请求和自绘面板。由 DnfDebug.cpp 在功能代码之后包含。
// 窗口框、选项卡、按钮、勾选框都用客户端自带的原版界面图（Skin.h）。
// 不卡的关键：面板默认隐藏；显示时也只在状态真的变化后重画一次，没有定时整块刷新。

// ---- 动作与键位 ----------------------------------------------------------------
enum Action { A_PANEL, A_KILL, A_KNIFE, A_DMG, A_GHOST, A_SPEED, A_NOCD, A_STATS, A_CLEAR,
    A_PICKUP, A_SELL, A_DISJOINT, A_LEFT, A_RIGHT, A_UP, A_DOWN, A_WARP, A_COUNT };
enum { M_CTRL = 1, M_ALT = 2, M_SHIFT = 4 };
struct Hotkey { int vk, mods, on; };
struct ActionInfo { const wchar_t* key; const wchar_t* label; Hotkey def; const wchar_t* verb; };
static const ActionInfo g_actions[A_COUNT] = {
    { L"Panel", L"打开" APP_NAME, { ASSIST ? 'Z' : VK_END, M_CTRL, 1 }, nullptr },
    { L"Kill", L"全怪秒杀", { VK_INSERT, 0, 1 }, nullptr },
    { L"Knife", L"刀刀秒杀", { VK_F8, 0, 1 }, nullptr },
    { L"Damage", L"伤害秒杀", { VK_F10, 0, 1 }, nullptr },
    { L"Ghost", L"透明无敌", { VK_DELETE, 0, 1 }, nullptr },
    { L"Speed", L"速度修改", { VK_HOME, 0, 1 }, nullptr },
    { L"NoCd", L"技能无CD", { VK_F9, 0, 1 }, nullptr },
    { L"Stats", L"属性修改", { VK_PRIOR, 0, 1 }, nullptr },
    { L"Clear", L"一键清房", { 0, 0, 0 }, L"clear" },
    { L"Pickup", L"一键拾取", { 'Q', M_ALT, 1 }, L"pickup" },
    { L"Sell", L"一键出售", { 'E', M_ALT, 1 }, L"sell" },
    { L"Disjoint", L"一键分解", { 'W', M_ALT, 1 }, L"disjoint" },
    { L"Left", L"向左顺图", { VK_LEFT, M_ALT, 1 }, L"left" },
    { L"Right", L"向右顺图", { VK_RIGHT, M_ALT, 1 }, L"right" },
    { L"Up", L"向上顺图", { VK_UP, M_ALT, 1 }, L"up" },
    { L"Down", L"向下顺图", { VK_DOWN, M_ALT, 1 }, L"down" },
    { L"MapWarp", L"地图瞬移开关", { 'R', M_ALT, 1 }, nullptr },
};
static const Hotkey RECOVERY = { VK_HOME, M_CTRL | M_SHIFT, 1 }; // 忘记键位时固定可用
static bool has_action(int a) { return a == A_PANEL || (a >= A_PICKUP) == ASSIST; } // 这个 DLL 有没有这项功能
static Hotkey g_keys[A_COUNT];
static SRWLOCK g_keys_lock = SRWLOCK_INIT;
static volatile LONG g_masks[4]; // 出售人物、出售宠物、分解人物、分解宠物；位号 = 装备品质编号
static const wchar_t* const g_mask_keys[4] = { L"Sell", L"SellPet", L"Disjoint", L"DisjointPet" };
static volatile LONG g_recording = -1; // 正在录入的动作；A_COUNT 起是第几个连发键
static volatile LONG g_active, g_selected; // 秒杀：是否已一键激活；勾选了哪些功能（位号 = Action）
static const LONG SELECTABLE = ((1 << (A_STATS + 1)) - 1) & ~1;
static DWORD g_gui_thread;
static HANDLE g_sc_event;
static volatile LONG g_sc_action = -1, g_shop_open;
enum { UM_OPEN = WM_APP + 81, UM_TIP, UM_CONFIG };

static std::wstring key_name(int vk) {
    if ((vk >= 'A' && vk <= 'Z') || (vk >= '0' && vk <= '9')) return std::wstring(1, (wchar_t)vk);
    if (vk >= VK_F1 && vk <= VK_F24) return L"F" + std::to_wstring(vk - VK_F1 + 1);
    if (vk >= VK_NUMPAD0 && vk <= VK_NUMPAD9) return L"Num " + std::to_wstring(vk - VK_NUMPAD0);
    switch (vk) {
    case VK_LEFT: return L"←"; case VK_RIGHT: return L"→"; case VK_UP: return L"↑"; case VK_DOWN: return L"↓";
    case VK_HOME: return L"Home"; case VK_END: return L"End"; case VK_INSERT: return L"Insert"; case VK_DELETE: return L"Delete";
    case VK_PRIOR: return L"PageUp"; case VK_NEXT: return L"PageDown"; case VK_OEM_3: return L"~"; case VK_OEM_MINUS: return L"-";
    case VK_OEM_PLUS: return L"="; case VK_OEM_4: return L"["; case VK_OEM_6: return L"]"; case VK_OEM_5: return L"\\";
    case VK_OEM_1: return L";"; case VK_OEM_7: return L"'"; case VK_OEM_COMMA: return L","; case VK_OEM_PERIOD: return L".";
    case VK_OEM_2: return L"/"; case VK_SPACE: return L"Space"; case VK_CAPITAL: return L"Caps";
    case VK_MULTIPLY: return L"Num *"; case VK_ADD: return L"Num +"; case VK_SUBTRACT: return L"Num -"; case VK_DIVIDE: return L"Num /"; case VK_DECIMAL: return L"Num .";
    }
    return {};
}
// 按键连发：几个格子，录入方式和快捷键一样，改完立即保存。
static const int RAPID_SLOTS = 12;
struct RapidSlot { int vk, on; };
static RapidSlot g_slots[RAPID_SLOTS];
static unsigned char g_rapid[256];         // 启用的连发键
static SRWLOCK g_rapid_lock = SRWLOCK_INIT;
static volatile LONG g_phys[256];          // 物理键按下状态（Raw Input 维护；不含 SendInput 合成事件）
static volatile LONG g_raw_ready;
static volatile LONG g_chat_suspend;       // Enter 打开聊天/输入后暂停，再按 Enter 或 Esc 恢复
static void rapid_install_helper(void);
static void rapid_poll_shared(void);
static void rapid_tick(void);
static bool rapid_key_allowed(int vk) {
    if (vk <= 0 || vk > 254) return false;
    switch (vk) {
    case VK_LBUTTON: case VK_RBUTTON: case VK_MBUTTON: case VK_XBUTTON1: case VK_XBUTTON2:
    case VK_SHIFT: case VK_CONTROL: case VK_MENU: case VK_LWIN: case VK_RWIN:
    case VK_ESCAPE: case VK_TAB: case VK_RETURN: case VK_BACK: case VK_CANCEL: case VK_CLEAR: case VK_PAUSE: case VK_CAPITAL:
    case VK_APPS: case VK_SNAPSHOT: case VK_NUMLOCK: case VK_SCROLL: case VK_SLEEP:
    case VK_LSHIFT: case VK_RSHIFT: case VK_LCONTROL: case VK_RCONTROL: case VK_LMENU: case VK_RMENU:
        return false;
    }
    return !key_name(vk).empty();
}
static std::wstring combo_name(const Hotkey& k) {
    std::wstring s;
    if (k.mods & M_CTRL) s += L"Ctrl + ";
    if (k.mods & M_ALT) s += L"Alt + ";
    if (k.mods & M_SHIFT) s += L"Shift + ";
    return s + key_name(k.vk);
}
static bool hotkey_allowed(const Hotkey& k) {
    if (k.mods < 0 || k.mods > 7 || key_name(k.vk).empty()) return false;
    if (k.vk == RECOVERY.vk && k.mods == RECOVERY.mods) return false;
    return !((k.mods & M_ALT) && k.vk == VK_F4);
}
static int hotkey_conflict(const Hotkey* set, int self, const Hotkey& k) {
    for (int i = 0; i < A_COUNT; ++i) if (i != self && set[i].on && k.on && set[i].vk == k.vk && set[i].mods == k.mods) return i;
    return -1;
}
static void load_rapid_config(void);
// 还在用旧默认键的，换成现在的默认键；自己改过的不动。
static void upgrade_hotkeys(void) {
    if (GetPrivateProfileIntW(L"Hotkeys", L"Version", 0, g_ini_path) >= 2) return;
    static const struct { int action; const wchar_t* old; } moved[] = { { A_PANEL, L"35,0,1" }, { A_PICKUP, L"116,1,1" }, { A_SELL, L"118,1,1" }, { A_DISJOINT, L"119,1,1" } };
    if (ASSIST) for (auto& m : moved) {
        wchar_t buf[48] = {}; GetPrivateProfileStringW(L"Hotkeys", g_actions[m.action].key, L"", buf, 47, g_ini_path);
        if (!wcscmp(buf, m.old)) WritePrivateProfileStringW(L"Hotkeys", g_actions[m.action].key, nullptr, g_ini_path);
    }
    WritePrivateProfileStringW(L"Hotkeys", L"Version", L"2", g_ini_path);
}
static void load_hotkeys(void) {
    Hotkey next[A_COUNT];
    for (int i = 0; i < A_COUNT; ++i) {
        wchar_t buf[48] = {}; Hotkey k{};
        GetPrivateProfileStringW(L"Hotkeys", g_actions[i].key, L"", buf, 47, g_ini_path);
        if (swscanf_s(buf, L"%d,%d,%d", &k.vk, &k.mods, &k.on) != 3 || !hotkey_allowed(k)) k = g_actions[i].def;
        k.on = i == A_PANEL || (k.on && has_action(i)) ? 1 : 0;
        next[i] = k;
    }
    // 键位重复时停用一个，避免一个键触发两件事；玩家自己存过的优先。
    auto saved = [](int i) { wchar_t buf[8] = {}; GetPrivateProfileStringW(L"Hotkeys", g_actions[i].key, L"", buf, 7, g_ini_path); return buf[0] != 0; };
    for (int i = 0; i < A_COUNT; ++i) if (int c = hotkey_conflict(next, i, next[i]); c >= 0) next[c == A_PANEL || i != A_PANEL && saved(c) && !saved(i) ? i : max(c, i)].on = 0;
    AcquireSRWLockExclusive(&g_keys_lock); memcpy(g_keys, next, sizeof(next)); ReleaseSRWLockExclusive(&g_keys_lock);
    // 品质默认全不选：没主动选过之前，按键不会卖掉或分解任何东西。
    for (int i = 0; i < 4; ++i) InterlockedExchange(&g_masks[i], (LONG)GetPrivateProfileIntW(L"Quality", g_mask_keys[i], 0, g_ini_path) & 255);
    InterlockedExchange(&g_warp_on, ASSIST && GetPrivateProfileIntW(L"Assist", L"MapWarp", 0, g_ini_path) ? 1 : 0);
    InterlockedExchange(&g_selected, (LONG)GetPrivateProfileIntW(L"Debug", L"Selected", 1 << A_KILL, g_ini_path) & SELECTABLE);
    load_rapid_config();
}
static void rapid_apply(const RapidSlot* slots) {
    AcquireSRWLockExclusive(&g_rapid_lock);
    memcpy(g_slots, slots, sizeof(g_slots)); memset(g_rapid, 0, sizeof(g_rapid));
    for (const RapidSlot& k : g_slots) if (k.vk && k.on) g_rapid[k.vk] = 1;
    ReleaseSRWLockExclusive(&g_rapid_lock);
}
static void load_rapid_config(void) {
    RapidSlot next[RAPID_SLOTS]{}; int n = 0; bool seen[256]{};
    wchar_t buf[1024] = {};
    GetPrivateProfileStringW(L"RapidFire", L"Slots", L"-", buf, 1023, g_ini_path); // 键码:启用,键码:启用,...
    bool old = !wcscmp(buf, L"-");
    if (old) GetPrivateProfileStringW(L"RapidFire", L"Keys", L"", buf, 1023, g_ini_path); // v25 只存启用的键
    for (wchar_t* p = buf; *p && n < RAPID_SLOTS;) {
        wchar_t* end = nullptr; long vk = wcstol(p, &end, 10), on = 1;
        if (end == p) { ++p; continue; }
        if (!old && *end == L':') on = wcstol(end + 1, &end, 10);
        if (rapid_key_allowed((int)vk) && !seen[vk]) { seen[vk] = true; next[n++] = { (int)vk, on ? 1 : 0 }; }
        p = end;
    }
    rapid_apply(next);
    log_line("rapid config loaded: %d key(s)", n);
}
static bool save_rapid(const RapidSlot* slots) {
    std::wstring v;
    for (int i = 0; i < RAPID_SLOTS; ++i) if (slots[i].vk) { if (!v.empty()) v += L","; v += std::to_wstring(slots[i].vk) + L":" + std::to_wstring(slots[i].on); }
    if (!WritePrivateProfileStringW(L"RapidFire", L"Slots", v.c_str(), g_ini_path)) return false;
    rapid_apply(slots);
    return true;
}
static bool ini_write(const wchar_t* section, const wchar_t* key, const std::wstring& value) {
    return WritePrivateProfileStringW(section, key, value.c_str(), g_ini_path) != FALSE;
}
static bool save_hotkey(int i, const Hotkey& k) {
    if (!ini_write(L"Hotkeys", g_actions[i].key, std::to_wstring(k.vk) + L"," + std::to_wstring(k.mods) + L"," + std::to_wstring(k.on))) return false;
    AcquireSRWLockExclusive(&g_keys_lock); g_keys[i] = k; ReleaseSRWLockExclusive(&g_keys_lock);
    return true;
}
// 提示统一由内辅的界面线程画在右上角；秒杀单独用时自己画。
static HWND tip_owner(void) {
    static HWND assist;
    if (ASSIST) return g_gui_hwnd;
    if (!assist || !IsWindow(assist)) {
        assist = nullptr;
        for (HWND h = nullptr; (h = FindWindowExW(nullptr, h, L"DnfAssistPanel", L"内辅")) != nullptr;) {
            DWORD pid = 0; GetWindowThreadProcessId(h, &pid); if (pid == GetCurrentProcessId()) { assist = h; break; }
        }
    }
    return assist ? assist : g_gui_hwnd;
}
static void post_tip(const wchar_t* text, bool warn, int ms) {
    HWND to = tip_owner(); if (!to) return;
    size_t bytes = (wcslen(text) + 1) * 2; // 可能由另一个 DLL 释放，用进程堆
    void* copy = HeapAlloc(GetProcessHeap(), 0, bytes); if (!copy) return;
    memcpy(copy, text, bytes);
    if (!PostMessageW(to, UM_TIP, (WPARAM)(ms * 2 + (warn ? 1 : 0)), (LPARAM)copy)) HeapFree(GetProcessHeap(), 0, copy);
}
static void show_tip(const wchar_t* text, bool warn) { post_tip(text, warn, warn ? 4000 : 3000); }
static volatile LONG* feature_state(int a) {
    switch (a) {
    case A_KILL: return &g_kill_enabled; case A_KNIFE: return &g_knife_enabled; case A_DMG: return &g_dmg_enabled;
    case A_GHOST: return &g_ghost_enabled; case A_SPEED: return &g_speed_enabled; case A_NOCD: return &g_nocd_enabled;
    case A_STATS: return &g_stats_enabled;
    }
    return nullptr;
}
static void run_action(int a) {
    switch (a) {
    case A_PANEL: if (g_gui_hwnd) PostMessageW(g_gui_hwnd, UM_OPEN, 0, 0); return;
    case A_KILL: InterlockedExchange(&g_toggle_kill, 1); return;
    case A_KNIFE: InterlockedExchange(&g_toggle_knife, 1); return;
    case A_DMG: InterlockedExchange(&g_toggle_dmg, 1); return;
    case A_GHOST: InterlockedExchange(&g_toggle_ghost, 1); return;
    case A_SPEED: InterlockedExchange(&g_toggle_speed, 1); return;
    case A_NOCD: InterlockedExchange(&g_toggle_nocd, 1); return;
    case A_STATS: InterlockedExchange(&g_toggle_stats, 1); return;
    }
#ifdef DNF_ASSIST
    if (a == A_WARP) {
        if (!link_locate() || !warp_ready()) { show_tip(L"这个客户端版本不支持地图瞬移。", true); return; }
        LONG on = !g_warp_on; InterlockedExchange(&g_warp_on, on);
        WritePrivateProfileStringW(L"Assist", L"MapWarp", on ? L"1" : L"0", g_ini_path);
        show_tip(on ? L"地图瞬移已开启，打开世界地图，点哪里就到哪里。" : L"地图瞬移已关闭。", false);
        PostMessageW(g_gui_hwnd, UM_CONFIG, 0, 0); request_game_tick(); return;
    }
#endif
    if ((a == A_SELL && !(g_masks[0] | g_masks[1])) || (a == A_DISJOINT && !(g_masks[2] | g_masks[3]))) {
        PostMessageW(g_gui_hwnd, UM_OPEN, 3, 0);
        show_tip(a == A_SELL ? L"先勾选要出售的品质，再按出售键。" : L"先勾选要分解的品质，再按分解键。", true); return;
    }
    // 不跨房间排队执行拾取。操作尚未结束时告诉玩家此次按键没有发送。
    if (InterlockedCompareExchange(&g_sc_action, a, -1) == -1) SetEvent(g_sc_event);
    else if (a == A_PICKUP) show_tip(L"上一次操作尚未完成，请稍后再拾取。", true);
}
// 由内辅的按键线程调用；只读按键状态，游戏在后台或正在录入键位时不触发。
static void poll_hotkeys(void) {
    static bool held[A_COUNT + 1];
    Hotkey set[A_COUNT + 1];
    AcquireSRWLockShared(&g_keys_lock); memcpy(set, g_keys, sizeof(g_keys)); ReleaseSRWLockShared(&g_keys_lock);
    set[A_COUNT] = RECOVERY;
    auto down = [](int vk) { return (GetAsyncKeyState(vk) & 0x8000) != 0; };
    int mods = (down(VK_CONTROL) ? M_CTRL : 0) | (down(VK_MENU) ? M_ALT : 0) | (down(VK_SHIFT) ? M_SHIFT : 0);
    // 刚录完的键还按着，等全部松开再恢复，免得录键的同时触发功能。
    static bool settling; bool any = mods != 0;
    for (int i = 0; i <= A_COUNT; ++i) any |= down(set[i].vk);
    if (g_recording >= 0) settling = true; else if (!any) settling = false;
    bool live = !settling && game_foreground();
    for (int i = 0; i <= A_COUNT; ++i) {
        // 组合键按“整组成立”触发：跑动时方向键已经按着，再按 Alt 也要能顺图。
        bool d = down(set[i].vk) && (!set[i].mods || mods == set[i].mods);
        if (live && set[i].on && d && !held[i] && mods == set[i].mods) run_action(i == A_COUNT ? A_PANEL : i);
        held[i] = d;
    }
}

// ---- 便利功能：请求本机服务端 ------------------------------------------------------
// 管道收发会等待，放在单独线程，不占用游戏线程和界面线程。
static bool shortcut_call(const char* request, std::string& reply) {
    HANDLE pipe = INVALID_HANDLE_VALUE;
    for (int i = 0; i < 20 && pipe == INVALID_HANDLE_VALUE; ++i) {
        pipe = CreateFileW(L"\\\\.\\pipe\\Serve100.Shortcut", GENERIC_READ | GENERIC_WRITE, 0, nullptr, OPEN_EXISTING, SECURITY_SQOS_PRESENT | SECURITY_IDENTIFICATION, nullptr);
        if (pipe == INVALID_HANDLE_VALUE) {
            // 服务端在两次请求之间会重建管道，短暂找不到或忙都重试，最多约 0.5 秒。
            DWORD e = GetLastError();
            if (e != ERROR_PIPE_BUSY && e != ERROR_FILE_NOT_FOUND) { log_line("shortcut pipe open failed err=%lu", (unsigned long)e); return false; }
            Sleep(25);
        }
    }
    if (pipe == INVALID_HANDLE_VALUE) return false;
    DWORD n = 0; bool ok = WriteFile(pipe, request, (DWORD)strlen(request), &n, nullptr) != FALSE;
    char buf[512];
    while (ok && reply.find('\n') == std::string::npos && reply.size() < 2048) {
        ok = ReadFile(pipe, buf, sizeof(buf), &n, nullptr) && n;
        if (ok) reply.append(buf, n);
    }
    CloseHandle(pipe);
    return reply.find('\n') != std::string::npos;
}
static void open_shop(LONG page) { // 1 商店 2 回收
    if (!shop_locate()) { show_tip(L"这个客户端版本不支持自循环商店，已停用。", true); return; }
    if (!ensure_tick_hook()) { show_tip(L"没有找到游戏窗口。", true); return; }
    InterlockedExchange(&g_shop_result, 0);
    InterlockedExchange(&g_shop_req, page);
    if (!InterlockedExchange(&g_tick_pending, 1)) PostMessageW(g_game_hwnd, g_tick_msg, 0, 0);
    for (int i = 0; i < 150 && !g_shop_result; ++i) Sleep(20);
    LONG r = g_shop_result;
    if (InterlockedExchange(&g_shop_req, 0)) { InterlockedExchange(&g_tick_pending, 0); r = 4; }
    if (r == 1) return;
    show_tip(r == 2 ? L"还没有连上游戏服务端。" : r == 3 ? L"商店窗口出错，已停用，请重启游戏。" : r == 4 ? L"游戏没有响应，请再试一次。" : L"商店没有打开，原因请看聊天栏。", true);
}
static DWORD WINAPI shortcut_worker(void*) {
    while (!g_stop) {
        WaitForSingleObject(g_sc_event, INFINITE);
        if (LONG page = InterlockedExchange(&g_shop_open, 0)) open_shop(page);
        int a = g_sc_action; if (a < 0) continue;
        if (a == A_CLEAR) { // 先让客户端按正常流程杀（有掉落），剩下的再由服务端清
            InterlockedExchange64(&g_clear_until, (LONG64)GetTickCount64() + 1500);
            Sleep(2000);
        }
        char request[60], masks[16] = "", mark[24] = "";
        if (a == A_SELL || a == A_DISJOINT) { int at = a == A_SELL ? 0 : 2; snprintf(masks, sizeof(masks), " %ld %ld", g_masks[at], g_masks[at + 1]); }
        if (client_bind()) snprintf(mark, sizeof(mark), " #%lu", (unsigned long)GetCurrentProcessId());
        snprintf(request, sizeof(request), "%ls%s%s\n", g_actions[a].verb, masks, mark);
        std::string reply;
        if (!shortcut_call(request, reply)) log_line("shortcut %ls: no reply from the local server", g_actions[a].verb), show_tip(L"没有连上本机服务端，请确认服务端已更新并在本机运行。", true);
        else {
            size_t tab = reply.find('\t'), end = reply.find('\n');
            bool good = reply.compare(0, 3, "ok\t") == 0;
            std::string text = tab == std::string::npos || tab > end ? "" : reply.substr(tab + 1, end - tab - 1);
            wchar_t wide[256] = {}; MultiByteToWideChar(CP_UTF8, 0, text.c_str(), -1, wide, 255);
            log_line("shortcut %ls: %s", g_actions[a].verb, reply.substr(0, end).c_str());
            if (wide[0]) show_tip(wide, !good);
        }
        InterlockedExchange(&g_sc_action, -1);
    }
    return 0;
}

// ---- 自绘面板 -----------------------------------------------------------------------
namespace ui {
// 坐标按游戏 600 线高的界面来定，显示时与游戏画面同倍率放大，大小和原版窗口一致。
constexpr int W = 430, H = ASSIST ? 376 : 404;
constexpr COLORREF BODY = RGB(12, 13, 16), EDGE = RGB(92, 90, 84), LINE = RGB(60, 54, 46), INK = RGB(240, 236, 226), MUTED = RGB(196, 190, 178), DIM = RGB(140, 134, 124),
    GOLD = RGB(230, 200, 155), GOOD = RGB(140, 219, 120), AMBER = RGB(255, 190, 90);
struct Grade { int bit; const wchar_t* name; COLORREF color; };
static const Grade grades[8] = { { 0, L"普通", RGB(255, 255, 255) }, { 1, L"高级", RGB(104, 213, 237) }, { 2, L"稀有", RGB(179, 107, 255) },
    { 3, L"神器", RGB(255, 0, 240) }, { 4, L"史诗", RGB(255, 180, 0) }, { 5, L"勇者", RGB(255, 102, 102) }, { 6, L"传说", RGB(255, 120, 0) }, { 7, L"神话", RGB(255, 140, 110) } };
static const wchar_t* const notes[8] = { nullptr, L"血量直接归零，适合普通副本", L"团本用，压到1血补一刀", nullptr,
    L"怪物打不到你", L"攻速、施放、移动，倍率在下面填", L"冷却、MP等限制都跳过", L"数值在“面板属性”页填" };
enum Page { P_DEBUG = 1, P_ATTR, P_MAIN, P_KEYS, P_RAPID };
enum Id { NONE, CLOSE, TAB = 10, FEATURE = 20, KEYCELL = 40, KEYSW = 60, GRADE = 100, GRADEROW = 140, RESET = 150, ACTIVATE, CLEAR_ROOM, RAPID_CLEAR, WARP, RUN_PICKUP, RUN_SELL, RUN_DISJOINT,
    ATTR = 160, VALUE = 170, SLOT = 180, SLOTSW = 200 };
static const int FIRST = ASSIST ? P_MAIN : P_DEBUG, LAST = ASSIST ? P_RAPID : P_ATTR;
static const wchar_t* const stat_names[STAT_COUNT] = { L"力量", L"智力", L"体力", L"精神", L"属性强化（火冰光暗）" };
static const wchar_t* const value_names[4] = { L"伤害秒杀倍数", L"攻击速度", L"施放速度", L"移动速度" };
static int editing = -1; static std::wstring edit_text; // 正在输入的格子（ATTR 或 VALUE 起的编号）
static int page = FIRST, hot, pressed, dpi = 96;
static HFONT f_text;
static HDC back; static HBITMAP back_bmp; // 画面缓存，只重画变化的部分
static std::wstring note; static COLORREF note_color = MUTED;
static uint64_t last_state = ~0ull;
static bool opened; // 用户是否打开了面板；切出游戏时只是暂时藏起来
// 左上角按钮，各自能拖动，位置按 600 线高的游戏画面算。state：1 悬停 2 按下 4 已拖动
struct FloatButton { const wchar_t *text, *key; int x, y, shop; HWND h; int state; };
static FloatButton g_buttons[] = { { APP_NAME, L"Button", ASSIST ? 10 : 66, 10, 0 },
#ifdef DNF_ASSIST
    { L"商店", L"Shop", 0, 0, 1 }, { L"回收", L"Recycle", 0, 0, 2 }, // 没拖动过就排在“内辅”下面
#endif
};
static RECT game_at; // 游戏画面在屏幕上的位置

static int px(int n) { return MulDiv(n, dpi, 96); }
static RECT box(int x, int y, int w, int h) { return { px(x), px(y), px(x + w), px(y + h) }; }
static int key_y(int a) { return 74 + (ASSIST && a ? a - A_PICKUP + 1 : a) * 26; }
static int mask_y(int row) { return 74 + row * 24 + (row / 2) * 28; } // 出售人物、出售宠物、分解人物、分解宠物
static RECT area(int id) {
    if (id == CLOSE) return box(W - 20, 2, 16, 16);
    if (id > TAB && id <= TAB + LAST) return box(8 + (id - TAB - FIRST) * 66, 25, 65, 20);
    if (id > FEATURE && id <= FEATURE + 7) return box(10, 52 + (id - FEATURE - 1) * 26, W - 20, 24);
    if (id >= VALUE && id < VALUE + 4) return box(262, 242 + (id - VALUE) * 24, 140, 21);
    if (id >= KEYCELL && id < KEYCELL + A_COUNT) return box(140, key_y(id - KEYCELL), 176, 22);
    if (id >= KEYSW && id < KEYSW + A_COUNT) return box(350, key_y(id - KEYSW) + 2, 19, 19);
    if (id >= GRADE && id < GRADE + 32) return box(60 + (id - GRADE) % 8 * 45, mask_y((id - GRADE) / 8), 45, 22);
    if (id >= GRADEROW && id < GRADEROW + 4) return box(14, mask_y(id - GRADEROW), 42, 21);
    if (id == WARP) return box(14, 228, W - 28, 22);
    if (id >= RUN_PICKUP && id <= RUN_DISJOINT) return box(14 + (id - RUN_PICKUP) * 136, 316, 130, 26);
    if (id == RESET || id == RAPID_CLEAR) return box(W - 112, H - 34, 100, 24);
    if (id == ACTIVATE) return box(12, 344, 270, 28);
    if (id == CLEAR_ROOM) return box(290, 344, W - 302, 28);
    if (id >= ATTR && id < ATTR + STAT_COUNT) return box(276, 78 + (id - ATTR) * 28, 140, 22);
    if (id >= SLOT && id < SLOT + RAPID_SLOTS) return box(38 + (id - SLOT) / 6 * 206, 78 + (id - SLOT) % 6 * 30, 134, 22);
    if (id >= SLOTSW && id < SLOTSW + RAPID_SLOTS) return box(180 + (id - SLOTSW) / 6 * 206, 80 + (id - SLOTSW) % 6 * 30, 19, 19);
    return {};
}
template <class F> static void each_control(F f) {
    f(CLOSE); for (int i = FIRST; i <= LAST; ++i) f(TAB + i);
    if (page == P_DEBUG) { for (int i = 1; i <= 7; ++i) f(FEATURE + i); for (int i = 0; i < 4; ++i) f(VALUE + i); f(ACTIVATE); f(CLEAR_ROOM); }
    else if (page == P_ATTR) { for (int i = 0; i < STAT_COUNT; ++i) f(ATTR + i); }
    else if (page == P_KEYS) { for (int i = 0; i < A_COUNT; ++i) if (has_action(i)) { f(KEYCELL + i); if (i != A_PANEL) f(KEYSW + i); } f(RESET); }
    else if (page == P_RAPID) { for (int i = 0; i < RAPID_SLOTS; ++i) { f(SLOT + i); if (g_slots[i].vk) f(SLOTSW + i); } f(RAPID_CLEAR); }
    else { for (int i = 0; i < 32; ++i) f(GRADE + i); for (int i = 0; i < 4; ++i) f(GRADEROW + i); f(WARP); f(RUN_PICKUP); f(RUN_SELL); f(RUN_DISJOINT); }
}
static int hit(POINT p) { int found = NONE; each_control([&](int id) { RECT r = area(id); if (PtInRect(&r, p)) found = id; }); return found; }
static void redraw(void) { if (g_gui_hwnd && IsWindowVisible(g_gui_hwnd)) InvalidateRect(g_gui_hwnd, nullptr, FALSE); }
static void redraw(int id) { if (id) { RECT r = area(id); InflateRect(&r, 2, 2); InvalidateRect(g_gui_hwnd, &r, FALSE); } }
static void say(const std::wstring& s, COLORREF c = MUTED) { note = s; note_color = c; redraw(); }

static void make_fonts(void) { // 游戏界面用的就是 12 号宋体
    static int made; if (made == dpi) return;
    made = dpi; if (f_text) DeleteObject(f_text);
    f_text = CreateFontW(-px(12), 0, 0, 0, FW_NORMAL, 0, 0, 0, GB2312_CHARSET, 0, 0, NONANTIALIASED_QUALITY, DEFAULT_PITCH, L"SimSun");
    if (back_bmp) { SelectObject(back, GetStockObject(DEFAULT_GUI_FONT)); DeleteDC(back); DeleteObject(back_bmp); back = nullptr; back_bmp = nullptr; }
}
static void fill(HDC dc, const RECT& r, COLORREF c) { SetDCBrushColor(dc, c); FillRect(dc, &r, (HBRUSH)GetStockObject(DC_BRUSH)); }
static void frame(HDC dc, const RECT& r, COLORREF c) { SetDCBrushColor(dc, c); FrameRect(dc, &r, (HBRUSH)GetStockObject(DC_BRUSH)); }
static void shade(HDC dc, const RECT& r, COLORREF top, COLORREF bottom) {
    auto v = [](LONG x, LONG y, COLORREF c) { return TRIVERTEX{ x, y, (COLOR16)(GetRValue(c) << 8), (COLOR16)(GetGValue(c) << 8), (COLOR16)(GetBValue(c) << 8), 0 }; };
    TRIVERTEX p[2] = { v(r.left, r.top, top), v(r.right, r.bottom, bottom) }; GRADIENT_RECT g = { 0, 1 };
    GradientFill(dc, p, 2, &g, 1, GRADIENT_FILL_RECT_V);
}
static void art(HDC dc, int id, const RECT& r, skin::Cut cut = {}, COLORREF fallback = RGB(44, 46, 52)) {
    if (!RectVisible(dc, &r) || skin::draw(dc, id, r, cut, dpi)) return;
    fill(dc, r, LINE); RECT in = r; InflateRect(&in, -max(1, px(1)), -max(1, px(1))); fill(dc, in, fallback);
}
static void text(HDC dc, RECT r, const std::wstring& s, COLORREF c, UINT align = DT_LEFT) {
    if (!RectVisible(dc, &r)) return;
    SelectObject(dc, f_text); outlined(dc, r, s.c_str(), (int)s.size(), c, align | DT_VCENTER | DT_SINGLELINE | DT_NOPREFIX | DT_END_ELLIPSIS);
}
static void button(HDC dc, int id, const wchar_t* s) {
    bool h = hot == id; art(dc, h && pressed == id ? 14 : h ? 13 : 12, area(id), { 5, 5, 5, 5 }, h ? RGB(24, 90, 170) : RGB(12, 44, 84)); text(dc, area(id), s, h ? INK : GOLD, DT_CENTER);
}
static void check(HDC dc, int x, int y, bool on, bool h, int size = 19) { art(dc, on ? 360 : h ? 359 : 358, box(x, y, size, size), {}, on ? AMBER : RGB(30, 28, 26)); }
static void row(HDC dc, const RECT& r, bool h) { art(dc, 46, r, { 4, 4, 4, 4 }); if (h && RectVisible(dc, &r)) skin::draw(dc, 47, r, { 4, 4, 4, 4 }, dpi); }
static void input(HDC dc, int id, const std::wstring& shown, bool set) {
    bool e = editing == id; RECT r = area(id); row(dc, r, e || hot == id);
    text(dc, r, e ? edit_text + L"_" : shown, e ? AMBER : set ? INK : DIM, DT_CENTER);
}
static void banner(HDC dc, int y, const wchar_t* s, const std::wstring& right) { // 每一组的横条标题
    RECT r = box(10, y, W - 20, 20); if (!RectVisible(dc, &r)) return;
    shade(dc, r, RGB(30, 52, 92), RGB(15, 27, 52)); frame(dc, r, RGB(40, 60, 98));
    text(dc, box(18, y, 100, 20), s, GOLD); text(dc, box(120, y, W - 138, 20), right, MUTED, DT_RIGHT);
}
static Hotkey key_of(int a) { AcquireSRWLockShared(&g_keys_lock); Hotkey k = g_keys[a]; ReleaseSRWLockShared(&g_keys_lock); return k; }
static std::wstring key_text(int a) { Hotkey k = key_of(a); return k.on ? combo_name(k) : L"未设快捷键"; }
static std::wstring move_keys(void) {
    bool plain = true; std::wstring s;
    for (int a = A_LEFT; a <= A_DOWN; ++a) { Hotkey k = key_of(a), d = g_actions[a].def; plain &= k.on && k.vk == d.vk && k.mods == d.mods; if (k.on) s += (s.empty() ? L"" : L"、") + combo_name(k); }
    return plain ? L"Alt + 方向键" : s.empty() ? L"未设快捷键" : s;
}
static std::wstring number(double v) { wchar_t b[40]; swprintf_s(b, L"%.9g", v); return b; }
static double value_of(int i) { return i ? g_cfg.target[i - 1] : (double)g_dmg_multiplier; }

static void draw_debug(HDC dc) {
    for (int a = A_KILL; a <= A_STATS; ++a) {
        int y = 52 + (a - 1) * 26; bool on = *feature_state(a) != 0, sel = (g_selected >> a & 1) != 0, h = hot == FEATURE + a;
        row(dc, area(FEATURE + a), h); check(dc, 15, y + 2, sel, h);
        text(dc, box(42, y, 64, 24), g_actions[a].label, on ? AMBER : INK);
        text(dc, box(110, y, 232, 24), notes[a] ? notes[a] : L"真实命中扣血×" + std::to_wstring(g_dmg_multiplier) + L"，团本可用", DIM);
        text(dc, box(344, y, 68, 24), on ? L"生效中" : sel ? L"待激活" : L"", on ? GOOD : DIM, DT_RIGHT);
    }
    fill(dc, box(10, 237, W - 20, 1), LINE);
    for (int i = 0; i < 4; ++i) {
        text(dc, box(20, 242 + i * 24, 236, 21), std::wstring(value_names[i]) + (i ? L"（倍，0 表示不改）" : L"（倍）"), MUTED);
        input(dc, VALUE + i, i && value_of(i) <= 0 ? L"不改" : number(value_of(i)), !i || value_of(i) > 0);
    }
    button(dc, ACTIVATE, g_active ? L"全部停用" : L"一键激活勾选的功能"); button(dc, CLEAR_ROOM, L"一键清房");
}
static void draw_attr(HDC dc) {
    text(dc, box(20, 54, 120, 20), L"属性", GOLD); text(dc, box(170, 54, 90, 20), L"原来的值", GOLD, DT_CENTER); text(dc, box(276, 54, 140, 20), L"改成", GOLD, DT_CENTER);
    for (int i = 0; i < STAT_COUNT; ++i) {
        int y = 78 + i * 28, v = 0; LONG t = g_stat_target[i];
        text(dc, box(20, y, 146, 22), stat_names[i], INK);
        text(dc, box(170, y, 90, 22), stat_original(i, &v) ? std::to_wstring(v) : L"-", MUTED, DT_CENTER);
        input(dc, ATTR + i, t ? std::to_wstring(t) : L"不改", t != 0);
    }
    fill(dc, box(10, 224, W - 20, 1), LINE);
    text(dc, box(18, 232, W - 36, 18), L"点右边的数字直接输入，按回车或点别处自动保存；填 0 表示不改。", MUTED);
    text(dc, box(18, 252, W - 36, 18), L"勾选“属性修改”并激活后生效，停用后恢复原值。", MUTED);
}
static void draw_main(HDC dc) {
    for (int part = 0; part < 2; ++part) {
        int a = part ? A_DISJOINT : A_SELL; bool on = key_of(a).on != 0;
        banner(dc, 50 + part * 76, part ? L"分解" : L"出售", on ? L"城镇按 " + key_text(a) + (part ? L" 直接分解，无法还原" : L" 直接卖出") : L"快捷键已关闭");
    }
    for (int r = 0; r < 4; ++r) {
        int y = mask_y(r); LONG mask = g_masks[r]; RECT at = area(GRADEROW + r);
        row(dc, at, hot == GRADEROW + r); text(dc, at, r & 1 ? L"宠物" : L"人物", mask == 255 ? AMBER : GOLD, DT_CENTER);
        for (int i = 0; i < 8; ++i) {
            int id = GRADE + r * 8 + i, x = 60 + i * 45;
            check(dc, x + 1, y + 3, (mask >> grades[i].bit) & 1, hot == id, 16); text(dc, box(x + 18, y, 27, 22), grades[i].name, grades[i].color);
        }
    }
    banner(dc, 204, L"功能", L"贵重装备请先锁定或放进仓库");
    check(dc, 18, 231, g_warp_on != 0, hot == WARP, 16);
    text(dc, box(38, 228, 250, 22), L"地图瞬移：打开世界地图，点哪里到哪里", g_warp_on ? AMBER : INK); text(dc, box(290, 228, 122, 22), key_text(A_WARP), MUTED, DT_RIGHT);
    text(dc, box(18, 250, 210, 20), L"顺图：组队时全队一起过图", INK); text(dc, box(230, 250, 182, 20), move_keys(), MUTED, DT_RIGHT);
    text(dc, box(18, 270, 210, 20), L"拾取：收起当前房间的全部掉落", INK); text(dc, box(230, 270, 182, 20), key_text(A_PICKUP), MUTED, DT_RIGHT);
    text(dc, box(18, 292, W - 36, 18), L"自动跳过穿戴、锁定、强化、增幅、附魔、限时和开封过的装备。", DIM);
    button(dc, RUN_PICKUP, L"一键拾取"); button(dc, RUN_SELL, L"一键出售"); button(dc, RUN_DISJOINT, L"一键分解");
}
static void draw_keys(HDC dc) {
    text(dc, box(24, 50, 100, 20), L"功能", GOLD); text(dc, box(140, 50, 176, 20), L"快捷键", GOLD, DT_CENTER); text(dc, box(330, 50, 60, 20), L"启用", GOLD, DT_CENTER);
    for (int i = 0; i < A_COUNT; ++i) {
        if (!has_action(i)) continue;
        int y = key_y(i); bool rec = g_recording == i; Hotkey k = key_of(i);
        text(dc, box(24, y, 112, 22), g_actions[i].label, k.on ? INK : DIM);
        row(dc, area(KEYCELL + i), rec || hot == KEYCELL + i);
        text(dc, area(KEYCELL + i), rec ? L"请按新键，Esc取消" : combo_name(k), rec ? AMBER : k.on ? INK : DIM, DT_CENTER);
        if (i == A_PANEL) text(dc, box(330, y, 60, 22), L"常开", DIM, DT_CENTER); else check(dc, 350, y + 2, k.on != 0, hot == KEYSW + i);
    }
}
static void draw_rapid(HDC dc) {
    RapidSlot k[RAPID_SLOTS]; AcquireSRWLockShared(&g_rapid_lock); memcpy(k, g_slots, sizeof(k)); ReleaseSRWLockShared(&g_rapid_lock);
    text(dc, box(18, 52, W - 36, 20), L"点格子录入按键，右边勾选启用", GOLD);
    for (int i = 0; i < RAPID_SLOTS; ++i) {
        RECT r = area(SLOT + i); int x = 14 + i / 6 * 206, y = 78 + i % 6 * 30; bool rec = g_recording == A_COUNT + i, on = k[i].vk && k[i].on;
        text(dc, box(x, y, 22, 22), std::to_wstring(i + 1), on ? INK : DIM, DT_CENTER);
        row(dc, r, rec || hot == SLOT + i);
        text(dc, r, rec ? L"请按键，Esc取消" : k[i].vk ? key_name(k[i].vk) : L"点这里设置", rec ? AMBER : on ? INK : DIM, DT_CENTER);
        if (k[i].vk) check(dc, x + 166, y + 2, k[i].on != 0, hot == SLOTSW + i);
    }
    text(dc, box(18, 266, W - 36, 18), L"按住启用的键自动连发，松开停止。", MUTED);
    text(dc, box(18, 286, W - 36, 18), L"聊天、输入文字和切出游戏时暂停。", MUTED);
}
static void paint(HDC dc) {
    SetBkMode(dc, TRANSPARENT);
    RECT all = box(0, 0, W, H), title = box(1, 1, W - 2, 19); fill(dc, all, BODY);
    if (RectVisible(dc, &title)) {
        shade(dc, title, RGB(21, 45, 90), RGB(16, 31, 62));
        fill(dc, box(1, 1, W - 2, 1), RGB(44, 82, 155)); fill(dc, box(1, 19, W - 2, 1), RGB(26, 44, 87));
        skin::draw(dc, 483, title, {}, dpi); // 装备栏标题上的光带
    }
    frame(dc, all, EDGE);
    text(dc, box(100, 1, W - 200, 19), APP_NAME, GOLD, DT_CENTER);
    art(dc, hot == CLOSE ? 43 : 42, box(W - 17, 6, 10, 9));
    static const wchar_t* const tabs[5] = { L"调试功能", L"面板属性", L"基础设置", L"快捷键", L"按键连发" };
    fill(dc, box(1, 45, W - 2, 1), LINE);
    for (int i = FIRST; i <= LAST; ++i) {
        bool on = page == i, h = hot == TAB + i;
        art(dc, on ? 31 : h ? 30 : 29, area(TAB + i), { 5, 5, 5, 3 }, on ? RGB(90, 72, 36) : RGB(40, 40, 42)); text(dc, area(TAB + i), tabs[i - 1], on ? RGB(255, 222, 160) : h ? GOLD : RGB(158, 136, 104), DT_CENTER);
    }
    if (page == P_DEBUG) draw_debug(dc); else if (page == P_ATTR) draw_attr(dc); else if (page == P_KEYS) draw_keys(dc); else if (page == P_RAPID) draw_rapid(dc); else draw_main(dc);
    int right = W - 112;
    if (page == P_KEYS) button(dc, RESET, L"恢复默认键位");
    else if (page == P_RAPID) button(dc, RAPID_CLEAR, L"全部清除");
    else text(dc, box(right - 20, H - 26, 120, 20), std::wstring(read_player() ? L"角色已就绪 " : L"等待进入角色 ") + DNFDEBUG_VERSION_W, DIM, DT_RIGHT);
    text(dc, box(14, H - 26, right - 40, 20), note.empty() ? (ASSIST ? L"忘记键位按 " + combo_name(RECOVERY) : L"所有设置自动保存") : note, note.empty() ? DIM : note_color);
}
static void paint_window(HWND h) {
    PAINTSTRUCT ps; HDC screen = BeginPaint(h, &ps); bool fresh = !back;
    if (fresh) { back = CreateCompatibleDC(screen); back_bmp = CreateCompatibleBitmap(screen, px(W), px(H)); SelectObject(back, back_bmp); }
    RECT r = ps.rcPaint; if (fresh) r = { 0, 0, px(W), px(H) };
    int saved = SaveDC(back); IntersectClipRect(back, r.left, r.top, r.right, r.bottom);
    paint(back); RestoreDC(back, saved);
    BitBlt(screen, r.left, r.top, r.right - r.left, r.bottom - r.top, back, r.left, r.top, SRCCOPY); EndPaint(h, &ps);
}
// 影响画面的全部状态压成一个数，只有它变了才重画。
static uint64_t state_code(void) {
    uint64_t h = 1469598103934665603ull; auto mix = [&](uint64_t v) { h = (h ^ v) * 1099511628211ull; };
    for (int a = A_KILL; a <= A_STATS; ++a) mix(*feature_state(a) != 0);
    mix(g_active); mix(g_selected); for (int i = 0; page == P_ATTR && i < STAT_COUNT; ++i) { int v = 0; stat_original(i, &v); mix(v); mix(g_stat_target[i]); }
    mix(g_dmg_multiplier); for (double v : g_cfg.target) mix((uint64_t)(int64_t)(v * 1000)); mix(read_player() != 0); mix(g_warp_on); for (LONG m : g_masks) mix(m);
    AcquireSRWLockShared(&g_rapid_lock); for (const RapidSlot& k : g_slots) mix(k.vk * 2 + k.on); ReleaseSRWLockShared(&g_rapid_lock);
    return h;
}

// ---- 操作 ----
static void stop_recording(void) {
    if (InterlockedExchange(&g_recording, -1) < 0) return;
    if (g_game_hwnd && IsWindow(g_game_hwnd)) SetForegroundWindow(g_game_hwnd);
    redraw();
}
// 数值输入：只在输入时临时拿走焦点，离开输入框就保存。
static void finish_edit(bool save, bool leave = true) {
    int id = editing; if (id < 0) return;
    editing = -1;
    if (save) {
        bool ok = true; double v = wcstod(edit_text.c_str(), nullptr);
        if (id < VALUE) {
            ok = ini_write(L"Stats", g_stat_keys[id - ATTR], std::to_wstring((LONG)v)); if (ok) InterlockedExchange(&g_stat_target[id - ATTR], (LONG)v);
        } else if (id > VALUE) {
            ok = ini_write(L"Speed", g_speed_keys[id - VALUE - 1], number(v)); if (ok) g_cfg.target[id - VALUE - 1] = v;
        } else if (v >= 1) {
            ok = ini_write(L"Damage", L"Multiplier", std::to_wstring((LONG)v)); if (ok) InterlockedExchange(&g_dmg_multiplier, (LONG)v);
        } else { say(L"倍数至少填 1。", AMBER); id = 0; }
        if (id) say(ok ? L"已保存。" : L"保存失败，请检查 dnfdebug.ini 是否只读。", ok ? GOOD : AMBER);
    }
    if (leave && GetForegroundWindow() == g_gui_hwnd && g_game_hwnd && IsWindow(g_game_hwnd)) SetForegroundWindow(g_game_hwnd);
    redraw();
}
static void take_focus(void) { note.clear(); if (GetForegroundWindow() != g_gui_hwnd) SetForegroundWindow(g_gui_hwnd); SetFocus(g_gui_hwnd); redraw(); }
static void start_edit(int id) {
    editing = id; edit_text = id < VALUE ? std::to_wstring(g_stat_target[id - ATTR]) : number(value_of(id - VALUE)); take_focus();
}
static void edit_key(int vk) {
    if (vk >= VK_NUMPAD0 && vk <= VK_NUMPAD9) vk += '0' - VK_NUMPAD0;
    if (vk >= '0' && vk <= '9') { if (edit_text == L"0") edit_text.clear(); if (edit_text.size() < 9) edit_text += (wchar_t)vk; }
    else if (vk == VK_OEM_PERIOD || vk == VK_DECIMAL) { if (editing > VALUE && edit_text.size() < 8 && edit_text.find(L'.') == std::wstring::npos) edit_text += edit_text.empty() ? L"0." : L"."; }
    else if (vk == VK_BACK) { if (!edit_text.empty()) edit_text.pop_back(); }
    else if (vk == VK_DELETE) edit_text.clear();
    else if (vk == VK_RETURN) { finish_edit(true); return; }
    else if (vk == VK_ESCAPE) { finish_edit(false); return; }
    else if (vk == VK_TAB) { // 换到下一个格子
        int base = editing < VALUE ? ATTR : VALUE, n = editing < VALUE ? (int)STAT_COUNT : 4, next = base + (editing - base + 1) % n;
        finish_edit(true, false); start_edit(next); return;
    }
    redraw(editing);
}
static void close_panel(void) { finish_edit(true); opened = false; stop_recording(); KillTimer(g_gui_hwnd, 1); ShowWindow(g_gui_hwnd, SW_HIDE); note.clear(); }
static void open_panel(int to) {
    bool shown = opened;
    if (!to && shown) { close_panel(); return; }
    if (to) page = to;
    note.clear(); opened = true;
    ensure_tick_hook(); // 用于在面板打开期间吞掉 Esc，避免同时弹出游戏系统菜单
    if (!shown) {
        HWND game = game_window(); if (!game) game = GetForegroundWindow();
        RECT c{}; POINT o{}; if (game) { GetClientRect(game, &c); ClientToScreen(game, &o); }
        bool sized = c.right > 200 && c.bottom > 200;
        int want = sized ? c.bottom * 96 / 600 : 96, fit = sized ? min((c.right - 12) * 96 / W, (c.bottom - 12) * 96 / H) : 96;
        dpi = max(80, min(want, fit)); make_fonts();
        int x = o.x + max(0L, (c.right - px(W)) / 2), y = o.y + max(0L, (c.bottom - px(H)) / 2);
        last_state = state_code();
        SetWindowPos(g_gui_hwnd, HWND_TOPMOST, x, y, px(W), px(H), SWP_NOACTIVATE | SWP_SHOWWINDOW);
        SetTimer(g_gui_hwnd, 1, 250, nullptr);
    }
    redraw();
}
// 按钮、面板、提示条跟着游戏窗口走：游戏不在前台就收起，回来再显示；只在位置或状态变化时动窗口。
static void follow(bool live) {
    RECT c{}; POINT o{}; HWND game = live ? game_window() : nullptr;
    if (!game || IsIconic(game) || !GetClientRect(game, &c) || c.bottom < 200) live = false;
    if (!live) {
        for (FloatButton& b : g_buttons) if (IsWindowVisible(b.h)) ShowWindow(b.h, SW_HIDE);
        if (IsWindowVisible(g_gui_hwnd)) ShowWindow(g_gui_hwnd, SW_HIDE);
        if (g_tip_hwnd && IsWindowVisible(g_tip_hwnd)) ShowWindow(g_tip_hwnd, SW_HIDE);
        return;
    }
    ClientToScreen(game, &o); RECT now = { o.x, o.y, o.x + c.right, o.y + c.bottom };
    bool moved = !EqualRect(&now, &game_at), first = !game_at.right && !game_at.left;
    if (opened && moved && !first) {
        RECT p; GetWindowRect(g_gui_hwnd, &p);
        SetWindowPos(g_gui_hwnd, nullptr, p.left + now.left - game_at.left, p.top + now.top - game_at.top, 0, 0, SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE);
    }
    game_at = now;
    if (opened && !IsWindowVisible(g_gui_hwnd)) SetWindowPos(g_gui_hwnd, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE | SWP_SHOWWINDOW);
    for (FloatButton& b : g_buttons) {
        if (b.state & 2 || !(moved || !IsWindowVisible(b.h))) continue; // 正在拖动的不动
        int d = c.bottom * 96 / 600, w = MulDiv(52, d, 96), h = MulDiv(24, d, 96);
        int x = max(0, min(MulDiv(b.x, d, 96), (int)c.right - w)), y = max(0, min(MulDiv(b.y, d, 96), (int)c.bottom - h));
        SetWindowPos(b.h, HWND_TOPMOST, o.x + x, o.y + y, w, h, SWP_NOACTIVATE | SWP_SHOWWINDOW);
    }
}
static LRESULT CALLBACK button_proc(HWND h, UINT m, WPARAM w, LPARAM l) {
    static POINT grab;
    FloatButton* b = (FloatButton*)GetWindowLongPtrW(h, GWLP_USERDATA);
    if (!b) return DefWindowProcW(h, m, w, l);
    switch (m) {
    case WM_ERASEBKGND: return 1;
    case WM_MOUSEACTIVATE: return MA_NOACTIVATE;
    case WM_PAINT: {
        PAINTSTRUCT ps; HDC dc = BeginPaint(h, &ps); RECT r; GetClientRect(h, &r); int d = max(48, (int)r.bottom * 96 / 24);
        fill(dc, r, BODY);
        if (!skin::draw(dc, b->state & 2 ? 14 : b->state & 1 ? 13 : 12, r, { 5, 5, 5, 5 }, d)) fill(dc, r, RGB(12, 44, 84));
        HFONT f = CreateFontW(-MulDiv(12, d, 96), 0, 0, 0, FW_NORMAL, 0, 0, 0, GB2312_CHARSET, 0, 0, d == 96 ? NONANTIALIASED_QUALITY : CLEARTYPE_QUALITY, DEFAULT_PITCH, L"SimSun");
        HGDIOBJ old = SelectObject(dc, f); SetBkMode(dc, TRANSPARENT); SetTextColor(dc, b->state & 1 ? INK : GOLD);
        DrawTextW(dc, b->text, 2, &r, DT_CENTER | DT_VCENTER | DT_SINGLELINE); SelectObject(dc, old); DeleteObject(f); EndPaint(h, &ps); return 0;
    }
    case WM_LBUTTONDOWN: b->state = 3; GetCursorPos(&grab); SetCapture(h); InvalidateRect(h, nullptr, FALSE); return 0;
    case WM_MOUSEMOVE: {
        if (!(b->state & 1)) { b->state |= 1; TRACKMOUSEEVENT t{ sizeof(t), TME_LEAVE, h, 0 }; TrackMouseEvent(&t); InvalidateRect(h, nullptr, FALSE); }
        if (!(b->state & 2)) return 0;
        POINT p; GetCursorPos(&p);
        if (!(b->state & 4) && abs(p.x - grab.x) < 5 && abs(p.y - grab.y) < 5) return 0;
        b->state |= 4; RECT r; GetWindowRect(h, &r);
        int x = max(game_at.left, min(r.left + p.x - grab.x, game_at.right - (r.right - r.left))), y = max(game_at.top, min(r.top + p.y - grab.y, game_at.bottom - (r.bottom - r.top)));
        SetWindowPos(h, nullptr, x, y, 0, 0, SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE); grab = p; return 0;
    }
    case WM_LBUTTONUP: {
        int was = b->state; b->state &= 1; ReleaseCapture(); InvalidateRect(h, nullptr, FALSE);
        if (was & 4) {
            RECT r; GetWindowRect(h, &r); int d = max(1L, (game_at.bottom - game_at.top) * 96 / 600);
            b->x = MulDiv(r.left - game_at.left, 96, d); b->y = MulDiv(r.top - game_at.top, 96, d);
            ini_write(L"Panel", (std::wstring(b->key) + L"X").c_str(), std::to_wstring(b->x)); ini_write(L"Panel", (std::wstring(b->key) + L"Y").c_str(), std::to_wstring(b->y));
        } else if (!(was & 2)) return 0;
        else if (b->shop) { InterlockedExchange(&g_shop_open, b->shop); SetEvent(g_sc_event); }
        else open_panel(0);
        return 0;
    }
    case WM_CAPTURECHANGED: b->state &= 1; return 0;
    case WM_MOUSELEAVE: b->state &= ~1; InvalidateRect(h, nullptr, FALSE); return 0;
    }
    return DefWindowProcW(h, m, w, l);
}
static void set_mask(int row, int mask) {
    if (!ini_write(L"Quality", g_mask_keys[row], std::to_wstring(mask))) { say(L"保存失败，请检查 dnfassist.ini 是否只读。", AMBER); return; }
    InterlockedExchange(&g_masks[row], mask); say(L"已保存。", GOOD);
}
static void select_feature(int a) {
    LONG next = g_selected ^ (1L << a);
    if (next >> a & 1) { if (a == A_KILL) next &= ~(1L << A_KNIFE); if (a == A_KNIFE) next &= ~(1L << A_KILL); } // 两种秒杀互斥
    if (!ini_write(L"Debug", L"Selected", std::to_wstring(next))) { say(L"保存失败，请检查 dnfdebug.ini 是否只读。", AMBER); return; }
    InterlockedExchange(&g_selected, next); redraw();
}
static void click(int id) {
    if (id >= ATTR && id < VALUE + 4) { finish_edit(true, false); start_edit(id); return; }
    finish_edit(true);
    if (id == CLOSE) { close_panel(); return; }
    if (id > TAB && id <= TAB + LAST) { stop_recording(); page = id - TAB; note.clear(); redraw(); return; }
    if (id > FEATURE && id <= FEATURE + 7) { select_feature(id - FEATURE); return; }
    if (id == ACTIVATE) {
        if (!g_active && !g_selected) { say(L"先勾选要用的功能。", AMBER); return; }
        if (!g_active && !read_player()) { say(L"进入角色后再激活。", AMBER); return; }
        InterlockedExchange(&g_active, !g_active); show_tip(g_active ? L"勾选的功能已激活。" : L"已全部停用。", false); redraw(); return;
    }
    if (id == CLEAR_ROOM) { show_tip(L"正在清理当前房间……", false); run_action(A_CLEAR); return; }
    if (id == WARP) { run_action(A_WARP); return; }
    if (id >= RUN_PICKUP && id <= RUN_DISJOINT) { run_action(A_PICKUP + id - RUN_PICKUP); return; }
    if (id >= SLOT && id < SLOT + RAPID_SLOTS) {
        InterlockedExchange(&g_recording, A_COUNT + id - SLOT); take_focus(); return;
    }
    if (id == RAPID_CLEAR || (id >= SLOTSW && id < SLOTSW + RAPID_SLOTS)) {
        stop_recording(); RapidSlot next[RAPID_SLOTS]{};
        if (id != RAPID_CLEAR) { memcpy(next, g_slots, sizeof(next)); next[id - SLOTSW].on ^= 1; }
        bool ok = save_rapid(next); say(ok ? L"已保存。" : L"保存失败，请检查 dnfassist.ini 是否只读。", ok ? GOOD : AMBER); return;
    }
    if (id >= KEYCELL && id < KEYCELL + A_COUNT) {
        InterlockedExchange(&g_recording, id - KEYCELL); take_focus(); return; // 只有录入键位时才临时拿走焦点
    }
    if (id >= KEYSW && id < KEYSW + A_COUNT) {
        int i = id - KEYSW; Hotkey k = g_keys[i]; k.on = !k.on;
        int c = hotkey_conflict(g_keys, i, k);
        if (c >= 0) { say(std::wstring(L"和“") + g_actions[c].label + L"”的键位重复，请先换一个。", AMBER); return; }
        say(save_hotkey(i, k) ? L"已保存。" : L"保存失败，请检查 dnfdebug.ini 是否只读。", GOOD); return;
    }
    if (id >= GRADE && id < GRADE + 32) { int r = (id - GRADE) / 8; set_mask(r, (int)g_masks[r] ^ (1 << grades[(id - GRADE) % 8].bit)); return; }
    if (id >= GRADEROW && id < GRADEROW + 4) { int r = id - GRADEROW; set_mask(r, g_masks[r] == 255 ? 0 : 255); return; }
    if (id == RESET) { stop_recording(); bool ok = true; for (int i = 0; i < A_COUNT; ++i) if (has_action(i)) ok &= save_hotkey(i, g_actions[i].def); say(ok ? L"已恢复默认键位。" : L"保存失败，请检查 dnfdebug.ini 是否只读。", ok ? GOOD : AMBER); }
}
static void record_key(int vk) {
    if (vk == VK_CONTROL || vk == VK_MENU || vk == VK_SHIFT || vk == VK_LWIN || vk == VK_RWIN) return;
    int i = g_recording; if (i < 0) return;
    if (vk == VK_ESCAPE) { stop_recording(); return; }
    if (i >= A_COUNT) {
        RapidSlot next[RAPID_SLOTS]; memcpy(next, g_slots, sizeof(next)); int self = i - A_COUNT;
        if (!rapid_key_allowed(vk)) { say(L"这个键不能连发，请换一个。", AMBER); return; }
        for (int j = 0; j < RAPID_SLOTS; ++j) if (j != self && next[j].vk == vk) { say(L"和“连发键 " + std::to_wstring(j + 1) + L"”重复，请换一个。", AMBER); return; }
        next[self] = { vk, 1 };
        bool ok = save_rapid(next); stop_recording();
        say(ok ? L"已保存。" : L"保存失败，请检查 dnfassist.ini 是否只读。", ok ? GOOD : AMBER); return;
    }
    auto down = [](int v) { return GetKeyState(v) < 0; };
    Hotkey k = { vk, (down(VK_CONTROL) ? M_CTRL : 0) | (down(VK_MENU) ? M_ALT : 0) | (down(VK_SHIFT) ? M_SHIFT : 0), 1 };
    if (!hotkey_allowed(k)) { say(L"这个键不能用，请换一个。", AMBER); return; }
    int c = hotkey_conflict(g_keys, i, k);
    if (c >= 0) { say(std::wstring(L"和“") + g_actions[c].label + L"”重复，请换一个。", AMBER); return; }
    bool ok = save_hotkey(i, k); stop_recording();
    say(ok ? L"已保存。" : L"保存失败，请检查 dnfdebug.ini 是否只读。", ok ? GOOD : AMBER);
}
static LRESULT CALLBACK proc(HWND h, UINT m, WPARAM w, LPARAM l) {
    switch (m) {
    case UM_OPEN: open_panel((int)w); return 0;
    case UM_CONFIG: redraw(); return 0;
    case UM_TIP: tip_show((wchar_t*)l, (w & 1) != 0, (int)(w >> 1)); HeapFree(GetProcessHeap(), 0, (void*)l); return 0;
    case WM_ERASEBKGND: return 1;
    case WM_PAINT: paint_window(h); return 0;
    case WM_TIMER: if (w == 2) { follow(game_foreground()); return 0; } { uint64_t s = state_code(); if (s != last_state) { last_state = s; redraw(); } return 0; }
    case WM_MOUSEACTIVATE: return MA_NOACTIVATE; // 点面板时游戏保持前台
    case WM_NCHITTEST: { POINT p = { (short)LOWORD(l), (short)HIWORD(l) }; ScreenToClient(h, &p); return p.y < px(20) && hit(p) == NONE ? HTCAPTION : HTCLIENT; }
    case WM_MOUSEMOVE: {
        TRACKMOUSEEVENT t{ sizeof(t), TME_LEAVE, h, 0 }; TrackMouseEvent(&t);
        int id = hit({ (short)LOWORD(l), (short)HIWORD(l) }); if (id != hot) { int was = hot; hot = id; redraw(was); redraw(id); } return 0;
    }
    case WM_MOUSELEAVE: if (hot) { int was = hot; hot = NONE; redraw(was); } return 0;
    case WM_LBUTTONDOWN: pressed = hit({ (short)LOWORD(l), (short)HIWORD(l) }); SetCapture(h); redraw(pressed); return 0;
    case WM_LBUTTONUP: { int id = pressed; pressed = NONE; ReleaseCapture(); redraw(id); if (id && id == hit({ (short)LOWORD(l), (short)HIWORD(l) })) click(id); return 0; }
    case WM_KEYDOWN: case WM_SYSKEYDOWN: if (editing >= 0) edit_key((int)w); else record_key((int)w); return 0;
    case WM_KILLFOCUS: finish_edit(true); if (InterlockedExchange(&g_recording, -1) >= 0) redraw(); return 0;
    case WM_CLOSE: close_panel(); return 0;
    }
    return DefWindowProcW(h, m, w, l);
}
} // namespace ui

// 第一次进入角色时，把常用键位在右上角提示一遍。
static void tip_keys(void) {
    const int ms = 9000;
    post_tip((L"内辅设置：" + ui::key_text(A_PANEL)).c_str(), false, ms);
    post_tip((L"拾取：" + ui::key_text(A_PICKUP) + L"　分解：" + ui::key_text(A_DISJOINT) + L"　出售：" + ui::key_text(A_SELL)).c_str(), false, ms);
    post_tip((L"全队顺图：" + ui::move_keys()).c_str(), false, ms);
    post_tip((L"地图瞬移：" + ui::key_text(A_WARP) + (g_warp_on ? L"（已开启）" : L"（未开启）")).c_str(), false, ms);
}
static DWORD WINAPI gui_worker(void*) {
    std::wstring client = g_dir; client.resize(client.find_last_of(L'\\') == std::wstring::npos ? 0 : client.find_last_of(L'\\'));
    log_line(skin::load(client) ? "native UI images loaded" : "native UI images unavailable; using plain panel");
    WNDCLASSW wc{}; wc.lpfnWndProc = ui::proc; wc.hInstance = (HINSTANCE)g_module; wc.hCursor = LoadCursorW(nullptr, IDC_ARROW); wc.lpszClassName = L"DnfAssistPanel";
    RegisterClassW(&wc);
    // 挂在一个隐藏窗口名下，系统和启动器就不会把面板误当成游戏主窗口。
    g_ui_owner = CreateWindowExW(WS_EX_TOOLWINDOW, L"STATIC", L"", WS_POPUP, 0, 0, 0, 0, nullptr, nullptr, wc.hInstance, nullptr);
    const DWORD ex = WS_EX_TOPMOST | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE;
    HWND h = CreateWindowExW(ex, wc.lpszClassName, APP_NAME, WS_POPUP, 0, 0, ui::W, ui::H, g_ui_owner, nullptr, wc.hInstance, nullptr);
    if (!h) { log_line("panel CreateWindow failed err=%lu", (unsigned long)GetLastError()); return 0; }
    WNDCLASSW bc{}; bc.lpfnWndProc = ui::button_proc; bc.hInstance = wc.hInstance; bc.hCursor = wc.hCursor; bc.lpszClassName = L"DnfAssistButton"; RegisterClassW(&bc);
    for (ui::FloatButton& b : ui::g_buttons) {
        const ui::FloatButton& top = ui::g_buttons[0]; int below = (int)(&b - &top) * 28;
        b.x = GetPrivateProfileIntW(L"Panel", (std::wstring(b.key) + L"X").c_str(), below ? top.x : b.x, g_ini_path);
        b.y = GetPrivateProfileIntW(L"Panel", (std::wstring(b.key) + L"Y").c_str(), below ? top.y + below : b.y, g_ini_path);
        b.h = CreateWindowExW(ex, bc.lpszClassName, b.text, WS_POPUP, 0, 0, 1, 1, g_ui_owner, nullptr, bc.hInstance, nullptr);
        SetWindowLongPtrW(b.h, GWLP_USERDATA, (LONG_PTR)&b);
    }
    g_gui_hwnd = h; SetTimer(h, 2, 33, nullptr); ImmAssociateContext(h, nullptr); // 输入数字和录键不经过输入法
    SetThreadPriority(GetCurrentThread(), THREAD_PRIORITY_ABOVE_NORMAL);
    if (ASSIST) rapid_install_helper();
    MSG msg; while (GetMessageW(&msg, nullptr, 0, 0) > 0) { TranslateMessage(&msg); DispatchMessageW(&msg); }
    return 0;
}
