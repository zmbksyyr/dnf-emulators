#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <stdio.h>
#include <string.h>
#include "logging.h"

namespace {
constexpr DWORD QueueCapacity = 128;
constexpr DWORD MessageCapacity = 16384;
constexpr DWORD BatchCapacity = 8;
struct Record {
    SYSTEMTIME time;
    DWORD thread;
    unsigned line;
    DWORD length;
    bool host;
    wchar_t message[MessageCapacity + 1];
};
struct LastErrorGuard {
    DWORD value = GetLastError();
    ~LastErrorGuard() { SetLastError(value); }
};

SRWLOCK queueLock = SRWLOCK_INIT;
Record queue[QueueCapacity];
DWORD head = 0, queued = 0;
volatile LONG initialized = 0;
volatile LONG64 produced = 0, consumed = 0, dropped = 0;
volatile LONG64 flushTarget = 0, flushRequest = 0, flushComplete = 0;
HANDLE wakeEvent = nullptr, flushEvent = nullptr;
HANDLE worker = nullptr;
DWORD workerThread = 0;
HANDLE logFile = INVALID_HANDLE_VALUE;
HANDLE hostFile = INVALID_HANDLE_VALUE;
HANDLE consoleOutput = INVALID_HANDLE_VALUE;
wchar_t logDirectory[1024] = {};

LONG64 Read(volatile LONG64* value) { return InterlockedCompareExchange64(value, 0, 0); }

bool Enabled(const wchar_t* key, const wchar_t* config) {
    wchar_t value[8];
    GetPrivateProfileStringW(L"Logs", key, L"1", value, ARRAYSIZE(value), config);
    return value[0] == L'1' && value[1] == 0;
}

bool Path(wchar_t* output, DWORD capacity, const wchar_t* directory,
          const wchar_t* leaf) {
    DWORD n = 0;
    while (directory[n]) {
        if (n + 1 >= capacity) return false;
        output[n] = directory[n];
        ++n;
    }
    if (n && output[n - 1] != L'\\' && output[n - 1] != L'/') {
        if (n + 1 >= capacity) return false;
        output[n++] = L'\\';
    }
    for (DWORD p = 0;; ++p) {
        if (n + 1 >= capacity) return false;
        output[n++] = leaf[p];
        if (!leaf[p]) return true;
    }
}

void WriteBytes(HANDLE file, const void* data, DWORD bytes) {
    const char* cursor = static_cast<const char*>(data);
    while (bytes) {
        DWORD written = 0;
        if (!WriteFile(file, cursor, bytes, &written, nullptr) || !written) return;
        cursor += written;
        bytes -= written;
    }
}

void WriteWide(const wchar_t* text, DWORD length) {
    while (length) {
        DWORD written = 0;
        if (!WriteConsoleW(consoleOutput, text, length, &written, nullptr) || !written) return;
        text += written;
        length -= written;
    }
}

void WriteRecord(const Record& record) {
    char prefix[96];
    const int prefixLength = sprintf_s(prefix, "[%02u:%02u:%02u.%03u][T%lu][L%u] ",
                                       record.time.wHour, record.time.wMinute,
                                       record.time.wSecond, record.time.wMilliseconds,
                                       record.thread, record.line);
    const bool newline = record.message[record.length - 1] != L'\n';
    if (consoleOutput != INVALID_HANDLE_VALUE) {
        wchar_t widePrefix[96];
        const int count = MultiByteToWideChar(CP_UTF8, 0, prefix, prefixLength,
                                              widePrefix, ARRAYSIZE(widePrefix));
        if (count) WriteWide(widePrefix, static_cast<DWORD>(count));
        WriteWide(record.message, record.length);
        if (newline) WriteWide(L"\r\n", 2);
    }
    const HANDLE output = record.host ? hostFile : logFile;
    if (output != INVALID_HANDLE_VALUE) {
        char utf8[MessageCapacity * 4];
        const int count = WideCharToMultiByte(CP_UTF8, 0, record.message,
                                              static_cast<int>(record.length),
                                              utf8, ARRAYSIZE(utf8), nullptr, nullptr);
        if (count) {
            WriteBytes(output, prefix, static_cast<DWORD>(prefixLength));
            WriteBytes(output, utf8, static_cast<DWORD>(count));
            if (newline) WriteBytes(output, "\r\n", 2);
        }
    }
}

DWORD WINAPI Worker(void*) {
    SetThreadPriority(GetCurrentThread(), THREAD_PRIORITY_BELOW_NORMAL);
    Record batch[BatchCapacity];
    ULONGLONG lastFlush = GetTickCount64();
    LONG64 reportedDrops = 0;
    for (;;) {
        const ULONGLONG now = GetTickCount64();
        const DWORD wait = now - lastFlush >= 1000 ? 0 : static_cast<DWORD>(1000 - (now - lastFlush));
        WaitForSingleObject(wakeEvent, wait);
        DWORD count;
        do {
            AcquireSRWLockExclusive(&queueLock);
            count = queued < BatchCapacity ? queued : BatchCapacity;
            for (DWORD p = 0; p < count; ++p) {
                batch[p] = queue[head];
                head = (head + 1) % QueueCapacity;
            }
            queued -= count;
            ReleaseSRWLockExclusive(&queueLock);
            for (DWORD p = 0; p < count; ++p) WriteRecord(batch[p]);
            if (count) InterlockedAdd64(&consumed, count);

            const LONG64 lost = Read(&dropped);
            if (lost != reportedDrops) {
                Record notice = {};
                GetLocalTime(&notice.time);
                notice.thread = GetCurrentThreadId();
                notice.host = hostFile != INVALID_HANDLE_VALUE;
                notice.length = static_cast<DWORD>(swprintf_s(notice.message,
                    L"[GameNative] dropped %lld log records (queue full or busy)", lost - reportedDrops));
                WriteRecord(notice);
                reportedDrops = lost;
            }
            const LONG64 request = Read(&flushRequest);
            const bool requested = request > Read(&flushComplete) && Read(&consumed) >= Read(&flushTarget);
            const ULONGLONG current = GetTickCount64();
            if (requested || current - lastFlush >= 1000) {
                if (logFile != INVALID_HANDLE_VALUE) FlushFileBuffers(logFile);
                if (hostFile != INVALID_HANDLE_VALUE) FlushFileBuffers(hostFile);
                lastFlush = GetTickCount64();
            }
            if (requested) {
                InterlockedExchange64(&flushComplete, request);
                SetEvent(flushEvent);
            }
        } while (count);
    }
}
}

