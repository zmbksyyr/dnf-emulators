#pragma once

#include <windows.h>

#define DNF100_PLUGIN_ABI 1u
#define DNF100_PLUGIN_QUERY_EXPORT "GetDnf100ModuleAbi"
#define DNF100_PLUGIN_START_EXPORT "StartDnf100Module"

typedef struct Dnf100PluginHost {
    DWORD size;                     /* sizeof(Dnf100PluginHost), x64 = 16 */
    DWORD abi;                      /* DNF100_PLUGIN_ABI (1) */
    void (*log)(const char* text);  /* thread-safe, one line at a time */
} Dnf100PluginHost;

typedef DWORD(WINAPI* Dnf100PluginQueryFn)(void);
typedef DWORD(WINAPI* Dnf100PluginStartFn)(const Dnf100PluginHost* host);

#if defined(__cplusplus) && defined(_WIN64)
static_assert(sizeof(Dnf100PluginHost) == 16, "Dnf100PluginHost ABI 1 must stay 16 bytes on x64");
#endif
