// 在入口点暂停，完成汉化初始化后才允许游戏主线程继续。
#define WIN32_LEAN_AND_MEAN
#define NOMINMAX
#include <windows.h>
#include <tlhelp32.h>
#include <cstdint>
#include <filesystem>
#include <iostream>
#include <string>
#include <vector>
#include <stdexcept>

namespace {
struct Handle {
    HANDLE value = nullptr;
    explicit Handle(HANDLE h = nullptr) : value(h) {}
    ~Handle() { if (value && value != INVALID_HANDLE_VALUE) CloseHandle(value); }
    Handle(const Handle&) = delete;
    Handle& operator=(const Handle&) = delete;
};

void require(bool ok, const char* message) { if (!ok) throw std::runtime_error(message); }

void requireWin32(BOOL ok, const char* message) {
    if (!ok) {
        DWORD error = GetLastError();
        throw std::runtime_error(std::string(message) + "（系统错误码 " + std::to_string(error) + "）");
    }
}

uintptr_t remoteModule(DWORD pid, const std::wstring& path, bool basename = false) {
    Handle snapshot(CreateToolhelp32Snapshot(TH32CS_SNAPMODULE, pid));
    require(snapshot.value != INVALID_HANDLE_VALUE, "无法枚举客户端模块");
    MODULEENTRY32W entry{}; entry.dwSize = sizeof(entry);
    if (Module32FirstW(snapshot.value, &entry)) do {
        if (!_wcsicmp(basename ? entry.szModule : entry.szExePath, path.c_str()))
            return reinterpret_cast<uintptr_t>(entry.modBaseAddr);
    } while (Module32NextW(snapshot.value, &entry));
    throw std::runtime_error("客户端缺少所需模块");
}

DWORD remoteCall(HANDLE process, uintptr_t address, void* argument) {
    Handle thread(CreateRemoteThread(process, nullptr, 0,
        reinterpret_cast<LPTHREAD_START_ROUTINE>(address), argument, 0, nullptr));
    require(thread.value != nullptr, "无法创建汉化初始化线程");
    require(WaitForSingleObject(thread.value, 120000) == WAIT_OBJECT_0, "汉化初始化超时");
    DWORD code = 0;
    require(GetExitCodeThread(thread.value, &code), "无法读取汉化初始化结果");
    return code;
}

void inject(HANDLE process, DWORD pid, const std::filesystem::path& dll) {
    auto load = GetProcAddress(GetModuleHandleW(L"kernel32.dll"), "LoadLibraryW");
    HMODULE owner = nullptr;
    require(load && GetModuleHandleExW(GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS |
        GET_MODULE_HANDLE_EX_FLAG_UNCHANGED_REFCOUNT, reinterpret_cast<LPCWSTR>(load), &owner),
        "无法定位系统模块加载函数");
    wchar_t ownerPath[32768];
    require(GetModuleFileNameW(owner, ownerPath, 32768) != 0, "无法读取系统模块路径");
    auto address = remoteModule(pid, std::filesystem::path(ownerPath).filename().wstring(), true) +
        reinterpret_cast<uintptr_t>(load) - reinterpret_cast<uintptr_t>(owner);
    auto path = dll.wstring();
    SIZE_T bytes = (path.size() + 1) * sizeof(wchar_t), written = 0;
    void* allocation = VirtualAllocEx(process, nullptr, bytes, MEM_COMMIT | MEM_RESERVE, PAGE_READWRITE);
    require(allocation != nullptr, "无法分配汉化模块路径");
    // 超时会结束整个子进程，不提前释放仍可能被远程线程使用的参数。
    require(WriteProcessMemory(process, allocation, path.c_str(), bytes, &written) && written == bytes,
        "无法传递汉化模块路径");
    remoteCall(process, address, allocation);
    VirtualFreeEx(process, allocation, 0, MEM_RELEASE);
    auto remote = remoteModule(pid, dll.wstring());
    HMODULE local = LoadLibraryExW(dll.c_str(), nullptr, DONT_RESOLVE_DLL_REFERENCES);
    require(local != nullptr, "无法读取汉化模块导出表");
    auto initialize = GetProcAddress(local, "InitializeLocalization");
    auto offset = reinterpret_cast<uintptr_t>(initialize) - reinterpret_cast<uintptr_t>(local);
    FreeLibrary(local);
    require(initialize != nullptr, "汉化模块缺少初始化入口");
    require(remoteCall(process, remote + offset, nullptr) == 0, "汉化模块初始化失败，请查看模块目录日志");
}

void entryBarrier(PROCESS_INFORMATION& process) {
    uintptr_t entry = 0;
    BYTE original = 0;
    auto deadline = GetTickCount64() + 60000;
    while (GetTickCount64() < deadline) {
        DEBUG_EVENT event{};
        if (!WaitForDebugEvent(&event, 250)) continue;
        DWORD disposition = DBG_CONTINUE;
        bool reached = false;
        if (event.dwDebugEventCode == CREATE_PROCESS_DEBUG_EVENT) {
            auto& created = event.u.CreateProcessInfo;
            entry = reinterpret_cast<uintptr_t>(created.lpStartAddress);
            SIZE_T count = 0;
            require(ReadProcessMemory(process.hProcess, reinterpret_cast<void*>(entry), &original, 1, &count) && count == 1,
                "无法读取游戏入口点");
            BYTE breakpoint = 0xcc;
            DWORD protection = 0, unused = 0;
            require(VirtualProtectEx(process.hProcess, reinterpret_cast<void*>(entry), 1, PAGE_EXECUTE_READWRITE, &protection),
                "无法设置游戏入口保护");
            require(WriteProcessMemory(process.hProcess, reinterpret_cast<void*>(entry), &breakpoint, 1, &count) && count == 1,
                "无法设置游戏入口暂停点");
            require(VirtualProtectEx(process.hProcess, reinterpret_cast<void*>(entry), 1, protection, &unused) &&
                FlushInstructionCache(process.hProcess, reinterpret_cast<void*>(entry), 1), "游戏入口保护恢复失败");
            if (created.hFile) CloseHandle(created.hFile);
            // 调试事件的进程/线程句柄由 Windows 调试设施记录并在退出/分离时关闭。
            // 不能提前关闭：DebugActiveProcessStop 会先打开进程，再清理记录的句柄；
            // 旧句柄值被新句柄复用时，清理会误关刚打开的进程，导致分离失败。
            // CreateProcessW 返回的 process.hProcess/hThread 仍由调用方的 Handle 管理。
        } else if (event.dwDebugEventCode == LOAD_DLL_DEBUG_EVENT) {
            if (event.u.LoadDll.hFile) CloseHandle(event.u.LoadDll.hFile);
        } else if (event.dwDebugEventCode == CREATE_THREAD_DEBUG_EVENT) {
            // 与 CREATE_PROCESS_DEBUG_EVENT 相同，由调试设施管理其线程句柄。
        } else if (event.dwDebugEventCode == EXIT_PROCESS_DEBUG_EVENT) {
            ContinueDebugEvent(event.dwProcessId, event.dwThreadId, DBG_CONTINUE);
            throw std::runtime_error("游戏在汉化准备完成前退出");
        } else if (event.dwDebugEventCode == EXCEPTION_DEBUG_EVENT) {
            auto& exception = event.u.Exception.ExceptionRecord;
            if (exception.ExceptionCode == EXCEPTION_BREAKPOINT &&
                reinterpret_cast<uintptr_t>(exception.ExceptionAddress) == entry && event.dwThreadId == process.dwThreadId) {
                DWORD protection = 0, unused = 0;
                SIZE_T count = 0;
                require(VirtualProtectEx(process.hProcess, reinterpret_cast<void*>(entry), 1, PAGE_EXECUTE_READWRITE, &protection),
                    "无法恢复游戏入口保护");
                require(WriteProcessMemory(process.hProcess, reinterpret_cast<void*>(entry), &original, 1, &count) && count == 1,
                    "无法恢复游戏入口字节");
                require(VirtualProtectEx(process.hProcess, reinterpret_cast<void*>(entry), 1, protection, &unused) &&
                    FlushInstructionCache(process.hProcess, reinterpret_cast<void*>(entry), 1), "恢复游戏入口失败");
                CONTEXT context{}; context.ContextFlags = CONTEXT_CONTROL;
                require(GetThreadContext(process.hThread, &context), "无法读取游戏主线程状态");
                context.Rip = entry;
                require(SetThreadContext(process.hThread, &context), "无法恢复游戏主线程入口");
                require(SuspendThread(process.hThread) != static_cast<DWORD>(-1), "无法保持游戏主线程暂停");
                reached = true;
            } else if (exception.ExceptionCode != EXCEPTION_BREAKPOINT) disposition = DBG_EXCEPTION_NOT_HANDLED;
        }
        requireWin32(ContinueDebugEvent(event.dwProcessId, event.dwThreadId, disposition), "无法继续客户端调试事件");
        if (reached) {
            requireWin32(DebugActiveProcessStop(process.dwProcessId), "无法退出启动期调试状态");
            return;
        }
    }
    throw std::runtime_error("等待游戏入口点超时");
}
}

