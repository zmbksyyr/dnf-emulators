// 用脱壳镜像里真实的客户端输入法函数回放消息，对比插件装入前后。
// 用法：ImeReplay.exe <DNF.unpacked.fixed.exe> <DnfIme_test.dll>
#include <windows.h>
#include <imm.h>
#include <cstdint>
#include <cstdio>
#include <cstring>

static uint8_t* const kBase = reinterpret_cast<uint8_t*>(0x140000000);
static wchar_t g_comp[64], g_result[64];
static int g_cancels, g_failed;
static uint8_t g_list[64];

template <class T> static T& At(uint32_t rva) { return *reinterpret_cast<T*>(kBase + rva); }
static HIMC WINAPI GetCtx(HWND) { return reinterpret_cast<HIMC>(1); }
static BOOL WINAPI FreeCtx(HWND, HIMC) { return TRUE; }
static HWND g_window;
// 客户端的设置落到真实窗口的输入法上下文，才能读回最终位置。
static BOOL WINAPI SetFormMock(HIMC, COMPOSITIONFORM* form) {
    HIMC real = ImmGetContext(g_window);
    BOOL ok = ImmSetCompositionWindow(real, form);
    ImmReleaseContext(g_window, real);
    return ok;
}
static LONG WINAPI CandList(HIMC, DWORD, void*, DWORD) { return 0; }
static BOOL WINAPI NotifyMock(HIMC, DWORD action, DWORD index, DWORD) { if (action == NI_COMPOSITIONSTR && index == CPS_CANCEL) ++g_cancels; return TRUE; }
static LONG WINAPI CompString(HIMC, DWORD index, void* buffer, DWORD size) {
    const wchar_t* s = index == GCS_RESULTSTR ? g_result : g_comp;
    LONG bytes = (LONG)wcslen(s) * 2;
    if (buffer && size) memcpy(buffer, s, min((DWORD)bytes, size));
    return bytes;
}
static void* __fastcall FillMock(void* p, int v, size_t n) { return memset(p, v, n); }
static SHORT WINAPI KeyState(int) { return 0; }

static LRESULT CALLBACK GameProc(HWND w, UINT m, WPARAM wp, LPARAM lp) {
    if (m == WM_CHAR || m == WM_IME_STARTCOMPOSITION || m == WM_IME_ENDCOMPOSITION || m == WM_IME_COMPOSITION || m == WM_IME_NOTIFY) {
        reinterpret_cast<int64_t(__fastcall*)(void*, UINT, WPARAM, LPARAM)>(kBase + 0x514AE10)(kBase + 0xA25CEB8, m, wp, lp);
        return 0;
    }
    return DefWindowProcW(w, m, wp, lp);
}
static void Jump(uint8_t* at, void* to) { at[0] = 0x48; at[1] = 0xB8; memcpy(at + 2, &to, 8); at[10] = 0xFF; at[11] = 0xE0; }
static void Reset() {
    memset(kBase + 0xA87A7E0, 0, 0x800); memset(kBase + 0xA87AFE0, 0, 0x800);
    for (uint32_t r = 0xA8697C0; r < 0xA8697C8; ++r) At<uint8_t>(r) = 0;
    At<uint8_t>(0xA8697C6) = 1; g_cancels = 0; g_comp[0] = g_result[0] = 0;
    At<void*>(0xA0C6C00) = At<void*>(0xA0C6C08) = At<void*>(0xA0C6C10) = nullptr;
}
static const wchar_t* Typed() { return &At<wchar_t>(0xA87A7E0); }
static const wchar_t* Composing() { return &At<wchar_t>(0xA87AFE0); }
static void Check(const char* name, bool ok) { printf("  %-46s %s\n", name, ok ? "OK" : "FAIL"); if (!ok) ++g_failed; }
static void StaleList() { At<void*>(0xA0C6C00) = g_list; At<void*>(0xA0C6C08) = g_list + 32; At<void*>(0xA0C6C10) = g_list + 64; }

