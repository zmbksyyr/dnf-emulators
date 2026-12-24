#include <windows.h>
#include <assert.h>
#include <stdio.h>
#include <wchar.h>
int wmain(int argc,wchar_t** argv){
 assert(argc==4);
 // The caller supplies an absolute DLL path and an unrelated working directory.
 assert(SetCurrentDirectoryW(argv[2]));
 HMODULE proxy=LoadLibraryW(argv[1]);assert(proxy);
 const char* exports[]={"DirectInput8Create","DllCanUnloadNow","DllGetClassObject",
                       "DllRegisterServer","DllUnregisterServer","GetdfDIJoystick"};
 for(auto name:exports)assert(GetProcAddress(proxy,name));
 using GetDf=const void*(WINAPI*)();
 auto get=(GetDf)GetProcAddress(proxy,"GetdfDIJoystick");
 assert(get());assert(get()); // Bootstrap must only start the host once.
 HMODULE host=GetModuleHandleW(L"ChineseLocalization.dll");
 if(!wcscmp(argv[3],L"real")){
  assert(host);
  using Count=LONG(WINAPI*)(); Count count=nullptr;
  for(int i=0;i<60;i++){
   HMODULE plugin=GetModuleHandleW(L"ChainTestPlugin.dll");
   if(plugin)count=(Count)GetProcAddress(plugin,"HostStartCount");
   if(count&&count()==1)break;
   Sleep(50);
  }
  assert(count&&count()==1);
 }else if(!wcscmp(argv[3],L"ok")){
  assert(host);using Count=LONG(WINAPI*)();
  auto count=(Count)GetProcAddress(host,"HostStartCount");assert(count&&count()==1);
 }else assert(!host);
 wprintf(L"PASS: host chain %ls; all proxy exports; system forwarding; independent working directory\n",argv[3]);
 return 0;
}
