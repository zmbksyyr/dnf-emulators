#pragma once
#include <windows.h>

struct ClientPatchVersionInfo {
    DWORD magic, size, apiVersion, componentVersion;
    DWORD configVersion, minimumConfigVersion, gameNativeApiVersion, reserved;
};
static_assert(sizeof(ClientPatchVersionInfo) == 32);

constexpr DWORD ClientPatchVersionMagic = 0x31565053;
constexpr DWORD ClientPatchHostApi = 0x00010000;

// A FALSE result requires complete rollback. An exception stops startup.
using ClientPatchPluginInitFn = BOOL (*)();