// 仿照客户端内存布局的界面树：根 -> 面板 -> 输入框。
struct Ui { uint8_t control[3][1600]; uint64_t node[4][3]; uint64_t counter[2]; uint64_t vtable[16]; uint8_t manager[128]; };
static Ui g_ui;
static void Put(int c, uint32_t offset, uint64_t value) { memcpy(g_ui.control[c] + offset, &value, 8); }
static void PutInt(int c, uint32_t offset, int value) { memcpy(g_ui.control[c] + offset, &value, 4); }
static uint64_t Addr(void* p) { return reinterpret_cast<uint64_t>(p); }
static void BuildUi(uint32_t process) {
    g_ui = {}; g_ui.counter[1] = 1; g_ui.vtable[8] = Addr(kBase + process);
    for (int c = 0; c < 3; ++c) { Put(c, 0, Addr(g_ui.vtable)); PutInt(c, 0x160, 0x100 + c); }
    for (int c = 0; c < 2; ++c) {
        uint64_t* head = g_ui.node[c * 2]; uint64_t* child = g_ui.node[c * 2 + 1];
        head[0] = Addr(child); child[0] = Addr(head); child[2] = Addr(g_ui.control[c + 1]);
        Put(c, 0xC8, Addr(head)); Put(c, 0xD0, 1);
        Put(c + 1, 0xB0, Addr(g_ui.control[c])); Put(c + 1, 0xB8, Addr(g_ui.counter));
    }
    PutInt(2, 0xA4, 300); PutInt(2, 0xA8, 200);
    At<int>(0xA0CBEB8) = 960; At<int>(0xA0CBEBC) = 600; At<int>(0xA0C6B4C) = 0x102;
    At<uint64_t>(0xA666C98) = At<uint64_t>(0xA666CA0) = 0; At<uint64_t>(0xA2710F8) = 0;
}
static POINT ImeAt(HWND w) {
    COMPOSITIONFORM form = {}; HIMC real = ImmGetContext(w);
    ImmGetCompositionWindow(real, &form); ImmReleaseContext(w, real); return form.ptCurrentPos;
}
static bool Near(POINT p, int uiX, int uiY) {
    RECT c; GetClientRect(g_window, &c);
    return p.x == MulDiv(uiX, c.right, 960) && p.y == MulDiv(uiY, c.bottom, 600);
}
static void RunPlacement(HWND w, bool fixed) {
    auto type = [&] { Reset(); wcscpy_s(g_comp, L"a"); SendMessageW(w, WM_IME_STARTCOMPOSITION, 0, 0); SendMessageW(w, WM_IME_COMPOSITION, 0, GCS_COMPSTR); return ImeAt(w); };
    BuildUi(0x50F8420); PutInt(2, 1120, 344); PutInt(2, 1124, 201);
    At<uint64_t>(0xA666C98) = Addr(g_ui.control[1]); At<uint64_t>(0xA666CA0) = Addr(g_ui.counter);
    POINT p = type();
    if (!fixed) { Check("ime window thrown off screen (bug)", p.x == -1000 && p.y == -1000); return; }
    Check("single-line: ime window at caret", Near(p, 344, 201));
    CANDIDATEFORM cand = {}; HIMC real = ImmGetContext(w); ImmGetCandidateWindow(real, 0, &cand); ImmReleaseContext(w, real);
    Check("candidate window at caret", cand.dwStyle == CFS_EXCLUDE && Near(cand.ptCurrentPos, 344, 201) && cand.rcArea.bottom > cand.rcArea.top);
    IMECHARPOSITION q = {sizeof(q)}; LRESULT answered = SendMessageW(w, WM_IME_REQUEST, IMR_QUERYCHARPOSITION, (LPARAM)&q);
    POINT back = q.pt; ScreenToClient(w, &back);
    Check("caret query answered in screen coordinates", answered && Near(back, 344, 201) && q.cLineHeight > 0);
    BuildUi(0x51737B0); PutInt(2, 1304, 500); PutInt(2, 1308, 410); PutInt(2, 1120, 7); PutInt(2, 1124, 9);
    void* manager = g_ui.manager; *reinterpret_cast<uint64_t*>(g_ui.manager + 0x60) = Addr(g_ui.control[0]); At<void*>(0xA2710F8) = manager;
    Check("multi-line, found from main window", Near(type(), 500, 410));
    BuildUi(0x50F8420); At<uint64_t>(0xA666C98) = Addr(g_ui.control[0]); At<uint64_t>(0xA666CA0) = Addr(g_ui.counter);
    Check("caret not drawn yet: uses edit box", Near(type(), 300, 200));
    At<int>(0xA0C6B4C) = 0x999; p = type();
    Check("unknown edit box: client behaviour kept", p.x == -1000 && p.y == -1000);
    BuildUi(0x50F8420); At<uint64_t>(0xA666C98) = 0x1234; At<uint64_t>(0xA666CA0) = Addr(g_ui.counter); p = type();
    Check("bad pointer does not crash", p.x == -1000 && !wcscmp(Composing(), L"a"));
    Put(2, 0xC8, Addr(g_ui.node[0])); Put(2, 0xD0, 1ull << 60); At<int>(0xA0C6B4C) = 0x999;
    At<uint64_t>(0xA666C98) = Addr(g_ui.control[0]); type();
    Check("looped tree does not hang", true);
    BuildUi(0x50F8420);
}

