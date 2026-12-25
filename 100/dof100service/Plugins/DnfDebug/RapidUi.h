#pragma once
// 按键连发设置窗口（在 Panel.h 的 namespace ui 内包含）
static const int RW = 690, RH = 352;
static HWND g_rapid_hwnd, g_esc_hwnd;
static int rdpi = 96;
static int rhot = -1, rpressed = -1;
static int ehover, epressed;
static const int RBTN_OFF = 200, RBTN_SAVE = 201, RBTN_CANCEL = 202;
static const int RKEY_BASE = 300;

struct RKey { int vk, x, y, w, h; const wchar_t* label; };
static RKey g_rkeys[96];
static int g_rkey_count;
static bool g_rkeys_ready;

static void build_rkeys(void) {
    if (g_rkeys_ready) return;
    g_rkeys_ready = true;
    g_rkey_count = 0;
    auto add = [&](int vk, const wchar_t* label, int w, int& x, int y) {
        RKey& k = g_rkeys[g_rkey_count++];
        k.vk = vk; k.x = x; k.y = y; k.w = w; k.h = 26; k.label = label;
        x += w + 3;
    };
    static const wchar_t* const fl[12] = { L"F1", L"F2", L"F3", L"F4", L"F5", L"F6", L"F7", L"F8", L"F9", L"F10", L"F11", L"F12" };
    static const wchar_t* const dl[10] = { L"1", L"2", L"3", L"4", L"5", L"6", L"7", L"8", L"9", L"0" };
    static const wchar_t* const ql[12] = { L"Q", L"W", L"E", L"R", L"T", L"Y", L"U", L"I", L"O", L"P", L"[", L"]" };
    static const wchar_t* const al[11] = { L"A", L"S", L"D", L"F", L"G", L"H", L"J", L"K", L"L", L";", L"'" };
    static const wchar_t* const zl[10] = { L"Z", L"X", L"C", L"V", L"B", L"N", L"M", L",", L".", L"/" };
    int x, y;
    y = 58; x = 16;
    add(VK_ESCAPE, L"Esc", 40, x, y); x += 8;
    for (int i = 0; i < 12; ++i) add(VK_F1 + i, fl[i], 32, x, y);

    y = 90; x = 16;
    add(VK_OEM_3, L"`", 32, x, y);
    for (int i = 0; i < 10; ++i) add('1' + i, dl[i], 32, x, y);
    add(VK_OEM_MINUS, L"-", 32, x, y); add(VK_OEM_PLUS, L"=", 32, x, y);
    x += 6; add(VK_BACK, L"Backspace", 72, x, y);

    y = 122; x = 16;
    add(VK_TAB, L"Tab", 52, x, y); x += 6;
    const int qv[12] = { 'Q', 'W', 'E', 'R', 'T', 'Y', 'U', 'I', 'O', 'P', VK_OEM_4, VK_OEM_6 };
    for (int i = 0; i < 12; ++i) add(qv[i], ql[i], 32, x, y);
    x += 6; add(VK_OEM_5, L"\\", 54, x, y);

    y = 154; x = 16;
    add(VK_CAPITAL, L"Caps", 68, x, y); x += 6;
    const int av[11] = { 'A', 'S', 'D', 'F', 'G', 'H', 'J', 'K', 'L', VK_OEM_1, VK_OEM_7 };
    for (int i = 0; i < 11; ++i) add(av[i], al[i], 32, x, y);
    x += 6; add(VK_RETURN, L"Enter", 82, x, y);

    y = 186; x = 16;
    add(VK_LSHIFT, L"Shift", 88, x, y); x += 6;
    const int zv[10] = { 'Z', 'X', 'C', 'V', 'B', 'N', 'M', VK_OEM_COMMA, VK_OEM_PERIOD, VK_OEM_2 };
    for (int i = 0; i < 10; ++i) add(zv[i], zl[i], 32, x, y);
    x += 6; add(VK_RSHIFT, L"Shift", 80, x, y);
    x = 593; add(VK_UP, L"↑", 32, x, y);

    y = 218; x = 16;
    add(VK_LCONTROL, L"Ctrl", 56, x, y); add(VK_LMENU, L"Alt", 56, x, y);
    add(VK_SPACE, L"Space", 210, x, y);
    add(VK_RMENU, L"Alt", 56, x, y); add(VK_RCONTROL, L"Ctrl", 56, x, y);
    x = 558;
    add(VK_LEFT, L"←", 32, x, y); add(VK_DOWN, L"↓", 32, x, y); add(VK_RIGHT, L"→", 32, x, y);
}

