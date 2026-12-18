#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <cstdio>
int wmain(int argc,wchar_t** argv){
 if(argc!=2){std::puts("usage: reject_host <absolute ST.dll>");return 2;}
 HMODULE dll=LoadLibraryW(argv[1]);if(!dll){std::printf("LoadLibrary failed %lu\n",GetLastError());return 3;}
 using Status=long (__cdecl*)();using Stop=void (__cdecl*)();using Version=unsigned (__cdecl*)();
 auto status=reinterpret_cast<Status>(GetProcAddress(dll,"ST_Status"));
 auto stop=reinterpret_cast<Stop>(GetProcAddress(dll,"ST_Stop"));
 auto version=reinterpret_cast<Version>(GetProcAddress(dll,"ST_Version"));
 if(!status||!stop||!version){std::puts("FAIL exported API missing");return 4;}
 if(version()!=0x30000){std::puts("FAIL version");return 5;}
 for(unsigned n=0;n<400 && status()==0;++n)Sleep(25);
 long s=status();stop();
 if(s!=-2){std::printf("FAIL foreign-process rejection status=%ld\n",s);return 6;}
 Sleep(100); // Do not unload a DLL while its startup worker may be returning.
 std::puts("PASS wrong-EXE rejection, DLL loader dependencies, ST_Status/ST_Stop/ST_Version exports");
 return 0;
}