static void Run(HWND w, bool fixed) {
    printf(fixed ? "with plugin\n" : "original client\n");
    Reset(); wcscpy_s(g_result, L"臺灣");
    SendMessageW(w, WM_IME_STARTCOMPOSITION, 0, 0);
    SendMessageW(w, WM_IME_COMPOSITION, 0, GCS_RESULTSTR);
    Check("commit reaches buffer", !wcscmp(Typed(), L"臺灣"));
    SendMessageW(w, WM_IME_ENDCOMPOSITION, 0, 0);
    Check("commit survives end", !wcscmp(Typed(), L"臺灣"));
    SendMessageW(w, WM_IME_STARTCOMPOSITION, 0, 0);
    Check(fixed ? "fast typing keeps previous commit" : "fast typing wipes previous commit (bug)", !wcscmp(Typed(), fixed ? L"臺灣" : L""));

    Reset(); wcscpy_s(g_comp, L"abc");
    SendMessageW(w, WM_IME_STARTCOMPOSITION, 0, 0);
    SendMessageW(w, WM_IME_COMPOSITION, 0, GCS_COMPSTR);
    Check("composition shown", !wcscmp(Composing(), L"abc") && !g_cancels);
    g_comp[0] = 0; wcscpy_s(g_result, L"字");
    SendMessageW(w, WM_IME_COMPOSITION, 0, GCS_RESULTSTR);
    SendMessageW(w, WM_IME_ENDCOMPOSITION, 0, 0);
    Check("multi-frame commit once", !wcscmp(Typed(), L"字"));

    Reset(); wcscpy_s(g_comp, L"abc");
    SendMessageW(w, WM_NULL, 0, 0);
    At<uint8_t>(0xA8697C6) = 0;
    SendMessageW(w, WM_IME_COMPOSITION, 0, GCS_COMPSTR);
    Check(fixed ? "brief flag drop keeps composition" : "brief flag drop cancels (bug)", fixed ? !g_cancels && !wcscmp(Composing(), L"abc") : g_cancels == 1);

    Reset(); SendMessageW(w, WM_NULL, 0, 0); At<uint8_t>(0xA8697C6) = 0; Sleep(400);
    SendMessageW(w, WM_IME_COMPOSITION, 0, GCS_COMPSTR);
    Check("no edit box / password still cancels", g_cancels == 1);

    Reset(); StaleList();
    SendMessageW(w, WM_CHAR, VK_RETURN, 0);
    Check(fixed ? "enter works with stale candidates" : "enter swallowed by stale candidates (bug)", At<uint8_t>(0xA8697C0) == (fixed ? 1 : 0));

    Reset(); SendMessageW(w, WM_IME_STARTCOMPOSITION, 0, 0); StaleList();
    SendMessageW(w, WM_CHAR, VK_RETURN, 0);
    Check("enter while choosing is not sent to chat", At<uint8_t>(0xA8697C0) == 0);
    SendMessageW(w, WM_IME_ENDCOMPOSITION, 0, 0);
    if (fixed) Check("candidates closed at end", At<void*>(0xA0C6C00) == At<void*>(0xA0C6C08));

    Reset(); for (const wchar_t* p = L"ab1"; *p; ++p) SendMessageW(w, WM_CHAR, *p, 0);
    Check("plain typing unchanged", !wcscmp(Typed(), L"ab1"));

    auto page = reinterpret_cast<int(__fastcall*)()>(kBase + 0x514B240);
    if (!fixed) At<WORD>(0xA0C6C22) = 950;
    Check(fixed ? "code page reported as 936" : "code page reported as 950", (page() & 0xFFFF) == (fixed ? 936 : 950));
    if (fixed) {
        At<WORD>(0xA0C6C22) = 950; SendMessageW(w, WM_INPUTLANGCHANGE, 136, 0x04040404);
        Check("code page fixed after switching IME", (page() & 0xFFFF) == 936);
        At<WORD>(0xA0C6C22) = 932; SendMessageW(w, WM_INPUTLANGCHANGE, 128, 0x04110411);
        Check("other code pages untouched", (page() & 0xFFFF) == 932);
    }
}

