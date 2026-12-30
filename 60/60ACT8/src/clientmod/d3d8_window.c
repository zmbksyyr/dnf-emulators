/*
 * d3d8_proxy.c - d3d8.dll proxy (x86).
 *
 * Second half of the hijack pair. guard_init() is idempotent: if version.dll
 * already installed the guard this only logs a note; otherwise it installs
 * the guard here (d3d8.dll loads before any client rendering code runs).
 * Debug/Validate exports are naked thunks to the real SysWOW64 d3d8.dll.
 *
 * Direct3DCreate8 is wrapped: IDirect3D8 vtable[15] (CreateDevice) is
 * replaced so the client's fullscreen D3DPRESENT_PARAMETERS is turned into
 * Windowed=TRUE. This stops d3d8 from switching the desktop to 640x480 and
 * keeps the game in an ordinary 640x480 window (2026-12-17 background-run
 * requirement).
 *
 * 2026-12-30 (PR #12): the window is locked to the client's native 640x480
 * client area with a fixed non-resizable style (no WS_THICKFRAME / no
 * WS_MAXIMIZEBOX, so drag-resize / maximize / Aero-snap cannot stretch it),
 * and the process is made DPI-aware before any window is created so Windows
 * display scaling (125%/150%) no longer bitmap-stretches the 640x480 frame.
 */
#include <windows.h>
#include <stdio.h>
#include <stdarg.h>
#include <wchar.h>
#include <string.h>

#define FWD(fn) \
    FARPROC p_##fn; \
    __attribute__((naked)) void thunk_##fn(void) { __asm__ __volatile__("jmp *%0" :: "m"(p_##fn)); }

FWD(DebugSetMute)
FWD(Direct3D8EnableMaximizedWindowedModeShim)
FWD(ValidatePixelShader)
FWD(ValidateVertexShader)

FARPROC p_Direct3DCreate8;

static HMODULE g_real;

/* ---- windowed CreateDevice hook ---- */
typedef HRESULT (__stdcall *PFN_CreateDevice8)(void *self, UINT adapter, UINT devtype, HWND hwnd,
                                               DWORD behavior, void *pp, void **out);
typedef HRESULT (__stdcall *PFN_GetAdapterDisplayMode)(void *self, UINT adapter, void *mode);

typedef HRESULT (__stdcall *PFN_Reset)(void *self, void *pp);
static void *g_win_vt[17];
static void *g_orig_create_device = NULL;
static void *g_dev_vt[256];
static void *g_orig_reset = NULL;
static int   g_dev_hooked = 0;
static int   g_win_hooked = 0;
static int   g_win_force = 1;

/* 固定尺寸窗口：原版 640x480 客户区，不允许拖拽缩放 / 最大化拉伸 */
#define WIN_FIXED_STYLE (WS_OVERLAPPED | WS_CAPTION | WS_SYSMENU | WS_MINIMIZEBOX | WS_VISIBLE | WS_CLIPSIBLINGS | WS_CLIPCHILDREN)
static HWND  g_win_hwnd = NULL;
static UINT  g_win_w = 640, g_win_h = 480;

static void winlog(const char *fmt, ...)
{
    WCHAR exe[MAX_PATH];
    char path[MAX_PATH * 2];
    FILE *f;
    va_list ap;
    int n, i;
    DWORD plen;

    plen = GetModuleFileNameW(NULL, exe, MAX_PATH);
    if (!plen) return;
    for (i = (int)plen - 1; i >= 0; i--) {
        if (exe[i] == L'\\' || exe[i] == L'/') { exe[i + 1] = 0; break; }
    }
    n = WideCharToMultiByte(CP_ACP, 0, exe, -1, path, sizeof(path) - 32, NULL, NULL);
    if (n <= 0) return;
    strcat(path, "wbds_guard.log");
    f = fopen(path, "ab");
    if (!f) return;
    fprintf(f, "[%lu] [WIN] ", (unsigned long)GetCurrentThreadId());
    va_start(ap, fmt);
    vfprintf(f, fmt, ap);
    va_end(ap);
    fputc('\n', f);
    fclose(f);
}

/* make the game's window an ordinary 640x480 caption window parked in the
   bottom-right corner of the primary screen (in-process, called on the UI
   thread right after CreateDevice so no cross-process SendMessage blocking) */
