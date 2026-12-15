#define WIN32_LEAN_AND_MEAN
#include "../plugin_api.h"
#include "logging.h"
#include <array>
#include <cwchar>
#include <string>

namespace {
constexpr size_t pluginLimit = 64;

void Report(const wchar_t* filename, const wchar_t* status, DWORD error = 0) {
    wchar_t message[400];
    _snwprintf_s(message, _countof(message), _TRUNCATE,
                 L"GameNative [Plugins] %ls: %ls (error=%lu)", filename, status, error);
    LoggingHost(message);
}

bool Compatible(const ClientPatchVersionInfo* metadata) {
    if (!metadata) return false;
    __try {
        return metadata->magic == ClientPatchVersionMagic &&
            metadata->size >= sizeof(ClientPatchVersionInfo) &&
            (metadata->apiVersion >> 16) == (ClientPatchHostApi >> 16) &&
            metadata->apiVersion <= ClientPatchHostApi;
    } __except (EXCEPTION_EXECUTE_HANDLER) {
        return false;
    }
}

bool Invoke(ClientPatchPluginInitFn initialize, BOOL& result, DWORD& error) {
    __try {
        SetLastError(ERROR_SUCCESS);
        result = initialize();
        error = result ? ERROR_SUCCESS : GetLastError();
        return true;
    } __except (EXCEPTION_EXECUTE_HANDLER) {
        error = GetExceptionCode();
        return false;
    }
}

std::wstring PluginName(const wchar_t* value) {
    while (*value == L' ' || *value == L'\t') ++value;
    if (_wcsnicmp(value, L"plugin\\", 7) == 0 || _wcsnicmp(value, L"plugin/", 7) == 0)
        value += 7;
    std::wstring name(value);
    const auto last = name.find_last_not_of(L" \t");
    if (last == std::wstring::npos) return {};
    name.resize(last + 1);
    if (name.size() <= 4 || _wcsicmp(name.c_str() + name.size() - 4, L".dll") != 0 ||
        name.find_first_of(L"\\/:*?\"<>|") != std::wstring::npos ||
        _wcsicmp(name.c_str(), L"GameNative.dll") == 0) return {};
    return name;
}
}

bool LoadConfiguredPlugins(const std::wstring& clientDirectory) {
    const auto config = clientDirectory + L"\\client.ini";
    wchar_t section[32768];
    const DWORD chars = GetPrivateProfileSectionW(L"Plugins", section, _countof(section), config.c_str());
    if (chars == 0) return true;
    if (chars >= _countof(section) - 2) {
        Report(L"client.ini", L"section exceeds limit", ERROR_BUFFER_OVERFLOW);
        return true;
    }

    const auto directory = clientDirectory + L"\\plugin\\";
    std::array<HMODULE, pluginLimit> loaded{};
    size_t count = 0;
    size_t entries = 0;
    for (const wchar_t* row = section; *row; row += wcslen(row) + 1) {
        const auto* equals = wcschr(row, L'=');
        if (!equals || !equals[1]) continue;
        if (entries++ == pluginLimit) {
            Report(L"client.ini", L"remaining entries skipped", ERROR_BUFFER_OVERFLOW);
            break;
        }
        auto name = PluginName(equals + 1);
        if (name.empty()) {
            Report(L"client.ini", L"invalid plugin filename", ERROR_INVALID_NAME);
            continue;
        }

        const auto path = directory + name;
        HMODULE module = LoadLibraryExW(path.c_str(), nullptr,
            LOAD_LIBRARY_SEARCH_DLL_LOAD_DIR | LOAD_LIBRARY_SEARCH_APPLICATION_DIR | LOAD_LIBRARY_SEARCH_SYSTEM32);
        if (!module) {
            Report(name.c_str(), L"load failed", GetLastError());
            continue;
        }
        bool duplicate = false;
        for (size_t i = 0; i < count; ++i) duplicate |= loaded[i] == module;
        if (duplicate) {
            FreeLibrary(module);
            continue;
        }
        loaded[count++] = module; // Keep the loader's reference for the rest of the process.

        const auto* metadata = reinterpret_cast<const ClientPatchVersionInfo*>(
            GetProcAddress(module, "ClientPatchPluginVersion"));
        if (!Compatible(metadata)) {
            Report(name.c_str(), L"SPV1 ABI rejected", ERROR_REVISION_MISMATCH);
            continue;
        }
        const auto address = GetProcAddress(module, "ClientPatchPluginInit");
        const auto initialize = reinterpret_cast<ClientPatchPluginInitFn>(
            reinterpret_cast<UINT_PTR>(address));
        if (!initialize) {
            Report(name.c_str(), L"initialization export missing", ERROR_PROC_NOT_FOUND);
            continue;
        }
        BOOL initialized = FALSE;
        DWORD error = 0;
        if (!Invoke(initialize, initialized, error)) {
            Report(name.c_str(), L"initialization raised an exception", error);
            return false;
        }
        Report(name.c_str(), initialized ? L"initialized" : L"initialization returned FALSE", error);
    }
    return true;
}
