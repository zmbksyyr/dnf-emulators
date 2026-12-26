#pragma once
// 内辅和秒杀界面：键位、提示条、便利功能请求和自绘面板。由 DnfDebug.cpp 在功能代码之后包含。
// 窗口框、选项卡、按钮、勾选框都用客户端自带的原版界面图（Skin.h）。
// 不卡的关键：面板默认隐藏；显示时也只在状态真的变化后重画一次，没有定时整块刷新。

// ---- 动作与键位 ----------------------------------------------------------------
enum Action { A_PANEL, A_KILL, A_KNIFE, A_DMG, A_GHOST, A_SPEED, A_NOCD, A_STATS, A_CLEAR,
    A_PICKUP, A_SELL, A_DISJOINT, A_LEFT, A_RIGHT, A_UP, A_DOWN, A_COUNT };
enum { M_CTRL = 1, M_ALT = 2, M_SHIFT = 4 };
struct Hotkey { int vk, mods, on; };
struct ActionInfo { const wchar_t* key; const wchar_t* label; Hotkey def; const wchar_t* verb; };
static const ActionInfo g_actions[A_COUNT] = {
    { L"Panel", L"打开" APP_NAME, { VK_END, ASSIST ? 0 : M_CTRL, 1 }, nullptr },
    { L"Kill", L"全怪秒杀", { VK_INSERT, 0, 1 }, nullptr },
    { L"Knife", L"刀刀秒杀", { VK_F8, 0, 1 }, nullptr },
    { L"Damage", L"伤害秒杀", { VK_F10, 0, 1 }, nullptr },
    { L"Ghost", L"透明无敌", { VK_DELETE, 0, 1 }, nullptr },
    { L"Speed", L"速度修改", { VK_HOME, 0, 1 }, nullptr },
    { L"NoCd", L"技能无CD", { VK_F9, 0, 1 }, nullptr },
    { L"Stats", L"属性修改", { VK_PRIOR, 0, 1 }, nullptr },
    { L"Clear", L"一键清房", { 0, 0, 0 }, L"clear" },
    { L"Pickup", L"一键拾取", { VK_F5, M_CTRL, 1 }, L"pickup" },
    { L"Sell", L"一键出售", { VK_F7, M_CTRL, 1 }, L"sell" },
    { L"Disjoint", L"一键分解", { VK_F8, M_CTRL, 1 }, L"disjoint" },
    { L"Left", L"向左顺图", { VK_LEFT, M_ALT, 1 }, L"left" },
    { L"Right", L"向右顺图", { VK_RIGHT, M_ALT, 1 }, L"right" },
    { L"Up", L"向上顺图", { VK_UP, M_ALT, 1 }, L"up" },
    { L"Down", L"向下顺图", { VK_DOWN, M_ALT, 1 }, L"down" },
};
static const Hotkey RECOVERY = { VK_HOME, M_CTRL | M_SHIFT, 1 }; // 忘记键位时固定可用
static bool has_action(int a) { return a == A_PANEL || (a >= A_PICKUP) == ASSIST; } // 这个 DLL 有没有这项功能
static Hotkey g_keys[A_COUNT];
static SRWLOCK g_keys_lock = SRWLOCK_INIT;
static volatile LONG g_mask_sell, g_mask_disjoint; // 位号 = 装备品质编号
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
static void load_hotkeys(void) {
    Hotkey next[A_COUNT];
    for (int i = 0; i < A_COUNT; ++i) {
        wchar_t buf[48] = {}; Hotkey k{};
        GetPrivateProfileStringW(L"Hotkeys", g_actions[i].key, L"", buf, 47, g_ini_path);
        if (swscanf_s(buf, L"%d,%d,%d", &k.vk, &k.mods, &k.on) != 3 || !hotkey_allowed(k)) k = g_actions[i].def;
        k.on = i == A_PANEL || (k.on && has_action(i)) ? 1 : 0;
        next[i] = k;
    }
    // 手改 ini 造成重复时，后一个停用，避免一个键触发两件事。
    for (int i = 1; i < A_COUNT; ++i) if (hotkey_conflict(next, i, next[i]) >= 0 && hotkey_conflict(next, i, next[i]) < i) next[i].on = 0;
    AcquireSRWLockExclusive(&g_keys_lock); memcpy(g_keys, next, sizeof(next)); ReleaseSRWLockExclusive(&g_keys_lock);
    // 品质默认全不选：没主动选过之前，按键不会卖掉或分解任何东西。
    InterlockedExchange(&g_mask_sell, (LONG)GetPrivateProfileIntW(L"Quality", L"Sell", 0, g_ini_path) & 255);
    InterlockedExchange(&g_mask_disjoint, (LONG)GetPrivateProfileIntW(L"Quality", L"Disjoint", 0, g_ini_path) & 255);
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
static void post_tip(const wchar_t* text, bool warn, bool disassembled) {
    if (!g_gui_hwnd) return;
    wchar_t* copy = _wcsdup(text);
    if (copy && !PostMessageW(g_gui_hwnd, UM_TIP, disassembled ? 2 : (WPARAM)warn, (LPARAM)copy)) free(copy);
}
static void show_tip(const wchar_t* text, bool warn) { post_tip(text, warn, false); }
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
    if (a == A_SELL && !g_mask_sell) { PostMessageW(g_gui_hwnd, UM_OPEN, 4, 0); show_tip(L"先选好要出售的品质，再按出售键。", true); return; }
    if (a == A_DISJOINT && !g_mask_disjoint) { PostMessageW(g_gui_hwnd, UM_OPEN, 5, 0); show_tip(L"先选好要分解的品质，再按分解键。", true); return; }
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
        char request[48];
        int mask = a == A_SELL ? (int)g_mask_sell : a == A_DISJOINT ? (int)g_mask_disjoint : 0;
        if (mask) snprintf(request, sizeof(request), "%ls %d\n", g_actions[a].verb, mask);
        else snprintf(request, sizeof(request), "%ls\n", g_actions[a].verb);
        std::string reply;
        if (!shortcut_call(request, reply)) log_line("shortcut %ls: no reply from the local server", g_actions[a].verb), show_tip(L"没有连上本机服务端，请确认服务端已更新并在本机运行。", true);
        else {
            size_t tab = reply.find('\t'), end = reply.find('\n');
            bool good = reply.compare(0, 3, "ok\t") == 0;
            std::string text = tab == std::string::npos || tab > end ? "" : reply.substr(tab + 1, end - tab - 1);
            wchar_t wide[256] = {}; MultiByteToWideChar(CP_UTF8, 0, text.c_str(), -1, wide, 255);
            log_line("shortcut %ls: %s", g_actions[a].verb, reply.substr(0, end).c_str());
            if (wide[0]) post_tip(wide, !good, good && a == A_DISJOINT);
        }
        InterlockedExchange(&g_sc_action, -1);
    }
    return 0;
}