static void win_style_window(HWND hwnd, UINT w, UINT h)
{
    LONG st, ex;
    RECT rc;
    int sw, sh, cw, ch, x, y;

    if (!hwnd || !IsWindow(hwnd)) return;
    if (!w) w = 640;
    if (!h) h = 480;
    g_win_hwnd = hwnd; g_win_w = w; g_win_h = h;
    sw = GetSystemMetrics(SM_CXSCREEN);
    sh = GetSystemMetrics(SM_CYSCREEN);
    rc.left = 0; rc.top = 0; rc.right = (LONG)w; rc.bottom = (LONG)h;
    AdjustWindowRect(&rc, WIN_FIXED_STYLE, FALSE);
    cw = rc.right - rc.left; ch = rc.bottom - rc.top;
    x = sw - cw - 6; y = sh - ch - 48;
    if (x < 0) x = 0;
    if (y < 0) y = 0;
    ex = GetWindowLongW(hwnd, GWL_EXSTYLE);
    ex &= ~(WS_EX_TOPMOST | WS_EX_TOOLWINDOW | WS_EX_APPWINDOW);
    ex |= WS_EX_WINDOWEDGE;
    SetWindowLongW(hwnd, GWL_EXSTYLE, ex);
    st = WIN_FIXED_STYLE;
    SetWindowLongW(hwnd, GWL_STYLE, st);
    SetWindowPos(hwnd, HWND_NOTOPMOST, x, y, cw, ch, SWP_NOACTIVATE | SWP_FRAMECHANGED | SWP_SHOWWINDOW);
    winlog("win_style_window hwnd=%p -> (%d,%d) %dx%d client %ux%u fixed-style=%08lx", (void *)hwnd, x, y, cw, ch, w, h, (unsigned long)st);
}

static HRESULT __stdcall dev_reset(void *self, void *pp)
{
    BYTE save[64];
    BYTE *p = (BYTE *)pp;
    DWORD was_win = 0xffffffffu;
    HRESULT hr;

    if (p) {
        memcpy(save, p, 64);
        was_win = *(DWORD *)(p + 0x1c);
        *(DWORD *)(p + 0x1c) = 1;          /* Windowed = TRUE */
        *(DWORD *)(p + 0x2c) = 0;
        *(DWORD *)(p + 0x30) = 0;
        hr = ((PFN_Reset)g_orig_reset)(self, pp);
        winlog("Reset forced-windowed: wasWin=%lu size=%ux%u hr=%08lx",
               (unsigned long)was_win, *(UINT *)(p + 0), *(UINT *)(p + 4), (unsigned long)hr);
        if (SUCCEEDED(hr))
        {
            if (g_win_hwnd && IsWindow(g_win_hwnd))
                win_style_window(g_win_hwnd, g_win_w, g_win_h);
            return hr;
        }
        winlog("Reset forced-windowed FAILED hr=%08lx, retry original", (unsigned long)hr);
        memcpy(p, save, 64);
    }
    hr = ((PFN_Reset)g_orig_reset)(self, pp);
    winlog("Reset original-params hr=%08lx", (unsigned long)hr);
    return hr;
}

static void win_hook_device(void *dev)
{
    void **vt;
    MEMORY_BASIC_INFORMATION mbi;
    int i;

    if (!dev || g_dev_hooked) return;
    vt = *(void ***)dev;
    if (!vt) return;
    if (VirtualQuery((void *)vt[14], &mbi, sizeof(mbi)) == 0 || (HMODULE)mbi.AllocationBase != g_real) {
        winlog("device vtable[14]=%p not in d3d8 module (base=%p) -> Reset hook skipped", vt[14], (void *)mbi.AllocationBase);
        return;
    }
    for (i = 0; i < 256; i++)
        g_dev_vt[i] = vt[i];
    g_orig_reset = vt[14];
    g_dev_vt[14] = (void *)dev_reset;
    *(void ***)dev = g_dev_vt;
    g_dev_hooked = 1;
    winlog("IDirect3DDevice8 vtable hooked (slot14=Reset -> forced windowed), orig=%p", g_orig_reset);
}

static HRESULT __stdcall win_create_device(void *self, UINT adapter, UINT devtype, HWND hwnd,
                                           DWORD behavior, void *pp, void **out)
{
    BYTE save[64];
    BYTE *p = (BYTE *)pp;
    DWORD was_win = 0xffffffffu, was_auto = 0;
    HRESULT hr;

    if (p && g_win_force) {
        memcpy(save, p, sizeof(save));
        was_win = *(DWORD *)(p + 0x1c);
        was_auto = *(DWORD *)(p + 0x30);
        *(DWORD *)(p + 0x1c) = 1;          /* Windowed = TRUE */
        *(DWORD *)(p + 0x2c) = 0;          /* FullScreen_RefreshRateInHz = 0 */
        *(DWORD *)(p + 0x30) = 0;          /* FullScreen_PresentationInterval = 0 */
        if (*(DWORD *)(p + 0x08) == 0) {
            DWORD mode[4] = {0, 0, 0, 0};
            void **vt = *(void ***)self;
            if (((PFN_GetAdapterDisplayMode)vt[8])(self, adapter, mode) == 0)
                *(DWORD *)(p + 0x08) = mode[3];
        }
        hr = ((PFN_CreateDevice8)g_orig_create_device)(self, adapter, devtype, hwnd, behavior, pp, out);
        winlog("CreateDevice windowed: hwnd=%p behavior=%08lx size=%ux%u fmt=%lu wasWin=%lu wasPresInt=%lu hr=%08lx",
               (void *)hwnd, (unsigned long)behavior, *(UINT *)(p + 0), *(UINT *)(p + 4),
               (unsigned long)*(DWORD *)(p + 0x08), (unsigned long)was_win, (unsigned long)was_auto,
               (unsigned long)hr);
        if (SUCCEEDED(hr)) {
            if (out && *out)
                win_hook_device(*out);
            win_style_window(hwnd, *(UINT *)(p + 0), *(UINT *)(p + 4));
            return hr;
        }
        winlog("CreateDevice windowed FAILED hr=%08lx, retry with original params", (unsigned long)hr);
        memcpy(p, save, sizeof(save));
    }
    hr = ((PFN_CreateDevice8)g_orig_create_device)(self, adapter, devtype, hwnd, behavior, pp, out);
    winlog("CreateDevice original-params hr=%08lx", (unsigned long)hr);
    return hr;
}