static RECT rk_rect(const RKey& k) { return box(k.x, k.y, k.w, k.h); }
static RECT rbtn_off(void) { return box(350, 308, 100, 30); }
static RECT rbtn_save(void) { return box(458, 308, 88, 30); }
static RECT rbtn_cancel(void) { return box(554, 308, 88, 30); }
static RECT rbtn_close(void) { return box(RW - 19, 5, 10, 9); }
static int rapid_hit(POINT p) {
    RECT r;
    r = rbtn_close(); if (PtInRect(&r, p)) return CLOSE;
    r = rbtn_off(); if (PtInRect(&r, p)) return RBTN_OFF;
    r = rbtn_save(); if (PtInRect(&r, p)) return RBTN_SAVE;
    r = rbtn_cancel(); if (PtInRect(&r, p)) return RBTN_CANCEL;
    for (int i = 0; i < g_rkey_count; ++i) { r = rk_rect(g_rkeys[i]); if (PtInRect(&r, p)) return RKEY_BASE + i; }
    return -1;
}
static int rapid_enabled_count(void) {
    int n = 0;
    for (int k = 8; k < 255; ++k) if (g_rapid_draft[k]) ++n;
    return n;
}
static void rapid_paint(HDC dc) {
    int saved = SaveDC(dc); SetBkMode(dc, TRANSPARENT);
    RECT all = box(0, 0, RW, RH); fill(dc, all, BODY);
    if (!skin::draw(dc, 451, all, { 4, 18, 4, 4 }, dpi, { 8, 8, 8, 8 })) {
        fill(dc, box(0, 0, RW, 20), RGB(34, 29, 25));
        SetDCBrushColor(dc, LINE); FrameRect(dc, &all, (HBRUSH)GetStockObject(DC_BRUSH));
    }
    text_plain(dc, box(100, 0, RW - 200, 21), L"按键连发", GOLD, DT_CENTER);
    art(dc, rhot == CLOSE ? 43 : 42, rbtn_close());
    text_plain(dc, box(18, 26, RW - 36, 22), L"点击键位切换连发：亮起为启用，再点一次关闭", GOLD);
    for (int i = 0; i < g_rkey_count; ++i) {
        const RKey& k = g_rkeys[i];
        RECT r = rk_rect(k);
        bool allowed = rapid_key_allowed(k.vk);
        bool on = allowed && g_rapid_draft[k.vk] != 0;
        bool hov = rhot == RKEY_BASE + i;
        COLORREF bg, fg, bd;
        if (!allowed) { bg = RGB(188, 185, 176); fg = RGB(128, 124, 116); bd = RGB(110, 106, 98); }
        else if (on) { bg = hov ? RGB(255, 244, 176) : RGB(244, 226, 128); fg = RGB(45, 35, 10); bd = RGB(170, 132, 40); }
        else { bg = hov ? RGB(218, 232, 250) : RGB(240, 240, 233); fg = RGB(55, 55, 50); bd = RGB(120, 116, 106); }
        fill(dc, box(k.x + 1, k.y + 2, k.w, k.h), RGB(8, 8, 8));
        fill(dc, r, bg);
        SetDCBrushColor(dc, bd); FrameRect(dc, &r, (HBRUSH)GetStockObject(DC_BRUSH));
        text_key(dc, r, k.label, fg, DT_CENTER);
    }
    wchar_t buf[96];
    bool dirty = memcmp(g_rapid_draft, g_rapid, 256) != 0;
    swprintf_s(buf, L"已启用 %d 个键%s", rapid_enabled_count(), dirty ? L"（有修改未保存）" : L"");
    text_plain(dc, box(18, 256, 420, 20), buf, dirty ? AMBER : (rapid_enabled_count() ? GOLD : INK));
    text_plain(dc, box(18, 278, RW - 36, 18), L"按住启用键连发，松开停止；聊天和失焦时暂停。", MUTED);
    text_plain(dc, box(18, 294, RW - 36, 18), L"全部关闭只清空当前选择，点保存后生效。", DIM);
    auto rbutton = [&](int id, RECT r, const wchar_t* s) {
        bool h = rhot == id;
        art(dc, h && rpressed == id ? 14 : h ? 13 : 12, r, { 5, 5, 5, 5 }, h ? RGB(24, 90, 170) : RGB(12, 44, 84));
        text_plain(dc, r, s, h ? INK : GOLD, DT_CENTER);
    };
    rbutton(RBTN_OFF, rbtn_off(), L"全部关闭");
    rbutton(RBTN_SAVE, rbtn_save(), L"保存");
    rbutton(RBTN_CANCEL, rbtn_cancel(), L"取消");
    RestoreDC(dc, saved);
}

