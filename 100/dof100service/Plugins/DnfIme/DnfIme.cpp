// DnfIme.dll：让台湾等 TSF 输入法能在 100 级客户端里打字。
// 只读写客户端自己的输入法状态变量，并在消息前后补一次客户端已有的“关闭候选”处理；不改任何代码段。
// 地址对应 DNF.exe SHA-256 F8AAF5D9…；特征对不上时什么也不做。
#include <windows.h>
#include <imm.h>
#include <cstdarg>
#include <cstdint>
#include <cstdio>
#include <cstring>

namespace {
constexpr uint32_t kImeObject = 0xA0C6BA0;     // +0x60/+0x68 候选列表首尾，+0x82 代码页
constexpr uint32_t kGameWindow = 0xA8697B0;    // 客户端登记输入法的窗口
constexpr uint32_t kJustEnded = 0xA8697C4;     // 上次组字刚结束；为 1 时 STARTCOMPOSITION 会清空待取文字
constexpr uint32_t kPendingText = 0xA87A7E0;   // 等编辑框下一帧取走的文字
constexpr uint32_t kEditAccepts = 0xA8697C6;   // 当前有可输入中文的编辑框；为 0 时客户端取消组字
constexpr uint32_t kImeNotify = 0x514A960;
constexpr uint32_t kImeDispatch = 0x514AE10;
constexpr uint32_t kGetCodePage = 0x514B240;
constexpr uint32_t kFocusId = 0xA0C6B4C;       // 当前输入框的控件编号
constexpr uint32_t kHoverControl = 0xA666C98;  // 鼠标最近经过的控件（弱引用：对象、计数块）
constexpr uint32_t kWindowManager = 0xA2710F8; // 指针；+0x60 是主界面控件
constexpr uint32_t kUiWidth = 0xA0CBEB8;       // 界面坐标系的宽、高
constexpr uint32_t kUiHeight = 0xA0CBEBC;
constexpr uint32_t kMultiLineProcess = 0x51737B0;
constexpr uint32_t kSingleLineProcess = 0x50F8420;
constexpr uint32_t kDerivedSingleProcess = 0x3875620; // 单行框的派生类，光标字段相同
constexpr int kLineHeight = 16;                // 界面坐标系里的行高
constexpr uint64_t kEditGraceMs = 250;
constexpr uint64_t kCommitMs = 250;

const uint8_t kNotifySig[] = {0x40,0x53,0x57,0x41,0x56,0x41,0x57,0x48,0x81,0xEC,0x68,0x02,0x00,0x00};
const uint8_t kDispatchSig[] = {0x48,0x89,0x5C,0x24,0x08,0x48,0x89,0x74,0x24,0x10,0x57,0x48,0x83,0xEC,0x20,0x80,0x79,0x08,0x00};
const uint8_t kCodePageSig[] = {0x0F,0xB7,0x05,0xDB,0xB9,0xF7,0x04,0xC3};

using NotifyFn = int64_t(__fastcall*)(void*, HWND, int64_t, int64_t);

HMODULE g_module;
uint8_t* g_base;
WNDPROC g_original;
HANDLE g_log = INVALID_HANDLE_VALUE;
bool g_composing;
uint64_t g_editSeen;
uint64_t g_committed;
uint32_t g_loggedFocus = 0xFFFFFFFF;
bool g_loggedFound;
LONG g_lines;

template <class T> T& At(uint32_t rva) { return *reinterpret_cast<T*>(g_base + rva); }

void Log(const char* format, ...) {
    if (g_log == INVALID_HANDLE_VALUE || InterlockedIncrement(&g_lines) > 2000) return;
    char text[400];
    SYSTEMTIME t; GetLocalTime(&t);
    int n = sprintf_s(text, "%02u:%02u:%02u.%03u ", t.wHour, t.wMinute, t.wSecond, t.wMilliseconds);
    va_list args; va_start(args, format);
    int m = _vsnprintf_s(text + n, sizeof(text) - n - 2, _TRUNCATE, format, args);
    va_end(args);
    n = m < 0 ? (int)strlen(text) : n + m;
    text[n++] = '\r'; text[n++] = '\n';
    DWORD written; WriteFile(g_log, text, n, &written, nullptr);
}

bool HasCandidates() {
    return At<void*>(kImeObject + 0x60) != At<void*>(kImeObject + 0x68);
}
void ClearCandidates(HWND window, const char* why) {
    if (!HasCandidates()) return;
    reinterpret_cast<NotifyFn>(g_base + kImeNotify)(g_base + kImeObject, window, IMN_CLOSECANDIDATE, 0);
    Log("stale candidates cleared (%s)", why);
}

// 控件：+0 虚表，+0xA4/+0xA8 坐标，+0xB0/+0xB8 父控件弱引用，+0xC8/+0xD0 子控件链表，+0x160 编号。
template <class T> T Field(const uint8_t* control, uint32_t offset) { return *reinterpret_cast<const T*>(control + offset); }

uint8_t* RootOf(uint8_t* control) {
    for (int i = 0; control && i < 64; ++i) {
        uint8_t* parent = Field<uint8_t*>(control, 0xB0);
        const uint8_t* counter = Field<uint8_t*>(control, 0xB8);
        if (!parent || !counter || Field<int>(counter, 8) <= 0) break;
        control = parent;
    }
    return control;
}
uint8_t* FindControl(uint8_t* control, uint32_t id, int depth, int& budget) {
    if (!control || depth > 64 || --budget < 0) return nullptr;
    if (Field<uint32_t>(control, 0x160) == id) return control;
    uint8_t* head = Field<uint8_t*>(control, 0xC8);
    uint64_t left = Field<uint64_t>(control, 0xD0);
    if (!head) return nullptr;
    for (uint8_t* node = Field<uint8_t*>(head, 0); node && node != head && left; node = Field<uint8_t*>(node, 0), --left)
        if (uint8_t* found = FindControl(Field<uint8_t*>(node, 0x10), id, depth + 1, budget)) return found;
    return nullptr;
}
// 当前输入框的光标，换算成窗口客户区坐标。界面树只在窗口线程上变动，这里也只在窗口线程调用。
bool CaretPosition(HWND window, POINT& caret, int& lineHeight) {
    __try {
        const uint32_t id = At<uint32_t>(kFocusId);
        const int uiWidth = At<int>(kUiWidth), uiHeight = At<int>(kUiHeight);
        if (id == 0xFFFFFFFF || uiWidth <= 0 || uiHeight <= 0) return false;
        uint8_t* edit = nullptr;
        int budget = 60000;
        const uint8_t* counter = At<uint8_t*>(kHoverControl + 8);
        if (counter && Field<int>(counter, 8) > 0) edit = FindControl(RootOf(At<uint8_t*>(kHoverControl)), id, 0, budget);
        if (!edit) {
            const uint8_t* manager = At<uint8_t*>(kWindowManager);
            budget = 60000;
            if (manager) edit = FindControl(RootOf(Field<uint8_t*>(manager, 0x60)), id, 0, budget);
        }
        if (!edit) return false;
        const uint8_t* process = Field<uint8_t*>(Field<uint8_t*>(edit, 0), 0x40);
        int x = Field<int>(edit, 0xA4), y = Field<int>(edit, 0xA8), cx = -1, cy = -1;
        if (process == g_base + kMultiLineProcess) { cx = Field<int>(edit, 1304); cy = Field<int>(edit, 1308); }
        else if (process == g_base + kSingleLineProcess || process == g_base + kDerivedSingleProcess) { cx = Field<int>(edit, 1120); cy = Field<int>(edit, 1124); }
        // 还没画过光标时用输入框自己的位置。
        if (cx >= 0 && cx <= uiWidth && cy > 0 && cy <= uiHeight) { x = cx; y = cy; }
        RECT client;
        if (x < 0 || y < 0 || x > uiWidth || y > uiHeight || !GetClientRect(window, &client) || client.bottom <= 0) return false;
        caret.x = MulDiv(x, client.right, uiWidth);
        caret.y = MulDiv(y, client.bottom, uiHeight);
        lineHeight = MulDiv(kLineHeight, client.bottom, uiHeight);
        return true;
    } __except (EXCEPTION_EXECUTE_HANDLER) { return false; }
}
// 客户端每次组字都把输入法窗口挪到 (-1000,-1000)，自带窗口的输入法会被挤到屏幕左上角；挪回光标处。
void PlaceImeWindow(HWND window) {
    POINT caret; int height;
    const bool found = CaretPosition(window, caret, height);
    const uint32_t id = At<uint32_t>(kFocusId);
    if (id != g_loggedFocus || found != g_loggedFound) {
        g_loggedFocus = id; g_loggedFound = found;
        if (found) Log("ime window follows edit %X at %ld,%ld", id, caret.x, caret.y);
        else Log("edit %X not located; ime window left alone", id);
    }
    if (!found) return;
    const HIMC context = ImmGetContext(window);
    if (!context) return;
    COMPOSITIONFORM composition = {};
    composition.dwStyle = CFS_POINT;
    composition.ptCurrentPos = caret;
    ImmSetCompositionWindow(context, &composition);
    CANDIDATEFORM candidate = {};
    candidate.dwStyle = CFS_EXCLUDE;
    candidate.ptCurrentPos = caret;
    candidate.rcArea = {caret.x, caret.y, caret.x + 1, caret.y + height};
    ImmSetCandidateWindow(context, &candidate);
    ImmReleaseContext(window, context);
}
// 新式输入法直接问光标在屏幕哪里。
bool AnswerCharPosition(HWND window, IMECHARPOSITION* position) {
    POINT caret; int height; RECT client;
    if (!position || position->dwSize < sizeof(IMECHARPOSITION) || !CaretPosition(window, caret, height)) return false;
    GetClientRect(window, &client);
    MapWindowPoints(window, nullptr, &caret, 1);
    MapWindowPoints(window, nullptr, reinterpret_cast<POINT*>(&client), 2);
    position->pt = caret;
    position->cLineHeight = height;
    position->rcDocument = client;
    return true;
}
// 部分编辑框带代码页名单，繁体输入法报 950 会被整框拒收；改报国服输入法的 936。
void FixCodePage() {
    WORD& page = At<WORD>(kImeObject + 0x82);
    if (page != 950) return;
    page = 936;
    Log("code page 950 -> 936");
}

LRESULT CALLBACK ImeProc(HWND window, UINT message, WPARAM wParam, LPARAM lParam) {
    if (message == WM_IME_REQUEST && wParam == IMR_QUERYCHARPOSITION &&
        AnswerCharPosition(window, reinterpret_cast<IMECHARPOSITION*>(lParam))) return TRUE;
    const uint64_t now = GetTickCount64();
    if (At<uint8_t>(kEditAccepts)) g_editSeen = now;

    const bool composition = message == WM_IME_COMPOSITION && (lParam & GCS_COMPSTR);
    const bool candidates = message == WM_IME_NOTIFY && (wParam == IMN_OPENCANDIDATE || wParam == IMN_CHANGECANDIDATE);
    if (message == WM_IME_STARTCOMPOSITION) {
        g_composing = true;
        // 连续打字时上一个字还没被编辑框取走，不能被新的组字清掉。
        if (g_committed && now - g_committed <= kCommitMs && At<uint8_t>(kJustEnded) && At<wchar_t>(kPendingText)) {
            At<uint8_t>(kJustEnded) = 0;
            Log("pending commit kept across next composition");
        }
    }
    // 其他编辑框复位会把标志短暂清零，此时来的组字消息会被客户端取消。
    if ((composition || candidates) && !At<uint8_t>(kEditAccepts) && g_editSeen && now - g_editSeen <= kEditGraceMs) {
        At<uint8_t>(kEditAccepts) = 1;
        Log("composition kept: edit flag was briefly off");
    }
    // 候选没关闭时客户端会吞掉回车；已经不在组字就先收掉。
    if (message == WM_CHAR && wParam == VK_RETURN && !g_composing) ClearCandidates(window, "enter");

    const LRESULT result = CallWindowProcW(g_original, window, message, wParam, lParam);

    if (message == WM_IME_STARTCOMPOSITION || message == WM_IME_COMPOSITION || candidates) PlaceImeWindow(window);

    switch (message) {
    case WM_INPUTLANGCHANGE:
        Log("input language %08llX", (unsigned long long)lParam);
        FixCodePage();
        break;
    case WM_IME_COMPOSITION:
        if (lParam & GCS_RESULTSTR) {
            g_committed = now;
            Log("commit");
        }
        break;
    case WM_IME_NOTIFY:
        if (wParam == IMN_OPENCANDIDATE) Log("candidates opened, listed=%d", HasCandidates() ? 1 : 0);
        break;
    case WM_IME_ENDCOMPOSITION:
        g_composing = false;
        ClearCandidates(window, "end");
        break;
    }
    return result;
}

bool Matches(uint32_t rva, const uint8_t* bytes, size_t size) {
    return memcmp(g_base + rva, bytes, size) == 0;
}
bool SupportedClient() {
    const auto* dos = reinterpret_cast<const IMAGE_DOS_HEADER*>(g_base);
    if (dos->e_magic != IMAGE_DOS_SIGNATURE) return false;
    const auto* nt = reinterpret_cast<const IMAGE_NT_HEADERS64*>(g_base + dos->e_lfanew);
    if (nt->Signature != IMAGE_NT_SIGNATURE || nt->OptionalHeader.SizeOfImage <= kPendingText) return false;
    __try {
        return Matches(kImeNotify, kNotifySig, sizeof(kNotifySig)) &&
            Matches(kImeDispatch, kDispatchSig, sizeof(kDispatchSig)) &&
            Matches(kGetCodePage, kCodePageSig, sizeof(kCodePageSig));
    } __except (EXCEPTION_EXECUTE_HANDLER) { return false; }
}
bool Install() {
    const HWND window = At<HWND>(kGameWindow);
    DWORD pid = 0;
    if (!window || !GetWindowThreadProcessId(window, &pid) || pid != GetCurrentProcessId()) return false;
    // 先记下原过程再替换，避免替换瞬间来的消息找不到它。
    g_original = reinterpret_cast<WNDPROC>(GetWindowLongPtrW(window, GWLP_WNDPROC));
    if (!g_original || !SetWindowLongPtrW(window, GWLP_WNDPROC, reinterpret_cast<LONG_PTR>(&ImeProc))) return false;
    FixCodePage();
    Log("installed hwnd=%p layout=%p codepage=%u", window,
        GetKeyboardLayout(GetWindowThreadProcessId(window, nullptr)), At<WORD>(kImeObject + 0x82));
    return true;
}

DWORD WINAPI Boot(void*) {
    wchar_t dir[MAX_PATH * 2] = {}, path[MAX_PATH * 2 + 40];
    GetModuleFileNameW(g_module, dir, MAX_PATH * 2 - 1);
    if (wchar_t* slash = wcsrchr(dir, L'\\')) *slash = 0;
    swprintf_s(path, L"%ls\\dnfime.log", dir);
    g_log = CreateFileW(path, FILE_APPEND_DATA, FILE_SHARE_READ | FILE_SHARE_WRITE | FILE_SHARE_DELETE,
        nullptr, CREATE_ALWAYS, FILE_ATTRIBUTE_NORMAL, nullptr);
    Log("ready pid=%lu", (unsigned long)GetCurrentProcessId());
    if (!SupportedClient()) { Log("unsupported DNF.exe build; plugin idle"); return 0; }
    for (int i = 0; i < 600; ++i) {
        if (Install()) return 0;
        Sleep(200);
    }
    Log("game window not found; plugin idle");
    return 0;
}

void Start(uint8_t* base) {
    g_base = base;
    HMODULE pinned;
    GetModuleHandleExW(GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS | GET_MODULE_HANDLE_EX_FLAG_PIN,
        reinterpret_cast<LPCWSTR>(&Start), &pinned);
    if (HANDLE thread = CreateThread(nullptr, 0, Boot, nullptr, 0, nullptr)) CloseHandle(thread);
}
bool HostIsDnf() {
    wchar_t exe[MAX_PATH * 2] = {};
    GetModuleFileNameW(nullptr, exe, MAX_PATH * 2 - 1);
    const wchar_t* name = wcsrchr(exe, L'\\');
    return _wcsicmp(name ? name + 1 : exe, L"DNF.exe") == 0;
}
}

// 启动器用一次性 WH_GETMESSAGE 钩子装入本 DLL，过程本身不做事。
extern "C" __declspec(dllexport) LRESULT CALLBACK DnfDebugGetMsgHook(int code, WPARAM w, LPARAM l) {
    return CallNextHookEx(nullptr, code, w, l);
}
#ifdef DNFIME_TEST
extern "C" __declspec(dllexport) void DnfImeTestStart(uint8_t* base) { Start(base); }
#endif

BOOL WINAPI DllMain(HINSTANCE module, DWORD reason, LPVOID) {
    if (reason == DLL_PROCESS_ATTACH) {
        g_module = module;
        DisableThreadLibraryCalls(module);
        if (HostIsDnf()) Start(reinterpret_cast<uint8_t*>(GetModuleHandleW(nullptr)));
    }
    return TRUE;
}