void LoggingInitialize(const wchar_t* exeDirectory) {
    LastErrorGuard preserve;
    if (!exeDirectory || !*exeDirectory) return;
    wchar_t config[1024], hostConfig[1024];
    if (!Path(config, ARRAYSIZE(config), exeDirectory, L"client.ini") ||
        !Path(hostConfig, ARRAYSIZE(hostConfig), exeDirectory, L"GameNative.ini")) return;
    if (InterlockedCompareExchange(&initialized, 1, 0) != 0) return;
    wchar_t directory[1024];
    if (Path(directory, ARRAYSIZE(directory), exeDirectory, L"logs") &&
        (CreateDirectoryW(directory, nullptr) || GetLastError() == ERROR_ALREADY_EXISTS)) {
        for (DWORD p = 0;; ++p) {
            logDirectory[p] = directory[p];
            if (!directory[p]) break;
        }
    }
    if (Enabled(L"Console", config)) {
        if (!GetConsoleWindow()) AllocConsole();
        consoleOutput = CreateFileW(L"CONOUT$", GENERIC_WRITE,
                                    FILE_SHARE_READ | FILE_SHARE_WRITE, nullptr,
                                    OPEN_EXISTING, FILE_ATTRIBUTE_NORMAL, nullptr);
    }
    if (logDirectory[0]) {
        FILETIME created = {}, exited = {}, kernel = {}, user = {};
        if (!GetProcessTimes(GetCurrentProcess(), &created, &exited, &kernel, &user))
            GetSystemTimeAsFileTime(&created);
        const auto openLog = [&](const wchar_t* prefix, const wchar_t* ini) -> HANDLE {
            if (!Enabled(L"File", ini)) return INVALID_HANDLE_VALUE;
            wchar_t name[80], file[1024];
            swprintf_s(name, L"%s-%lu-%08lX%08lX.log", prefix, GetCurrentProcessId(),
                       created.dwHighDateTime, created.dwLowDateTime);
            if (!Path(file, ARRAYSIZE(file), logDirectory, name)) return INVALID_HANDLE_VALUE;
            return CreateFileW(file, GENERIC_WRITE, FILE_SHARE_READ, nullptr,
                               CREATE_NEW, FILE_ATTRIBUTE_NORMAL, nullptr);
        };
        logFile = openLog(L"client", config);
        hostFile = openLog(L"GameNative", hostConfig);
    }
    if (logFile == INVALID_HANDLE_VALUE && hostFile == INVALID_HANDLE_VALUE &&
        consoleOutput == INVALID_HANDLE_VALUE) return;
    wakeEvent = CreateEventW(nullptr, FALSE, FALSE, nullptr);
    flushEvent = CreateEventW(nullptr, FALSE, FALSE, nullptr);
    if (wakeEvent && flushEvent) worker = CreateThread(nullptr, 0, Worker, nullptr, 0, &workerThread);
    if (worker) {
        InterlockedExchange(&initialized, 2);
    } else {
        if (wakeEvent) CloseHandle(wakeEvent);
        if (flushEvent) CloseHandle(flushEvent);
        if (logFile != INVALID_HANDLE_VALUE) CloseHandle(logFile);
        if (hostFile != INVALID_HANDLE_VALUE) CloseHandle(hostFile);
        if (consoleOutput != INVALID_HANDLE_VALUE) CloseHandle(consoleOutput);
        wakeEvent = flushEvent = nullptr;
        logFile = hostFile = consoleOutput = INVALID_HANDLE_VALUE;
    }
}

