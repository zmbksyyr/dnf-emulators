#define WIN32_LEAN_AND_MEAN
#define NOMINMAX
#include <windows.h>
#include <cassert>
#include <string>
#include <iterator>

int wmain(int argc, wchar_t** argv) {
    assert(argc == 2);
    wchar_t full[32768]{};
    assert(GetFullPathNameW(argv[1], static_cast<DWORD>(std::size(full)), full, nullptr));
    const std::wstring path = full;
    const auto slash = path.find_last_of(L"\\/");
    assert(slash != path.npos);
    const auto directory = path.substr(0, slash + 1);
    // Load from the given absolute path while the current directory differs.
    // Loading alone must do no I/O and no native patching.
    assert(GetFileAttributesW((directory + L"female-infighter.status.json").c_str()) == INVALID_FILE_ATTRIBUTES);
    const auto library = LoadLibraryW(full);
    assert(library);
    assert(GetFileAttributesW((directory + L"female-infighter.status.json").c_str()) == INVALID_FILE_ATTRIBUTES);
    using Start = DWORD (WINAPI*)();
    using Name = const char* (WINAPI*)();
    const auto start = reinterpret_cast<Start>(GetProcAddress(library, "ModStart"));
    const auto name = reinterpret_cast<Name>(GetProcAddress(library, "ModName"));
    assert(start && name && std::string(name()) == "FemaleInfighter115");
    // A different executable must be rejected before any hook is installed.
    assert(start() == ERROR_REVISION_MISMATCH);
    assert(start() == ERROR_REVISION_MISMATCH);
    const auto file = CreateFileW((directory + L"female-infighter.status.json").c_str(), GENERIC_READ,
        FILE_SHARE_READ | FILE_SHARE_WRITE, nullptr, OPEN_EXISTING, FILE_ATTRIBUTE_NORMAL, nullptr);
    assert(file != INVALID_HANDLE_VALUE);
    char buffer[2048]{};
    DWORD read = 0;
    assert(ReadFile(file, buffer, sizeof(buffer) - 1, &read, nullptr) && read > 0);
    CloseHandle(file);
    const std::string status(buffer, read);
    assert(status.find("\"ready\":false") != status.npos);
    assert(status.find("\"enabled\":false") != status.npos);
    assert(status.find("native-image-gate-rejected") != status.npos);
    assert(status.find("\"registeredSkills\":0") != status.npos);
    assert(FreeLibrary(library));
    return 0;
}
