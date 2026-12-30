/*
 * d3d8_passthrough.c - d3d8.dll transparent forwarding proxy (x86).
 *
 * 2026-12-30 (PR #13): restores the original client display behaviour.
 * The previous proxy (d3d8_window.c) unconditionally rewrote
 * D3DPRESENT_PARAMETERS.Windowed to TRUE in CreateDevice / Reset and forced
 * WS_OVERLAPPEDWINDOW / WS_CAPTION on the game window. That broke the in-game
 * "全屏" setting (it never entered fullscreen) and added a Windows white
 * title bar/caption strip that the original client does not have.
 *
 * This version performs NO D3D hooking and NO window-style modification:
 * every exported entry point jumps straight to the system SysWOW64\d3d8.dll.
 * The in-game 全屏 / 窗口 setting therefore behaves exactly like the original
 * client (fullscreen = borderless 640x480, no caption strip, cannot be
 * stretched; windowed = whatever window the original DNF.exe creates).
 *
 * The only process-level setting applied is DPI awareness, so that Windows
 * display scaling (125% / 150%) does not bitmap-stretch the 640x480 frame.
 * It does not create or alter any window and does not write any log file.
 */
#include <windows.h>
#include <wchar.h>

#define FWD(fn) \
    FARPROC p_##fn; \
    __attribute__((naked)) void thunk_##fn(void) { __asm__ __volatile__("jmp *%0" :: "m"(p_##fn)); }

FWD(DebugSetMute)
FWD(Direct3D8EnableMaximizedWindowedModeShim)
FWD(Direct3DCreate8)
FWD(ValidatePixelShader)
FWD(ValidateVertexShader)

/* Keep the export name used by d3d8.def from the previous proxy. */
__attribute__((naked)) void my_Direct3DCreate8(void)
{
    __asm__ __volatile__("jmp *%0" :: "m"(p_Direct3DCreate8));
}

/* Declare the process DPI-aware before any window is created, so Windows
   does not bitmap-scale the native 640x480 client area on 125%/150% screens. */
static void enable_dpi_aware(void)
{
    HMODULE u = GetModuleHandleW(L"user32.dll");
    typedef BOOL (WINAPI *PFN_SetProcessDpiAwarenessContext)(HANDLE);
    typedef BOOL (WINAPI *PFN_SetProcessDPIAware)(void);
    PFN_SetProcessDpiAwarenessContext set_ctx;
    PFN_SetProcessDPIAware set_aware;

    if (!u) return;   /* user32 is statically imported; never LoadLibrary in DllMain */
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
    HMODULE real = NULL;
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
        wsprintfW(full, L"%s\\d3d8.dll", dir);
        real = LoadLibraryW(full);
    }
    if (!real)
        real = LoadLibraryW(L"d3d8.dll");
    if (!real) return;
    for (i = 0; names[i]; i++) {
        FARPROC fp = GetProcAddress(real, names[i]);
        if (fp) *ptrs[i] = fp;
    }
}

BOOL WINAPI DllMain(HINSTANCE hinst, DWORD reason, LPVOID reserved)
{
    (void)reserved;
    if (reason == DLL_PROCESS_ATTACH) {
        DisableThreadLibraryCalls(hinst);
        enable_dpi_aware();
        resolve_real();
    }
    return TRUE;
}
