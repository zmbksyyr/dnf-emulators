#pragma once
// 游戏画面下方的一行提示：不抢焦点、鼠标可穿透，约 2 秒后消失。只由界面线程调用。
static HWND g_tip_hwnd, g_ui_owner;
static wchar_t g_tip_text[256];
static bool g_tip_warn, g_tip_disassembled;
static int g_tip_scale = 96; // 与游戏画面同倍率
// 只开速度、无CD时不会装主线程钩子，这里自己找一次游戏窗口。
static HWND game_window(void) {
    if (!g_game_hwnd || !IsWindow(g_game_hwnd)) { HWND w = nullptr; EnumWindows(find_game_window, (LPARAM)&w); g_game_hwnd = w; }
    return g_game_hwnd;
}
static LRESULT CALLBACK tip_proc(HWND h, UINT m, WPARAM w, LPARAM l) {
    if (m == WM_TIMER) { KillTimer(h, 1); ShowWindow(h, SW_HIDE); return 0; }
    if (m == WM_NCHITTEST) return HTTRANSPARENT;
    if (m != WM_PAINT) return DefWindowProcW(h, m, w, l);
    PAINTSTRUCT ps; HDC dc = BeginPaint(h, &ps); RECT r; GetClientRect(h, &r);
    SetDCBrushColor(dc, RGB(14, 15, 18)); FillRect(dc, &r, (HBRUSH)GetStockObject(DC_BRUSH)); skin::draw(dc, 46, r, { 4, 4, 4, 4 }, g_tip_scale);
    HFONT f = CreateFontW(-MulDiv(12, g_tip_scale, 96), 0, 0, 0, FW_NORMAL, 0, 0, 0, GB2312_CHARSET, 0, 0, g_tip_scale == 96 ? NONANTIALIASED_QUALITY : CLEARTYPE_QUALITY, DEFAULT_PITCH, L"SimSun");
    HGDIOBJ old = SelectObject(dc, f); SetBkMode(dc, TRANSPARENT); SetTextColor(dc, g_tip_warn ? RGB(255, 190, 90) : RGB(230, 200, 155));
    if (g_tip_disassembled) {
        RECT title = r;
        title.bottom = MulDiv(32, g_tip_scale, 96);
        SetTextColor(dc, RGB(255, 211, 114));
        DrawTextW(dc, L"装备分解完成", -1, &title, DT_CENTER | DT_VCENTER | DT_SINGLELINE);
        int pad = MulDiv(16, g_tip_scale, 96);
        r.left += pad; r.right -= pad; r.top = title.bottom;
        SetTextColor(dc, RGB(244, 242, 230));
        DrawTextW(dc, g_tip_text, -1, &r, DT_CENTER | DT_WORDBREAK | DT_NOPREFIX | DT_END_ELLIPSIS);
    } else DrawTextW(dc, g_tip_text, -1, &r, DT_CENTER | DT_VCENTER | DT_SINGLELINE | DT_NOPREFIX | DT_END_ELLIPSIS);
    SelectObject(dc, old); DeleteObject(f); EndPaint(h, &ps); return 0;
}
static void tip_show(const wchar_t* s, bool warn, bool disassembled = false) {
    if (!game_window() || IsIconic(g_game_hwnd) || !game_foreground()) return;
    if (!g_tip_hwnd) {
        WNDCLASSW wc{}; wc.lpfnWndProc = tip_proc; wc.hInstance = (HINSTANCE)g_module; wc.lpszClassName = L"DnfAssistTip"; RegisterClassW(&wc);
        g_tip_hwnd = CreateWindowExW(WS_EX_TOPMOST | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE | WS_EX_TRANSPARENT | WS_EX_LAYERED, wc.lpszClassName, L"", WS_POPUP, 0, 0, 0, 0, g_ui_owner, nullptr, wc.hInstance, nullptr);
        if (!g_tip_hwnd) return;
        SetLayeredWindowAttributes(g_tip_hwnd, 0, 238, LWA_ALPHA);
    }
    wcsncpy_s(g_tip_text, s, _TRUNCATE); g_tip_warn = warn; g_tip_disassembled = disassembled;
    RECT c; POINT o{}; GetClientRect(g_game_hwnd, &c); ClientToScreen(g_game_hwnd, &o); int d = g_tip_scale = max(80, (int)c.bottom * 96 / 600);
    int w = min((int)c.right - 20, MulDiv(max(180, 40 + (int)wcslen(g_tip_text) * 12), d, 96)), h = MulDiv(26, d, 96);
    if (disassembled) {
        w = min((int)c.right - 20, MulDiv(378, d, 96)); h = MulDiv(96, d, 96);
        MessageBeep(MB_ICONASTERISK);
    }
    int y = disassembled ? (c.bottom - h) / 2 : c.bottom - MulDiv(110, d, 96) - h;
    SetWindowPos(g_tip_hwnd, HWND_TOPMOST, o.x + (c.right - w) / 2, o.y + y, w, h, SWP_NOACTIVATE | SWP_SHOWWINDOW);
    InvalidateRect(g_tip_hwnd, nullptr, FALSE); SetTimer(g_tip_hwnd, 1, disassembled ? 4000 : warn ? 3000 : 2000, nullptr);
}