int wmain(int argc, wchar_t** argv) {
    if (argc != 4) return 2;
    PROCESS_INFORMATION process{};
    try {
        auto executable = std::filesystem::absolute(argv[1]).lexically_normal();
        auto dll = std::filesystem::absolute(argv[2]).lexically_normal();
        require(executable.filename() == L"DFO.exe" && std::filesystem::is_regular_file(dll), "汉化启动路径无效");
        std::wstring payload = argv[3];
        require(payload.find(L'"') == std::wstring::npos, "客户端启动参数无效");
        std::wstring command = L"\"" + executable.wstring() + L"\" " + payload;
        STARTUPINFOW startup{}; startup.cb = sizeof(startup);
        Handle job(CreateJobObjectW(nullptr, nullptr));
        JOBOBJECT_EXTENDED_LIMIT_INFORMATION limits{};
        limits.BasicLimitInformation.LimitFlags = JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE;
        require(job.value && SetInformationJobObject(job.value, JobObjectExtendedLimitInformation, &limits, sizeof(limits)),
            "无法建立汉化启动进程组");
        require(CreateProcessW(executable.c_str(), command.data(), nullptr, nullptr, FALSE,
            DEBUG_ONLY_THIS_PROCESS | CREATE_SUSPENDED, nullptr, executable.parent_path().c_str(), &startup, &process),
            "无法创建客户端进程");
        Handle processHandle(process.hProcess), threadHandle(process.hThread);
        require(AssignProcessToJobObject(job.value, process.hProcess), "无法登记客户端进程组");
        require(ResumeThread(process.hThread) != static_cast<DWORD>(-1), "无法初始化客户端加载器");
        entryBarrier(process);
        inject(process.hProcess, process.dwProcessId, dll);
        require(ResumeThread(process.hThread) != static_cast<DWORD>(-1), "无法恢复客户端主线程");
        std::cout << "READY " << process.dwProcessId << std::endl;
        WaitForSingleObject(process.hProcess, INFINITE);
        DWORD code = 1;
        GetExitCodeProcess(process.hProcess, &code);
        return static_cast<int>(code);
    } catch (const std::exception& error) {
        // 进程组随栈展开关闭，会结束客户端；初始化失败绝不放行半安装状态。
        std::cerr << error.what() << std::endl;
        return 1;
    }
}
