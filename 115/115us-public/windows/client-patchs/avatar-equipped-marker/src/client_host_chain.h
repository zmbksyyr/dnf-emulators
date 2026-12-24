#pragma once
// Called once by Bootstrap, outside DllMain. Use the proxy's own directory;
// launching from another working directory must not break the plugin chain.
static void StartClientHost() {
 wchar_t path[MAX_PATH]{};
 DWORD n=GetModuleFileNameW(gSelf,path,MAX_PATH);
 if(!n||n>=MAX_PATH){Log("CLIENT_HOST rejected proxy module path error=%lu",GetLastError());return;}
 wchar_t* slash=wcsrchr(path,L'\\');
 if(!slash||wcscpy_s(slash+1,MAX_PATH-(slash+1-path),L"ChineseLocalization.dll")){
  Log("CLIENT_HOST rejected host path length");return;
 }
 HMODULE host=LoadLibraryExW(path,nullptr,LOAD_WITH_ALTERED_SEARCH_PATH);
 if(!host){Log("CLIENT_HOST load failed error=%lu pid=%lu",GetLastError(),GetCurrentProcessId());return;}
 using Start=DWORD(WINAPI*)();
 auto start=(Start)GetProcAddress(host,"StartLocalization");
 if(!start){DWORD error=GetLastError();Log("CLIENT_HOST missing StartLocalization error=%lu",error);FreeLibrary(host);return;}
 DWORD result=start();
 // The host owns running plugin threads. Keep its module loaded to process exit.
 Log("CLIENT_HOST started result=%lu pid=%lu chain=restored",result,GetCurrentProcessId());
}
