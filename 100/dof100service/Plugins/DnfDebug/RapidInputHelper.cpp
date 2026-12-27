#include <windows.h>
#include <stdio.h>
#include <stdlib.h>

#pragma pack(push, 1)
struct RapidShared {
    volatile LONG magic;
    volatile LONG seq;
    volatile LONG heartbeat;
    volatile LONG state[256];
    volatile LONG events[256];
};
#pragma pack(pop)
static const LONG MAGIC = 0x52494431;

static RapidShared* g_sh;
static HWND g_hwnd;
static DWORD g_parent;

static void on_key(unsigned vk, bool down) {
    if (!g_sh || vk >= 256) return;
    InterlockedExchange(&g_sh->state[vk], down ? 1 : 0);
    // 只有这一个写入方：先写事件再推进序号，读取方不会读到旧事件。
    InterlockedExchange(&g_sh->events[g_sh->seq & 255], (LONG)(vk | (down ? 0x100u : 0u)));
    InterlockedIncrement(&g_sh->seq);
}

static LRESULT CALLBACK WndProc(HWND h, UINT m, WPARAM w, LPARAM l) {
    if (m == WM_INPUT) {
        RAWINPUT ri{}; UINT sz = sizeof(ri);
        if (GetRawInputData((HRAWINPUT)l, RID_INPUT, &ri, &sz, sizeof(RAWINPUTHEADER)) != (UINT)-1
            && ri.header.dwType == RIM_TYPEKEYBOARD) {
            unsigned vk = ri.data.keyboard.VKey;
            if (vk < 256) {
                bool down = (ri.data.keyboard.Message == WM_KEYDOWN || ri.data.keyboard.Message == WM_SYSKEYDOWN);
                on_key(vk, down);
            }
        }
        return 0;
    }
    if (m == WM_TIMER) {
        if (g_sh) InterlockedExchange(&g_sh->heartbeat, (LONG)GetTickCount());
        if (g_parent) {
            HANDLE p = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, FALSE, g_parent);
            if (!p) { PostQuitMessage(0); return 0; }
            DWORD code = 0;
            if (!GetExitCodeProcess(p, &code) || code != STILL_ACTIVE) { CloseHandle(p); PostQuitMessage(0); return 0; }
            CloseHandle(p);
        }
        return 0;
    }
    return DefWindowProcW(h, m, w, l);
}

int wmain(int argc, wchar_t** argv) {
    for (int i = 1; i + 1 < argc; ++i) {
        if (wcscmp(argv[i], L"--parent") == 0) g_parent = (DWORD)wcstoul(argv[i + 1], nullptr, 10);
    }
    if (!g_parent) return 1;
    wchar_t name[64]; swprintf_s(name, L"Local\\DNF100RapidInputV1-%lu", (unsigned long)g_parent);
    HANDLE map = CreateFileMappingW(INVALID_HANDLE_VALUE, nullptr, PAGE_READWRITE, 0, sizeof(RapidShared), name);
    if (!map) return 2;
    if (GetLastError() == ERROR_ALREADY_EXISTS) return 0;
    g_sh = (RapidShared*)MapViewOfFile(map, FILE_MAP_ALL_ACCESS, 0, 0, sizeof(RapidShared));
    if (!g_sh) return 3;
    ZeroMemory((void*)g_sh, sizeof(RapidShared));
    InterlockedExchange(&g_sh->heartbeat, (LONG)GetTickCount());

    WNDCLASSW wc{};
    wc.lpfnWndProc = WndProc;
    wc.hInstance = GetModuleHandleW(nullptr);
    wc.lpszClassName = L"DnfRapidInputHelperWnd";
    RegisterClassW(&wc);
    g_hwnd = CreateWindowExW(0, wc.lpszClassName, L"", WS_OVERLAPPED, 0, 0, 1, 1, nullptr, nullptr, wc.hInstance, nullptr);
    RAWINPUTDEVICE rid{};
    rid.usUsagePage = 1; rid.usUsage = 6; rid.dwFlags = RIDEV_INPUTSINK; rid.hwndTarget = g_hwnd;
    if (!RegisterRawInputDevices(&rid, 1, sizeof(rid))) return 4;
    SetTimer(g_hwnd, 1, 500, nullptr);
    InterlockedExchange(&g_sh->magic, MAGIC);

    MSG msg;
    while (GetMessageW(&msg, nullptr, 0, 0) > 0) { TranslateMessage(&msg); DispatchMessageW(&msg); }
    return 0;
}
