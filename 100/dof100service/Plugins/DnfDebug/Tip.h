#pragma once
// 画面右上角的提示：一条一行，新的排在下面，各自到时消失。不抢焦点、鼠标可穿透。只由界面线程调用。
static HWND g_tip_hwnd, g_ui_owner;
struct TipLine { std::wstring text; bool warn; uint64_t until; };
static std::vector<TipLine> g_tips;
static int g_tip_scale = 96; // 与游戏画面同倍率
static const int TIP_ROW = 22, TIP_GAP = 2, TIP_ROWS = 6;
static const COLORREF TIP_CLEAR = RGB(255, 0, 255); // 行与行之间透明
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
static int tip_px(int n) { return MulDiv(n, g_tip_scale, 96); }
static HFONT tip_font(void) {
    static HFONT font; static int scale;
    if (!font || scale != g_tip_scale) {
        if (font) DeleteObject(font);
        scale = g_tip_scale;
        font = CreateFontW(-tip_px(12), 0, 0, 0, FW_NORMAL, 0, 0, 0, GB2312_CHARSET, 0, 0, NONANTIALIASED_QUALITY, DEFAULT_PITCH, L"SimSun");
    }
    return font;
}
static int tip_width(HDC dc, const std::wstring& s) { SIZE z{}; GetTextExtentPoint32W(dc, s.c_str(), (int)s.size(), &z); return z.cx + tip_px(20); }
static void tip_layout(void) {
    uint64_t now = GetTickCount64();
    g_tips.erase(std::remove_if(g_tips.begin(), g_tips.end(), [&](const TipLine& t) { return t.until <= now; }), g_tips.end());
    HWND game = game_window(); RECT c{}; POINT o{};
    if (g_tips.empty() || !game || !GetClientRect(game, &c) || c.bottom < 200 || !game_foreground()) { ShowWindow(g_tip_hwnd, SW_HIDE); if (g_tips.empty()) KillTimer(g_tip_hwnd, 1); return; }
    ClientToScreen(game, &o); g_tip_scale = max(80, (int)c.bottom * 96 / 600);
    HDC dc = GetDC(g_tip_hwnd); HGDIOBJ old = SelectObject(dc, tip_font()); int w = 0;
    for (const TipLine& t : g_tips) w = max(w, tip_width(dc, t.text));
    SelectObject(dc, old); ReleaseDC(g_tip_hwnd, dc);
    int right = c.right - tip_px(172); // 让开右上角的小地图
    if (right < c.right / 2) right = c.right - tip_px(8);
    w = min(w, right - tip_px(8));
    SetWindowPos(g_tip_hwnd, HWND_TOPMOST, o.x + right - w, o.y + tip_px(26), w, tip_px((TIP_ROW + TIP_GAP) * (int)g_tips.size()), SWP_NOACTIVATE | SWP_SHOWWINDOW);
    InvalidateRect(g_tip_hwnd, nullptr, FALSE);
}
static LRESULT CALLBACK tip_proc(HWND h, UINT m, WPARAM w, LPARAM l) {
    if (m == WM_TIMER) {
        uint64_t now = GetTickCount64(); bool stale = (IsWindowVisible(h) != FALSE) != game_foreground();
        for (const TipLine& t : g_tips) stale |= t.until <= now;
        if (stale || g_tips.empty()) tip_layout();
        return 0;
    }
    if (m == WM_NCHITTEST) return HTTRANSPARENT;
    if (m == WM_ERASEBKGND) return 1;
    if (m != WM_PAINT) return DefWindowProcW(h, m, w, l);
    PAINTSTRUCT ps; HDC screen = BeginPaint(h, &ps); RECT all; GetClientRect(h, &all);
    HDC dc = CreateCompatibleDC(screen); HBITMAP bmp = CreateCompatibleBitmap(screen, all.right, all.bottom); HGDIOBJ old_bmp = SelectObject(dc, bmp), old = SelectObject(dc, tip_font());
    SetDCBrushColor(dc, TIP_CLEAR); FillRect(dc, &all, (HBRUSH)GetStockObject(DC_BRUSH)); SetBkMode(dc, TRANSPARENT);
    int y = 0;
    for (const TipLine& t : g_tips) {
        RECT r = { max(0L, all.right - tip_width(dc, t.text)), y, all.right, y + tip_px(TIP_ROW) };
        SetDCBrushColor(dc, RGB(14, 15, 18)); FillRect(dc, &r, (HBRUSH)GetStockObject(DC_BRUSH));
        SetDCBrushColor(dc, RGB(52, 48, 42)); FrameRect(dc, &r, (HBRUSH)GetStockObject(DC_BRUSH));
        outlined(dc, r, t.text.c_str(), (int)t.text.size(), t.warn ? RGB(255, 170, 80) : RGB(230, 210, 165), DT_CENTER | DT_VCENTER | DT_SINGLELINE | DT_NOPREFIX | DT_END_ELLIPSIS);
        y += tip_px(TIP_ROW + TIP_GAP);
    }
    BitBlt(screen, 0, 0, all.right, all.bottom, dc, 0, 0, SRCCOPY);
    SelectObject(dc, old); SelectObject(dc, old_bmp); DeleteObject(bmp); DeleteDC(dc); EndPaint(h, &ps); return 0;
}
static void tip_show(const wchar_t* s, bool warn, int ms) {
    if (!g_tip_hwnd) {
        WNDCLASSW wc{}; wc.lpfnWndProc = tip_proc; wc.hInstance = (HINSTANCE)g_module; wc.lpszClassName = L"DnfAssistTip"; RegisterClassW(&wc);
        g_tip_hwnd = CreateWindowExW(WS_EX_TOPMOST | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE | WS_EX_TRANSPARENT | WS_EX_LAYERED, wc.lpszClassName, L"", WS_POPUP, 0, 0, 0, 0, g_ui_owner, nullptr, wc.hInstance, nullptr);
        if (!g_tip_hwnd) return;
        SetLayeredWindowAttributes(g_tip_hwnd, TIP_CLEAR, 235, LWA_ALPHA | LWA_COLORKEY);
    }
    uint64_t until = GetTickCount64() + ms;
    for (TipLine& t : g_tips) if (t.text == s) { t.until = until; t.warn = warn; tip_layout(); return; } // 连按同一个键只续时间
    if (g_tips.size() >= TIP_ROWS) g_tips.erase(g_tips.begin());
    g_tips.push_back({ s, warn, until });
    SetTimer(g_tip_hwnd, 1, 200, nullptr); tip_layout();
}
