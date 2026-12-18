#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <intrin.h>
#include <cwchar>
#include <cstring>
#include <stdexcept>
#include <string_view>
#include "../plugin_api.h"

namespace {
using namespace std::literals;

constexpr DWORD mutexSlot = 0x07feb530;
constexpr DWORD windowSlot = 0x07febd60;
constexpr DWORD windowReturn = 0x062a8749;
constexpr DWORD imageTimestamp = 0x67765139;
const BYTE* startupWindowReturn;

struct Signature { DWORD rva; std::string_view bytes; };
constexpr Signature signatures[] = {
    {0x04ed408a, "\x4c\x8b\xc0\x33\xd2\x33\xc9\xff\x15\x99\x74\x11\x03\x49\x89\x85\x98\x10\x00\x00"sv},
    {0x0620f686, "\x8d\x56\x01\x33\xc9\xff\x15\x9f\xbe\xdd\x01\x48\x8b\xd8\xff\x15\xae\xc0\xdd\x01\x3d\xb7\x00\x00\x00\x0f\x84\xb5\x00\x00\x00"sv},
    {0x062a873b, "\x33\xd2\x48\x8b\xc8\x48\x8b\xf0\xff\x15\x17\x36\xd4\x01\x48\x85\xc0\x74\x10\x48\x8b\xc8\xff\x15\x71\x35\xd4\x01\x32\xc0"sv},
};

bool Read(const void* from, void* to, SIZE_T size) {
    SIZE_T copied = 0;
    return ReadProcessMemory(GetCurrentProcess(), from, to, size, &copied) && copied == size;
}

bool MatchesImage(const BYTE* image) {
    IMAGE_DOS_HEADER dos{};
    IMAGE_NT_HEADERS64 nt{};
    if (!image || !Read(image, &dos, sizeof(dos)) || dos.e_magic != IMAGE_DOS_SIGNATURE ||
        dos.e_lfanew < sizeof(dos) || dos.e_lfanew > 4096 - sizeof(nt) ||
        !Read(image + dos.e_lfanew, &nt, sizeof(nt)) || nt.Signature != IMAGE_NT_SIGNATURE ||
        nt.FileHeader.Machine != IMAGE_FILE_MACHINE_AMD64 || nt.FileHeader.TimeDateStamp != imageTimestamp ||
        nt.OptionalHeader.Magic != IMAGE_NT_OPTIONAL_HDR64_MAGIC ||
        nt.OptionalHeader.SizeOfImage < windowSlot + sizeof(void*)) return false;

    for (const auto& [rva, bytes] : signatures) {
        char actual[32];
        if (!Read(image + rva, actual, bytes.size()) || std::memcmp(bytes.data(), actual, bytes.size())) return false;
    }
    return true;
}

HANDLE WINAPI ScopedMutex(LPSECURITY_ATTRIBUTES attributes, BOOL initialOwner, LPCWSTR name) {
    wchar_t scoped[64];
    if (name && (std::wcscmp(name, L"NeopleDNFClient") == 0 ||
        std::wcscmp(name, L"dbefeuate_ccen_khxfor_lcar_blr") == 0)) {
        const DWORD previousError = GetLastError();
        swprintf_s(scoped, L"%ls_%lu", name, GetCurrentProcessId());
        SetLastError(previousError);
        name = scoped;
    }
    return CreateMutexW(attributes, initialOwner, name);
}

HWND WINAPI FindStartupWindow(LPCWSTR className, LPCWSTR title) {
    // Do not consult any window or owning process at the startup gate.
    if (_ReturnAddress() == startupWindowReturn) return nullptr;
    return FindWindowW(className, title);
}

bool Install(BYTE* image) {
    if (!MatchesImage(image)) {
        SetLastError(ERROR_REVISION_MISMATCH);
        return false;
    }

    auto* mutex = reinterpret_cast<void* volatile*>(image + mutexSlot);
    auto* window = reinterpret_cast<void* volatile*>(image + windowSlot);
    const auto scoped = reinterpret_cast<void*>(ScopedMutex);
    const auto skipWindow = reinterpret_cast<void*>(FindStartupWindow);
    const auto nativeMutex = reinterpret_cast<void*>(CreateMutexW);
    const auto nativeWindow = reinterpret_cast<void*>(FindWindowW);
    void* currentMutex = nullptr;
    void* currentWindow = nullptr;
    if (!Read(image + mutexSlot, &currentMutex, sizeof(currentMutex)) ||
        !Read(image + windowSlot, &currentWindow, sizeof(currentWindow))) return false;
    if (currentMutex == scoped && currentWindow == skipWindow) return true;
    if (currentMutex != nativeMutex || currentWindow != nativeWindow) {
        SetLastError(ERROR_INVALID_ADDRESS);
        return false;
    }

    // Both slots occupy the same import page. GameNative calls this before the game entry.
    constexpr SIZE_T span = windowSlot - mutexSlot + sizeof(void*);
    DWORD previousProtection = 0;
    if (!VirtualProtect(image + mutexSlot, span, PAGE_READWRITE, &previousProtection)) return false;

    startupWindowReturn = image + windowReturn;
    const bool wroteMutex = InterlockedCompareExchangePointer(mutex, scoped, nativeMutex) == nativeMutex;
    const bool installed = wroteMutex &&
        InterlockedCompareExchangePointer(window, skipWindow, nativeWindow) == nativeWindow;
    const bool rolledBack = !wroteMutex || installed ||
        InterlockedCompareExchangePointer(mutex, nativeMutex, scoped) == scoped;

    DWORD unused = 0;
    if (!VirtualProtect(image + mutexSlot, span, previousProtection, &unused) || !rolledBack)
        throw std::runtime_error("MultiInstance import update could not be restored");
    if (!installed) SetLastError(ERROR_INVALID_ADDRESS);
    return installed;
}
}

extern "C" __declspec(dllexport) extern const ClientPatchVersionInfo ClientPatchPluginVersion = {
    ClientPatchVersionMagic, sizeof(ClientPatchVersionInfo), ClientPatchHostApi, 0x01000000, 0, 0, 0, 0,
};

extern "C" __declspec(dllexport) BOOL ClientPatchPluginInit() {
    return Install(reinterpret_cast<BYTE*>(GetModuleHandleW(nullptr))) ? TRUE : FALSE;
}
