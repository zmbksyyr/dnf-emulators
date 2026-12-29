#include <windows.h>
#include <string.h>

/*
 * Route B proxy DLL for the local DNF client working copy.
 * GLauncherGetLoginInfoJsonStr is implemented here; the other 20 plain
 * GLauncher* exports are x64 jump thunks (glauncher_proxy_thunks.asm) to
 * resolved addresses in glauncher_sdk_orig.dll.
 *
 * Login-info payload sources (in order):
 *   1. DNF_LAUNCHER_LOGIN_INFO_FILE: path to a UTF-8 JSON file
 *   2. DNF_LAUNCHER_LOGIN_INFO: inline UTF-8 JSON string
 *   3. fallback "{}"
 * Optional call log: DNF_LAUNCHER_PROXY_LOG path.
 */

void *g_orig_GLauncherFree = NULL;
void *g_orig_GLauncherInitialize = NULL;
void *g_orig_GLauncherInitialize2 = NULL;
void *g_orig_GLauncherInitialize3 = NULL;
void *g_orig_GLauncherSetLogger = NULL;
void *g_orig_GLauncherSetLauncherEventCallback = NULL;
void *g_orig_GLauncherGetInstallChannelInfo = NULL;
void *g_orig_GLauncherGetInstallChannelInfo3 = NULL;
void *g_orig_GLauncherGetConfigChannelID = NULL;
void *g_orig_GLauncherGetLoginFrom = NULL;
void *g_orig_GLauncherGetMapleID = NULL;
void *g_orig_GLauncherGetMapleUrl = NULL;
void *g_orig_GLauncherGetMsdkWebTokenEncodeUrl = NULL;
void *g_orig_GLauncherAsyncAutoLogin = NULL;
void *g_orig_GLauncherAsyncCheckUpgrade = NULL;
void *g_orig_GLauncherAsyncGameEventNotify = NULL;
void *g_orig_GLauncherAsyncGetGameAccountLoginStr = NULL;
void *g_orig_GLauncherAsyncGetMsdkWebTokenEncodeUrl = NULL;
void *g_orig_GLauncherAsyncSetGameHwnd = NULL;
void *g_orig_GLauncherReportPlayerAction = NULL;

static HMODULE g_orig_module = NULL;

static void resolve_orig(HINSTANCE instance) {
    char module_path[32768];
    DWORD n = GetModuleFileNameA(instance, module_path, (DWORD)sizeof(module_path));
    if (n == 0 || n >= (DWORD)sizeof(module_path)) {
        return;
    }
    char *slash = strrchr(module_path, '\\');
    if (slash == NULL) {
        slash = strrchr(module_path, '/');
    }
    if (slash == NULL) {
        return;
    }
    strcpy(slash + 1, "glauncher_sdk_orig.dll");
    g_orig_module = LoadLibraryA(module_path);
    if (g_orig_module == NULL) {
        return;
    }
#define RESOLVE(name) g_orig_##name = (void *)GetProcAddress(g_orig_module, #name)
    RESOLVE(GLauncherFree);
    RESOLVE(GLauncherInitialize);
    RESOLVE(GLauncherInitialize2);
    RESOLVE(GLauncherInitialize3);
    RESOLVE(GLauncherSetLogger);
    RESOLVE(GLauncherSetLauncherEventCallback);
    RESOLVE(GLauncherGetInstallChannelInfo);
    RESOLVE(GLauncherGetInstallChannelInfo3);
    RESOLVE(GLauncherGetConfigChannelID);
    RESOLVE(GLauncherGetLoginFrom);
    RESOLVE(GLauncherGetMapleID);
    RESOLVE(GLauncherGetMapleUrl);
    RESOLVE(GLauncherGetMsdkWebTokenEncodeUrl);
    RESOLVE(GLauncherAsyncAutoLogin);
    RESOLVE(GLauncherAsyncCheckUpgrade);
    RESOLVE(GLauncherAsyncGameEventNotify);
    RESOLVE(GLauncherAsyncGetGameAccountLoginStr);
    RESOLVE(GLauncherAsyncGetMsdkWebTokenEncodeUrl);
    RESOLVE(GLauncherAsyncSetGameHwnd);
    RESOLVE(GLauncherReportPlayerAction);
#undef RESOLVE
}