static void close_rapid_window(void) {
    if (g_rapid_hwnd && IsWindowVisible(g_rapid_hwnd)) ShowWindow(g_rapid_hwnd, SW_HIDE);
    InterlockedExchange(&g_rapid_window_open, 0);
    rhot = rpressed = -1;
}
static void open_rapid_window(void) {
    if (!g_rapid_hwnd) return;
    AcquireSRWLockShared(&g_rapid_lock);
    memcpy(g_rapid_draft, g_rapid, 256);
    ReleaseSRWLockShared(&g_rapid_lock);
    InterlockedExchange(&g_chat_suspend, 0);
    rhot = rpressed = -1;
    HWND game = game_window();
    if (game) {
        RECT c{}; POINT o{};
        GetClientRect(game, &c); ClientToScreen(game, &o);
        if (c.right >= 200 && c.bottom >= 200) {
            int want = c.bottom * 96 / 600;
            int fit = min((c.right - 12) * 96 / RW, (c.bottom - 12) * 96 / RH);
            rdpi = max(80, min(want, fit));
            dpi = rdpi; make_fonts();
            int w = px(RW), h = px(RH);
            int x = o.x + max(0L, (c.right - w) / 2);
            int y = o.y + max(0L, (c.bottom - h) / 2);
            SetWindowPos(g_rapid_hwnd, HWND_TOPMOST, x, y, w, h, SWP_NOACTIVATE);
        }
    }
    InterlockedExchange(&g_rapid_window_open, 1);
    InterlockedExchange(&g_esc_entry_shown, 0);
    ShowWindow(g_rapid_hwnd, SW_SHOWNOACTIVATE);
    InvalidateRect(g_rapid_hwnd, nullptr, FALSE);
}

static void rapid_click(int id) {
    if (id == CLOSE || id == RBTN_CANCEL) { close_rapid_window(); return; }
    if (id == RBTN_OFF) {
        memset(g_rapid_draft, 0, sizeof(g_rapid_draft));
        InvalidateRect(g_rapid_hwnd, nullptr, FALSE);
        return;
    }
    if (id == RBTN_SAVE) {
        if (save_rapid_keys(g_rapid_draft)) {
            log_line("rapid settings saved: %d key(s)", rapid_enabled_count());
            close_rapid_window();
            show_tip(L"按键连发设置已保存。", false);
        } else {
            show_tip(L"保存失败，请检查 dnfassist.ini 是否只读。", true);
        }
        return;
    }
    if (id >= RKEY_BASE) {
        int i = id - RKEY_BASE;
        if (i < g_rkey_count) {
            int vk = g_rkeys[i].vk;
            if (rapid_key_allowed(vk)) g_rapid_draft[vk] ^= 1;
            InvalidateRect(g_rapid_hwnd, nullptr, FALSE);
        }
    }
}

