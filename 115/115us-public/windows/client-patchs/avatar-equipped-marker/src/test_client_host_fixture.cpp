#include <windows.h>
static LONG count;
#ifndef HOST_NO_ENTRY
extern "C" __declspec(dllexport) DWORD WINAPI StartLocalization(){InterlockedIncrement(&count);return 0;}
#endif
extern "C" __declspec(dllexport) LONG WINAPI HostStartCount(){return count;}
