#pragma once

#include <Windows.h>

// Original RS.dll is x86. Its exports use cdecl, not stdcall.
extern "C" HRESULT __cdecl PutRSInfo(DWORD uin, LONG rsid, ULONG size, const void* data);
extern "C" HRESULT __cdecl PutRSInfo2(DWORD uin, LONG rsid, ULONG size, const void* data);
extern "C" HRESULT __cdecl ClearRSInfo(DWORD uin, LONG rsid);
extern "C" HRESULT __cdecl ClearRSInfo2(DWORD uin, LONG rsid);
