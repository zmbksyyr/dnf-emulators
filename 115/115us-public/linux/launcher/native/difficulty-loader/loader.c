#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <stdint.h>
#include <wchar.h>

// Forward every system export. No game code is patched by the loader.
static HMODULE self_module;
static HMODULE original;
static INIT_ONCE original_once = INIT_ONCE_STATIC_INIT;

static BOOL CALLBACK open_original(PINIT_ONCE once, PVOID arg, PVOID *context) {
    (void)once; (void)arg; (void)context;
    wchar_t path[32768];
    UINT n = GetSystemDirectoryW(path, 32768);
    if (!n || n + 13 >= 32768) return FALSE;
    wcscat(path, L"\\dinput8.dll");
    original = LoadLibraryW(path);
    return original != NULL;
}

static FARPROC system_export(const char *name) {
    if (!InitOnceExecuteOnce(&original_once, open_original, NULL, NULL)) return NULL;
    return GetProcAddress(original, name);
}

static DWORD WINAPI load_difficulty(LPVOID ignored) {
    (void)ignored;
    wchar_t path[32768];
    DWORD n = GetModuleFileNameW(self_module, path, 32768);
    if (!n || n >= 32768) return 0;
    wchar_t *slash = wcsrchr(path, L'\\');
    if (!slash) return 0;
    *slash = 0;
    const wchar_t *suffix = L"\\.115us-gmtool\\115us-difficulty.dll";
    if (wcslen(path) + wcslen(suffix) >= 32768) return 0;
    wcscat(path, suffix);
    LoadLibraryW(path);
    return 0;
}

BOOL WINAPI DllMain(HINSTANCE module, DWORD reason, LPVOID reserved) {
    (void)reserved;
    if (reason == DLL_PROCESS_ATTACH) {
        self_module = module;
        DisableThreadLibraryCalls(module);
        // LoadLibrary executes on a worker after DllMain releases the loader lock.
        HANDLE thread = CreateThread(NULL, 0, load_difficulty, NULL, 0, NULL);
        if (thread) CloseHandle(thread);
    }
    return TRUE;
}

HRESULT WINAPI DirectInput8Create(HINSTANCE instance, DWORD version, const GUID *iid, void **out, void *outer) {
    typedef HRESULT (WINAPI *Fn)(HINSTANCE, DWORD, const GUID *, void **, void *);
    Fn fn = (Fn)system_export("DirectInput8Create");
    return fn ? fn(instance, version, iid, out, outer) : E_FAIL;
}
HRESULT WINAPI DllCanUnloadNow(void) {
    typedef HRESULT (WINAPI *Fn)(void);
    Fn fn = (Fn)system_export("DllCanUnloadNow");
    return fn ? fn() : S_FALSE;
}
HRESULT WINAPI DllGetClassObject(const GUID *clsid, const GUID *iid, void **out) {
    typedef HRESULT (WINAPI *Fn)(const GUID *, const GUID *, void **);
    Fn fn = (Fn)system_export("DllGetClassObject");
    return fn ? fn(clsid, iid, out) : E_FAIL;
}
HRESULT WINAPI DllRegisterServer(void) {
    typedef HRESULT (WINAPI *Fn)(void);
    Fn fn = (Fn)system_export("DllRegisterServer");
    return fn ? fn() : E_FAIL;
}
HRESULT WINAPI DllUnregisterServer(void) {
    typedef HRESULT (WINAPI *Fn)(void);
    Fn fn = (Fn)system_export("DllUnregisterServer");
    return fn ? fn() : E_FAIL;
}
const void * WINAPI GetdfDIJoystick(void) {
    typedef const void * (WINAPI *Fn)(void);
    Fn fn = (Fn)system_export("GetdfDIJoystick");
    return fn ? fn() : NULL;
}