int wmain(int argc, wchar_t** argv) {
    if (argc < 3) return 2;
    uint8_t* front = kBase - 0x50000;
    if (VirtualAlloc(front, 0x50000 + 0xD451000, MEM_RESERVE | MEM_COMMIT, PAGE_EXECUTE_READWRITE) != front) { printf("map failed %lu\n", GetLastError()); return 2; }
    HANDLE f = CreateFileW(argv[1], GENERIC_READ, FILE_SHARE_READ, nullptr, OPEN_EXISTING, 0, nullptr);
    DWORD got = 0;
    if (f == INVALID_HANDLE_VALUE || !ReadFile(f, kBase, 0xD451000, &got, nullptr)) { printf("read failed\n"); return 2; }
    CloseHandle(f);
    Jump(front, (void*)&NotifyMock); Jump(front + 0x10, (void*)&FillMock);
    At<void*>(119000200) = (void*)&KeyState;  At<void*>(119000480) = (void*)&DefWindowProcW;
    At<void*>(118997808) = (void*)&GetCtx;    At<void*>(118997800) = (void*)&FreeCtx;
    At<void*>(118997792) = (void*)&CompString; At<void*>(118997784) = (void*)&CandList;
    At<void*>(118997752) = (void*)&NotifyMock;    At<void*>(118997744) = (void*)&SetFormMock;
    WNDCLASSW c = {}; c.lpfnWndProc = GameProc; c.hInstance = GetModuleHandleW(nullptr); c.lpszClassName = L"ImeReplay";
    RegisterClassW(&c);
    HWND w = CreateWindowW(c.lpszClassName, L"", WS_OVERLAPPEDWINDOW, 0, 0, 100, 100, nullptr, nullptr, c.hInstance, nullptr);
    g_window = w; SetWindowPos(w, nullptr, 0, 0, 800, 520, SWP_NOZORDER | SWP_NOACTIVATE);
    At<HWND>(0xA8697B0) = w; At<uint8_t>(0xA25CEC0) = 1;
    Run(w, false); RunPlacement(w, false);
    HMODULE dll = LoadLibraryW(argv[2]);
    auto start = dll ? reinterpret_cast<void(*)(uint8_t*)>(GetProcAddress(dll, "DnfImeTestStart")) : nullptr;
    if (!start) { printf("plugin load failed %lu\n", GetLastError()); return 2; }
    start(kBase);
    for (int i = 0; i < 50 && GetWindowLongPtrW(w, GWLP_WNDPROC) == (LONG_PTR)GameProc; ++i) { Sleep(100); MSG m; while (PeekMessageW(&m, nullptr, 0, 0, PM_REMOVE)) DispatchMessageW(&m); }
    Sleep(100);
    Run(w, true); RunPlacement(w, true);
    printf("%s\n", g_failed ? "FAILED" : "ALL PASS");
    return g_failed ? 1 : 0;
}