void * __stdcall my_Direct3DCreate8(UINT sdkVersion)
{
    void *obj;
    FARPROC fp = p_Direct3DCreate8;
    if (!fp)
        return NULL;
    obj = ((void *(__stdcall *)(UINT))fp)(sdkVersion);
    if (obj && !g_win_hooked) {
        void **vt = *(void ***)obj;
        int i;
        for (i = 0; i < 17; i++)
            g_win_vt[i] = vt[i];
        g_orig_create_device = vt[15];
        g_win_vt[15] = (void *)win_create_device;
        *(void ***)obj = g_win_vt;
        g_win_hooked = 1;
        winlog("Direct3DCreate8 sdk=%u obj=%p vtable hooked (slot15=CreateDevice -> windowed)", sdkVersion, obj);
    }
    return obj;
}

/* 让进程在创建任何窗口前成为 DPI 感知（Win10 1703+ 用 PerMonitorV2，旧系统回退 SetProcessDPIAware），
   避免 Windows 显示缩放把 640x480 窗口按位图拉大（125%/150% 下模糊、变形、看起来被拉伸） */
static void enable_dpi_aware(void)
{
    HMODULE u = GetModuleHandleW(L"user32.dll");
    typedef BOOL (WINAPI *PFN_SetProcessDpiAwarenessContext)(HANDLE);
    typedef BOOL (WINAPI *PFN_SetProcessDPIAware)(void);
    PFN_SetProcessDpiAwarenessContext set_ctx;
    PFN_SetProcessDPIAware set_aware;

    if (!u) return;   /* user32 已由导入表静态加载，此处无需也不应在 DllMain 里 LoadLibrary */
    set_ctx = (PFN_SetProcessDpiAwarenessContext)(void *)GetProcAddress(u, "SetProcessDpiAwarenessContext");
    if (set_ctx)
    {
        if (set_ctx((HANDLE)(LONG_PTR)-4)) return;   /* DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2 */
        if (set_ctx((HANDLE)(LONG_PTR)-3)) return;   /* DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE */
    }
    set_aware = (PFN_SetProcessDPIAware)(void *)GetProcAddress(u, "SetProcessDPIAware");
    if (set_aware) set_aware();
}

static void resolve_real(void)
{
    static const char *names[] = {
        "DebugSetMute", "Direct3D8EnableMaximizedWindowedModeShim",
        "Direct3DCreate8", "ValidatePixelShader", "ValidateVertexShader", NULL
    };
    FARPROC *ptrs[5];
    WCHAR dir[MAX_PATH];
    WCHAR full[MAX_PATH];
    int i;

    ptrs[0] = &p_DebugSetMute;
    ptrs[1] = &p_Direct3D8EnableMaximizedWindowedModeShim;
    ptrs[2] = &p_Direct3DCreate8;
    ptrs[3] = &p_ValidatePixelShader;
    ptrs[4] = &p_ValidateVertexShader;

    if (GetSystemWow64DirectoryW(dir, MAX_PATH) == 0) {
        if (GetSystemDirectoryW(dir, MAX_PATH) == 0)
            dir[0] = 0;
    }
    if (dir[0]) {
        swprintf(full, MAX_PATH, L"%s\\d3d8.dll", dir);
        g_real = LoadLibraryW(full);
    }
    if (!g_real)
        g_real = LoadLibraryW(L"d3d8.dll");
    if (!g_real) return;
    for (i = 0; names[i]; i++) {
        FARPROC fp = GetProcAddress(g_real, names[i]);
        if (fp) *ptrs[i] = fp;
    }
}

BOOL WINAPI DllMain(HINSTANCE hinst, DWORD reason, LPVOID reserved)
{
    (void)reserved;
    if (reason == DLL_PROCESS_ATTACH) {
        DisableThreadLibraryCalls(hinst);
        /* phase9: window-only proxy, guard_init removed; PR #12: DPI-aware + fixed 640x480 window */
        enable_dpi_aware();
        resolve_real();
    }
    return TRUE;
}