static LRESULT CALLBACK rapid_proc(HWND h, UINT m, WPARAM w, LPARAM l) {
    switch (m) {
    case WM_ERASEBKGND: return 1;
    case WM_MOUSEACTIVATE: return MA_NOACTIVATE;
    case WM_PAINT: {
        PAINTSTRUCT ps; HDC screen = BeginPaint(h, &ps);
        HDC dc = CreateCompatibleDC(screen);
        HBITMAP bmp = CreateCompatibleBitmap(screen, px(RW), px(RH));
        HGDIOBJ old = SelectObject(dc, bmp);
        rapid_paint(dc);
        BitBlt(screen, 0, 0, px(RW), px(RH), dc, 0, 0, SRCCOPY);
        SelectObject(dc, old); DeleteObject(bmp); DeleteDC(dc); EndPaint(h, &ps);
        return 0;
    }
    case WM_NCHITTEST: {
        POINT p = { (short)LOWORD(l), (short)HIWORD(l) };
        ScreenToClient(h, &p);
        return p.y < px(22) && rapid_hit(p) == -1 ? HTCAPTION : HTCLIENT;
    }
    case WM_MOUSEMOVE: {
        TRACKMOUSEEVENT t{ sizeof(t), TME_LEAVE, h, 0 };
        TrackMouseEvent(&t);
        int id = rapid_hit({ (short)LOWORD(l), (short)HIWORD(l) });
        if (id != rhot) { rhot = id; InvalidateRect(h, nullptr, FALSE); }
        return 0;
    }
    case WM_MOUSELEAVE:
        if (rhot != -1) { rhot = -1; InvalidateRect(h, nullptr, FALSE); }
        return 0;
    case WM_LBUTTONDOWN:
        rpressed = rapid_hit({ (short)LOWORD(l), (short)HIWORD(l) });
        SetCapture(h); InvalidateRect(h, nullptr, FALSE); return 0;
    case WM_LBUTTONUP: {
        int id = rpressed; rpressed = -1; ReleaseCapture();
        InvalidateRect(h, nullptr, FALSE);
        if (id >= 0 && id == rapid_hit({ (short)LOWORD(l), (short)HIWORD(l) })) rapid_click(id);
        return 0;
    }
    case WM_CAPTURECHANGED:
        rpressed = -1;
        return 0;
    case WM_CLOSE:
        close_rapid_window();
        return 0;
    }
    return DefWindowProcW(h, m, w, l);
}