static void proxy_log(const char *line) {
    char path[32768];
    DWORD n = GetEnvironmentVariableA("DNF_LAUNCHER_PROXY_LOG", path, (DWORD)sizeof(path));
    if (n == 0 || n >= (DWORD)sizeof(path)) {
        return;
    }
    HANDLE h = CreateFileA(path, FILE_APPEND_DATA, FILE_SHARE_READ | FILE_SHARE_WRITE,
                           NULL, OPEN_ALWAYS, FILE_ATTRIBUTE_NORMAL, NULL);
    if (h == INVALID_HANDLE_VALUE) {
        return;
    }
    DWORD wrote = 0;
    WriteFile(h, line, (DWORD)strlen(line), &wrote, NULL);
    CloseHandle(h);
}

static int trim_len(char *s, DWORD n) {
    while (n > 0 && (s[n - 1] == '\r' || s[n - 1] == '\n' || s[n - 1] == ' ' || s[n - 1] == '\t')) {
        n--;
    }
    return (int)n;
}

static int load_payload(char *buf, int cap, int *source) {
    static const char fallback[] = "{}";
    char path[32768];
    *source = 0;

    DWORD n = GetEnvironmentVariableA("DNF_LAUNCHER_LOGIN_INFO_FILE", path, (DWORD)sizeof(path));
    if (n > 0 && n < (DWORD)sizeof(path)) {
        HANDLE h = CreateFileA(path, GENERIC_READ,
                               FILE_SHARE_READ | FILE_SHARE_WRITE | FILE_SHARE_DELETE,
                               NULL, OPEN_EXISTING, FILE_ATTRIBUTE_NORMAL, NULL);
        if (h != INVALID_HANDLE_VALUE) {
            char tmp[4096];
            DWORD got = 0;
            BOOL ok = ReadFile(h, tmp, (DWORD)(sizeof(tmp) - 1), &got, NULL);
            CloseHandle(h);
            if (ok) {
                int len = trim_len(tmp, got);
                if (len > 0 && len < cap) {
                    memcpy(buf, tmp, (size_t)len);
                    buf[len] = '\0';
                    *source = 1;
                    return len;
                }
            }
        }
    }

    n = GetEnvironmentVariableA("DNF_LAUNCHER_LOGIN_INFO", buf, (DWORD)cap);
    if (n > 0 && n < (DWORD)cap) {
        *source = 2;
        return (int)n;
    }

    if ((int)sizeof(fallback) <= cap) {
        memcpy(buf, fallback, sizeof(fallback));
        *source = 3;
        return (int)sizeof(fallback) - 1;
    }
    return -1;
}

int __cdecl GLauncherGetLoginInfoJsonStr(char *buf) {
    if (buf == NULL) {
        proxy_log("{\"fn\":\"GLauncherGetLoginInfoJsonStr\",\"ret\":-2,\"error\":\"null_buffer\"}\r\n");
        return -2;
    }
    char payload[4096];
    int source = 0;
    int n = load_payload(payload, (int)sizeof(payload), &source);
    if (n < 0 || n > 4095) {
        proxy_log("{\"fn\":\"GLauncherGetLoginInfoJsonStr\",\"ret\":-2,\"error\":\"payload_too_large\"}\r\n");
        return -2;
    }
    memcpy(buf, payload, (size_t)n);
    buf[n] = '\0';
    char line[256];
    wsprintfA(line, "{\"tick_ms\":%lu,\"fn\":\"GLauncherGetLoginInfoJsonStr\",\"bytes\":%d,\"source\":%d,\"ret\":0}\r\n",
              GetTickCount(), n, source);
    proxy_log(line);
    return 0;
}

BOOL WINAPI DllMain(HINSTANCE instance, DWORD reason, LPVOID reserved) {
    (void)reserved;
    if (reason == DLL_PROCESS_ATTACH) {
        DisableThreadLibraryCalls(instance);
        resolve_orig(instance);
    }
    return TRUE;
}