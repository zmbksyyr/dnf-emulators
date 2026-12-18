#pragma once
#include <windows.h>

void LoggingInitialize(const wchar_t* exeDirectory);
const wchar_t* LoggingDirectory();
void LoggingObserve(unsigned line, const wchar_t* message);
void LoggingHost(const wchar_t* message);
// Requests a background flush. Waiting is bounded to at most one second.
// True means the worker completed the queued snapshot, not an IO guarantee.
bool LoggingFlush(DWORD timeoutMilliseconds = 200);
