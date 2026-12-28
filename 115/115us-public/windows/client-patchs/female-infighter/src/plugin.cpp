#define WIN32_LEAN_AND_MEAN
#define NOMINMAX
#include <windows.h>
#include "verified_image.h"
#include "skill_registry.h"
#include "registrar_hook.h"
#include "behavior.generated.h"
#include "hud.generated.h"
#include "call_hook.h"
#include <cstdio>
#include <iterator>
#include <mutex>
#include <string>

namespace {
HMODULE module = nullptr;
// Native destructors may report after other CRT globals have been torn down.
// Keep diagnostics and the Memory implementation alive with the registry.
std::mutex& output_mutex = *new std::mutex;
std::wstring& directory = *new std::wstring;
INIT_ONCE start_once = INIT_ONCE_STATIC_INIT;
DWORD start_result = ERROR_GEN_FAILURE;
fi115::abi::ProcessMemory& memory = *new fi115::abi::ProcessMemory;
// Retain these through process shutdown. The host pins the plugin, and native
// actor destruction can still dispatch callbacks during CRT teardown.
fi115::abi::VerifiedImage* image = nullptr;
fi115::SkillRegistry* registry = nullptr;
fi115::RegistrarHook* registrar = nullptr;
fi115::HudRenderer* hud = nullptr;
fi115::abi::CallHook* hud_hook = nullptr;
bool enabled = false;
unsigned registration_batches = 0, registered_skills = 0, faults = 0;
unsigned lifecycle_lines = 0;

bool output_path() {
    wchar_t path[32768]{};
    const auto count = GetModuleFileNameW(module, path, static_cast<DWORD>(std::size(path)));
    if (!count || count >= std::size(path)) return false;
    directory.assign(path, count);
    const auto slash = directory.find_last_of(L"\\/");
    if (slash == directory.npos) return false;
    directory.resize(slash + 1);
    return true;
}
bool write_file(const std::wstring& path, const char* data, std::size_t length, bool append) {
    const auto file = CreateFileW(path.c_str(), append ? FILE_APPEND_DATA : GENERIC_WRITE,
        FILE_SHARE_READ | FILE_SHARE_DELETE, nullptr, append ? OPEN_ALWAYS : CREATE_ALWAYS,
        FILE_ATTRIBUTE_NORMAL, nullptr);
    if (file == INVALID_HANDLE_VALUE) return false;
    DWORD written = 0;
    const bool ok = WriteFile(file, data, static_cast<DWORD>(length), &written, nullptr) && written == length;
    CloseHandle(file);
    return ok;
}
bool status(const char* reason) {
    char json[1024]{};
    const int size = std::snprintf(json, sizeof(json),
        "{\"version\":\"0.4.7-test\",\"ready\":%s,\"enabled\":%s,"
        "\"rejectReason\":\"%s\",\"skillPrograms\":%zu,\"registrationBatches\":%u,"
        "\"registeredSkills\":%u,\"faults\":%u,\"pid\":%lu}\r\n",
        enabled && !faults && !reason[0] ? "true" : "false", enabled ? "true" : "false", reason,
        std::size(fi115::generated::programs), registration_batches, registered_skills,
        faults, GetCurrentProcessId());
    if (size < 0 || static_cast<std::size_t>(size) >= sizeof(json)) return false;
    const auto target = directory + L"female-infighter.status.json";
    const auto temporary = target + L".tmp";
    if (!write_file(temporary, json, static_cast<std::size_t>(size), false)) return false;
    return MoveFileExW(temporary.c_str(), target.c_str(), MOVEFILE_REPLACE_EXISTING | MOVEFILE_WRITE_THROUGH) != 0;
}
void log(const char* message, std::uintptr_t actor = 0, int skill = -1, int fault = -1) {
    char line[512]{};
    SYSTEMTIME now{};
    GetLocalTime(&now);
    const int size = std::snprintf(line, sizeof(line), "%04u-%02u-%02u %02u:%02u:%02u %s object=%llx skill=%d fault=%d\r\n",
        now.wYear, now.wMonth, now.wDay, now.wHour, now.wMinute, now.wSecond, message,
        static_cast<unsigned long long>(actor), skill, fault);
    if (size > 0 && static_cast<std::size_t>(size) < sizeof(line))
        write_file(directory + L"female-infighter.log", line, static_cast<std::size_t>(size), true);
}
std::uint32_t tick() { return GetTickCount(); }
// native_battle resolves form through each skill's native VP definition and
// actor battle state. This callback is used only by the nonnative test path.
bool unused_form(std::uintptr_t, int, fi115::Form&) { return false; }
void report(std::uintptr_t object, int skill, fi115::SkillRegistry::Fault fault) {
    std::lock_guard<std::mutex> lock(output_mutex);
    ++faults;
    // Bound persistent logs when an invalid resource repeats every frame.
    if (faults <= 32 || (faults & (faults - 1)) == 0) {
        log("native-callback-failed", object, skill, static_cast<int>(fault));
        status("runtime-fault-see-log");
    }
}
void trace(std::uintptr_t object, int skill, const char* action, std::uint64_t generation,
           unsigned phase, int state, const char* detail) {
    std::lock_guard<std::mutex> lock(output_mutex);
    // Bounded across the whole process; no per-frame file writes.
    if (lifecycle_lines >= 512) return;
    ++lifecycle_lines;
    char message[384]{};
    std::snprintf(message, sizeof(message), "lifecycle %s gen=%llu phase=%u state=%d detail=%.160s",
        action, static_cast<unsigned long long>(generation), phase, state, detail);
    log(message, object, skill);
}
void registration_fault(std::uintptr_t actor, void*) {
    report(actor, -1, fi115::SkillRegistry::Fault::Unexpected);
}
std::uintptr_t __fastcall after_hud(std::uintptr_t manager) noexcept {
    using Draw = std::uintptr_t (__fastcall*)(std::uintptr_t);
    const auto result = reinterpret_cast<Draw>(hud->original())(manager);
    try {
        if (!registry->draw_hud(*hud, manager)) report(0, 285, fi115::SkillRegistry::Fault::Unexpected);
    } catch (...) { report(0, 285, fi115::SkillRegistry::Fault::Unexpected); }
    return result;
}
void after_registrar(std::uintptr_t actor, void*) {
    // This slot belongs to the native female-priest registrar. Eligibility
    // uses the actor's PVF profession catalog and existing state/skill map;
    // other professions and pre-existing skills are never inserted again.
    using Eligible = std::uint8_t (__fastcall*)(std::uintptr_t, std::uint32_t, std::uint32_t);
    const auto eligible = reinterpret_cast<Eligible>(image->calls().get(fi115::abi::Entry::Eligible));
    unsigned count = 0;
    for (const auto& program : fi115::generated::programs) {
        if (!eligible(actor, static_cast<unsigned>(program.state), static_cast<unsigned>(program.id))) continue;
        if (!registry->add(actor, program)) {
            report(actor, program.id, fi115::SkillRegistry::Fault::Unexpected);
            continue;
        }
        ++count;
    }
    if (count) {
        std::lock_guard<std::mutex> lock(output_mutex);
        ++registration_batches;
        registered_skills += count;
        log("native-skills-registered", actor, static_cast<int>(count));
        status(faults ? "runtime-fault-see-log" : "");
    }
}
DWORD initialize() {
    if (!output_path()) return ERROR_PATH_NOT_FOUND;
    std::lock_guard<std::mutex> lock(output_mutex);
    if (!status("initializing")) return ERROR_WRITE_FAULT;
    log("initializing");
    auto verified = new fi115::abi::VerifiedImage;
    if (!verified->bind(memory, reinterpret_cast<std::uintptr_t>(GetModuleHandleW(nullptr)))) {
        delete verified;
        log("native-image-gate-rejected");
        status("native-image-gate-rejected");
        return ERROR_REVISION_MISMATCH;
    }
    // Pin before publishing any callbacks, including when loaded without the
    // normal host. Failure leaves the native slot untouched.
    HMODULE pinned = nullptr;
    if (!GetModuleHandleExW(GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS | GET_MODULE_HANDLE_EX_FLAG_PIN,
            reinterpret_cast<LPCWSTR>(&module), &pinned)) {
        delete verified;
        status("module-pin-failed");
        return ERROR_DLL_INIT_FAILED;
    }
    auto skills = new fi115::SkillRegistry(memory, verified->calls(), verified->vtable(),
        &tick, &unused_form, &report, nullptr, nullptr, true, true, &trace);
    if (!skills->activate()) {
        delete skills;
        delete verified;
        status("registry-activation-failed");
        return ERROR_DLL_INIT_FAILED;
    }
    image = verified;
    registry = skills;
    hud = new fi115::HudRenderer;
    const auto base = reinterpret_cast<std::uintptr_t>(GetModuleHandleW(nullptr));
    if (!hud->bind(memory, base, fi115::generated::hud_guards, std::size(fi115::generated::hud_guards),
        image->calls().get(fi115::abi::Entry::ReleaseShared))) {
        status("hud-image-gate-rejected"); return ERROR_REVISION_MISMATCH;
    }
    hud_hook = new fi115::abi::CallHook;
    auto hud_result = hud_hook->install(memory, base + fi115::generated::hud_call_rva,
        fi115::generated::hud_call_before, reinterpret_cast<std::uintptr_t>(&after_hud));
    // A startup thread may be between termination and its signalled state,
    // or executing the guarded instruction. Retry only uninstalled transient
    // failures; never overwrite a mismatch or an already published callback.
    for (unsigned attempt = 0; attempt < 8 && !hud_hook->installed() &&
            (hud_result == fi115::abi::CallHook::Result::Threads ||
             hud_result == fi115::abi::CallHook::Result::Busy); ++attempt) {
        log("hud-call-install-retry", 0, 285, static_cast<int>(hud_result));
        Sleep(10);
        hud_result = hud_hook->install(memory, base + fi115::generated::hud_call_rva,
            fi115::generated::hud_call_before, reinterpret_cast<std::uintptr_t>(&after_hud));
    }
    if (hud_result != fi115::abi::CallHook::Result::Ok) {
        log("hud-call-install-failed", 0, 285, static_cast<int>(hud_result));
        status("hud-call-install-failed"); return ERROR_DLL_INIT_FAILED;
    }
    registrar = new fi115::RegistrarHook;
    const auto result = registrar->install(memory, image->registrar_slot(),
        image->calls().get(fi115::abi::Entry::Registrar), &after_registrar, nullptr, &registration_fault);
    enabled = registrar->installed();
    if (result != fi115::abi::PointerHook::Result::Ok) {
        // A protection-restore failure can leave a live callback. Retain all
        // objects, and report actual installed state instead of freeing them.
        log("registrar-install-failed", 0, -1, static_cast<int>(result));
        status("registrar-install-failed");
        return ERROR_DLL_INIT_FAILED;
    }
    log("native-hooks-enabled");
    if (!status("")) return ERROR_WRITE_FAULT;
    return ERROR_SUCCESS;
}
BOOL CALLBACK start(PINIT_ONCE, PVOID, PVOID*) {
    try { start_result = initialize(); }
    catch (...) {
        start_result = ERROR_DLL_INIT_FAILED;
        if (!directory.empty()) {
            std::lock_guard<std::mutex> lock(output_mutex);
            log("initialization-exception");
            status("initialization-exception");
        }
    }
    return TRUE;
}
}
extern "C" __declspec(dllexport) DWORD WINAPI ModStart() {
    if (!InitOnceExecuteOnce(&start_once, &start, nullptr, nullptr)) return ERROR_DLL_INIT_FAILED;
    return start_result;
}
extern "C" __declspec(dllexport) const char* WINAPI ModName() { return "FemaleInfighter115"; }
BOOL WINAPI DllMain(HINSTANCE instance, DWORD reason, LPVOID) {
    if (reason == DLL_PROCESS_ATTACH) module = instance;
    // No native hooks, file I/O, threads or cleanup under the loader lock.
    return TRUE;
}