static LRESULT CALLBACK esc_entry_proc(HWND h, UINT m, WPARAM w, LPARAM l) {
    switch (m) {
    case WM_ERASEBKGND: return 1;
    case WM_MOUSEACTIVATE: return MA_NOACTIVATE;
    case WM_PAINT: {
        PAINTSTRUCT ps; HDC dc = BeginPaint(h, &ps);
        RECT r; GetClientRect(h, &r);
        fill(dc, r, BODY);
        int d = max(48, (int)r.bottom * 96 / 30);
        if (!skin::draw(dc, epressed ? 14 : ehover ? 13 : 12, r, { 5, 5, 5, 5 }, d))
            fill(dc, r, RGB(12, 44, 84));
        HFONT f = CreateFontW(-MulDiv(12, d, 96), 0, 0, 0, FW_NORMAL, 0, 0, 0, GB2312_CHARSET, 0, 0, NONANTIALIASED_QUALITY, DEFAULT_PITCH, L"SimSun");
        HGDIOBJ old = SelectObject(dc, f);
        SetBkMode(dc, TRANSPARENT); SetTextColor(dc, ehover ? INK : GOLD);
        DrawTextW(dc, L"按键连发", 4, &r, DT_CENTER | DT_VCENTER | DT_SINGLELINE);
        SelectObject(dc, old); DeleteObject(f); EndPaint(h, &ps);
        return 0;
    }
    case WM_MOUSEMOVE: {
        if (!ehover) {
            ehover = 1;
            TRACKMOUSEEVENT t{ sizeof(t), TME_LEAVE, h, 0 };
            TrackMouseEvent(&t);
            InvalidateRect(h, nullptr, FALSE);
        }
        return 0;
    }
    case WM_MOUSELEAVE:
        ehover = 0; InvalidateRect(h, nullptr, FALSE); return 0;
    case WM_LBUTTONDOWN:
        epressed = 1; SetCapture(h); InvalidateRect(h, nullptr, FALSE); return 0;
    case WM_LBUTTONUP: {
        bool was = epressed != 0; epressed = 0; ReleaseCapture();
        InvalidateRect(h, nullptr, FALSE);
        if (was) open_rapid_window();
        return 0;
    }
    case WM_CAPTURECHANGED:
        epressed = 0;
        return 0;
    }
    return DefWindowProcW(h, m, w, l);
}

static void init_rapid_windows(HINSTANCE inst, HWND owner) {
    build_rkeys();
    WNDCLASSW rc{};
    rc.lpfnWndProc = rapid_proc;
    rc.hInstance = inst;
    rc.hCursor = LoadCursorW(nullptr, IDC_ARROW);
    rc.lpszClassName = L"DnfAssistRapid";
    RegisterClassW(&rc);
    g_rapid_hwnd = CreateWindowExW(WS_EX_TOPMOST | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE,
        rc.lpszClassName, L"KeyRepeat", WS_POPUP, 0, 0, RW, RH, owner, nullptr, inst, nullptr);
    WNDCLASSW ec{};
    ec.lpfnWndProc = esc_entry_proc;
    ec.hInstance = inst;
    ec.hCursor = LoadCursorW(nullptr, IDC_ARROW);
    ec.lpszClassName = L"DnfAssistEscEntry";
    RegisterClassW(&ec);
    g_esc_hwnd = CreateWindowExW(WS_EX_TOPMOST | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE,
        ec.lpszClassName, L"KeyRepeatEntry", WS_POPUP, 0, 0, 1, 1, owner, nullptr, inst, nullptr);
}
static void rapid_aux_follow(bool live, HWND game, const RECT& c, const POINT& o) {
    if (!live || !game) {
        if (g_esc_hwnd && IsWindowVisible(g_esc_hwnd)) ShowWindow(g_esc_hwnd, SW_HIDE);
        if (g_rapid_hwnd && IsWindowVisible(g_rapid_hwnd)) ShowWindow(g_rapid_hwnd, SW_HIDE);
        return;
    }
    bool showEntry = false;
    if (g_esc_hwnd) {
        if (showEntry) {
            int ew = c.bottom * 104 / 600;
            int eh = c.bottom * 30 / 600;
            int ex = (int)c.right - ew - c.bottom * 18 / 600;
            int ey = (int)(c.bottom * 0.52) - eh / 2;
            SetWindowPos(g_esc_hwnd, HWND_TOPMOST, o.x + ex, o.y + ey, ew, eh, SWP_NOACTIVATE | SWP_SHOWWINDOW);
        } else if (IsWindowVisible(g_esc_hwnd)) {
            ShowWindow(g_esc_hwnd, SW_HIDE);
        }
    }
    if (g_rapid_hwnd) {
        if (g_rapid_window_open) {
            if (!IsWindowVisible(g_rapid_hwnd)) ShowWindow(g_rapid_hwnd, SW_SHOWNOACTIVATE);
        } else if (IsWindowVisible(g_rapid_hwnd)) {
            ShowWindow(g_rapid_hwnd, SW_HIDE);
        }
    }
}
