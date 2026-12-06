// In-game native feature panels for the 95JP (ARAD.exe) client.
// Loaded as RS.dll.  All UI work is dispatched to the game's UI thread.
#include "pch.h"
#define _WINSOCK_DEPRECATED_NO_WARNINGS
#include <stdint.h>
#include <stdio.h>
#include <stdlib.h>
#include <stdarg.h>
#include <string.h>
#include <wchar.h>
#include <process.h>
#include <imm.h>
#include <winsock2.h>
#include <ws2tcpip.h>
#include <mmsystem.h>
#include <bcrypt.h>
#pragma comment(lib, "bcrypt.lib")

#include "keyboard_ids.h"
#include "panel_ids.h"
#include "hud_icons.h"

#pragma comment(lib, "imm32.lib")
#pragma comment(lib, "ws2_32.lib")
#pragma comment(lib, "winmm.lib")

namespace rsfeatures
{
constexpr uintptr_t kAradBase = 0x400000;
constexpr uintptr_t kManagerGlobal = 0x62EF53C;
constexpr uintptr_t kOpenWindow = 0x36DB2F0;
constexpr uintptr_t kCloseWindow = 0x36D5AD0;
constexpr uintptr_t kControlLookup = 0x2DE6310;
constexpr uintptr_t kJpBuildWindow = 0x68730;
constexpr uintptr_t kJpSetText = 0x9F520;
constexpr uintptr_t kJpClassObject = 0x5E4280;
constexpr uintptr_t kJpClassHandler = 0xF3F50;
constexpr size_t kClassCopySize = 0x180;
constexpr int kMaxWindowId = 0x659;
constexpr int kButtonClickEvent = 13;
constexpr int kMaxStatsRows = 64;
constexpr int kMaxStatsSources = 64;
constexpr int kPageSize = 7;
// hud2.xui 内置的隐藏探针控件（PVF 条目 ui/hud/hud2.xui）。
// 只有原生 HUD 窗口存在时才能通过 GetControl 找到它，用它判断是否已进入城镇/ dungeon。
constexpr int kHudProbeControlId = 5099;
constexpr uint32_t kStatsRoute = 0x31545341;   // "AST1"
constexpr uint32_t kActivityRoute = 0x31505041; // "APP1"

enum Dispatch
{
    kDispatchToggleKeyboard = 1,
    kDispatchToggleStats = 2,
    kDispatchToggleActivity = 3,
    kDispatchTick = 4,
    kDispatchStatsReady = 5,
    kDispatchActivityReady = 6,
    kDispatchActivityConfigReady = 7,
    kDispatchReopenPanels = 8,
    kDispatchSyncHudBar = 9,
};

enum PanelKind
{
    kPanelKeyboard = 0,
    kPanelStats = 1,
    kPanelActivity = 2,
    kPanelHudBar = 3,
    kPanelActivityConfig = 4,
};

struct GameNativeApi
{
    DWORD cbSize;
    DWORD version;
    BOOL  (__cdecl* mount)(LPCWSTR virtualPath, LPCWSTR diskPath, DWORD flags);
    BOOL  (__cdecl* unmount)(LPCWSTR virtualPath);
    BOOL  (__cdecl* reserveWindowIds)(LPCWSTR owner, DWORD count, INT afterWindowId, INT* windowIds);
    BOOL  (__cdecl* releaseWindowIds)(LPCWSTR owner);
    BOOL  (__cdecl* registerWindowFactory)(LPCWSTR owner, void* factory, void* context);
    BOOL  (__cdecl* unregisterWindowFactory)(LPCWSTR owner);
    BOOL  (__cdecl* chatReady)();
    BOOL  (__cdecl* postChatNotice)(LPCWSTR text, INT color);
    INT   (__cdecl* chatRgb)(INT red, INT green, INT blue);
    void  (__cdecl* refreshPluginClips)();
    BOOL  (__cdecl* postLoadNotice)(LPCWSTR text, INT color);
};

struct SharedPtr { void* object; void* block; };

struct Panel
{
    PanelKind kind;
    const wchar_t* virtualPath;
    const wchar_t* fileName;
    int id;
    void* window;
    unsigned char classCopy[kClassCopySize];
    bool mounted;
    bool reserved;
    bool open;
};

static HMODULE g_module;
static HMODULE g_jp;
static uintptr_t g_arad;
static GameNativeApi g_api;
static bool g_apiReady;

static Panel g_keyboard = { kPanelKeyboard, L"ui/rs-features/keyboard.xui", L"Keyboard.xui", 0, nullptr, {}, false, false, false };
static Panel g_stats = { kPanelStats, L"ui/rs-features/stats.xui", L"Stats.xui", 0, nullptr, {}, false, false, false };
static Panel g_activity = { kPanelActivity, L"ui/rs-features/activity.xui", L"Activity.xui", 0, nullptr, {}, false, false, false };
static Panel g_hudBar = { kPanelHudBar, L"ui/hud/rsfeatures_hudbar.xui", L"HudBar.xui", 0, nullptr, {}, false, false, false };
static Panel* g_panels[4] = { &g_keyboard, &g_stats, &g_activity, &g_hudBar };
static void TogglePanel(Panel& panel, int hotkey);
static void CreateOverlay();
static int __cdecl HudBarEventHandler(void* self, void* context, int eventType, int controlId, int a, int b);
static const wchar_t* kOwner = L"RS.Features";

static wchar_t g_rootDir[MAX_PATH];
static wchar_t g_featureDir[MAX_PATH];
static wchar_t g_logPath[MAX_PATH];

static HWND g_gameWindow;
static DWORD g_gameThreadId;
static DWORD g_controllerThreadId;
static int g_clientWidth;
static int g_clientHeight;
static unsigned g_clientChangedAt;
static HHOOK g_callHook;
static HHOOK g_getMessageHook;
static UINT g_dispatchMessage;

static bool g_keyDown[256];
static bool g_savedEnabled[256];
static bool g_draftEnabled[256];
static DWORD g_lastTap[256];
static bool g_repeatThreadStarted;
static bool g_keyboardDirty;
static int g_repeatIntervalMs = 20;

static bool IsExtendedScan(unsigned scan)
{
    switch (scan)
    {
    case 0x1C: case 0x1D: case 0x35: case 0x37: case 0x38: case 0x45: case 0x46:
    case 0x47: case 0x48: case 0x49: case 0x4B: case 0x4D: case 0x4F:
    case 0x50: case 0x51: case 0x52: case 0x53: case 0x5B: case 0x5C: case 0x5D:
        return true;
    default:
        return false;
    }
}

static void SendKeyPulse(unsigned scan)
{
    UINT vk = MapVirtualKeyW(scan, MAPVK_VSC_TO_VK_EX);
    if (!vk) vk = scan;
    INPUT down = {};
    down.type = INPUT_KEYBOARD;
    down.ki.wVk = (WORD)vk;
    down.ki.wScan = (WORD)scan;
    down.ki.dwFlags = IsExtendedScan(scan) ? KEYEVENTF_EXTENDEDKEY : 0;
    INPUT up = down;
    up.ki.dwFlags |= KEYEVENTF_KEYUP;
    SendInput(1, &down, sizeof(down));
    Sleep(1);
    SendInput(1, &up, sizeof(up));
}

static void WriteLog(const wchar_t* text)
{
    if (!g_logPath[0]) return;
    SYSTEMTIME st;
    GetLocalTime(&st);
    wchar_t line[1200];
    _snwprintf_s(line, _countof(line), _TRUNCATE, L"[%04u-%02u-%02u %02u:%02u:%02u] %s\r\n",
        st.wYear, st.wMonth, st.wDay, st.wHour, st.wMinute, st.wSecond, text);
    char utf8[4096];
    int bytes = WideCharToMultiByte(CP_UTF8, 0, line, -1, utf8, sizeof(utf8) - 1, nullptr, nullptr);
    if (bytes <= 0) return;
    HANDLE file = CreateFileW(g_logPath, FILE_APPEND_DATA, FILE_SHARE_READ, nullptr,
        OPEN_ALWAYS, FILE_ATTRIBUTE_NORMAL, nullptr);
    if (file == INVALID_HANDLE_VALUE) return;
    LARGE_INTEGER size = {};
    if (GetFileSizeEx(file, &size) && size.QuadPart == 0)
    {
        const unsigned char bom[3] = { 0xEF, 0xBB, 0xBF };
        DWORD written = 0;
        WriteFile(file, bom, sizeof(bom), &written, nullptr);
    }
    DWORD written = 0;
    WriteFile(file, utf8, (DWORD)(bytes - 1), &written, nullptr);
    CloseHandle(file);
}

static void LogF(const wchar_t* format, ...)
{
    wchar_t message[1024];
    va_list args;
    va_start(args, format);
    _vsnwprintf_s(message, _countof(message), _TRUNCATE, format, args);
    va_end(args);
    WriteLog(message);
}

static uintptr_t Arad(uintptr_t preferred)
{
    if (!g_arad) g_arad = (uintptr_t)GetModuleHandleW(nullptr);
    return g_arad + (preferred - kAradBase);
}

static uintptr_t Jp(uintptr_t offset)
{
    return (uintptr_t)g_jp + offset;
}

static bool Readable(const void* pointer, size_t length)
{
    if (!pointer || !length) return false;
    MEMORY_BASIC_INFORMATION memory = {};
    if (!VirtualQuery(pointer, &memory, sizeof(memory))) return false;
    if (memory.State != MEM_COMMIT || (memory.Protect & (PAGE_GUARD | PAGE_NOACCESS))) return false;
    uintptr_t begin = (uintptr_t)pointer;
    uintptr_t end = (uintptr_t)memory.BaseAddress + memory.RegionSize;
    return begin <= end && length <= end - begin;
}

static void* Manager()
{
    void** slot = (void**)Arad(kManagerGlobal);
    if (!Readable(slot, sizeof(void*))) return nullptr;
    return *slot;
}

static Panel* PanelById(int id)
{
    for (Panel* panel : g_panels)
        if (panel->id && panel->id == id) return panel;
    return nullptr;
}

static Panel* PanelByWindow(void* window)
{
    if (!window) return nullptr;
    for (Panel* panel : g_panels)
        if (panel->window == window) return panel;
    return nullptr;
}

static bool IsOpen(Panel& panel)
{
    void* manager = Manager();
    if (!manager || !panel.window || panel.id < 0 || panel.id >= kMaxWindowId) return false;
    auto* slot = (uintptr_t*)((unsigned char*)manager + 0x10C + panel.id * 0x14);
    if (!Readable(slot, 12)) return false;
    // 引擎窗口槽位是 std::vector：+0 分配器，+4 first，+8 last。
    uintptr_t begin = slot[1], end = slot[2];
    if (begin > end || end - begin > 64 || (end - begin) % 4) return false;
    if (begin == end) return false;
    if (!Readable((void*)begin, (size_t)(end - begin))) return false;
    for (uintptr_t it = begin; it < end; it += 4)
        if (*(void**)it == panel.window) return true;
    return false;
}

static void OpenPanel(Panel& panel)
{
    void* manager = Manager();
    if (!manager || !panel.id) return;
    typedef void* (__thiscall* OpenFn)(void*, int, int, int);
    OpenFn open = (OpenFn)Arad(kOpenWindow);
    void* result = nullptr;
    __try { result = open(manager, panel.id, 0, 0); }
    __except (EXCEPTION_EXECUTE_HANDLER) { LogF(L"open window %d exception", panel.id); }
    panel.open = result != nullptr || panel.window != nullptr;
    LogF(L"open id=%d result=%p window=%p registered=%d", panel.id, result,
        panel.window, IsOpen(panel) ? 1 : 0);
}

static void ClosePanel(Panel& panel)
{
    void* manager = Manager();
    if (!manager || !panel.id) return;
    typedef int (__thiscall* CloseFn)(void*, int, int, int);
    CloseFn close = (CloseFn)Arad(kCloseWindow);
    __try { close(manager, panel.id, -1, 0); }
    __except (EXCEPTION_EXECUTE_HANDLER) { LogF(L"close window %d exception", panel.id); }
    panel.open = false;
}

static bool GetControl(void* window, int id, SharedPtr& result)
{
    result = {};
    if (!window) return false;
    typedef void (__thiscall* LookupFn)(void*, SharedPtr*, int);
    LookupFn lookup = (LookupFn)Arad(kControlLookup);
    __try { lookup(window, &result, id); }
    __except (EXCEPTION_EXECUTE_HANDLER) { result = {}; }
    return result.object != nullptr;
}

static void ReleaseShared(SharedPtr& value)
{
    void* block = value.block;
    value.object = nullptr;
    value.block = nullptr;
    if (!block || !Readable(block, 12)) return;
    __try
    {
        auto* uses = (volatile long*)((unsigned char*)block + 4);
        if (InterlockedDecrement(uses) == 0)
        {
            auto** vtable = *(void***)block;
            ((void(__thiscall*)(void*))vtable[0])(block);
            auto* weak = (volatile long*)((unsigned char*)block + 8);
            if (InterlockedDecrement(weak) == 0)
                ((void(__thiscall*)(void*))vtable[1])(block);
        }
    }
    __except (EXCEPTION_EXECUTE_HANDLER) {}
}

// 遍历管理器里的所有窗口，找到原生 HUD 窗口（含探针控件 5099 的那个）。
// 必须在游戏 UI 线程调用。槽位向量布局：+0 分配器，+4 first，+8 last。
static void* FindHudWindowIn(uintptr_t begin, uintptr_t end)
{
    if (begin > end || end - begin > 64 || (end - begin) % 4) return nullptr;
    if (begin == end) return nullptr;
    if (!Readable((void*)begin, (size_t)(end - begin))) return nullptr;
    for (uintptr_t it = begin; it < end; it += 4)
    {
        uintptr_t window = *(uintptr_t*)it;
        // 窗口对象在堆上；只要求对象可读且 vtable 落在游戏模块内，
        // 避免把管理器槽位里的其他数据当成窗口。
        if (!window || !Readable((void*)window, 8)) continue;
        uintptr_t vtable = *(uintptr_t*)window;
        if (vtable < g_arad || vtable >= g_arad + 0x8000000) continue;
        SharedPtr control;
        if (GetControl((void*)window, kHudProbeControlId, control))
        {
            ReleaseShared(control);
            return (void*)window;
        }
    }
    return nullptr;
}

static void* FindHudWindow()
{
    void* manager = Manager();
    if (!manager) return nullptr;
    for (int id = 1; id < kMaxWindowId; ++id)
    {
        auto* slot = (uintptr_t*)((unsigned char*)manager + 0x10C + id * 0x14);
        if (!Readable(slot, 12)) continue;
        void* window = FindHudWindowIn(slot[1], slot[2]);
        if (window) return window;
    }
    // 槽位数组之后（manager+0x8000）还有一组窗口向量，OpenWindow 也会查它。
    auto* extra = (uintptr_t*)((unsigned char*)manager + 0x8000);
    if (Readable(extra, 12))
    {
        void* window = FindHudWindowIn(extra[1], extra[2]);
        if (window) return window;
    }
    return nullptr;
}

// Matched ARAD.exe: 03784E96-03784EAC dispatches this=window+1D8,
// (controlId,eventType,arg1,arg2). Preserve every other event-table slot.
constexpr int kNativeStatsButton = 65001;
constexpr int kNativeActivityButton = 65002;
constexpr int kNativeKeyboardButton = 65003;
struct NativeEventHook
{
    void** table;
    void* original;
};
static NativeEventHook g_nativeEventHooks[16] = {};
static int g_nativeEventHookCount;
typedef int (__thiscall* NativeEventFn)(void*, int, int, int, int);

// 匹配 EXE：+11C 是绘制 owner；点击由 +134 分发器向订阅者槽1派发。
struct HudEntryReceiver
{
    void** table;
    unsigned category;
    WPARAM action;
    int controlId;
    void* button;
};

static void* __fastcall HudEntryKeepAlive(HudEntryReceiver* receiver, void*, unsigned)
{
    return receiver;
}

static int __fastcall HudEntryEvent(HudEntryReceiver* receiver, void*, SharedPtr control,
    int eventType, int, int)
{
    if (eventType == kButtonClickEvent && control.object == receiver->button)
    {
        BOOL posted = PostMessageW(g_gameWindow, g_dispatchMessage, receiver->action, 0);
        LogF(L"HUD click control=%d button=%p action=%u posted=%d",
            receiver->controlId, control.object, (unsigned)receiver->action, posted);
    }
    // 原生订阅和分发均传入独立的共享引用，回调恰好消费一次。
    ReleaseShared(control);
    return 0;
}

static void __fastcall HudEntryTick(HudEntryReceiver*, void*) {}

static void* g_hudEntryTable[] = {
    (void*)&HudEntryKeepAlive, (void*)&HudEntryEvent, (void*)&HudEntryTick
};
static HudEntryReceiver g_hudEntryReceivers[] = {
    { g_hudEntryTable, 1, kDispatchToggleStats, kNativeStatsButton, nullptr },
    { g_hudEntryTable, 1, kDispatchToggleActivity, kNativeActivityButton, nullptr },
    { g_hudEntryTable, 1, kDispatchToggleKeyboard, kNativeKeyboardButton, nullptr },
};

static void SyncHudEntries(unsigned char* manager)
{
    if (!Readable(manager, 0x54)) return;
    auto* hud = *(unsigned char**)(manager + 0x50);
    if (!Readable(hud, 0x58) || *(uintptr_t*)hud != Arad(0x5583930)) return;
    void* container = *(void**)(hud + 0x54);
    if (!Readable(container, 0x30)) return;
    typedef void (__thiscall* LookupFn)(void*, SharedPtr*, int);
    LookupFn lookup = (LookupFn)Arad(0x2DE2F80);
    static void* lastContainer = nullptr;
    if (container != lastContainer)
    {
        lastContainer = container;
        LogF(L"HUD owner found hud=%p container=%p", hud, container);
    }
    typedef void (__thiscall* SubscribeFn)(void*, HudEntryReceiver*);
    SubscribeFn subscribe = (SubscribeFn)Arad(0x3C934A0);
    const unsigned char expected[] = { 0x55, 0x8B, 0xEC, 0x6A, 0xFF };
    if (!Readable((void*)subscribe, sizeof(expected)) ||
        memcmp((void*)subscribe, expected, sizeof(expected)) != 0) return;
    // 原生集合持有回调地址，接收者与 DLL 必须保持进程级寿命。
    static bool pinned = false;
    if (!pinned)
    {
        HMODULE module;
        pinned = GetModuleHandleExW(GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS |
            GET_MODULE_HANDLE_EX_FLAG_PIN, (LPCWSTR)&HudEntryEvent, &module) != FALSE;
        if (!pinned) return;
    }
    for (HudEntryReceiver& receiver : g_hudEntryReceivers)
    {
        SharedPtr control = {};
        __try { lookup(container, &control, receiver.controlId); }
        __except (EXCEPTION_EXECUTE_HANDLER) { control = {}; }
        if (Readable(control.object, 0x138))
        {
            void* dispatcher = *(void**)((unsigned char*)control.object + 0x134);
            if (receiver.button != control.object || !dispatcher)
            {
                receiver.button = control.object;
                __try
                {
                    subscribe(control.object, &receiver);
                    LogF(L"HUD click subscribed control=%d button=%p", receiver.controlId, control.object);
                }
                __except (EXCEPTION_EXECUTE_HANDLER)
                {
                    receiver.button = nullptr;
                    LogF(L"HUD subscribe exception control=%d", receiver.controlId);
                }
            }
        }
        else receiver.button = nullptr;
        ReleaseShared(control);
    }
}

static bool SyncMenuEntries(unsigned char* window)
{
    if (!Readable(window, 0x2B0) || *(uintptr_t*)window != Arad(0x52FE57C)) return false;
    // 原生菜单经 0x042A56C0 获取布局容器，返回 [this + 0x1E0]。
    void* container = *(void**)(window + 0x1E0);
    uintptr_t first = *(uintptr_t*)(window + 0x2A8);
    uintptr_t last = *(uintptr_t*)(window + 0x2AC);
    if (!Readable(container, 0x30) || first >= last || (last - first) % 8 ||
        last - first > 64 * 8 || !Readable((void*)first, last - first)) return true;
    int count = (int)((last - first) / 8);
    int rows = *(int*)(window + 0x204);
    // 三项从下一完整行开始，不复用原生槽；为底部操作区保留文字间距。
    int firstSlot = ((count + 7) / 8) * 8;
    int entryRow = firstSlot / 8 + 1;
    if (rows < entryRow || rows > 10) return true;
    typedef void (__thiscall* LookupFn)(void*, SharedPtr*, int);
    typedef void (__thiscall* SubscribeFn)(void*, HudEntryReceiver*);
    typedef void (__thiscall* PositionFn)(void*, int, int);
    LookupFn lookup = (LookupFn)Arad(0x2DE2F80);
    SubscribeFn subscribe = (SubscribeFn)Arad(0x3C934A0);
    PositionFn position = (PositionFn)Arad(0x3C8DB60);
    const unsigned char expected[] = { 0x55, 0x8B, 0xEC, 0x6A, 0xFF };
    if (!Readable((void*)subscribe, sizeof(expected)) ||
        memcmp((void*)subscribe, expected, sizeof(expected)) != 0) return true;
    static bool pinned = false;
    if (!pinned)
    {
        HMODULE module;
        pinned = GetModuleHandleExW(GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS |
            GET_MODULE_HANDLE_EX_FLAG_PIN, (LPCWSTR)&HudEntryEvent, &module) != FALSE;
        if (!pinned) return true;
    }
    const int labels[] = { 65005, 65006, 65004 };
    for (int i = 0; i < 3; ++i)
    {
        HudEntryReceiver& receiver = g_hudEntryReceivers[i];
        SharedPtr control = {}, label = {};
        __try
        {
            lookup(container, &control, receiver.controlId);
            lookup(container, &label, labels[i]);
            if (Readable(control.object, 0x138) && Readable(label.object, 0x74))
            {
                int slot = firstSlot + i;
                int x = 20 + 53 * (slot % 8);
                int y = 54 * (slot / 8 + 1);
                int iconY = y - 8;
                int labelX = x + 25;
                int labelY = y + 40;
                int labelLimit = 54 * rows + 48 - 16 - 2;
                if (labelY > labelLimit) labelY = labelLimit;
                auto* icon = (unsigned char*)control.object;
                auto* text = (unsigned char*)label.object;
                if (*(int*)(icon + 0x64) != x || *(int*)(icon + 0x68) != iconY)
                    position(icon, x, iconY);
                if (*(int*)(text + 0x64) != labelX || *(int*)(text + 0x68) != labelY)
                    position(text, labelX, labelY);
                void* dispatcher = *(void**)(icon + 0x134);
                if (receiver.button != icon || !dispatcher)
                {
                    receiver.button = icon;
                    subscribe(icon, &receiver);
                    LogF(L"menu entry subscribed control=%d slot=%d pos=%d,%d",
                        receiver.controlId, slot, x, iconY);
                }
                if (!*(unsigned char*)(icon + 0x60))
                    ((void(__thiscall*)(void*, bool))(*(void***)icon)[2])(icon, true);
                if (!*(unsigned char*)(text + 0x60))
                    ((void(__thiscall*)(void*, bool))(*(void***)text)[2])(text, true);
            }
            else receiver.button = nullptr;
        }
        __except (EXCEPTION_EXECUTE_HANDLER) { receiver.button = nullptr; }
        ReleaseShared(label);
        ReleaseShared(control);
    }
    return true;
}

static int __fastcall NativeEntryEvent(void* eventThis, void*, int controlId, int eventType, int a, int b)
{
    void** table = *(void***)eventThis;
    static unsigned diagnosticEvents = 0;
    if (diagnosticEvents < 64 && (eventType == kButtonClickEvent ||
        (controlId >= kNativeStatsButton && controlId <= kNativeKeyboardButton)))
    {
        ++diagnosticEvents;
        LogF(L"native event this=%p table=%p control=%d event=%d a=%d b=%d",
            eventThis, table, controlId, eventType, a, b);
    }
    NativeEventFn original = nullptr;
    for (int i = 0; i < g_nativeEventHookCount; ++i)
        if (g_nativeEventHooks[i].table == table)
            original = (NativeEventFn)g_nativeEventHooks[i].original;
    if (eventType == kButtonClickEvent && controlId >= kNativeStatsButton && controlId <= kNativeKeyboardButton)
    {
        void* window = (unsigned char*)eventThis - 0x1D8;
        SharedPtr control;
        bool ownButton = GetControl(window, controlId, control);
        ReleaseShared(control);
        if (ownButton)
        {
            // Do not destroy or open windows from inside the native button's callback.
            WPARAM action = controlId == kNativeStatsButton ? kDispatchToggleStats :
                controlId == kNativeActivityButton ? kDispatchToggleActivity : kDispatchToggleKeyboard;
            BOOL posted = PostMessageW(g_gameWindow, g_dispatchMessage, action, 0);
            LogF(L"native entry dispatch control=%d action=%u posted=%d", controlId, (unsigned)action, posted);
            return 1;
        }
    }
    return original ? original(eventThis, controlId, eventType, a, b) : 0;
}

static void HookNativeEntriesIn(uintptr_t begin, uintptr_t end)
{
    if (begin > end || end - begin > 64 || (end - begin) % 4 ||
        (end != begin && !Readable((void*)begin, end - begin))) return;
    for (uintptr_t it = begin; it < end; it += 4)
    {
        auto* window = *(unsigned char**)it;
        if (!Readable(window, 0x1DC)) continue;
        if (SyncMenuEntries(window)) continue;
        bool hasEntry = false;
        for (int id = kNativeStatsButton; id <= kNativeKeyboardButton; ++id)
        {
            SharedPtr control;
            hasEntry = GetControl(window, id, control);
            ReleaseShared(control);
            if (hasEntry) break;
        }
        if (!hasEntry) continue;
        void** table = *(void***)(window + 0x1D8);
        if (!Readable(table, sizeof(void*))) continue;
        bool known = false;
        for (int i = 0; i < g_nativeEventHookCount; ++i)
            if (g_nativeEventHooks[i].table == table) { known = true; break; }
        if (known || g_nativeEventHookCount == _countof(g_nativeEventHooks)) continue;
        void* original = table[0];
        MEMORY_BASIC_INFORMATION memory = {};
        if (!VirtualQuery(original, &memory, sizeof(memory)) || memory.State != MEM_COMMIT ||
            !(memory.Protect & (PAGE_EXECUTE | PAGE_EXECUTE_READ | PAGE_EXECUTE_READWRITE | PAGE_EXECUTE_WRITECOPY))) continue;
        DWORD protection;
        if (!VirtualProtect(table, sizeof(void*), PAGE_READWRITE, &protection)) continue;
        int index = g_nativeEventHookCount++;
        g_nativeEventHooks[index] = { table, original };
        void* observed = InterlockedCompareExchangePointer((PVOID volatile*)table, (void*)&NativeEntryEvent, original);
        DWORD ignored;
        VirtualProtect(table, sizeof(void*), protection, &ignored);
        if (observed != original)
        {
            --g_nativeEventHookCount;
            g_nativeEventHooks[index] = {};
            continue;
        }
        LogF(L"native entry events attached table=%p original=%p", table, original);
    }
}

static void SyncNativeEntries()
{
    auto* manager = (unsigned char*)Manager();
    if (!manager) return;
    static void* previousManager = nullptr;
    static int nextSlot = 0;
    static unsigned diagnosticBatches = 0;
    if (manager != previousManager)
    {
        previousManager = manager;
        nextSlot = 0;
    }
    LARGE_INTEGER frequency, started, finished;
    QueryPerformanceFrequency(&frequency);
    QueryPerformanceCounter(&started);
    SyncHudEntries(manager);
    // 优先探测菜单构造ID对应槽，实际对象仍由虚表确认；其余槽保留分批发现。
    auto* menuSlot = (uintptr_t*)(manager + 0x10C + 0x595 * 0x14);
    if (Readable(menuSlot, 12)) HookNativeEntriesIn(menuSlot[1], menuSlot[2]);
    int scanned = 0;
    // UI 线程分批发现入口，避免每半秒集中遍历全部窗口造成周期性停顿。
    while (scanned < 24)
    {
        int id = nextSlot++;
        auto* slot = (uintptr_t*)(manager + (id == kMaxWindowId ? 0x8000 : 0x10C + id * 0x14));
        int previousHookCount = g_nativeEventHookCount;
        if (Readable(slot, 12)) HookNativeEntriesIn(slot[1], slot[2]);
        if (g_nativeEventHookCount != previousHookCount)
            LogF(L"native entry discovered slot=%d", id);
        ++scanned;
        if (nextSlot > kMaxWindowId) nextSlot = 0;
        QueryPerformanceCounter(&finished);
        if ((finished.QuadPart - started.QuadPart) * 1000 >= frequency.QuadPart) break;
    }
    QueryPerformanceCounter(&finished);
    double elapsedMs = (finished.QuadPart - started.QuadPart) * 1000.0 / frequency.QuadPart;
    if (diagnosticBatches < 4 || elapsedMs >= 4.0)
    {
        ++diagnosticBatches;
        LogF(L"native scan batch slots=%d next=%d elapsedMs=%.3f", scanned, nextSlot, elapsedMs);
    }
}

static bool SetControlVisible(void* window, int id, bool visible)
{
    SharedPtr control;
    if (!GetControl(window, id, control) || !control.object) return false;
    bool done = false;
    __try
    {
        auto** vtable = *(void***)control.object;
        ((void(__thiscall*)(void*, bool))vtable[2])(control.object, visible);
        done = true;
    }
    __except (EXCEPTION_EXECUTE_HANDLER) { done = false; }
    ReleaseShared(control);
    return done;
}

static bool SetControlText(void* window, int id, const wchar_t* text)
{
    if (!window || !g_jp) return false;
    typedef bool (__cdecl* SetTextFn)(void*, int, const wchar_t*);
    SetTextFn set = (SetTextFn)Jp(kJpSetText);
    __try { return set(window, id, text); }
    __except (EXCEPTION_EXECUTE_HANDLER) { return false; }
}

// ---------------------------------------------------------------------------
// Native channel: capture the LOGIN endpoint/token and issue one-shot queries.
// ---------------------------------------------------------------------------

struct Endpoint
{
    bool valid;
    unsigned int token;
    sockaddr_in address;
};

static CRITICAL_SECTION g_endpointLock;
static Endpoint g_endpoint;

struct Capture
{
    SOCKET socket;
    unsigned int used;
    bool active;
    unsigned char data[65536];
};

static CRITICAL_SECTION g_captureLock;
static Capture g_captures[16];
static int (WSAAPI* g_realRecv)(SOCKET, char*, int, int);
static int (WSAAPI* g_realClose)(SOCKET);
static bool g_importsPatched;

static unsigned int ReadU16(const unsigned char* p) { return p[0] | ((unsigned)p[1] << 8); }
static unsigned int ReadU32(const unsigned char* p)
{
    return (unsigned)p[0] | ((unsigned)p[1] << 8) | ((unsigned)p[2] << 16) | ((unsigned)p[3] << 24);
}
static void WriteU16(unsigned char* p, unsigned v) { p[0] = (unsigned char)v; p[1] = (unsigned char)(v >> 8); }
static void WriteU32(unsigned char* p, unsigned v)
{
    p[0] = (unsigned char)v; p[1] = (unsigned char)(v >> 8);
    p[2] = (unsigned char)(v >> 16); p[3] = (unsigned char)(v >> 24);
}

static void ObserveLogin(const unsigned char* body, unsigned length)
{
    // ChannelPackets.Endpoint: [0]=1 [1]=1 [2]=1 [3]=channelType [4]=1
    // [5..8]=association [9..12]=ip length [13..]=ip [..]=port
    if (length < 17 || body[0] != 1) return;
    unsigned ipLength = ReadU32(body + 9);
    if (ipLength < 7 || ipLength > 15 || length < 13 + ipLength + 4) return;
    unsigned token = ReadU32(body + 5);
    unsigned port = ReadU32(body + 13 + ipLength);
    if (!token || !port || port > 65535) return;
    char ip[16] = {};
    memcpy(ip, body + 13, ipLength);
    unsigned long address = inet_addr(ip);
    if (address == INADDR_NONE) return;
    EnterCriticalSection(&g_endpointLock);
    memset(&g_endpoint, 0, sizeof(g_endpoint));
    g_endpoint.valid = true;
    g_endpoint.token = token;
    g_endpoint.address.sin_family = AF_INET;
    g_endpoint.address.sin_addr.s_addr = address;
    g_endpoint.address.sin_port = htons((u_short)port);
    LeaveCriticalSection(&g_endpointLock);
    wchar_t message[128];
    _snwprintf_s(message, _countof(message), _TRUNCATE, L"login endpoint captured %hs:%u", ip, port);
    WriteLog(message);
}

static void Observe(SOCKET socket, const unsigned char* bytes, unsigned count)
{
    EnterCriticalSection(&g_captureLock);
    Capture* capture = nullptr;
    for (int i = 0; i < 16; ++i)
        if (g_captures[i].active && g_captures[i].socket == socket) { capture = &g_captures[i]; break; }
    if (!capture)
        for (int i = 0; i < 16; ++i)
            if (!g_captures[i].active)
            {
                capture = &g_captures[i];
                memset(capture, 0, sizeof(*capture));
                capture->socket = socket;
                capture->active = true;
                break;
            }
    if (capture)
    {
        while (count)
        {
            unsigned length = 0;
            if (capture->used >= 16)
            {
                length = ReadU32(capture->data + 3);
                if (capture->data[0] > 1 || length < 16 || length > 65536)
                {
                    capture->used = 0;
                    capture->active = false;
                    break;
                }
            }
            unsigned want = capture->used < 16 ? 16 - capture->used : length - capture->used;
            unsigned take = count < want ? count : want;
            memcpy(capture->data + capture->used, bytes, take);
            capture->used += take;
            bytes += take;
            count -= take;
            if (capture->used < 16) continue;
            length = ReadU32(capture->data + 3);
            if (capture->data[0] > 1 || length < 16 || length > 65536)
            {
                capture->used = 0;
                capture->active = false;
                break;
            }
            if (capture->used < length) continue;
            if (capture->data[0] == 1 && ReadU16(capture->data + 1) == 1)
                ObserveLogin(capture->data + 16, length - 16);
            capture->used = 0;
        }
    }
    LeaveCriticalSection(&g_captureLock);
}

static int WSAAPI HookedRecv(SOCKET socket, char* buffer, int length, int flags)
{
    int result = g_realRecv(socket, buffer, length, flags);
    int error = WSAGetLastError();
    if (result > 0 && !(flags & MSG_PEEK)) Observe(socket, (unsigned char*)buffer, (unsigned)result);
    WSASetLastError(error);
    return result;
}

static int WSAAPI HookedClose(SOCKET socket)
{
    EnterCriticalSection(&g_captureLock);
    for (int i = 0; i < 16; ++i)
        if (g_captures[i].active && g_captures[i].socket == socket)
        {
            g_captures[i].active = false;
            g_captures[i].used = 0;
        }
    LeaveCriticalSection(&g_captureLock);
    return g_realClose(socket);
}

static bool PatchImports()
{
    unsigned char* base = (unsigned char*)GetModuleHandleW(nullptr);
    if (!base) return false;
    IMAGE_DOS_HEADER* dos = (IMAGE_DOS_HEADER*)base;
    if (dos->e_magic != IMAGE_DOS_SIGNATURE) return false;
    IMAGE_NT_HEADERS32* nt = (IMAGE_NT_HEADERS32*)(base + dos->e_lfanew);
    if (nt->Signature != IMAGE_NT_SIGNATURE || nt->FileHeader.Machine != IMAGE_FILE_MACHINE_I386) return false;
    IMAGE_DATA_DIRECTORY directory = nt->OptionalHeader.DataDirectory[IMAGE_DIRECTORY_ENTRY_IMPORT];
    if (!directory.VirtualAddress || !directory.Size) return false;
    IMAGE_IMPORT_DESCRIPTOR* descriptor = (IMAGE_IMPORT_DESCRIPTOR*)(base + directory.VirtualAddress);
    int found = 0;
    for (; descriptor->Name; ++descriptor)
    {
        const char* module = (const char*)(base + descriptor->Name);
        if (_stricmp(module, "WS2_32.dll")) continue;
        if (!descriptor->OriginalFirstThunk) return false;
        IMAGE_THUNK_DATA32* names = (IMAGE_THUNK_DATA32*)(base + descriptor->OriginalFirstThunk);
        IMAGE_THUNK_DATA32* iat = (IMAGE_THUNK_DATA32*)(base + descriptor->FirstThunk);
        for (; names->u1.AddressOfData; ++names, ++iat)
        {
            if (IMAGE_SNAP_BY_ORDINAL32(names->u1.Ordinal)) continue;
            const char* name = (const char*)((IMAGE_IMPORT_BY_NAME*)(base + names->u1.AddressOfData))->Name;
            void* replacement = nullptr;
            if (!strcmp(name, "recv")) { g_realRecv = (int (WSAAPI*)(SOCKET, char*, int, int))(uintptr_t)iat->u1.Function; replacement = (void*)&HookedRecv; found |= 1; }
            else if (!strcmp(name, "closesocket")) { g_realClose = (int (WSAAPI*)(SOCKET))(uintptr_t)iat->u1.Function; replacement = (void*)&HookedClose; found |= 2; }
            if (replacement)
            {
                DWORD old = 0;
                if (!VirtualProtect(&iat->u1.Function, sizeof(DWORD), PAGE_READWRITE, &old)) return false;
                InterlockedExchange((volatile LONG*)&iat->u1.Function, (LONG)(uintptr_t)replacement);
                DWORD unused = 0;
                VirtualProtect(&iat->u1.Function, sizeof(DWORD), old, &unused);
            }
        }
    }
    g_importsPatched = found == 3;
    LogF(L"winsock imports patched=%d recv=%d close=%d", g_importsPatched ? 1 : 0, (found & 1) ? 1 : 0, (found & 2) ? 1 : 0);
    return g_importsPatched;
}

static bool ReadExact(SOCKET socket, unsigned char* data, unsigned length)
{
    while (length)
    {
        int got = recv(socket, (char*)data, (int)length, 0);
        if (got <= 0) return false;
        data += got;
        length -= (unsigned)got;
    }
    return true;
}

static bool NativeQuery(uint32_t route, const unsigned char* body, unsigned bodyLength,
    unsigned char* output, unsigned* outputLength, unsigned capacity)
{
    Endpoint endpoint;
    EnterCriticalSection(&g_endpointLock);
    endpoint = g_endpoint;
    LeaveCriticalSection(&g_endpointLock);
    LogF(L"native query route=%08X len=%u endpoint=%d", route, bodyLength, endpoint.valid ? 1 : 0);
    if (!endpoint.valid) return false;

    SOCKET socket = ::socket(AF_INET, SOCK_STREAM, IPPROTO_TCP);
    if (socket == INVALID_SOCKET) { LogF(L"native query socket failed %d", WSAGetLastError()); return false; }
    DWORD timeout = 5000;
    setsockopt(socket, SOL_SOCKET, SO_RCVTIMEO, (const char*)&timeout, sizeof(timeout));
    setsockopt(socket, SOL_SOCKET, SO_SNDTIMEO, (const char*)&timeout, sizeof(timeout));
    u_long nonblocking = 1;
    ioctlsocket(socket, FIONBIO, &nonblocking);
    int connected = connect(socket, (const sockaddr*)&endpoint.address, sizeof(endpoint.address));
    bool ok = false;
    if (connected == SOCKET_ERROR)
    {
        int error = WSAGetLastError();
        if (error == WSAEWOULDBLOCK || error == WSAEINPROGRESS)
        {
            fd_set writes, errors;
            FD_ZERO(&writes); FD_ZERO(&errors);
            FD_SET(socket, &writes); FD_SET(socket, &errors);
            timeval wait = { 5, 0 };
            if (select(0, nullptr, &writes, &errors, &wait) > 0 && !FD_ISSET(socket, &errors))
            {
                int soError = 0, size = sizeof(soError);
                ok = getsockopt(socket, SOL_SOCKET, SO_ERROR, (char*)&soError, &size) == 0 && soError == 0;
            }
        }
    }
    else ok = true;
    LogF(L"native query connected=%d error=%d", ok ? 1 : 0, ok ? 0 : WSAGetLastError());

    if (ok)
    {
        nonblocking = 0;
        ioctlsocket(socket, FIONBIO, &nonblocking);
        unsigned char request[13 + 256];
        if (bodyLength <= 256)
        {
            WriteU16(request, 1);
            WriteU16(request + 2, (unsigned)(13 + bodyLength));
            WriteU32(request + 4, endpoint.token);
            WriteU32(request + 8, route);
            request[12] = 0;
            memcpy(request + 13, body, bodyLength);
            unsigned sent = 0, total = 13 + bodyLength;
            bool sendOk = true;
            while (sent < total)
            {
                int n = send(socket, (const char*)request + sent, (int)(total - sent), 0);
                if (n <= 0) { sendOk = false; break; }
                sent += (unsigned)n;
            }
            LogF(L"native query send ok=%d", sendOk ? 1 : 0);
            if (sendOk)
            {
                unsigned char header[13];
                if (ReadExact(socket, header, 13))
                {
                    unsigned length = ReadU16(header + 2);
                    LogF(L"native query header len=%u kind=%u", length, header[0]);
                    if (header[0] <= 1 && length >= 13 && length <= 65535 &&
                        ReadU32(header + 4) == endpoint.token && ReadU32(header + 8) == route)
                    {
                        unsigned payload = length - 13;
                        if (payload <= capacity && ReadExact(socket, output, payload))
                        {
                            *outputLength = payload;
                            ok = true;
                        }
                        else ok = false;
                    }
                    else ok = false;
                }
                else ok = false;
            }
            else ok = false;
        }
        else ok = false;
    }
    closesocket(socket);
    return ok;
}

// ---------------------------------------------------------------------------
// Queries and results.
// ---------------------------------------------------------------------------

struct QueryRequest
{
    PanelKind kind;
    int period;
    int scope;
    int claim;
    unsigned short characterId;
    unsigned int day;
    unsigned long long fingerprint;
    unsigned long long generation;
    unsigned int nonce;
};

static QueryRequest g_queue[8];
static int g_queueHead;
static int g_queueTail;
static CRITICAL_SECTION g_queueLock;
static HANDLE g_queueEvent;
static bool g_workerStarted;

// 统计查询由 UI 线程调度；一次只保留最后一次选择，响应后再冷却。
static bool g_statsQueryScheduled;
static bool g_statsQueryInFlight;
static bool g_statsQueryCompleted;
static DWORD g_statsQueryCompletedAt;
constexpr DWORD kStatsQueryCooldownMs = 1100;

static CRITICAL_SECTION g_resultLock;
static unsigned char g_statsBody[65536];
static unsigned g_statsBodyLength;
static bool g_statsOk;
static bool g_statsFailed;
static unsigned g_statsQueryPeriod;
static unsigned g_statsQueryScope;
static unsigned char g_activityBody[184];
static bool g_activityOk;
static bool g_activityFailed;
static unsigned g_activityQueryNonce;
static bool g_activityQueryIsClaim;
static unsigned char g_activityConfigBody[16384];
static unsigned g_activityConfigLength;
static bool g_activityConfigOk;
static volatile LONG g_statsResultReady;
static volatile LONG g_activityResultReady;
static volatile LONG g_activityConfigReady;

static bool EnqueueQuery(const QueryRequest& request)
{
    bool queued = false;
    EnterCriticalSection(&g_queueLock);
    int next = (g_queueTail + 1) % 8;
    if (next != g_queueHead)
    {
        g_queue[g_queueTail] = request;
        g_queueTail = next;
        queued = true;
    }
    LeaveCriticalSection(&g_queueLock);
    if (queued) SetEvent(g_queueEvent);
    return queued;
}

static unsigned __stdcall QueryThread(void*)
{
    WSADATA data;
    if (WSAStartup(MAKEWORD(2, 2), &data)) return 0;
    while (true)
    {
        WaitForSingleObject(g_queueEvent, INFINITE);
        QueryRequest request = {};
        bool have = false;
        EnterCriticalSection(&g_queueLock);
        if (g_queueHead != g_queueTail)
        {
            request = g_queue[g_queueHead];
            g_queueHead = (g_queueHead + 1) % 8;
            have = true;
        }
        LeaveCriticalSection(&g_queueLock);
        if (!have) continue;
        LogF(L"query start kind=%d", (int)request.kind);

        if (request.kind == kPanelStats)
        {
            unsigned char body[6] = { 'A', 'S', 'Q', '1', (unsigned char)request.period, (unsigned char)request.scope };
            unsigned char response[65536] = {};
            unsigned length = 0;
            bool ok = NativeQuery(kStatsRoute, body, sizeof(body), response, &length, sizeof(response)) &&
                length >= 4 && !memcmp(response, "ASR1", 4);
            LogF(L"stats query done ok=%d len=%u", ok ? 1 : 0, length);
            EnterCriticalSection(&g_resultLock);
            g_statsOk = ok;
            g_statsFailed = !ok;
            g_statsQueryPeriod = (unsigned)request.period;
            g_statsQueryScope = (unsigned)request.scope;
            g_statsBodyLength = ok ? length : 0;
            if (ok) memcpy(g_statsBody, response, length);
            LeaveCriticalSection(&g_resultLock);
            InterlockedExchange(&g_statsResultReady, 1);
            if (g_gameWindow) PostMessageW(g_gameWindow, g_dispatchMessage, kDispatchStatsReady, 0);
        }
        else if (request.kind == kPanelActivity)
        {
            unsigned char body[48] = {};
            memcpy(body, "APQ2", 4);
            WriteU16(body + 4, 2);
            WriteU16(body + 6, (unsigned)request.claim);
            WriteU16(body + 8, request.characterId);
            WriteU32(body + 12, request.day);
            unsigned long long fingerprint = request.fingerprint;
            unsigned long long generation = request.generation;
            memcpy(body + 16, &fingerprint, 8);
            memcpy(body + 24, &generation, 8);
            WriteU32(body + 32, request.nonce);
            unsigned char response[184] = {};
            unsigned length = 0;
            bool ok = NativeQuery(kActivityRoute, body, sizeof(body), response, &length, sizeof(response)) &&
                length == 184 && !memcmp(response, "APS2", 4) && ReadU16(response + 4) == 2 && ReadU16(response + 6) == 184;
            LogF(L"activity query done ok=%d len=%u claim=%d", ok ? 1 : 0, length, request.claim);
            EnterCriticalSection(&g_resultLock);
            g_activityOk = ok;
            g_activityFailed = !ok;
            g_activityQueryNonce = request.nonce;
            g_activityQueryIsClaim = request.claim != 0;
            if (ok) memcpy(g_activityBody, response, 184);
            LeaveCriticalSection(&g_resultLock);
            InterlockedExchange(&g_activityResultReady, 1);
            if (g_gameWindow) PostMessageW(g_gameWindow, g_dispatchMessage, kDispatchActivityReady, 0);
        }
        else if (request.kind == kPanelActivityConfig)
        {
            unsigned char body[8] = { 'A', 'C', 'Q', '1', 1, 0, 0, 0 };
            static unsigned char response[16384];
            unsigned length = 0;
            bool ok = NativeQuery(kActivityRoute, body, sizeof(body), response, &length, sizeof(response)) &&
                length > 4 && !memcmp(response, "ACP1", 4);
            LogF(L"activity config done ok=%d len=%u", ok ? 1 : 0, length);
            EnterCriticalSection(&g_resultLock);
            g_activityConfigOk = ok;
            g_activityConfigLength = ok ? length : 0;
            if (ok) memcpy(g_activityConfigBody, response, length);
            LeaveCriticalSection(&g_resultLock);
            InterlockedExchange(&g_activityConfigReady, 1);
            if (g_gameWindow) PostMessageW(g_gameWindow, g_dispatchMessage, kDispatchActivityConfigReady, 0);
        }
    }
    return 0;
}

// ---------------------------------------------------------------------------
// Account statistics panel.
// ---------------------------------------------------------------------------

struct StatsRow
{
    wchar_t name[40];
    long long value[5];
};

struct StatsSource
{
    wchar_t name[80];
    long long count;
};

struct StatsState
{
    bool ready;
    bool pending;
    wchar_t account[80];
    wchar_t adventure[80];
    wchar_t current[80];
    wchar_t range[80];
    wchar_t status[200];
    long long totals[5];
    StatsRow rows[kMaxStatsRows];
    int rowCount;
    StatsSource sources[kMaxStatsSources];
    int sourceCount;
    StatsSource gold[kMaxStatsSources];
    int goldCount;
    bool goldSupported;
    int period;
    int scope;
    int group;
    int sort;
    int page;
    bool sortVisible;
    DWORD pendingSince;
};

static StatsState g_statsState;

static void RenderStats();

static const wchar_t* kStatsLabels[5] = { L"疲劳消耗", L"深渊完成", L"史诗获得", L"神器获得", L"传说获得" };
static const wchar_t* kStatsColumns[5] = { L"疲劳", L"深渊", L"史诗", L"神器", L"传说" };
static const wchar_t* kPeriodNames[3] = { L"今日", L"本周", L"累计" };
static const wchar_t* kGroupNames[5] = { L"通关", L"装备", L"消耗", L"史诗来源", L"金币明细" };
static const wchar_t* kSortNames[5] = { L"角色", L"疲劳", L"深渊", L"史诗", L"神器" };

static int Utf8ToWide(const char* text, int length, wchar_t* output, int capacity)
{
    if (capacity <= 0) return 0;
    int count = MultiByteToWideChar(CP_UTF8, MB_ERR_INVALID_CHARS, text, length, output, capacity - 1);
    if (count < 0) count = 0;
    output[count] = 0;
    return count;
}

static const wchar_t* NextField(const wchar_t*& cursor)
{
    if (!cursor) return L"";
    const wchar_t* begin = cursor;
    while (*cursor && *cursor != L'\t') ++cursor;
    const wchar_t* end = cursor;
    if (*cursor == L'\t') ++cursor;
    static wchar_t buffer[256];
    size_t length = (size_t)(end - begin);
    if (length >= _countof(buffer)) length = _countof(buffer) - 1;
    wmemcpy(buffer, begin, length);
    buffer[length] = 0;
    return buffer;
}

static long long ParseNumber(const wchar_t* text)
{
    if (!text || !*text) return 0;
    return _wcstoi64(text, nullptr, 10);
}

static void ParseStatsResponse(const unsigned char* body, unsigned length)
{
    g_statsState.ready = false;
    g_statsState.rowCount = 0;
    g_statsState.sourceCount = 0;
    g_statsState.goldCount = 0;
    g_statsState.goldSupported = false;
    g_statsState.account[0] = 0;
    g_statsState.adventure[0] = 0;
    g_statsState.current[0] = 0;
    g_statsState.range[0] = 0;
    memset(g_statsState.totals, 0, sizeof(g_statsState.totals));
    if (length <= 4)
    {
        wcscpy_s(g_statsState.status, L"统计响应为空。");
        return;
    }
    static wchar_t text[65536];
    int count = Utf8ToWide((const char*)body, (int)length, text, _countof(text));
    if (count <= 0)
    {
        wcscpy_s(g_statsState.status, L"统计响应编码无效。");
        return;
    }
    const wchar_t* cursor = text;
    bool header = false;
    while (*cursor)
    {
        const wchar_t* end = cursor;
        while (*end && *end != L'\n') ++end;
        size_t lineLength = (size_t)(end - cursor);
        while (lineLength && cursor[lineLength - 1] == L'\r') --lineLength;
        wchar_t line[512];
        if (lineLength >= _countof(line)) lineLength = _countof(line) - 1;
        wmemcpy(line, cursor, lineLength);
        line[lineLength] = 0;
        cursor = *end ? end + 1 : end;

        if (!header)
        {
            header = !wcscmp(line, L"ASR1");
            continue;
        }
        const wchar_t* field = line;
        const wchar_t* key = NextField(field);
        if (!wcscmp(key, L"account"))
        {
            wcsncpy_s(g_statsState.account, NextField(field), _TRUNCATE);
        }
        else if (!wcscmp(key, L"adventure"))
        {
            wcsncpy_s(g_statsState.adventure, NextField(field), _TRUNCATE);
        }
        else if (!wcscmp(key, L"current"))
        {
            wcsncpy_s(g_statsState.current, NextField(field), _TRUNCATE);
        }
        else if (!wcscmp(key, L"range"))
        {
            wcsncpy_s(g_statsState.range, NextField(field), _TRUNCATE);
        }
        else if (!wcscmp(key, L"total"))
        {
            for (int i = 0; i < 5; ++i) g_statsState.totals[i] = ParseNumber(NextField(field));
        }
        else if (!wcscmp(key, L"char"))
        {
            if (g_statsState.rowCount < kMaxStatsRows)
            {
                StatsRow& row = g_statsState.rows[g_statsState.rowCount++];
                wcsncpy_s(row.name, NextField(field), _TRUNCATE);
                for (int i = 0; i < 5; ++i) row.value[i] = ParseNumber(NextField(field));
            }
        }
        else if (!wcscmp(key, L"gold_scope"))
        {
            g_statsState.goldSupported = !wcscmp(NextField(field), L"inventory_transactions");
        }
        else if (!wcscmp(key, L"gold"))
        {
            if (g_statsState.goldCount < kMaxStatsSources)
            {
                StatsSource& row = g_statsState.gold[g_statsState.goldCount++];
                wcsncpy_s(row.name, NextField(field), _TRUNCATE);
                row.count = ParseNumber(NextField(field));
            }
        }
        else if (!wcscmp(key, L"source"))
        {
            if (g_statsState.sourceCount < kMaxStatsSources)
            {
                StatsSource& source = g_statsState.sources[g_statsState.sourceCount++];
                wcsncpy_s(source.name, NextField(field), _TRUNCATE);
                source.count = ParseNumber(NextField(field));
            }
        }
    }
    if (!header)
    {
        wcscpy_s(g_statsState.status, L"统计响应格式无效。");
        return;
    }
    g_statsState.ready = true;
    g_statsState.status[0] = 0;
}

static void QueryStats();

static void ApplyStatsResult()
{
    if (!InterlockedExchange(&g_statsResultReady, 0)) return;
    unsigned char body[65536];
    unsigned length = 0;
    bool ok = false, failed = false;
    unsigned period = 0, scope = 0;
    EnterCriticalSection(&g_resultLock);
    ok = g_statsOk;
    failed = g_statsFailed;
    period = g_statsQueryPeriod;
    scope = g_statsQueryScope;
    if (ok)
    {
        length = g_statsBodyLength;
        memcpy(body, g_statsBody, length);
    }
    LeaveCriticalSection(&g_resultLock);
    g_statsQueryInFlight = false;
    g_statsQueryCompleted = true;
    g_statsQueryCompletedAt = GetTickCount();
    LogF(L"stats result ok=%d len=%u", ok ? 1 : 0, length);
    if (period != (unsigned)g_statsState.period || scope != (unsigned)g_statsState.scope ||
        g_statsQueryScheduled)
    {
        QueryStats();
        return;
    }
    g_statsState.pending = false;
    if (ok)
    {
        ParseStatsResponse(body, length);
    }
    else if (failed)
    {
        g_statsState.ready = false;
        wcscpy_s(g_statsState.status, L"统计查询未成功，请稍后刷新；若持续失败，请检查统计接口日志。");
    }
    RenderStats();
}

static int StatsSortMetric(int sort)
{
    switch (sort)
    {
    case 1: return 0;
    case 2: return 1;
    case 3: return 2;
    case 4: return 3;
    default: return -1;
    }
}

static int CompareStatsRows(const StatsRow& a, const StatsRow& b, int sort)
{
    if (sort == 0) return wcscmp(a.name, b.name);
    int metric = StatsSortMetric(sort);
    if (metric < 0) metric = 1;
    if (a.value[metric] < b.value[metric]) return 1;
    if (a.value[metric] > b.value[metric]) return -1;
    return wcscmp(a.name, b.name);
}

static void RenderStats()
{
    Panel& panel = g_stats;
    if (!panel.window) return;
    StatsState& state = g_statsState;
    wchar_t text[256];

    if (!state.ready)
        wcscpy_s(text, state.pending ? L"正在读取冒险团信息……" : L"冒险团信息暂未取得，请点击刷新。");
    else if (state.adventure[0])
        _snwprintf_s(text, _countof(text), _TRUNCATE, L"冒险团：%s", state.adventure);
    else if (state.account[0])
        _snwprintf_s(text, _countof(text), _TRUNCATE, L"冒险团未命名（账号 %s）", state.account);
    else
        wcscpy_s(text, L"冒险团未命名");
    if (state.ready)
    {
        size_t used = wcslen(text);
        _snwprintf_s(text + used, _countof(text) - used, _TRUNCATE,
            L"  当前角色：%s", state.current[0] ? state.current : L"服务端未提供");
    }
    SetControlText(panel.window, RS_STATS_PS_ACCOUNT, text);

    for (int i = 0; i < 5; ++i)
    {
        SetControlText(panel.window, kStatsLabelIds[i], kStatsLabels[i]);
        if (state.ready) _snwprintf_s(text, _countof(text), _TRUNCATE, L"%lld", state.totals[i]);
        else wcscpy_s(text, L"--");
        SetControlText(panel.window, kStatsValueIds[i], text);
    }
    wcscpy_s(text, state.range[0] ? state.range : L"");
    SetControlText(panel.window, RS_STATS_PS_RANGE, text);
    SetControlText(panel.window, RS_STATS_PS_ROLE_MODE, state.scope ? L"当前角色" : L"全账号");

    for (int i = 0; i < 3; ++i)
    {
        _snwprintf_s(text, _countof(text), _TRUNCATE, L"%s%s", state.period == i ? L"▶" : L"", kPeriodNames[i]);
        SetControlText(panel.window, kStatsTabIds[i], text);
    }
    for (int i = 0; i < 5; ++i)
    {
        _snwprintf_s(text, _countof(text), _TRUNCATE, L"%s%s", state.group == i ? L"▶" : L"", kGroupNames[i]);
        SetControlText(panel.window, kStatsGroupIds[i], text);
    }
    for (int i = 0; i < 5; ++i)
        SetControlText(panel.window, kStatsSortTextIds[i], kSortNames[i]);

    bool sourcesView = state.group == 3;
    bool goldView = state.group == 4;
    const wchar_t* columns[6] = { L"角色", L"疲劳", L"深渊", L"史诗", L"神器", L"传说" };
    if (sourcesView)
    {
        columns[0] = L"史诗来源"; columns[1] = L"数量";
        columns[2] = L""; columns[3] = L""; columns[4] = L""; columns[5] = L"";
    }
    else if (goldView)
    {
        columns[0] = L"项目"; columns[1] = L"金额";
        columns[2] = L""; columns[3] = L""; columns[4] = L""; columns[5] = L"";
    }
    for (int i = 0; i < 6; ++i) SetControlText(panel.window, kStatsColIds[i], columns[i]);

    for (int r = 0; r < kPageSize; ++r)
        for (int c = 0; c < 6; ++c)
            SetControlText(panel.window, kStatsCellIds[r][c], L"");

    int rows = sourcesView ? state.sourceCount : goldView ? state.goldCount : state.rowCount;
    int pages = rows > 0 ? (rows + kPageSize - 1) / kPageSize : 1;
    if (state.page >= pages) state.page = pages - 1;
    if (state.page < 0) state.page = 0;
    int start = state.page * kPageSize;

    if ((sourcesView || goldView) && state.ready)
    {
        const StatsSource* entries = goldView ? state.gold : state.sources;
        for (int i = 0; i < kMaxStatsSources; ++i)
        {
            int index = start + i;
            if (i >= kPageSize || index >= rows) break;
            SetControlText(panel.window, kStatsCellIds[i][0], entries[index].name);
            _snwprintf_s(text, _countof(text), _TRUNCATE, L"%lld", entries[index].count);
            SetControlText(panel.window, kStatsCellIds[i][1], text);
        }
    }
    else if (!goldView && state.ready)
    {
        int order[kMaxStatsRows];
        for (int i = 0; i < state.rowCount; ++i) order[i] = i;
        int sort = state.sort;
        for (int i = 1; i < state.rowCount; ++i)
        {
            int value = order[i];
            int j = i - 1;
            while (j >= 0 && CompareStatsRows(state.rows[order[j]], state.rows[value], sort) > 0)
            {
                order[j + 1] = order[j];
                --j;
            }
            order[j + 1] = value;
        }
        for (int i = 0; i < kPageSize; ++i)
        {
            int index = start + i;
            if (index >= state.rowCount) break;
            StatsRow& row = state.rows[order[index]];
            SetControlText(panel.window, kStatsCellIds[i][0], row.name);
            for (int c = 0; c < 5; ++c)
            {
                _snwprintf_s(text, _countof(text), _TRUNCATE, L"%lld", row.value[c]);
                SetControlText(panel.window, kStatsCellIds[i][c + 1], text);
            }
        }
    }

    _snwprintf_s(text, _countof(text), _TRUNCATE, L"第 %d / %d 页", state.page + 1, pages);
    SetControlText(panel.window, RS_STATS_PS_PAGE, text);

    if (goldView && state.ready)
        wcscpy_s(text, state.goldSupported
            ? L"金币仅含安装补丁后的背包事务收支，不含绕过背包事务的其他路径。"
            : L"当前服务端未提供金币账本，请安装配套服务端候选。");
    else if (!state.ready)
        wcsncpy_s(text, state.status, _TRUNCATE);
    else if (state.status[0])
        wcsncpy_s(text, state.status, _TRUNCATE);
    else if (state.period == 2)
        wcscpy_s(text, L"累计统计自安装服务端补丁后的真实事件，更早记录无法追溯。");
    else
        wcscpy_s(text, L"每日 06:00 重置；仅统计安装服务端补丁后的真实事件。");
    SetControlText(panel.window, RS_STATS_PS_STATUS, text);

    for (int i = 0; i < 5; ++i)
    {
        SetControlVisible(panel.window, kStatsSortIds[i], state.sortVisible);
        SetControlVisible(panel.window, kStatsSortTextIds[i], state.sortVisible);
        if (!state.sortVisible) SetControlText(panel.window, kStatsSortTextIds[i], L"");
    }
}

static void QueryStats()
{
    if (!g_stats.id) return;
    if (!g_endpoint.valid)
    {
        g_statsQueryScheduled = false;
        g_statsState.pending = false;
        wcscpy_s(g_statsState.status, L"尚未取得登录连接，请进入频道并选择角色后点击刷新。");
        RenderStats();
        return;
    }
    g_statsQueryScheduled = true;
    g_statsState.pending = true;
    wcscpy_s(g_statsState.status, L"正在安排统计查询，请稍候……");
    RenderStats();
}

static void PumpStatsQuery()
{
    if (!g_statsQueryScheduled || g_statsQueryInFlight) return;
    const DWORD now = GetTickCount();
    if (g_statsQueryCompleted && now - g_statsQueryCompletedAt < kStatsQueryCooldownMs) return;
    QueryRequest request = {};
    request.kind = kPanelStats;
    request.period = g_statsState.period;
    request.scope = g_statsState.scope;
    g_statsQueryScheduled = false;
    g_statsQueryInFlight = true;
    g_statsState.pending = true;
    g_statsState.pendingSince = now;
    wcscpy_s(g_statsState.status, L"正在读取账号统计……");
    RenderStats();
    LogF(L"stats query period=%d scope=%d", request.period, request.scope);
    if (!EnqueueQuery(request))
    {
        g_statsQueryInFlight = false;
        g_statsState.pending = false;
        wcscpy_s(g_statsState.status, L"查询队列已满，请稍后重试。");
        RenderStats();
    }
}

static int StatsEvent(int controlId)
{
    StatsState& state = g_statsState;
    if (controlId == RS_STATS_PS_CLOSE)
    {
        ClosePanel(g_stats);
        return 1;
    }
    if (controlId == RS_STATS_PS_REFRESH)
    {
        QueryStats();
        return 1;
    }
    for (int i = 0; i < 3; ++i)
        if (controlId == kStatsTabIds[i])
        {
            state.period = i;
            state.page = 0;
            QueryStats();
            return 1;
        }
    for (int i = 0; i < 5; ++i)
        if (controlId == kStatsGroupIds[i])
        {
            state.group = i;
            state.page = 0;
            state.sortVisible = false;
            state.sort = i == 0 ? 2 : i == 1 ? 3 : i == 2 ? 1 : 0;
            RenderStats();
            return 1;
        }
    if (controlId == RS_STATS_PS_ROLE_MODE)
    {
        state.scope = state.scope ? 0 : 1;
        state.page = 0;
        QueryStats();
        return 1;
    }
    if (controlId == RS_STATS_PS_PREV)
    {
        if (state.page > 0) --state.page;
        RenderStats();
        return 1;
    }
    if (controlId == RS_STATS_PS_NEXT)
    {
        ++state.page;
        RenderStats();
        return 1;
    }
    if (controlId == RS_STATS_PS_SORT_MENU)
    {
        state.sortVisible = !state.sortVisible;
        RenderStats();
        return 1;
    }
    for (int i = 0; i < 5; ++i)
        if (controlId == kStatsSortIds[i])
        {
            state.sort = i;
            state.sortVisible = false;
            state.page = 0;
            RenderStats();
            return 1;
        }
    if (controlId == RS_STATS_PS_RANK)
    {
        wcscpy_s(state.status, L"排行榜入口未接入。");
        RenderStats();
        return 1;
    }
    if (controlId == RS_STATS_PS_BATTLEPASS)
    {
        wcscpy_s(state.status, L"战令入口未接入。");
        RenderStats();
        return 1;
    }
    return 0;
}

static int __cdecl StatsEventHandler(void* self, void* context, int eventType, int controlId, int a, int b)
{
    (void)self; (void)context; (void)a; (void)b;
    if (eventType == kButtonClickEvent)
    {
        LogF(L"stats click control=%d", controlId);
        return StatsEvent(controlId);
    }
    return 0;
}

// ---------------------------------------------------------------------------
// Daily activity panel.
// ---------------------------------------------------------------------------

struct ActivityState
{
    bool ready;
    bool pending;
    bool pendingClaim;
    unsigned char body[184];
    unsigned short points;
    unsigned short maxRequired;
    unsigned short characterId;
    unsigned char claimed;
    unsigned int day;
    unsigned long long fingerprint;
    unsigned long long generation;
    unsigned int nonce;
    int selected;
    wchar_t status[200];
    DWORD pendingSince;
};

static ActivityState g_activityState;

// 服务端 activeness.json 的可读目录；打开面板时通过 ACQ1 拉取并刷新文字。
struct ActivityConfigState
{
    bool loaded;
    bool pending;
    int resetHour;
    wchar_t taskNames[8][64];
    wchar_t taskDetails[8][160];
    unsigned short rewardRequired[3];
    wchar_t rewardItems[3][3][96];
    int rewardItemCount[3];
};

static ActivityConfigState g_activityConfig = { false, false, 6, {}, {}, { 30, 50, 100 }, {}, {} };

static const wchar_t* kTaskNames[8] =
{
    L"完成深渊派对", L"通关魔界裂缝", L"通关艾肯副本", L"完成团队攻坚",
    L"开启赛丽亚的幸运", L"消耗100点疲劳值", L"通关异次元裂缝", L"通关史诗之路"
};
static const wchar_t* kTaskDetails[8] =
{
    L"击败任意一只深渊怪物即可完成。",
    L"成功通关一次魔界裂缝。",
    L"成功通关一次艾肯副本。",
    L"完成卢克、超时空或普雷团队攻坚。",
    L"开启任一赛丽亚的幸运一次。",
    L"今日累计实际消耗100点疲劳值。",
    L"成功通关一次异次元裂缝。",
    L"成功通关一次史诗之路。"
};

// 与 Activity.xui 中 3 档奖励/进度里程碑的文本控件对应。
static const int kActMilestoneIds[3] = { RS_ACT_AP_MILESTONE30, RS_ACT_AP_MILESTONE50, RS_ACT_AP_MILESTONE100 };
static const int kActPrizeTitleIds[3] = { 4028, 4033, 4038 };
static const int kActPrizeItemIds[3][3] =
{
    { 4029, 4030, 4031 },
    { 4034, 4035, 4036 },
    { 4039, 4040, 4041 },
};

static unsigned int ReadU64Low(const unsigned char* p)
{
    return ReadU32(p);
}

static unsigned long long ReadU64(const unsigned char* p)
{
    unsigned long long value = 0;
    memcpy(&value, p, 8);
    return value;
}

static bool ValidActivity(const unsigned char* body, unsigned length, unsigned short& status)
{
    status = 0;
    if (length != 184 || memcmp(body, "APS2", 4) || ReadU16(body + 4) != 2 || ReadU16(body + 6) != 184)
        return false;
    status = (unsigned short)ReadU16(body + 8);
    if (!ReadU16(body + 10) || !ReadU16(body + 14) || body[16] > 7) return false;
    if (!ReadU32(body + 20) || (!ReadU64Low(body + 24) && !ReadU32(body + 28))) return false;
    if (!ReadU64Low(body + 32) && !ReadU32(body + 36)) return false;
    for (unsigned i = 0; i < 8; ++i)
        if (ReadU16(body + 48 + i * 8) != i + 1 || !ReadU16(body + 50 + i * 8) ||
            ReadU16(body + 54 + i * 8) > ReadU16(body + 50 + i * 8)) return false;
    for (unsigned i = 0; i < 3; ++i)
        if (ReadU16(body + 112 + i * 24) != i + 1 || !ReadU16(body + 114 + i * 24)) return false;
    return true;
}

static void StoreActivity(const unsigned char* body, unsigned short status)
{
    ActivityState& state = g_activityState;
    memcpy(state.body, body, 184);
    state.ready = true;
    state.points = (unsigned short)ReadU16(body + 12);
    state.maxRequired = (unsigned short)ReadU16(body + 14);
    state.characterId = (unsigned short)ReadU16(body + 10);
    state.claimed = body[16];
    state.day = ReadU32(body + 20);
    state.fingerprint = ReadU64(body + 24);
    state.generation = ReadU64(body + 32);
    state.nonce = ReadU32(body + 40);
    state.pending = false;
    state.pendingClaim = false;
    if (status == 0) state.status[0] = 0;
    else wcscpy_s(state.status, status == 2 ? L"活跃值不足。" : L"领取失败，请稍后重试。");
}

static void RenderActivity()
{
    Panel& panel = g_activity;
    if (!panel.window) return;
    ActivityState& state = g_activityState;
    wchar_t text[256];

    if (state.ready)
    {
        _snwprintf_s(text, _countof(text), _TRUNCATE, L"今日活跃值 %u 点", state.points);
        SetControlText(panel.window, RS_ACT_AP_POINTS_TEXT, text);
    }
    else
    {
        SetControlText(panel.window, RS_ACT_AP_POINTS_TEXT, L"今日活跃值 -- 点");
    }

    for (int i = 0; i < 8; ++i)
    {
        const wchar_t* title = g_activityConfig.loaded ? g_activityConfig.taskNames[i] : kTaskNames[i];
        if (state.selected == i)
        {
            _snwprintf_s(text, _countof(text), _TRUNCATE, L"▶ %s", title);
            title = text;
        }
        SetControlText(panel.window, kActRowTitleIds[i], title);
        if (!state.ready)
        {
            SetControlText(panel.window, kActRowProgressIds[i], L"--");
            continue;
        }
        unsigned short target = (unsigned short)ReadU16(state.body + 50 + i * 8);
        unsigned short progress = (unsigned short)ReadU16(state.body + 54 + i * 8);
        unsigned short points = (unsigned short)ReadU16(state.body + 52 + i * 8);
        if (target && progress >= target)
            SetControlText(panel.window, kActRowProgressIds[i], L"完成");
        else
        {
            _snwprintf_s(text, _countof(text), _TRUNCATE, L"+%u", points);
            SetControlText(panel.window, kActRowProgressIds[i], text);
        }
    }

    for (int i = 0; i < 3; ++i)
    {
        bool claimed = state.ready && (state.claimed & (1 << i)) != 0;
        unsigned short required = state.ready ? (unsigned short)ReadU16(state.body + 114 + i * 24) : 0;
        bool ready = state.ready && !claimed && state.points >= required;
        bool claiming = ready && state.pendingClaim && state.pending;
        const wchar_t* label = !state.ready ? L"--" : claimed ? L"已领取" : claiming ? L"领取中" : ready ? L"领取奖励" : L"未达成";
        SetControlText(panel.window, kActPrizeStateIds[i], label);
        SetControlVisible(panel.window, kActClaimIds[i], ready && !state.pending);
    }

    {
        for (int i = 0; i < 3; ++i)
        {
            unsigned short value = g_activityConfig.loaded ? g_activityConfig.rewardRequired[i]
                : (unsigned short)(i == 0 ? 30 : i == 1 ? 50 : 100);
            _snwprintf_s(text, _countof(text), _TRUNCATE, L"%u点", value);
            SetControlText(panel.window, kActMilestoneIds[i], text);
            _snwprintf_s(text, _countof(text), _TRUNCATE, L"%u点奖励", value);
            SetControlText(panel.window, kActPrizeTitleIds[i], text);
            for (int j = 0; j < 3; ++j)
                SetControlText(panel.window, kActPrizeItemIds[i][j],
                    g_activityConfig.loaded && j < g_activityConfig.rewardItemCount[i]
                        ? g_activityConfig.rewardItems[i][j] : L"");
        }
    }

    if (g_activityConfig.loaded)
    {
        _snwprintf_s(text, _countof(text), _TRUNCATE, L"%02d:00 重置", g_activityConfig.resetHour);
        SetControlText(panel.window, RS_ACT_AP_RESET, text);
    }

    if (state.ready)
    {
        unsigned short target = (unsigned short)ReadU16(state.body + 50 + state.selected * 8);
        unsigned short progress = (unsigned short)ReadU16(state.body + 54 + state.selected * 8);
        const wchar_t* detail = g_activityConfig.loaded
            ? g_activityConfig.taskDetails[state.selected] : kTaskDetails[state.selected];
        if (state.selected == 5)
            _snwprintf_s(text, _countof(text), _TRUNCATE, L"今日已消耗 %u / %u 点疲劳值", progress, target);
        else
            wcsncpy_s(text, detail, _TRUNCATE);
    }
    else
    {
        wcscpy_s(text, L"正在读取每日活跃度……");
    }
    SetControlText(panel.window, RS_ACT_AP_DETAIL_TEXT, text);
    SetControlText(panel.window, RS_ACT_AP_PROGRESS, L"");
    if (state.status[0])
        SetControlText(panel.window, RS_ACT_AP_STATUS, state.status);
    else if (g_activityConfig.loaded)
    {
        _snwprintf_s(text, _countof(text), _TRUNCATE, L"每日 %02d:00 重置。", g_activityConfig.resetHour);
        SetControlText(panel.window, RS_ACT_AP_STATUS, text);
    }
    else
        SetControlText(panel.window, RS_ACT_AP_STATUS, L"每日 06:00 重置。");
}

static int SplitConfigFields(wchar_t* line, wchar_t* fields[], int capacity)
{
    int count = 0;
    wchar_t* cursor = line;
    while (count < capacity)
    {
        fields[count++] = cursor;
        wchar_t* tab = wcschr(cursor, L'\t');
        if (!tab) break;
        *tab = 0;
        cursor = tab + 1;
    }
    return count;
}

static void CopyConfigText(wchar_t* target, size_t capacity, const wchar_t* source)
{
    if (!source || !*source) return;
    wcsncpy_s(target, capacity, source, _TRUNCATE);
}

static void ApplyActivityConfig()
{
    if (!InterlockedExchange(&g_activityConfigReady, 0)) return;
    static unsigned char body[16384];
    unsigned length = 0;
    bool ok = false;
    EnterCriticalSection(&g_resultLock);
    ok = g_activityConfigOk;
    length = g_activityConfigLength;
    if (ok && length <= sizeof(body)) memcpy(body, g_activityConfigBody, length);
    LeaveCriticalSection(&g_resultLock);
    g_activityConfig.pending = false;
    if (!ok || length <= 4) return;

    static wchar_t text[12288];
    if (Utf8ToWide((const char*)body + 4, (int)(length - 4), text, _countof(text)) <= 0) return;

    bool sawTask = false;
    bool sawReward = false;
    wchar_t* cursor = text;
    while (cursor && *cursor)
    {
        wchar_t* line = cursor;
        wchar_t* newline = wcschr(cursor, L'\n');
        if (newline) { *newline = 0; cursor = newline + 1; }
        else cursor = nullptr;
        size_t lineLength = wcslen(line);
        if (lineLength && line[lineLength - 1] == L'\r') line[lineLength - 1] = 0;
        wchar_t* fields[13] = {};
        int count = SplitConfigFields(line, fields, _countof(fields));
        if (count >= 2 && !wcscmp(fields[0], L"R"))
            g_activityConfig.resetHour = _wtoi(fields[1]);
        else if (count >= 4 && !wcscmp(fields[0], L"T"))
        {
            int id = _wtoi(fields[1]);
            if (id >= 1 && id <= 8)
            {
                int index = id - 1;
                if (count > 4) CopyConfigText(g_activityConfig.taskNames[index],
                    _countof(g_activityConfig.taskNames[index]), fields[4]);
                if (count > 5) CopyConfigText(g_activityConfig.taskDetails[index],
                    _countof(g_activityConfig.taskDetails[index]), fields[5]);
                sawTask = true;
            }
        }
        else if (count >= 3 && !wcscmp(fields[0], L"W"))
        {
            int id = _wtoi(fields[1]);
            if (id >= 1 && id <= 3)
            {
                int index = id - 1;
                g_activityConfig.rewardRequired[index] = (unsigned short)_wtoi(fields[2]);
                int items = (count - 3) / 3;
                if (items > 3) items = 3;
                g_activityConfig.rewardItemCount[index] = items;
                for (int i = 0; i < items; ++i)
                    _snwprintf_s(g_activityConfig.rewardItems[index][i],
                        _countof(g_activityConfig.rewardItems[index][i]), _TRUNCATE,
                        L"%s ×%d", fields[3 + i * 3], _wtoi(fields[4 + i * 3]));
                sawReward = true;
            }
        }
    }

    if (!sawTask || !sawReward) return;
    g_activityConfig.loaded = true;
    LogF(L"activity config loaded reset=%d", g_activityConfig.resetHour);
    RenderActivity();
}

static void QueryActivityConfig()
{
    // 每次打开面板都重新拉取，服务端改 activeness.json 并重启后无需重启游戏。
    if (!g_activity.id || g_activityConfig.pending) return;
    if (!g_endpoint.valid) return;
    QueryRequest request = {};
    request.kind = kPanelActivityConfig;
    g_activityConfig.pending = true;
    if (!EnqueueQuery(request))
        g_activityConfig.pending = false;
}

static void QueryActivity()
{
    if (!g_activity.id || g_activityState.pending) return;
    if (!g_endpoint.valid)
    {
        wcscpy_s(g_activityState.status, L"尚未取得登录连接，请进入频道并选择角色后点击刷新。");
        RenderActivity();
        return;
    }
    QueryRequest request = {};
    request.kind = kPanelActivity;
    request.claim = 0;
    // 读取请求必须全零：服务端据此使用当前选中角色；带缓存值会被判为非法请求。
    request.characterId = 0;
    request.day = 0;
    request.fingerprint = 0;
    request.generation = 0;
    if (++g_activityState.nonce == 0) ++g_activityState.nonce;
    request.nonce = g_activityState.nonce;
    g_activityState.pending = true;
    g_activityState.pendingClaim = false;
    g_activityState.pendingSince = GetTickCount();
    wcscpy_s(g_activityState.status, L"正在读取每日活跃度……");
    RenderActivity();
    if (!EnqueueQuery(request))
    {
        g_activityState.pending = false;
        wcscpy_s(g_activityState.status, L"查询队列已满，请稍后重试。");
        RenderActivity();
    }
}

static void ClaimActivity(int stage)
{
    if (!g_activity.id || g_activityState.pending || !g_activityState.ready || stage < 1 || stage > 3) return;
    if (g_activityState.claimed & (1 << (stage - 1))) return;
    unsigned short required = (unsigned short)ReadU16(g_activityState.body + 114 + (stage - 1) * 24);
    if (g_activityState.points < required)
    {
        wcscpy_s(g_activityState.status, L"活跃值不足。");
        RenderActivity();
        return;
    }
    if (!g_endpoint.valid)
    {
        wcscpy_s(g_activityState.status, L"尚未取得登录连接，请进入频道后重试。");
        RenderActivity();
        return;
    }
    QueryRequest request = {};
    request.kind = kPanelActivity;
    request.claim = stage;
    request.characterId = g_activityState.characterId;
    request.day = g_activityState.day;
    request.fingerprint = g_activityState.fingerprint;
    request.generation = g_activityState.generation;
    if (++g_activityState.nonce == 0) ++g_activityState.nonce;
    request.nonce = g_activityState.nonce;
    g_activityState.pending = true;
    g_activityState.pendingClaim = true;
    g_activityState.pendingSince = GetTickCount();
    wcscpy_s(g_activityState.status, L"领取中……");
    RenderActivity();
    if (!EnqueueQuery(request))
    {
        g_activityState.pending = false;
        g_activityState.pendingClaim = false;
        wcscpy_s(g_activityState.status, L"查询队列已满，请稍后重试。");
        RenderActivity();
    }
}

static void ApplyActivityResult()
{
    if (!InterlockedExchange(&g_activityResultReady, 0)) return;
    unsigned char body[184];
    bool ok = false, failed = false, claim = false;
    unsigned nonce = 0;
    EnterCriticalSection(&g_resultLock);
    ok = g_activityOk;
    failed = g_activityFailed;
    claim = g_activityQueryIsClaim;
    nonce = g_activityQueryNonce;
    if (ok) memcpy(body, g_activityBody, 184);
    LeaveCriticalSection(&g_resultLock);
    if (nonce != g_activityState.nonce) return;
    g_activityState.pending = false;
    g_activityState.pendingClaim = false;
    if (!ok)
    {
        if (failed) wcscpy_s(g_activityState.status, L"查询失败。请确认已选角且服务端已安装活跃度接口。");
        RenderActivity();
        return;
    }
    unsigned short status = 0;
    if (!ValidActivity(body, 184, status))
    {
        wcscpy_s(g_activityState.status, L"活跃度响应无效。");
        RenderActivity();
        return;
    }
    StoreActivity(body, status);
    if (status == 0)
        wcscpy_s(g_activityState.status, claim ? L"领取成功。" : L"");
    RenderActivity();
}

static int ActivityEvent(int controlId)
{
    if (controlId == RS_ACT_AP_CLOSE || controlId == RS_ACT_AP_CLOSE_TOP)
    {
        ClosePanel(g_activity);
        return 1;
    }
    if (controlId == RS_ACT_AP_REFRESH)
    {
        QueryActivity();
        return 1;
    }
    if (controlId == RS_ACT_AP_FESTIVAL)
    {
        wcscpy_s(g_activityState.status, L"礼包赠礼入口未接入。");
        RenderActivity();
        return 1;
    }
    for (int i = 0; i < 8; ++i)
        if (controlId == kActRowIds[i])
        {
            g_activityState.selected = i;
            RenderActivity();
            return 1;
        }
    for (int i = 0; i < 3; ++i)
        if (controlId == kActClaimIds[i] || controlId == kActPrizeIds[i])
        {
            ClaimActivity(i + 1);
            return 1;
        }
    return 0;
}

static int __cdecl ActivityEventHandler(void* self, void* context, int eventType, int controlId, int a, int b)
{
    (void)self; (void)context; (void)a; (void)b;
    if (eventType == kButtonClickEvent)
    {
        LogF(L"activity click control=%d", controlId);
        return ActivityEvent(controlId);
    }
    return 0;
}

static int __cdecl HudBarEventHandler(void* self, void* context, int eventType, int controlId, int a, int b)
{
    (void)self; (void)context; (void)a; (void)b;
    if (eventType != kButtonClickEvent) return 0;
    LogF(L"hudbar click control=%d", controlId);
    if (controlId == 5001) TogglePanel(g_keyboard, VK_F9);
    else if (controlId == 5002) TogglePanel(g_stats, VK_F10);
    else if (controlId == 5003) TogglePanel(g_activity, VK_F11);
    return 1;
}

// ---------------------------------------------------------------------------
// Keyboard repeat panel.
// ---------------------------------------------------------------------------

static void RenderKeyboard()
{
    Panel& panel = g_keyboard;
    if (!panel.window) return;
    unsigned count = 0;
    for (int i = 0; i < kKeyCount; ++i)
    {
        unsigned scan = kKeyScan[i];
        bool on = scan < 256 && g_draftEnabled[scan];
        SetControlVisible(panel.window, RS_ID_KEY_ON(i), on);
        SetControlVisible(panel.window, RS_ID_KEY_OFF(i), !on);
        if (on) ++count;
    }
    wchar_t text[48];
    _snwprintf_s(text, _countof(text), _TRUNCATE, L"已启用 %u 个键", count);
    SetControlText(panel.window, RS_ID_KR_COUNT, text);
}

static void LoadKeyboardConfig()
{
    wchar_t path[MAX_PATH];
    _snwprintf_s(path, _countof(path), _TRUNCATE, L"%s\\KeyRepeat.ini", g_featureDir);
    wchar_t value[4096] = {};
    GetPrivateProfileStringW(L"Keys", L"Scans", L"", value, _countof(value), path);
    for (int i = 0; i < 256; ++i) g_savedEnabled[i] = false;
    const wchar_t* p = value;
    while (*p)
    {
        wchar_t* end = nullptr;
        long scan = wcstol(p, &end, 10);
        if (end == p) break;
        if (scan > 0 && scan < 256) g_savedEnabled[scan] = true;
        p = end;
        while (*p == L',' || *p == L' ') ++p;
    }
    for (int i = 0; i < 256; ++i) g_draftEnabled[i] = g_savedEnabled[i];
    int interval = GetPrivateProfileIntW(L"Repeat", L"IntervalMs", 20, path);
    if (interval < 5) interval = 5;
    if (interval > 500) interval = 500;
    g_repeatIntervalMs = interval;
}

static HMODULE g_autoFireModule;
static bool g_hostAutoFire;

// 让 95JP 宿主的 AutoFire 插件（GameGaurd.extensions 同源）接管低延迟连发。
// 插件使用低级键盘钩子与 DirectInput 设备状态，不走 80ms keybd_event。
static void WriteAutoFireConfig()
{
    wchar_t path[MAX_PATH];
    _snwprintf_s(path, _countof(path), _TRUNCATE, L"%s\\AutoFire.ini", g_rootDir);
    WritePrivateProfileStringW(L"General", L"Enabled", L"1", path);
    WritePrivateProfileStringW(L"General", L"ToggleKey", L"PGUP", path);
    WritePrivateProfileStringW(L"General", L"ReloadKey", L"PGDN", path);
    WritePrivateProfileStringW(L"General", L"ForegroundOnly", L"1", path);
    WritePrivateProfileStringW(L"General", L"Debug", L"1", path);
    WritePrivateProfileStringW(L"General", L"KeyPressDurationMs", L"16", path);
    WritePrivateProfileStringW(L"General", L"HoldThresholdMs", L"0", path);
    WritePrivateProfileStringW(L"RapidFire", nullptr, nullptr, path);
    for (int scan = 1; scan < 256; ++scan)
    {
        if (!g_savedEnabled[scan]) continue;
        wchar_t key[16];
        if (IsExtendedScan((unsigned)scan))
            _snwprintf_s(key, _countof(key), _TRUNCATE, L"SCE0%02X", scan);
        else
            _snwprintf_s(key, _countof(key), _TRUNCATE, L"SC%02X", scan);
        WritePrivateProfileStringW(L"RapidFire", key, L"1", path);
    }
}

static void LoadAutoFirePlugin()
{
    wchar_t path[MAX_PATH];
    _snwprintf_s(path, _countof(path), _TRUNCATE, L"%s\\AutoFire.dll", g_rootDir);
    g_autoFireModule = LoadLibraryW(path);
    if (!g_autoFireModule)
    {
        LogF(L"AutoFire.dll load failed %lu", GetLastError());
        return;
    }
    typedef BOOL (__cdecl* InitFn)();
    auto init = (InitFn)GetProcAddress(g_autoFireModule, "ClientPatchPluginInit");
    if (!init || !init())
    {
        LogF(L"AutoFire plugin init failed");
        FreeLibrary(g_autoFireModule);
        g_autoFireModule = nullptr;
        return;
    }
    g_hostAutoFire = true;
    LogF(L"AutoFire plugin loaded");
}

static void SaveKeyboardConfig()
{
    wchar_t value[4096] = {};
    size_t used = 0;
    for (int scan = 0; scan < 256; ++scan)
    {
        if (!g_draftEnabled[scan]) continue;
        wchar_t piece[12];
        int n = _snwprintf_s(piece, _countof(piece), _TRUNCATE, used ? L",%d" : L"%d", scan);
        if (n <= 0) continue;
        size_t length = wcslen(piece);
        if (used + length + 1 >= _countof(value)) break;
        wmemcpy(value + used, piece, length);
        used += length;
        value[used] = 0;
    }
    wchar_t path[MAX_PATH];
    _snwprintf_s(path, _countof(path), _TRUNCATE, L"%s\\KeyRepeat.ini", g_featureDir);
    WritePrivateProfileStringW(L"Keys", L"Scans", value, path);
    wchar_t interval[16];
    _snwprintf_s(interval, _countof(interval), _TRUNCATE, L"%d", g_repeatIntervalMs);
    WritePrivateProfileStringW(L"Repeat", L"IntervalMs", interval, path);
    for (int i = 0; i < 256; ++i) g_savedEnabled[i] = g_draftEnabled[i];
    WriteAutoFireConfig();
    if (g_hostAutoFire)
    {
        SendKeyPulse(0x51); // Page Down: AutoFire reload
        LogF(L"autofire config reloaded");
    }
    g_keyboardDirty = false;
}

static int KeyboardEvent(int controlId)
{
    if (controlId >= RS_ID_KEY_OFF(0) && controlId < RS_ID_KEY_OFF(kKeyCount))
    {
        int offset = controlId - RS_ID_KEY_OFF(0);
        int index = offset / 3;
        if (offset % 3 <= 1 && index >= 0 && index < kKeyCount)
        {
            unsigned scan = kKeyScan[index];
            if (scan) g_draftEnabled[scan] = !g_draftEnabled[scan];
            g_keyboardDirty = true;
            RenderKeyboard();
            return 1;
        }
    }
    if (controlId == RS_ID_KR_SAVE)
    {
        SaveKeyboardConfig();
        RenderKeyboard();
        LogF(L"keyboard saved");
        ClosePanel(g_keyboard);
        return 1;
    }
    if (controlId == RS_ID_KR_CANCEL)
    {
        for (int i = 0; i < 256; ++i) g_draftEnabled[i] = g_savedEnabled[i];
        RenderKeyboard();
        ClosePanel(g_keyboard);
        return 1;
    }
    if (controlId == RS_ID_KR_CLEAR)
    {
        for (int i = 0; i < 256; ++i) g_draftEnabled[i] = false;
        g_keyboardDirty = true;
        RenderKeyboard();
        return 1;
    }
    return 0;
}

static int __cdecl KeyboardEventHandler(void* self, void* context, int eventType, int controlId, int a, int b)
{
    (void)self; (void)context; (void)a; (void)b;
    if (eventType == kButtonClickEvent)
    {
        LogF(L"click control=%d", controlId);
        return KeyboardEvent(controlId);
    }
    return 0;
}

// ---------------------------------------------------------------------------
// Host integration.
// ---------------------------------------------------------------------------

static Panel* g_buildingPanel;

static void __cdecl PanelAttachThunk(void* window);
static void __cdecl PanelDetachThunk(void* window);

static bool CopyClass(Panel& panel, void* handler)
{
    if (!g_jp || *(uintptr_t*)Jp(0x5E4298) != Jp(kJpClassHandler)) return false;
    memcpy(panel.classCopy, (void*)Jp(kJpClassObject), kClassCopySize);
    *(uintptr_t*)(panel.classCopy + 0x18) = (uintptr_t)handler;
    *(uintptr_t*)(panel.classCopy + 0x1C) = (uintptr_t)&PanelDetachThunk;
    *(uintptr_t*)(panel.classCopy + 0x20) = (uintptr_t)&PanelAttachThunk;
    return true;
}

static void __cdecl PanelAttachThunk(void* window)
{
    Panel* panel = g_buildingPanel ? g_buildingPanel : PanelByWindow(window);
    if (panel)
    {
        panel->window = window;
        panel->open = true;
        LogF(L"attach panel=%d window=%p", (int)panel->kind, window);
    }
}

static void __cdecl PanelDetachThunk(void* window)
{
    Panel* panel = PanelByWindow(window);
    LogF(L"detach window=%p", window);
    if (panel)
    {
        if (panel->window == window) panel->window = nullptr;
        panel->open = false;
    }
}

static void* __cdecl FeatureFactory(int id, void* manager, void* context)
{
    Panel* panel = PanelById(id);
    if (!panel || !panel->classCopy[0]) return nullptr;
    typedef void* (__thiscall* BuildFn)(void*, void*, int, const wchar_t*, void*);
    BuildFn build = (BuildFn)Jp(kJpBuildWindow);
    g_buildingPanel = panel;
    void* window = nullptr;
    __try { window = build(panel->classCopy, manager, id, panel->virtualPath, context); }
    __except (EXCEPTION_EXECUTE_HANDLER) { window = nullptr; }
    g_buildingPanel = nullptr;
    panel->window = window;
    LogF(L"factory panel=%d id=%d window=%p", (int)panel->kind, id, window);
    return window;
}

static bool BindGameNative()
{
    HMODULE host = GetModuleHandleW(L"95JP.dll");
    if (!host) return false;
    typedef BOOL (__cdecl* GetApiFn)(DWORD, GameNativeApi*);
    auto getApi = (GetApiFn)GetProcAddress(host, "ClientPatchGetGameNativeApi");
    if (!getApi) return false;
    GameNativeApi api = {};
    api.cbSize = sizeof(api);
    if (!getApi(1, &api)) return false;
    g_api = api;
    g_apiReady = true;
    g_jp = host;
    return true;
}

static bool MountPanel(Panel& panel)
{
    if (!g_apiReady) return false;
    wchar_t disk[MAX_PATH];
    _snwprintf_s(disk, _countof(disk), _TRUNCATE, L"%s\\%s", g_featureDir, panel.fileName);
    if (GetFileAttributesW(disk) == INVALID_FILE_ATTRIBUTES)
    {
        LogF(L"missing xui %s", disk);
        return false;
    }
    BOOL ok = g_api.mount(panel.virtualPath, disk, 1);
    panel.mounted = ok != FALSE;
    LogF(L"mount %s -> %s : %d", panel.virtualPath, disk, ok);
    return panel.mounted;
}

static bool ReservePanels()
{
    int ids[4] = {};
    const INT anchors[] = { 837, 724, 364, 119 };
    for (INT anchor : anchors)
    {
        if (g_api.reserveWindowIds(kOwner, 4, anchor, ids) && ids[0] && ids[1] && ids[2] && ids[3])
        {
            g_keyboard.id = ids[0];
            g_stats.id = ids[1];
            g_activity.id = ids[2];
            g_hudBar.id = ids[3];
            LogF(L"reserved window ids %d,%d,%d,%d after %d", ids[0], ids[1], ids[2], ids[3], anchor);
            return true;
        }
        LogF(L"reserve 4 after %d failed", anchor);
    }
    // Fall back to one reservation per panel if the host only accepts a single id.
    int next = 0;
    for (Panel* panel : g_panels)
    {
        bool found = false;
        for (INT anchor : anchors)
        {
            int id = 0;
            if (g_api.reserveWindowIds(kOwner, 1, anchor + next, &id) && id)
            {
                panel->id = id;
                found = true;
                LogF(L"reserved %d after %d", id, anchor + next);
                break;
            }
        }
        if (!found) return false;
        ++next;
    }
    return true;
}

static bool RegisterFactory()
{
    if (!g_keyboard.id && !g_stats.id && !g_activity.id && !g_hudBar.id) return false;
    BOOL ok = g_api.registerWindowFactory(kOwner, (void*)&FeatureFactory, nullptr);
    LogF(L"register factory : %d", ok);
    return ok != FALSE;
}

static bool IsGameForeground()
{
    return g_gameWindow && GetForegroundWindow() == g_gameWindow;
}

static bool IsImeComposing()
{
    if (!g_gameWindow) return false;
    HIMC context = ImmGetContext(g_gameWindow);
    if (!context) return false;
    LONG bytes = ImmGetCompositionStringW(context, GCS_COMPSTR, nullptr, 0);
    ImmReleaseContext(g_gameWindow, context);
    return bytes > 0;
}

static unsigned __stdcall RepeatThread(void*)
{
    SetThreadPriority(GetCurrentThread(), THREAD_PRIORITY_ABOVE_NORMAL);
    timeBeginPeriod(1);
    while (true)
    {
        Sleep(1);
        if (!IsGameForeground() || IsImeComposing() || g_keyboard.open)
        {
            for (int i = 0; i < 256; ++i) g_lastTap[i] = 0;
            continue;
        }
        DWORD now = GetTickCount();
        for (int i = 0; i < kKeyCount; ++i)
        {
            unsigned scan = kKeyScan[i];
            if (!scan || scan >= 256 || !g_savedEnabled[scan]) continue;
            UINT vk = MapVirtualKeyW(scan, MAPVK_VSC_TO_VK_EX);
            if (!vk) vk = scan;
            if (!(GetAsyncKeyState((int)vk) & 0x8000))
            {
                g_lastTap[scan] = 0;
                continue;
            }
            if (g_lastTap[scan] && now - g_lastTap[scan] < (DWORD)g_repeatIntervalMs) continue;
            g_lastTap[scan] = now;
            SendKeyPulse(scan);
        }
    }
    timeEndPeriod(1);
    return 0;
}

static void TogglePanel(Panel& panel, int hotkey)
{
    (void)hotkey;
    if (!panel.id) return;
    const bool registered = IsOpen(panel);
    LogF(L"toggle id=%d cached=%d registered=%d window=%p", panel.id,
        panel.open ? 1 : 0, registered ? 1 : 0, panel.window);
    if (registered)
    {
        ClosePanel(panel);
        panel.open = false;
        return;
    }
    OpenPanel(panel);
    panel.open = IsOpen(panel);
    if (panel.kind == kPanelKeyboard)
    {
        for (int i = 0; i < 256; ++i) g_draftEnabled[i] = g_savedEnabled[i];
        RenderKeyboard();
    }
    else if (panel.kind == kPanelStats)
    {
        g_statsState.pending = false;
        g_statsState.sortVisible = false;
        g_statsState.status[0] = 0;
        RenderStats();
        QueryStats();
    }
    else if (panel.kind == kPanelActivity)
    {
        g_activityState.pending = false;
        g_activityState.pendingClaim = false;
        g_activityState.status[0] = 0;
        RenderActivity();
        QueryActivityConfig();
        QueryActivity();
    }
}

static void HandleHotkey(WPARAM key)
{
    bool control = (GetAsyncKeyState(VK_CONTROL) & 0x8000) != 0;
    bool alt = (GetAsyncKeyState(VK_MENU) & 0x8000) != 0;
    if (!control || !alt) return;
    if (key == VK_F9) TogglePanel(g_keyboard, VK_F9);
    else if (key == VK_F10) TogglePanel(g_stats, VK_F10);
    else if (key == VK_F11) TogglePanel(g_activity, VK_F11);
}

static void ProcessPendingResults()
{
    if (g_statsResultReady) ApplyStatsResult();
    if (g_activityResultReady) ApplyActivityResult();
    if (g_activityConfigReady) ApplyActivityConfig();
    PumpStatsQuery();
    if (g_statsQueryInFlight && g_statsState.pending &&
        GetTickCount() - g_statsState.pendingSince > 8000)
    {
        g_statsState.pending = false;
        wcscpy_s(g_statsState.status, L"查询超时。请确认已选角且服务端已安装账号统计接口。");
        RenderStats();
    }
    if (g_activityState.pending && GetTickCount() - g_activityState.pendingSince > 8000)
    {
        g_activityState.pending = false;
        g_activityState.pendingClaim = false;
        wcscpy_s(g_activityState.status, L"请求超时，请重试。");
        RenderActivity();
    }
}

// 游戏窗口尺寸变化后，插件窗口不会自动重新居中；释放并重建当前打开的面板，
// 让宿主按新的客户区尺寸重新计算位置。
static void ReopenPanel(Panel& panel)
{
    panel.open = IsOpen(panel);
    if (!panel.open) return;
    ClosePanel(panel);
    OpenPanel(panel);
    panel.open = IsOpen(panel);
    LogF(L"reopen panel=%d id=%d window=%p", (int)panel.kind, panel.id, panel.window);
}

static void ReopenPanelsForResize()
{
    ReopenPanel(g_keyboard);
    if (g_keyboard.open) RenderKeyboard();
    ReopenPanel(g_stats);
    if (g_stats.open) RenderStats();
    ReopenPanel(g_activity);
    if (g_activity.open) RenderActivity();
    ReopenPanel(g_hudBar);
}

static LRESULT CALLBACK GetMessageHook(int code, WPARAM wParam, LPARAM lParam)
{
    if (code >= 0 && lParam)
    {
        MSG* message = (MSG*)lParam;
        if (message->message == g_dispatchMessage)
        {
            static unsigned diagnosticDispatches = 0;
            if (diagnosticDispatches < 8)
            {
                ++diagnosticDispatches;
                LogF(L"dispatch received action=%u remove=%u", (unsigned)message->wParam, (unsigned)wParam);
            }
            switch (message->wParam)
            {
            case kDispatchToggleKeyboard:
                TogglePanel(g_keyboard, VK_F9);
                break;
            case kDispatchToggleStats:
                TogglePanel(g_stats, VK_F10);
                break;
            case kDispatchToggleActivity:
                TogglePanel(g_activity, VK_F11);
                break;
            case kDispatchStatsReady:
            case kDispatchActivityReady:
            case kDispatchActivityConfigReady:
                ProcessPendingResults();
                break;
            case kDispatchReopenPanels:
                ReopenPanelsForResize();
                break;
            case kDispatchSyncHudBar:
                SyncNativeEntries();
                break;
            default:
                break;
            }
        }
        else if (message->message == WM_KEYDOWN || message->message == WM_SYSKEYDOWN)
        {
            WPARAM key = message->wParam;
            bool down = g_keyDown[key & 0xFF] != false;
            if (!down)
            {
                g_keyDown[key & 0xFF] = true;
                HandleHotkey(key);
            }
            ProcessPendingResults();
        }
        else if (message->message == WM_KEYUP || message->message == WM_SYSKEYUP)
        {
            g_keyDown[message->wParam & 0xFF] = false;
        }
        else
        {
            ProcessPendingResults();
        }
    }
    return CallNextHookEx(g_getMessageHook, code, wParam, lParam);
}

static LRESULT CALLBACK CallWndHook(int code, WPARAM wParam, LPARAM lParam)
{
    if (code >= 0 && lParam)
    {
        const CWPSTRUCT* call = (const CWPSTRUCT*)lParam;
        if (call->message == g_dispatchMessage &&
            (call->wParam == kDispatchToggleKeyboard || call->wParam == kDispatchToggleStats ||
             call->wParam == kDispatchToggleActivity))
        {
            if (call->wParam == kDispatchToggleKeyboard) HandleHotkey(VK_F9);
            else if (call->wParam == kDispatchToggleStats) HandleHotkey(VK_F10);
            else HandleHotkey(VK_F11);
        }
    }
    return CallNextHookEx(g_callHook, code, wParam, lParam);
}

struct WindowSearch { HWND window; long area; };

static BOOL CALLBACK FindGameWindow(HWND window, LPARAM parameter)
{
    DWORD pid = 0;
    DWORD thread = GetWindowThreadProcessId(window, &pid);
    if (pid != GetCurrentProcessId() || thread == g_controllerThreadId || GetParent(window)) return TRUE;
    if (!IsWindowVisible(window)) return TRUE;
    RECT rect = {};
    if (!GetClientRect(window, &rect)) return TRUE;
    long area = (rect.right - rect.left) * (rect.bottom - rect.top);
    WindowSearch* best = (WindowSearch*)parameter;
    if (area > best->area) { best->window = window; best->area = area; }
    return TRUE;
}

static bool InstallHooks()
{
    if (g_getMessageHook) return true;
    WindowSearch best = {};
    EnumWindows(FindGameWindow, (LPARAM)&best);
    if (!best.window) return false;
    DWORD pid = 0;
    DWORD thread = GetWindowThreadProcessId(best.window, &pid);
    if (!thread) return false;
    g_gameWindow = best.window;
    g_gameThreadId = thread;
    RECT client = {};
    if (GetClientRect(g_gameWindow, &client))
    {
        g_clientWidth = client.right - client.left;
        g_clientHeight = client.bottom - client.top;
    }
    g_getMessageHook = SetWindowsHookExW(WH_GETMESSAGE, GetMessageHook, g_module, thread);
    g_callHook = SetWindowsHookExW(WH_CALLWNDPROC, CallWndHook, g_module, thread);
    LogF(L"game window %p thread %lu", g_gameWindow, (unsigned long)g_gameThreadId);
    return g_getMessageHook && g_callHook;
}

// Floating HUD icons: three native small icons over the game's bottom HUD row.
// Per-pixel alpha keeps only the icons visible, matching the game's own HUD buttons.
static HWND g_overlay;
static int g_overlayHover = -1;
static int g_overlayX;
static int g_overlayY;
static bool g_overlayPainted;

constexpr int kHudCell = 30;
constexpr int kHudGap = 2;
constexpr int kHudPad = 1;
constexpr int kHudWidth = kHudPad * 2 + kHudCell * 3 + kHudGap * 2;
constexpr int kHudHeight = 32;

struct HudIcon
{
    const unsigned char* pixels;
    int width;
    int height;
};

static const HudIcon kHudIcons[3][2] = {
    {
        { kHudIconKeyUp, kHudIconKeyUpWidth, kHudIconKeyUpHeight },
        { kHudIconKeyOver, kHudIconKeyOverWidth, kHudIconKeyOverHeight },
    },
    {
        { kHudIconStatsUp, kHudIconStatsUpWidth, kHudIconStatsUpHeight },
        { kHudIconStatsOver, kHudIconStatsOverWidth, kHudIconStatsOverHeight },
    },
    {
        { kHudIconActiveUp, kHudIconActiveUpWidth, kHudIconActiveUpHeight },
        { kHudIconActiveOver, kHudIconActiveOverWidth, kHudIconActiveOverHeight },
    },
};

static int OverlayCellAt(int x)
{
    for (int i = 0; i < 3; ++i)
    {
        int left = kHudPad + i * (kHudCell + kHudGap);
        if (x >= left && x < left + kHudCell) return i;
    }
    return -1;
}

static void OverlayPaint(HWND window)
{
    HDC screen = GetDC(nullptr);
    if (!screen) return;
    HDC memory = CreateCompatibleDC(screen);
    BITMAPINFO info = {};
    info.bmiHeader.biSize = sizeof(BITMAPINFOHEADER);
    info.bmiHeader.biWidth = kHudWidth;
    info.bmiHeader.biHeight = -kHudHeight;
    info.bmiHeader.biPlanes = 1;
    info.bmiHeader.biBitCount = 32;
    info.bmiHeader.biCompression = BI_RGB;
    void* bits = nullptr;
    HBITMAP bitmap = CreateDIBSection(screen, &info, DIB_RGB_COLORS, &bits, nullptr, 0);
    if (bitmap && bits)
    {
        HGDIOBJ old = SelectObject(memory, bitmap);
        memset(bits, 0, kHudWidth * kHudHeight * 4);
        unsigned char* buffer = static_cast<unsigned char*>(bits);
        for (int i = 0; i < 3; ++i)
        {
            const HudIcon& icon = kHudIcons[i][i == g_overlayHover ? 1 : 0];
            int x = kHudPad + i * (kHudCell + kHudGap) + (kHudCell - icon.width) / 2;
            int y = (kHudHeight - icon.height) / 2;
            for (int row = 0; row < icon.height; ++row)
                memcpy(buffer + ((y + row) * kHudWidth + x) * 4,
                    icon.pixels + row * icon.width * 4, icon.width * 4);
        }
        RECT rect = {};
        GetWindowRect(window, &rect);
        POINT source = { 0, 0 };
        SIZE size = { kHudWidth, kHudHeight };
        POINT target = { rect.left, rect.top };
        BLENDFUNCTION blend = { AC_SRC_OVER, 0, 255, AC_SRC_ALPHA };
        UpdateLayeredWindow(window, screen, &target, &size, memory, &source, 0, &blend, ULW_ALPHA);
        SelectObject(memory, old);
    }
    if (bitmap) DeleteObject(bitmap);
    DeleteDC(memory);
    ReleaseDC(nullptr, screen);
}

static LRESULT CALLBACK OverlayProc(HWND window, UINT message, WPARAM wParam, LPARAM lParam)
{
    switch (message)
    {
    case WM_PAINT:
    {
        PAINTSTRUCT paint = {};
        BeginPaint(window, &paint);
        EndPaint(window, &paint);
        OverlayPaint(window);
        return 0;
    }
    case WM_ERASEBKGND:
        return 1;
    case WM_MOUSEACTIVATE:
        return MA_NOACTIVATE;
    case WM_MOUSEMOVE:
    {
        int x = (short)LOWORD(lParam);
        int hover = OverlayCellAt(x);
        if (hover != g_overlayHover)
        {
            g_overlayHover = hover;
            OverlayPaint(window);
        }
        TRACKMOUSEEVENT track = { sizeof(track), TME_LEAVE, window, 0 };
        TrackMouseEvent(&track);
        return 0;
    }
    case WM_MOUSELEAVE:
        if (g_overlayHover != -1)
        {
            g_overlayHover = -1;
            OverlayPaint(window);
        }
        return 0;
    case WM_LBUTTONUP:
    {
        int x = (short)LOWORD(lParam);
        int index = OverlayCellAt(x);
        if (index >= 0 && g_gameWindow && g_dispatchMessage)
            PostMessageW(g_gameWindow, g_dispatchMessage, kDispatchToggleKeyboard + index, 0);
        return 0;
    }
    default:
        return DefWindowProcW(window, message, wParam, lParam);
    }
}

static void UpdateOverlay()
{
    if (!g_overlay || !g_gameWindow) return;
    bool show = GetForegroundWindow() == g_gameWindow && IsWindowVisible(g_gameWindow);
    if (!show)
    {
        if (IsWindowVisible(g_overlay)) ShowWindow(g_overlay, SW_HIDE);
        g_overlayPainted = false;
        return;
    }
    RECT client = {};
    if (!GetClientRect(g_gameWindow, &client)) return;
    POINT origin = { 0, 0 };
    if (!ClientToScreen(g_gameWindow, &origin)) return;
    int width = client.right - client.left;
    int height = client.bottom - client.top;
    if (width < 320 || height < 200) return;
    // 与原生 日/周/月 图标排同一条 HUD 行：右侧空位，位于技能栏上方。
    int x = origin.x + width * 470 / 1000;
    int y = origin.y + height - 78;
    if (x + kHudWidth > origin.x + width - 8)
        x = origin.x + width - kHudWidth - 8;
    if (x < origin.x + 8) x = origin.x + 8;
    if (!g_overlayPainted || x != g_overlayX || y != g_overlayY)
    {
        g_overlayX = x;
        g_overlayY = y;
        SetWindowPos(g_overlay, HWND_TOPMOST, x, y, kHudWidth, kHudHeight,
            SWP_NOACTIVATE | SWP_SHOWWINDOW);
        OverlayPaint(g_overlay);
        g_overlayPainted = true;
    }
}

static void CreateOverlay()
{
    if (g_overlay) return;
    WNDCLASSEXW cls = {};
    cls.cbSize = sizeof(cls);
    cls.hInstance = g_module;
    cls.lpfnWndProc = OverlayProc;
    cls.lpszClassName = L"RS.Features.HudOverlay";
    cls.hCursor = LoadCursorW(nullptr, IDC_ARROW);
    RegisterClassExW(&cls);
    g_overlay = CreateWindowExW(WS_EX_TOOLWINDOW | WS_EX_TOPMOST | WS_EX_NOACTIVATE | WS_EX_LAYERED,
        cls.lpszClassName, L"", WS_POPUP, 0, 0, kHudWidth, kHudHeight, nullptr, nullptr, g_module, nullptr);
    if (g_overlay)
    {
        ShowWindow(g_overlay, SW_SHOWNOACTIVATE);
        g_overlayPainted = false;
        LogF(L"hud overlay created");
    }
}

static LRESULT CALLBACK ControllerProc(HWND window, UINT message, WPARAM wParam, LPARAM lParam)
{
    if (message == WM_TIMER) return 0;
    return DefWindowProcW(window, message, wParam, lParam);
}

static unsigned __stdcall ControllerThread(void*)
{
    g_controllerThreadId = GetCurrentThreadId();
    g_dispatchMessage = RegisterWindowMessageW(L"RS.ClientFeatures.Dispatch");
    WNDCLASSEXW cls = {};
    cls.cbSize = sizeof(cls);
    cls.hInstance = g_module;
    cls.lpfnWndProc = ControllerProc;
    cls.lpszClassName = L"RS.ClientFeatures.Controller";
    RegisterClassExW(&cls);
    HWND window = CreateWindowExW(0, cls.lpszClassName, L"", 0, 0, 0, 0, 0, HWND_MESSAGE, nullptr, g_module, nullptr);
    if (window) SetTimer(window, 1, 200, nullptr);
    unsigned lastAttempt = 0;
    unsigned lastOverlay = 0;
    unsigned lastNativeSync = 0;
    while (true)
    {
        MSG message;
        while (PeekMessageW(&message, nullptr, 0, 0, PM_REMOVE))
        {
            TranslateMessage(&message);
            DispatchMessageW(&message);
        }
        DWORD now = GetTickCount();
        if (g_gameWindow && g_getMessageHook && now - lastNativeSync >= 50)
        {
            lastNativeSync = now;
            BOOL posted = PostMessageW(g_gameWindow, g_dispatchMessage, kDispatchSyncHudBar, 0);
            static unsigned diagnosticPosts = 0;
            if (diagnosticPosts < 4)
            {
                ++diagnosticPosts;
                LogF(L"native sync posted=%d message=%u hook=%p", posted, g_dispatchMessage, g_getMessageHook);
            }
        }
        if (now - lastOverlay >= 200)
        {
            lastOverlay = now;
            if (g_gameWindow && g_getMessageHook)
            {
                RECT client = {};
                if (GetClientRect(g_gameWindow, &client))
                {
                    int width = client.right - client.left;
                    int height = client.bottom - client.top;
                    if (width > 0 && height > 0 && (width != g_clientWidth || height != g_clientHeight))
                    {
                        g_clientWidth = width;
                        g_clientHeight = height;
                        g_clientChangedAt = now ? now : 1;
                        LogF(L"client resized %dx%d", width, height);
                    }
                    else if (g_clientChangedAt && now - g_clientChangedAt >= 600)
                    {
                        g_clientChangedAt = 0;
                        PostMessageW(g_gameWindow, g_dispatchMessage, kDispatchReopenPanels, 0);
                    }
                }
            }
        }
        if (!g_getMessageHook)
        {
            DWORD now = GetTickCount();
            if (now - lastAttempt >= 500)
            {
                lastAttempt = now;
                InstallHooks();
            }
        }
        Sleep(50);
    }
    return 0;
}

static bool MatchesModuleFile(const wchar_t* path, const char* expected)
{
    HANDLE file = CreateFileW(path, GENERIC_READ, FILE_SHARE_READ, nullptr, OPEN_EXISTING, FILE_ATTRIBUTE_NORMAL, nullptr);
    if (file == INVALID_HANDLE_VALUE) return false;
    BCRYPT_ALG_HANDLE algorithm = nullptr;
    BCRYPT_HASH_HANDLE hash = nullptr;
    unsigned char digest[32] = {};
    bool ok = BCryptOpenAlgorithmProvider(&algorithm, BCRYPT_SHA256_ALGORITHM, nullptr, 0) >= 0;
    if (ok) ok = BCryptCreateHash(algorithm, &hash, nullptr, 0, nullptr, 0, 0) >= 0;
    unsigned char buffer[32768];
    DWORD count = 0;
    while (ok)
    {
        if (!ReadFile(file, buffer, sizeof(buffer), &count, nullptr)) { ok = false; break; }
        if (!count) break;
        ok = BCryptHashData(hash, buffer, count, 0) >= 0;
    }
    if (ok) ok = BCryptFinishHash(hash, digest, sizeof(digest), 0) >= 0;
    if (hash) BCryptDestroyHash(hash);
    if (algorithm) BCryptCloseAlgorithmProvider(algorithm, 0);
    CloseHandle(file);
    char actual[65] = {};
    for (int i = 0; i < 32; ++i) sprintf_s(actual + i * 2, 3, "%02X", digest[i]);
    return ok && strcmp(actual, expected) == 0;
}

static unsigned __stdcall InitThread(void*)
{
    wchar_t modulePath[MAX_PATH];
    DWORD length = GetModuleFileNameW(g_module, modulePath, _countof(modulePath));
    if (!length || length >= _countof(modulePath)) return 0;
    wchar_t* slash = wcsrchr(modulePath, L'\\');
    if (slash) *slash = 0;
    swprintf_s(g_rootDir, L"%s", modulePath);
    _snwprintf_s(g_featureDir, _countof(g_featureDir), _TRUNCATE, L"%s\\RSFeatures", g_rootDir);
    CreateDirectoryW(g_featureDir, nullptr);
    _snwprintf_s(g_logPath, _countof(g_logPath), _TRUNCATE, L"%s\\rs-features.log", g_featureDir);
    LogF(L"RS features starting, root=%s", g_rootDir);

    wchar_t executable[MAX_PATH] = {}, host[MAX_PATH] = {};
    if (!GetModuleFileNameW(nullptr, executable, _countof(executable)) ||
        !MatchesModuleFile(executable, "26C0E1DB8A0F9BE569C116AD4BEC6419B075126C9DC68DF0BD17DD5185AF037F"))
    {
        LogF(L"unsupported ARAD.exe identity; feature hooks disabled");
        return 0;
    }
    _snwprintf_s(host, _countof(host), _TRUNCATE, L"%s\\95JP.dll", g_rootDir);
    if (!MatchesModuleFile(host, "8186FA30479B45E9BDD7D9FF7D56D7B63FFCDE9655C1EC521F6004C9AB5D590D"))
    {
        LogF(L"unsupported 95JP.dll identity; feature hooks disabled");
        return 0;
    }
    PatchImports();

    for (int i = 0; i < 600; ++i)
    {
        if (BindGameNative()) break;
        Sleep(100);
    }
    if (!g_apiReady)
    {
        LogF(L"95JP GameNative API not available");
        return 0;
    }
    LogF(L"GameNative API bound");
    for (int i = 0; i < 600; ++i)
    {
        uintptr_t handler = *(uintptr_t*)Jp(0x5E4298);
        uintptr_t allocator = *(uintptr_t*)Jp(0x5E4280);
        if (handler == Jp(kJpClassHandler) && allocator) break;
        Sleep(100);
    }
    if (*(uintptr_t*)Jp(0x5E4298) != Jp(kJpClassHandler))
    {
        LogF(L"host plugin window class not initialized");
        return 0;
    }
    if (!CopyClass(g_keyboard, (void*)&KeyboardEventHandler) ||
        !CopyClass(g_stats, (void*)&StatsEventHandler) ||
        !CopyClass(g_activity, (void*)&ActivityEventHandler) ||
        !CopyClass(g_hudBar, (void*)&HudBarEventHandler))
    {
        LogF(L"class copy failed");
        return 0;
    }
    MountPanel(g_keyboard);
    MountPanel(g_stats);
    MountPanel(g_activity);
    // HudBar.xui 已写入 Script.pvf（ui/hud/rsfeatures_hudbar.xui），由宿主直接从 PVF 加载。
    if (!ReservePanels() || !RegisterFactory())
    {
        LogF(L"window id reservation or factory registration failed");
        return 0;
    }
    // 入口条改为原生 HUD 同排的三枚小图标窗口（HudBar.xui 无边框、无标题栏），
    // 由探针控件 5099 确认原生 HUD 存在后显示，不再在选角界面出现。
    LoadKeyboardConfig();
    WriteAutoFireConfig();
    LoadAutoFirePlugin();
    g_statsState.sort = 2;
    InstallHooks();
    _beginthreadex(nullptr, 0, ControllerThread, nullptr, 0, nullptr);
    _beginthreadex(nullptr, 0, QueryThread, nullptr, 0, nullptr);
    if (!g_hostAutoFire && !g_repeatThreadStarted)
    {
        g_repeatThreadStarted = true;
        _beginthreadex(nullptr, 0, RepeatThread, nullptr, 0, nullptr);
    }
    LogF(L"RS features ready, keyboard=%d stats=%d activity=%d autofire=%d", g_keyboard.id, g_stats.id,
        g_activity.id, g_hostAutoFire ? 1 : 0);
    return 0;
}

} // namespace rsfeatures

extern "C" void RSFeaturesStartAsync()
{
    GetModuleHandleExW(GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS | GET_MODULE_HANDLE_EX_FLAG_UNCHANGED_REFCOUNT,
        (LPCWSTR)&RSFeaturesStartAsync, &rsfeatures::g_module);
    if (!rsfeatures::g_module) return;
    InitializeCriticalSection(&rsfeatures::g_endpointLock);
    InitializeCriticalSection(&rsfeatures::g_captureLock);
    InitializeCriticalSection(&rsfeatures::g_queueLock);
    InitializeCriticalSection(&rsfeatures::g_resultLock);
    rsfeatures::g_queueEvent = CreateEventW(nullptr, FALSE, FALSE, nullptr);
    uintptr_t thread = _beginthreadex(nullptr, 0, rsfeatures::InitThread, nullptr, 0, nullptr);
    if (thread) CloseHandle((HANDLE)thread);
}