const wchar_t* LoggingDirectory() { return logDirectory; }

static void Observe(bool host, unsigned line, const wchar_t* message) {
    LastErrorGuard preserve;
    if (!message || InterlockedCompareExchange(&initialized, 0, 0) != 2) return;
    if ((host ? hostFile : logFile) == INVALID_HANDLE_VALUE &&
        consoleOutput == INVALID_HANDLE_VALUE) return;
    DWORD length = 0;
    while (length < MessageCapacity && message[length]) ++length;
    if (!length) return;
    if (!TryAcquireSRWLockExclusive(&queueLock)) {
        InterlockedIncrement64(&dropped);
        SetEvent(wakeEvent);
        return;
    }
    if (queued == QueueCapacity) {
        InterlockedIncrement64(&dropped);
    } else {
        Record& record = queue[(head + queued) % QueueCapacity];
        GetLocalTime(&record.time);
        record.thread = GetCurrentThreadId();
        record.line = line;
        record.host = host;
        record.length = length;
        memcpy(record.message, message, length * sizeof(wchar_t));
        record.message[length] = 0;
        ++queued;
        InterlockedIncrement64(&produced);
    }
    ReleaseSRWLockExclusive(&queueLock);
    SetEvent(wakeEvent);
}

void LoggingObserve(unsigned line, const wchar_t* message) {
    Observe(false, line, message);
}

void LoggingHost(const wchar_t* message) {
    Observe(true, 0, message);
}

bool LoggingFlush(DWORD timeoutMilliseconds) {
    LastErrorGuard preserve;
    if (InterlockedCompareExchange(&initialized, 0, 0) != 2) return true;
    if (GetCurrentThreadId() == workerThread) return false;
    const LONG64 target = Read(&produced);
    LONG64 previous = Read(&flushTarget);
    while (previous < target) {
        const LONG64 observed = InterlockedCompareExchange64(&flushTarget, target, previous);
        if (observed == previous) break;
        previous = observed;
    }
    const LONG64 request = InterlockedIncrement64(&flushRequest);
    SetEvent(wakeEvent);
    const DWORD timeout = timeoutMilliseconds < 1000 ? timeoutMilliseconds : 1000;
    const ULONGLONG deadline = GetTickCount64() + timeout;
    while (Read(&flushComplete) < request) {
        const ULONGLONG now = GetTickCount64();
        if (now >= deadline) return false;
        WaitForSingleObject(flushEvent, static_cast<DWORD>(deadline - now));
    }
    return true;
}