// ---- 自绘面板 -----------------------------------------------------------------------
namespace ui {
// 坐标按游戏 600 线高的界面来定，显示时与游戏画面同倍率放大，大小和原版窗口一致。
constexpr int W = 400, H = 452;
constexpr COLORREF BODY = RGB(14, 15, 18), LINE = RGB(72, 60, 49), INK = RGB(240, 236, 226), MUTED = RGB(196, 190, 178), DIM = RGB(140, 134, 124),
    GOLD = RGB(230, 200, 155), GOOD = RGB(140, 219, 120), AMBER = RGB(255, 190, 90);
struct Grade { int bit; const wchar_t* name; COLORREF color; };
static const Grade grades[8] = { { 0, L"普通", RGB(255, 255, 255) }, { 1, L"高级", RGB(104, 213, 237) }, { 2, L"稀有", RGB(179, 107, 255) },
    { 5, L"勇者", RGB(255, 102, 102) }, { 3, L"神器", RGB(255, 0, 240) }, { 6, L"传说", RGB(255, 120, 0) }, { 4, L"史诗", RGB(255, 180, 0) }, { 7, L"神话", RGB(255, 140, 110) } };
static const wchar_t* const notes[8] = { nullptr, L"血量直接归零，适合普通副本", L"团本用，压到1血补一刀", nullptr,
    L"怪物打不到你", L"攻速/施放/移动，倍率见下", L"冷却、MP等限制都跳过", L"数值在“面板属性”页填" };
enum Page { P_DEBUG = 1, P_ATTR, P_KEYS, P_SELL, P_DISJOINT, P_RAPID };
enum Id { NONE, CLOSE, TAB = 10, FEATURE = 20, STEP = 40, KEYCELL = 60, KEYSW = 80, GRADE = 100, ALL = 110, CLEAR, RESET, ACTIVATE, CLEAR_ROOM, RAPID_CLEAR,
    ATTR = 120, SLOT = 130, SLOTSW = 150 };
static const int FIRST = ASSIST ? P_KEYS : P_DEBUG, LAST = ASSIST ? P_RAPID : P_ATTR;
static const wchar_t* const stat_names[STAT_COUNT] = { L"力量", L"智力", L"体力", L"精神", L"属性强化（火冰光暗）" };
static int editing = -1; static std::wstring edit_text; // 正在输入数值的属性
static int page = FIRST, hot, pressed, dpi = 96;
static HFONT f_text;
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
static int key_row(int a) { return ASSIST && a ? a - A_PICKUP + 1 : a; }
static RECT area(int id) {
    if (id == CLOSE) return box(378, 2, 16, 15);
    if (id > TAB && id <= TAB + 6) return box(10 + (id - TAB - FIRST) * 76, 26, 75, 21);
    if (id > FEATURE && id <= FEATURE + 7) return box(12, 56 + (id - FEATURE - 1) * 29, 376, 26);
    if (id >= STEP && id < STEP + 8) return box((id & 1) ? 352 : 268, 276 + ((id - STEP) / 2) * 26, 16, 19);
    if (id >= KEYCELL && id < KEYCELL + A_COUNT) return box(130, 76 + key_row(id - KEYCELL) * 22, 176, 20);
    if (id >= KEYSW && id < KEYSW + A_COUNT) return box(334, 76 + key_row(id - KEYSW) * 22, 20, 20);
    if (id >= GRADE && id < GRADE + 8) return box(12 + ((id - GRADE) % 2) * 190, 86 + ((id - GRADE) / 2) * 30, 186, 27);
    if (id == ALL) return box(262, 56, 56, 24);
    if (id == CLEAR) return box(324, 56, 64, 24);
    if (id == RESET) return box(292, 420, 96, 24);
    if (id == RAPID_CLEAR) return box(292, 420, 96, 24);
    if (id == ACTIVATE) return box(12, 384, 246, 30);
    if (id == CLEAR_ROOM) return box(266, 384, 122, 30);
    if (id >= ATTR && id < ATTR + STAT_COUNT) return box(262, 78 + (id - ATTR) * 28, 120, 22);
    if (id >= SLOT && id < SLOT + RAPID_SLOTS) return box(130, 76 + (id - SLOT) * 22, 176, 20);
    if (id >= SLOTSW && id < SLOTSW + RAPID_SLOTS) return box(334, 76 + (id - SLOTSW) * 22, 20, 20);
    return {};
}
template <class F> static void each_control(F f) {
    f(CLOSE); for (int i = FIRST; i <= LAST; ++i) f(TAB + i);
    if (page == P_DEBUG) { for (int i = 1; i <= 7; ++i) f(FEATURE + i); for (int i = 0; i < 8; ++i) f(STEP + i); f(ACTIVATE); f(CLEAR_ROOM); }
    else if (page == P_ATTR) { for (int i = 0; i < STAT_COUNT; ++i) f(ATTR + i); }
    else if (page == P_KEYS) { for (int i = 0; i < A_COUNT; ++i) if (has_action(i)) { f(KEYCELL + i); if (i != A_PANEL) f(KEYSW + i); } f(RESET); }
    else if (page == P_RAPID) { for (int i = 0; i < RAPID_SLOTS; ++i) { f(SLOT + i); if (g_slots[i].vk) f(SLOTSW + i); } f(RAPID_CLEAR); }
    else { for (int i = 0; i < 8; ++i) f(GRADE + i); f(ALL); f(CLEAR); }
}
static int hit(POINT p) { int found = NONE; each_control([&](int id) { RECT r = area(id); if (PtInRect(&r, p)) found = id; }); return found; }
static void redraw(void) { if (g_gui_hwnd && IsWindowVisible(g_gui_hwnd)) InvalidateRect(g_gui_hwnd, nullptr, FALSE); }
static void say(const std::wstring& s, COLORREF c = MUTED) { note = s; note_color = c; redraw(); }

static void make_fonts(void) { // 游戏界面用的就是 12 号宋体
    if (f_text) DeleteObject(f_text);
    f_text = CreateFontW(-px(12), 0, 0, 0, FW_NORMAL, 0, 0, 0, GB2312_CHARSET, 0, 0, NONANTIALIASED_QUALITY, DEFAULT_PITCH, L"SimSun");
}
static void fill(HDC dc, const RECT& r, COLORREF c) { SetDCBrushColor(dc, c); FillRect(dc, &r, (HBRUSH)GetStockObject(DC_BRUSH)); }
static void art(HDC dc, int id, const RECT& r, skin::Cut cut = {}, COLORREF fallback = RGB(44, 46, 52)) {
    if (skin::draw(dc, id, r, cut, dpi)) return;
    fill(dc, r, LINE); RECT in = r; InflateRect(&in, -max(1, px(1)), -max(1, px(1))); fill(dc, in, fallback);
}
static void text(HDC dc, RECT r, const std::wstring& s, COLORREF c, UINT align = DT_LEFT) {
    SelectObject(dc, f_text); UINT f = align | DT_VCENTER | DT_SINGLELINE | DT_NOPREFIX | DT_END_ELLIPSIS;
    RECT sh = r; OffsetRect(&sh, 1, 1); SetTextColor(dc, 0); DrawTextW(dc, s.c_str(), (int)s.size(), &sh, f);
    SetTextColor(dc, c); DrawTextW(dc, s.c_str(), (int)s.size(), &r, f);
}
static void button(HDC dc, int id, const wchar_t* s) {
    bool h = hot == id; art(dc, h && pressed == id ? 14 : h ? 13 : 12, area(id), { 5, 5, 5, 5 }, h ? RGB(24, 90, 170) : RGB(12, 44, 84)); text(dc, area(id), s, h ? INK : GOLD, DT_CENTER);
}
static void check(HDC dc, int x, int y, bool on, bool h) { art(dc, on ? 360 : h ? 359 : 358, box(x, y, 19, 19), {}, on ? AMBER : RGB(30, 28, 26)); }
static void row(HDC dc, const RECT& r, bool h) { art(dc, 46, r, { 4, 4, 4, 4 }); if (h) skin::draw(dc, 47, r, { 4, 4, 4, 4 }, dpi); }
static std::wstring times(double v) { wchar_t b[32]; if (v <= 0) return L"不改"; swprintf_s(b, L"%.3g 倍", v); return b; }

static void draw_debug(HDC dc) {
    for (int a = A_KILL; a <= A_STATS; ++a) {
        int y = 56 + (a - 1) * 29; bool on = *feature_state(a) != 0, sel = (g_selected >> a & 1) != 0, h = hot == FEATURE + a;
        row(dc, area(FEATURE + a), h); check(dc, 17, y + 3, sel, h);
        text(dc, box(44, y, 60, 26), g_actions[a].label, on ? AMBER : INK);
        text(dc, box(106, y, 172, 26), notes[a] ? notes[a] : L"真实命中扣血×" + std::to_wstring(g_dmg_multiplier) + L"，团本可用", DIM);
        text(dc, box(300, y, 80, 26), on ? L"生效中" : sel ? L"待激活" : L"", on ? GOOD : DIM, DT_RIGHT);
    }
    fill(dc, box(12, 266, 376, 1), LINE);
    static const wchar_t* const names[4] = { L"伤害秒杀倍数", L"攻击速度", L"施放速度", L"移动速度" };
    for (int i = 0; i < 4; ++i) {
        int y = 276 + i * 26;
        text(dc, box(20, y, 200, 19), names[i], MUTED);
        for (int d = 0; d < 2; ++d) { int id = STEP + i * 2 + d; art(dc, (d ? 191 : 374) + (hot == id), box(d ? 354 : 270, y + 3, 11, 13)); }
        text(dc, box(284, y, 68, 19), i ? times(g_cfg.target[i - 1]) : std::to_wstring(g_dmg_multiplier) + L" 倍", INK, DT_CENTER);
    }
    button(dc, ACTIVATE, g_active ? L"全部停用" : L"一键激活勾选的功能"); button(dc, CLEAR_ROOM, L"一键清房");
}
static void draw_attr(HDC dc) {
    text(dc, box(20, 54, 120, 20), L"属性", GOLD); text(dc, box(160, 54, 90, 20), L"原来的值", GOLD, DT_CENTER); text(dc, box(262, 54, 120, 20), L"改成", GOLD, DT_CENTER);
    for (int i = 0; i < STAT_COUNT; ++i) {
        int y = 78 + i * 28, v = 0; bool e = editing == i; LONG t = g_stat_target[i];
        text(dc, box(20, y, 140, 22), stat_names[i], INK);
        text(dc, box(160, y, 90, 22), stat_original(i, &v) ? std::to_wstring(v) : L"-", MUTED, DT_CENTER);
        row(dc, area(ATTR + i), e || hot == ATTR + i);
        text(dc, area(ATTR + i), e ? edit_text + L"_" : t ? std::to_wstring(t) : L"不改", e ? AMBER : t ? INK : DIM, DT_CENTER);
    }
    fill(dc, box(12, 224, 376, 1), LINE);
    text(dc, box(18, 232, 368, 18), L"点右边的数字直接输入，按回车或点别处自动保存；填 0 表示不改。", MUTED);
    text(dc, box(18, 252, 368, 18), L"勾选“属性修改”并激活后生效，停用后恢复原值。", MUTED);
}
static void draw_keys(HDC dc) {
    Hotkey k[A_COUNT]; AcquireSRWLockShared(&g_keys_lock); memcpy(k, g_keys, sizeof(k)); ReleaseSRWLockShared(&g_keys_lock);
    text(dc, box(24, 54, 90, 20), L"功能", GOLD); text(dc, box(130, 54, 176, 20), L"快捷键", GOLD, DT_CENTER); text(dc, box(314, 54, 60, 20), L"启用", GOLD, DT_CENTER);
    for (int i = 0; i < A_COUNT; ++i) {
        if (!has_action(i)) continue;
        int y = 76 + key_row(i) * 22; bool rec = g_recording == i;
        text(dc, box(24, y, 100, 20), g_actions[i].label, k[i].on ? INK : DIM);
        row(dc, area(KEYCELL + i), rec || hot == KEYCELL + i);
        text(dc, area(KEYCELL + i), rec ? L"请按新键，Esc取消" : combo_name(k[i]), rec ? AMBER : k[i].on ? INK : DIM, DT_CENTER);
        if (i == A_PANEL) text(dc, box(314, y, 60, 20), L"常开", DIM, DT_CENTER); else check(dc, 334, y, k[i].on != 0, hot == KEYSW + i);
    }
}
static void draw_quality(HDC dc) {
    bool dis = page == P_DISJOINT; int mask = dis ? g_mask_disjoint : g_mask_sell, count = 0; bool rare = false;
    for (auto& g : grades) if (mask & (1 << g.bit)) { ++count; rare |= g.bit == 3 || g.bit == 4 || g.bit == 6 || g.bit == 7; }
    text(dc, box(18, 56, 240, 24), (dis ? L"选择要分解的品质（已选 " : L"选择要出售的品质（已选 ") + std::to_wstring(count) + L"/8）", GOLD);
    button(dc, ALL, L"全选"); button(dc, CLEAR, L"全不选");
    for (int i = 0; i < 8; ++i) {
        RECT r = area(GRADE + i); int x = 12 + (i % 2) * 190, y = 86 + (i / 2) * 30; bool h = hot == GRADE + i;
        row(dc, r, h); check(dc, x + 5, y + 4, (mask >> grades[i].bit) & 1, h); text(dc, box(x + 34, y, 140, 27), grades[i].name, grades[i].color);
    }
    fill(dc, box(12, 212, 376, 1), LINE);
    Hotkey k; AcquireSRWLockShared(&g_keys_lock); k = g_keys[dis ? A_DISJOINT : A_SELL]; ReleaseSRWLockShared(&g_keys_lock);
    std::wstring s = !count ? (dis ? L"没有选品质，按分解键不会分解任何装备。" : L"没有选品质，按出售键不会卖出任何装备。")
        : !k.on ? L"快捷键已关闭，可在“快捷键”页打开。" : L"在城镇按 " + combo_name(k) + (dis ? L" 直接分解，不再询问，无法还原。" : L" 直接卖出，不再询问。");
    text(dc, box(18, 220, 368, 18), s, count ? AMBER : MUTED);
    text(dc, box(18, 240, 368, 18), L"没开封的封装装备也算在内。", MUTED);
    text(dc, box(18, 260, 368, 18), L"自动跳过：已穿戴、锁定、强化、增幅、附魔、限时、开封过的装备", MUTED);
    if (rare) text(dc, box(18, 280, 368, 18), L"已选中高级品质，贵重装备请先锁定或放进仓库。", AMBER);
    if (!dis) return;
    static const struct { int id, x, w; } parts[] = { { 1, 0, 66 }, { 5, 66, 90 }, { 2, 66, 90 }, { 3, 156, 66 } };
    for (auto& m : parts) skin::draw(dc, skin::MACHINE + m.id, box(89 + m.x, 318, m.w, 79), {}, dpi); // 原版分解机
}
static void draw_rapid(HDC dc) {
    RapidSlot k[RAPID_SLOTS]; AcquireSRWLockShared(&g_rapid_lock); memcpy(k, g_slots, sizeof(k)); ReleaseSRWLockShared(&g_rapid_lock);
    text(dc, box(24, 54, 90, 20), L"连发", GOLD); text(dc, box(130, 54, 176, 20), L"按键", GOLD, DT_CENTER); text(dc, box(314, 54, 60, 20), L"启用", GOLD, DT_CENTER);
    for (int i = 0; i < RAPID_SLOTS; ++i) {
        int y = 76 + i * 22; bool rec = g_recording == A_COUNT + i;
        text(dc, box(24, y, 100, 20), L"连发键 " + std::to_wstring(i + 1), k[i].vk && k[i].on ? INK : DIM);
        row(dc, area(SLOT + i), rec || hot == SLOT + i);
        text(dc, area(SLOT + i), rec ? L"请按新键，Esc取消" : k[i].vk ? key_name(k[i].vk) : L"点这里设置", rec ? AMBER : k[i].vk && k[i].on ? INK : DIM, DT_CENTER);
        if (k[i].vk) check(dc, 334, y, k[i].on != 0, hot == SLOTSW + i);
    }
    text(dc, box(24, 346, 352, 18), L"按住启用的键自动连发，松开停止；聊天和切出游戏时暂停。", MUTED);
}
static void paint(HDC dc) {
    int saved = SaveDC(dc); SetBkMode(dc, TRANSPARENT);
    RECT all = box(0, 0, W, H); fill(dc, all, BODY);
    if (!skin::draw(dc, 451, all, { 4, 18, 4, 4 }, dpi, { 8, 8, 8, 8 })) { fill(dc, box(0, 0, W, 18), RGB(34, 29, 25)); SetDCBrushColor(dc, LINE); FrameRect(dc, &all, (HBRUSH)GetStockObject(DC_BRUSH)); }
    text(dc, box(100, 0, 200, 19), APP_NAME, GOLD, DT_CENTER);
    art(dc, hot == CLOSE ? 43 : 42, box(381, 5, 10, 9));
    static const wchar_t* const tabs[6] = { L"调试功能", L"面板属性", L"快捷键", L"出售品质", L"分解品质", L"按键连发" };
    fill(dc, box(10, 47, 380, 1), LINE);
    for (int i = FIRST; i <= LAST; ++i) {
        bool on = page == i, h = hot == TAB + i;
        art(dc, on ? 31 : h ? 30 : 29, area(TAB + i), { 5, 5, 5, 3 }, on ? RGB(90, 72, 36) : RGB(40, 40, 42)); text(dc, area(TAB + i), tabs[i - 1], on ? GOLD : h ? INK : MUTED, DT_CENTER);
    }
    if (page == P_DEBUG) draw_debug(dc); else if (page == P_ATTR) draw_attr(dc); else if (page == P_KEYS) draw_keys(dc); else if (page == P_RAPID) draw_rapid(dc); else draw_quality(dc);
    if (page == P_KEYS) button(dc, RESET, L"恢复默认键位");
    else if (page == P_RAPID) button(dc, RAPID_CLEAR, L"全部清除");
    else text(dc, box(270, 422, 116, 20), std::wstring(read_player() ? L"角色已就绪 " : L"等待进入角色 ") + DNFDEBUG_VERSION_W, DIM, DT_RIGHT);
    Hotkey k; AcquireSRWLockShared(&g_keys_lock); k = g_keys[A_PANEL]; ReleaseSRWLockShared(&g_keys_lock);
    text(dc, box(18, 422, page == P_KEYS || page == P_RAPID ? 270 : 256, 20), note.empty() ? (ASSIST ? L"忘记键位按 " + combo_name(RECOVERY) : L"所有设置自动保存") : note, note.empty() ? DIM : note_color);
    RestoreDC(dc, saved);
}
// 影响画面的全部状态压成一个数，只有它变了才重画。
static uint64_t state_code(void) {
    uint64_t h = 1469598103934665603ull; auto mix = [&](uint64_t v) { h = (h ^ v) * 1099511628211ull; };
    for (int a = A_KILL; a <= A_STATS; ++a) mix(*feature_state(a) != 0);
    mix(g_active); mix(g_selected); for (int i = 0; page == P_ATTR && i < STAT_COUNT; ++i) { int v = 0; stat_original(i, &v); mix(v); mix(g_stat_target[i]); }
    mix(g_dmg_multiplier); for (double v : g_cfg.target) mix((uint64_t)(v * 1000)); mix(read_player() != 0);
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
static void finish_edit(bool save) {
    int i = editing; if (i < 0) return;
    editing = -1;
    if (save) {
        LONG v = edit_text.empty() ? 0 : (LONG)wcstol(edit_text.c_str(), nullptr, 10);
        if (ini_write(L"Stats", g_stat_keys[i], std::to_wstring(v))) { InterlockedExchange(&g_stat_target[i], v); say(L"已保存。", GOOD); }
        else say(L"保存失败，请检查 dnfdebug.ini 是否只读。", AMBER);
    }
    if (GetForegroundWindow() == g_gui_hwnd && g_game_hwnd && IsWindow(g_game_hwnd)) SetForegroundWindow(g_game_hwnd);
    redraw();
}
static void edit_key(int vk) {
    if (vk >= VK_NUMPAD0 && vk <= VK_NUMPAD9) vk += '0' - VK_NUMPAD0;
    if (vk >= '0' && vk <= '9') { if (edit_text == L"0") edit_text.clear(); if (edit_text.size() < 7) edit_text += (wchar_t)vk; }
    else if (vk == VK_BACK) { if (!edit_text.empty()) edit_text.pop_back(); }
    else if (vk == VK_RETURN) { finish_edit(true); return; }
    else if (vk == VK_ESCAPE) { finish_edit(false); return; }
    redraw();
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
static void step_value(int row, int dir) {
    if (row == 0) {
        static const LONG levels[] = { 2, 5, 10, 20, 50, 100, 200, 500, 1000, 5000, 10000, 100000, 1000000 };
        LONG cur = g_dmg_multiplier, next = cur;
        if (dir > 0) { for (LONG v : levels) if (v > cur) { next = v; break; } } else for (LONG v : levels) if (v < cur) next = v;
        if (next == cur) return;
        if (!ini_write(L"Damage", L"Multiplier", std::to_wstring(next))) { say(L"保存失败，请检查 dnfdebug.ini 是否只读。", AMBER); return; }
    } else {
        double v = g_cfg.target[row - 1] + dir * 0.5; v = v < 0.0 ? 0.0 : v > 20.0 ? 20.0 : v;
        wchar_t b[32]; swprintf_s(b, L"%.3g", v);
        if (!ini_write(L"Speed", g_speed_keys[row - 1], b)) { say(L"保存失败，请检查 dnfdebug.ini 是否只读。", AMBER); return; }
    }
    InterlockedExchange(&g_toggle_reload, 1); // 由按键线程统一重读并套用
}
static void set_mask(int mask) {
    bool dis = page == P_DISJOINT;
    if (!ini_write(L"Quality", dis ? L"Disjoint" : L"Sell", std::to_wstring(mask))) { say(L"保存失败，请检查 dnfdebug.ini 是否只读。", AMBER); return; }
    InterlockedExchange(dis ? &g_mask_disjoint : &g_mask_sell, mask); say(L"已保存。", GOOD);
}
static void select_feature(int a) {
    LONG next = g_selected ^ (1L << a);
    if (next >> a & 1) { if (a == A_KILL) next &= ~(1L << A_KNIFE); if (a == A_KNIFE) next &= ~(1L << A_KILL); } // 两种秒杀互斥
    if (!ini_write(L"Debug", L"Selected", std::to_wstring(next))) { say(L"保存失败，请检查 dnfdebug.ini 是否只读。", AMBER); return; }
    InterlockedExchange(&g_selected, next); redraw();
}
static void click(int id) {
    finish_edit(true);
    if (id == CLOSE) { close_panel(); return; }
    if (id > TAB && id <= TAB + 6) { stop_recording(); page = id - TAB; note.clear(); redraw(); return; }
    if (id > FEATURE && id <= FEATURE + 7) { select_feature(id - FEATURE); return; }
    if (id == ACTIVATE) {
        if (!g_active && !g_selected) { say(L"先勾选要用的功能。", AMBER); return; }
        if (!g_active && !read_player()) { say(L"进入角色后再激活。", AMBER); return; }
        InterlockedExchange(&g_active, !g_active); show_tip(g_active ? L"勾选的功能已激活。" : L"已全部停用。", false); redraw(); return;
    }
    if (id == CLEAR_ROOM) { show_tip(L"正在清理当前房间……", false); run_action(A_CLEAR); return; }
    if (id >= ATTR && id < ATTR + STAT_COUNT) {
        editing = id - ATTR; edit_text = std::to_wstring(g_stat_target[editing]); note.clear();
        SetForegroundWindow(g_gui_hwnd); SetFocus(g_gui_hwnd); redraw(); return;
    }
    if (id >= SLOT && id < SLOT + RAPID_SLOTS) {
        InterlockedExchange(&g_recording, A_COUNT + id - SLOT); note.clear();
        SetForegroundWindow(g_gui_hwnd); SetFocus(g_gui_hwnd); redraw(); return;
    }
    if (id == RAPID_CLEAR || (id >= SLOTSW && id < SLOTSW + RAPID_SLOTS)) {
        stop_recording(); RapidSlot next[RAPID_SLOTS]{};
        if (id != RAPID_CLEAR) { memcpy(next, g_slots, sizeof(next)); next[id - SLOTSW].on ^= 1; }
        bool ok = save_rapid(next); say(ok ? L"已保存。" : L"保存失败，请检查 dnfassist.ini 是否只读。", ok ? GOOD : AMBER); return;
    }
    if (id >= STEP && id < STEP + 8) { step_value((id - STEP) / 2, (id & 1) ? 1 : -1); return; }
    if (id >= KEYCELL && id < KEYCELL + A_COUNT) {
        InterlockedExchange(&g_recording, id - KEYCELL); note.clear();
        SetForegroundWindow(g_gui_hwnd); SetFocus(g_gui_hwnd); redraw(); return; // 只有录入键位时才临时拿走焦点
    }
    if (id >= KEYSW && id < KEYSW + A_COUNT) {
        int i = id - KEYSW; Hotkey k = g_keys[i]; k.on = !k.on;
        int c = hotkey_conflict(g_keys, i, k);
        if (c >= 0) { say(std::wstring(L"和“") + g_actions[c].label + L"”的键位重复，请先换一个。", AMBER); return; }
        say(save_hotkey(i, k) ? L"已保存。" : L"保存失败，请检查 dnfdebug.ini 是否只读。", GOOD); return;
    }
    if (id >= GRADE && id < GRADE + 8) { set_mask((int)(page == P_DISJOINT ? g_mask_disjoint : g_mask_sell) ^ (1 << grades[id - GRADE].bit)); return; }
    if (id == ALL) set_mask(255); else if (id == CLEAR) set_mask(0);
    else if (id == RESET) { stop_recording(); bool ok = true; for (int i = 0; i < A_COUNT; ++i) if (has_action(i)) ok &= save_hotkey(i, g_actions[i].def); say(ok ? L"已恢复默认键位。" : L"保存失败，请检查 dnfdebug.ini 是否只读。", ok ? GOOD : AMBER); }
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
    case UM_TIP: tip_show((wchar_t*)l, w == 1, w == 2); free((void*)l); return 0;
    case WM_ERASEBKGND: return 1;
    case WM_PAINT: {
        PAINTSTRUCT ps; HDC screen = BeginPaint(h, &ps); HDC dc = CreateCompatibleDC(screen);
        HBITMAP bmp = CreateCompatibleBitmap(screen, px(W), px(H)); HGDIOBJ old = SelectObject(dc, bmp);
        paint(dc); BitBlt(screen, 0, 0, px(W), px(H), dc, 0, 0, SRCCOPY);
        SelectObject(dc, old); DeleteObject(bmp); DeleteDC(dc); EndPaint(h, &ps); return 0;
    }
    case WM_TIMER: if (w == 2) { follow(game_foreground()); return 0; } { uint64_t s = state_code(); if (s != last_state) { last_state = s; redraw(); } return 0; }
    case WM_MOUSEACTIVATE: return MA_NOACTIVATE; // 点面板时游戏保持前台
    case WM_NCHITTEST: { POINT p = { (short)LOWORD(l), (short)HIWORD(l) }; ScreenToClient(h, &p); return p.y < px(20) && hit(p) == NONE ? HTCAPTION : HTCLIENT; }
    case WM_MOUSEMOVE: {
        TRACKMOUSEEVENT t{ sizeof(t), TME_LEAVE, h, 0 }; TrackMouseEvent(&t);
        int id = hit({ (short)LOWORD(l), (short)HIWORD(l) }); if (id != hot) { hot = id; redraw(); } return 0;
    }
    case WM_MOUSELEAVE: if (hot) { hot = NONE; redraw(); } return 0;
    case WM_LBUTTONDOWN: pressed = hit({ (short)LOWORD(l), (short)HIWORD(l) }); SetCapture(h); redraw(); return 0;
    case WM_LBUTTONUP: { int id = pressed; pressed = NONE; ReleaseCapture(); redraw(); if (id && id == hit({ (short)LOWORD(l), (short)HIWORD(l) })) click(id); return 0; }
    case WM_KEYDOWN: case WM_SYSKEYDOWN: if (editing >= 0) edit_key((int)w); else record_key((int)w); return 0;
    case WM_KILLFOCUS: finish_edit(true); if (InterlockedExchange(&g_recording, -1) >= 0) redraw(); return 0;
    case WM_CLOSE: close_panel(); return 0;
    }
    return DefWindowProcW(h, m, w, l);
}
} // namespace ui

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
    g_gui_hwnd = h; SetTimer(h, 2, 100, nullptr);
    if (ASSIST) rapid_install_helper();
    if (ASSIST) show_tip((L"内辅已加载，按 " + combo_name(g_keys[A_PANEL]) + L" 打开。").c_str(), false); // 两个 DLL 同时加载时只提示一次
    MSG msg; while (GetMessageW(&msg, nullptr, 0, 0) > 0) { TranslateMessage(&msg); DispatchMessageW(&msg); }
    return 0;
}
