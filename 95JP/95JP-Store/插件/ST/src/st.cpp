#define WIN32_LEAN_AND_MEAN
#define NOMINMAX
#include <windows.h>
#include <bcrypt.h>
#include <cstdint>
#include <cstdio>
#include <cstring>
#include <cwchar>
#include "policy.hpp"
#include "version_signatures.hpp"

static_assert(sizeof(void*)==4,"ST.dll must be PE32/x86");
namespace {
HMODULE g_module{};
HWND g_window{};
HHOOK g_hook{};
DWORD g_windowThread{};
volatile LONG g_stop=0, g_status=0, g_request=-1, g_inside=0;
std::uintptr_t g_base{};
wchar_t g_ini[32768]{}, g_log[32768]{};
bool g_dryRun=true;
unsigned g_cooldown=800;
ULONGLONG g_requestTime=0, g_lastCall=0;
const VersionProfile* g_profile=nullptr;

template<class T> bool readmem(std::uintptr_t at,T& out) {
    if(at<0x10000 || at>0x7fffffff || sizeof(T)>0x80000000u-at) return false;
    SIZE_T n=0;
    return ReadProcessMemory(GetCurrentProcess(),reinterpret_cast<void*>(at),&out,sizeof out,&n) && n==sizeof out;
}
std::uintptr_t addr(std::uintptr_t va) { return g_base+(va-0x400000); }
std::uintptr_t ptr(std::uintptr_t at) { std::uint32_t v=0; return readmem(at,v)?v:0; }
bool object(std::uintptr_t at, SIZE_T bytes) {
    if(at<0x10000 || at>0x7fffffff || bytes>0x80000000u-at) return false;
    MEMORY_BASIC_INFORMATION m{};
    if(!VirtualQuery(reinterpret_cast<void*>(at),&m,sizeof m) || m.State!=MEM_COMMIT ||
       (m.Protect&(PAGE_NOACCESS|PAGE_GUARD))) return false;
    return at+bytes<=reinterpret_cast<std::uintptr_t>(m.BaseAddress)+m.RegionSize;
}
void logline(const char* msg) {
    if(!g_log[0])return;
    SYSTEMTIME t{};GetLocalTime(&t);
    char line[1024];int n=std::snprintf(line,sizeof line,"%04u-%02u-%02u %02u:%02u:%02u [ST] %s\r\n",
      t.wYear,t.wMonth,t.wDay,t.wHour,t.wMinute,t.wSecond,msg);
    if(n<=0)return;
    HANDLE h=CreateFileW(g_log,FILE_APPEND_DATA,FILE_SHARE_READ|FILE_SHARE_WRITE,nullptr,OPEN_ALWAYS,FILE_ATTRIBUTE_NORMAL,nullptr);
    if(h==INVALID_HANDLE_VALUE)return;
    DWORD written{};WriteFile(h,line,static_cast<DWORD>(n<static_cast<int>(sizeof line)?n:sizeof line-1),&written,nullptr);CloseHandle(h);
}
bool file_hash(char (&hex)[65]) {
    wchar_t path[32768];if(!GetModuleFileNameW(nullptr,path,32768))return false;
    HANDLE f=CreateFileW(path,GENERIC_READ,FILE_SHARE_READ|FILE_SHARE_DELETE,nullptr,OPEN_EXISTING,FILE_FLAG_SEQUENTIAL_SCAN,nullptr);
    if(f==INVALID_HANDLE_VALUE)return false;
    BCRYPT_ALG_HANDLE alg{};BCRYPT_HASH_HANDLE hash{};
    bool ok=BCryptOpenAlgorithmProvider(&alg,BCRYPT_SHA256_ALGORITHM,nullptr,0)>=0;
    DWORD objectLen=0, resultLen=0;
    if(ok)ok=BCryptGetProperty(alg,BCRYPT_OBJECT_LENGTH,reinterpret_cast<PUCHAR>(&objectLen),sizeof objectLen,&resultLen,0)>=0;
    auto memory=ok?static_cast<PUCHAR>(HeapAlloc(GetProcessHeap(),0,objectLen)):nullptr;
    if(ok)ok=memory && BCryptCreateHash(alg,&hash,memory,objectLen,nullptr,0,0)>=0;
    auto buffer=static_cast<PUCHAR>(HeapAlloc(GetProcessHeap(),0,65536));
    if(!buffer)ok=false;
    DWORD count{};
    while(ok) {
        if(!ReadFile(f,buffer,65536,&count,nullptr)){ok=false;break;}
        if(!count)break;
        if(BCryptHashData(hash,buffer,count,0)<0){ok=false;break;}
    }
    unsigned char digest[32]{};
    if(ok)ok=BCryptFinishHash(hash,digest,sizeof digest,0)>=0;
    const char* chars="0123456789abcdef";
    if(ok)for(unsigned i=0;i<32;++i){hex[2*i]=chars[digest[i]>>4];hex[2*i+1]=chars[digest[i]&15];}
    if(hash)BCryptDestroyHash(hash);
    if(alg)BCryptCloseAlgorithmProvider(alg,0);
    if(memory)HeapFree(GetProcessHeap(),0,memory);
    if(buffer)HeapFree(GetProcessHeap(),0,buffer);
    CloseHandle(f);
    return ok;
}
bool executable_range(std::uintptr_t at,std::size_t bytes) {
    while(bytes) {
        MEMORY_BASIC_INFORMATION m{};
        if(!VirtualQuery(reinterpret_cast<void*>(at),&m,sizeof m) || m.State!=MEM_COMMIT ||
           (m.Protect&(PAGE_NOACCESS|PAGE_GUARD)))return false;
        auto p=m.Protect&0xff;
        if(p!=PAGE_EXECUTE && p!=PAGE_EXECUTE_READ && p!=PAGE_EXECUTE_READWRITE && p!=PAGE_EXECUTE_WRITECOPY)return false;
        auto end=reinterpret_cast<std::uintptr_t>(m.BaseAddress)+m.RegionSize;
        if(end<=at)return false;
        auto step=bytes<end-at?bytes:end-at;at+=step;bytes-=step;
    }
    return true;
}
bool signatures_ok(bool verbose) {
    for(std::size_t j=0;j<g_profile->signatureCount;++j) {
        const auto& sig=g_profile->signatures[j];
        unsigned char data[4096]{};SIZE_T n=0;
        bool valid=sig.size<=sizeof data && sig.rva<g_profile->imageSize &&
          sig.size<=g_profile->imageSize-sig.rva && executable_range(g_base+sig.rva,sig.size) &&
          ReadProcessMemory(GetCurrentProcess(),reinterpret_cast<void*>(g_base+sig.rva),data,sig.size,&n) && n==sig.size &&
          match_signature(sig,data,sig.size,static_cast<std::uint32_t>(g_base-g_profile->imageBase));
        if(!valid) {
            if(verbose) {char msg[256];std::snprintf(msg,sizeof msg,"REJECT code=%s RVA=0x%08lx bytes=%lu: unreadable/non-executable/changed full function.",sig.name,static_cast<unsigned long>(sig.rva),static_cast<unsigned long>(sig.size));logline(msg);}
            return false;
        }
    }
    return true;
}
bool version_ok() {
    g_base=reinterpret_cast<std::uintptr_t>(GetModuleHandleW(nullptr));
    IMAGE_DOS_HEADER dos{};
    if(!readmem(g_base,dos)||dos.e_magic!=IMAGE_DOS_SIGNATURE || dos.e_lfanew<=0 || dos.e_lfanew>0x100000) {logline("REJECT: invalid DOS header.");return false;}
    IMAGE_NT_HEADERS32 nt{};
    if(!readmem(g_base+dos.e_lfanew,nt)||nt.Signature!=IMAGE_NT_SIGNATURE ||
      nt.FileHeader.Machine!=IMAGE_FILE_MACHINE_I386 || nt.OptionalHeader.Magic!=IMAGE_NT_OPTIONAL_HDR32_MAGIC) {logline("REJECT: host is not PE32/i386.");return false;}
    char msg[256];std::snprintf(msg,sizeof msg,"HOST pid=%lu base=0x%08lx SizeOfImage=0x%08lx timestamp=0x%08lx DryRun=%u",GetCurrentProcessId(),static_cast<unsigned long>(g_base),static_cast<unsigned long>(nt.OptionalHeader.SizeOfImage),static_cast<unsigned long>(nt.FileHeader.TimeDateStamp),g_dryRun?1u:0u);logline(msg);
    char hash[65]{};
    if(!file_hash(hash)){logline("REJECT: could not read/hash main EXE.");return false;}
    std::snprintf(msg,sizeof msg,"HOST SHA256=%s",hash);logline(msg);
    g_profile=select_profile(kProfiles,sizeof(kProfiles)/sizeof(VersionProfile),nt.OptionalHeader.SizeOfImage,nt.FileHeader.TimeDateStamp,hash);
    if(!g_profile){logline("REJECT: EXE hash/image-size/timestamp not in the exact two-profile whitelist.");return false;}
    std::snprintf(msg,sizeof msg,"PROFILE matched=%s",g_profile->name);logline(msg);
    // Both known images have no base relocations. Do not assume they can be rebased.
    if(g_base!=g_profile->imageBase){logline("REJECT: known EXE has no relocations; unexpected runtime image base.");return false;}
    if(!signatures_ok(false)) {
        logline("WAIT: known EXE matched; waiting up to 15 seconds for executable code initialization.");
        for(unsigned n=0;n<100 && !InterlockedCompareExchange(&g_stop,0,0);++n) {
            Sleep(150);if(signatures_ok(false))break;
        }
    }
    if(InterlockedCompareExchange(&g_stop,0,0) || !signatures_ok(true))return false;
    logline("VERIFY PASS: full native code chunks and executable memory protection; gameplay acceptance still pending.");
    return true;
}
bool focus_ok() {
    HWND fg=GetForegroundWindow();DWORD pid=0;
    if(!fg || !GetWindowThreadProcessId(fg,&pid) || pid!=GetCurrentProcessId())return false;
    if(fg!=g_window && !IsChild(g_window,fg))return false;
    GUITHREADINFO info{};info.cbSize=sizeof info;
    if(GetGUIThreadInfo(g_windowThread,&info)) {
        if(info.flags&(GUI_INMENUMODE|GUI_POPUPMENUMODE|GUI_SYSTEMMENUMODE))return false;
        wchar_t cls[128]{};
        if(info.hwndFocus && GetClassNameW(info.hwndFocus,cls,128)) {
            if(_wcsnicmp(cls,L"Edit",4)==0 || _wcsnicmp(cls,L"RichEdit",8)==0 || _wcsnicmp(cls,L"Chrome_",7)==0)return false;
        }
    }
    return true;
}
void attempt(int direction) {
    if(GetCurrentThreadId()!=g_windowThread || !focus_ok() || InterlockedCompareExchange(&g_stop,0,0))return;
    auto now=GetTickCount64();
    if(now-g_requestTime>250 || (g_lastCall && now-g_lastCall<g_cooldown)){logline("BLOCK: queued key expired (>250ms) or cooldown active.");return;}
    std::uintptr_t stateObj=ptr(addr(0x62C9B8C));int state=0;
    if(!object(stateObj,0x40)||!readmem(stateObj+0x3c,state)||(state!=4&&state!=7)) {
        logline("BLOCK: state is not one of native transition states (4/7).");return;
    }
    // Native caller chain: existing context -> thiscall resolver -> actor -> map manager.
    // Do not call the lazy singleton constructor or treat the legacy global as an actor.
    const auto context=ptr(addr(0x62EE560));
    if(!object(context,0xc4)){logline("BLOCK: native actor context unavailable.");return;}
    using ResolveActor=void* (__thiscall*)(void*);
    const auto player=reinterpret_cast<std::uintptr_t>(reinterpret_cast<ResolveActor>(addr(0x28F9E20))(reinterpret_cast<void*>(context)));
    char diag[320];
    std::snprintf(diag,sizeof diag,"ACTOR nativeContext=0x%08lx resolvedActor=0x%08lx readable=%u",static_cast<unsigned long>(context),static_cast<unsigned long>(player),object(player,0x1a0)?1u:0u);logline(diag);
    if(!object(player,0x1a0)){logline("BLOCK: native resolver returned no readable actor.");return;}
    const auto manager=ptr(player+0x8c);
    std::snprintf(diag,sizeof diag,"ACTOR mapManager=0x%08lx readable=%u",static_cast<unsigned long>(manager),object(manager,0x1acc)?1u:0u);logline(diag);
    if(!object(manager,0x1acc)){logline("BLOCK: native actor map manager unavailable.");return;}
    unsigned char pending=1,exits=0;
    if(!readmem(manager+0x1ac8,pending)||pending || !readmem(manager+0x1a14,exits) || !(exits&st::mask_for(direction))) {
        logline("BLOCK: transition pending or no directional exit.");return;
    }
    auto gateBase=ptr(manager+0x1a04+4*direction);
    if(!object(gateBase,4)){logline("BLOCK: no gate object.");return;}
    using DynamicCast=void* (__cdecl*)(void*,long,void*,void*,int);
    auto cast=reinterpret_cast<DynamicCast>(addr(0x48CAAB4));
    auto gate=reinterpret_cast<std::uintptr_t>(cast(reinterpret_cast<void*>(gateBase),0,
                    reinterpret_cast<void*>(addr(0x61C6FB0)),reinterpret_cast<void*>(addr(0x61F215C)),0));
    unsigned char active=0,pass=0;
    if(!object(gate,0x19b6)||!readmem(gate+0x1991,active)||!readmem(gate+0x19b4,pass)||active!=1||pass!=1) {
        logline("BLOCK: native directional gate is inactive/closed.");return;
    }
    using CanPass=unsigned char (__thiscall*)(void*,int);
    bool nativePass=reinterpret_cast<CanPass>(addr(0x1DDF6A0))(reinterpret_cast<void*>(manager),direction)!=0;
    if(!st::eligible(direction,state,pending!=0,exits,nativePass,true,active!=0,pass!=0)) {
        logline("BLOCK: native direction predicate rejected.");return;
    }
    char message[180];std::snprintf(message,sizeof message,"%s direction=%d; native gate checks passed (not a server ACK).",
      g_dryRun?"DRYRUN":"REQUEST",direction);logline(message);
    g_lastCall=now;
    if(g_dryRun)return;
    // Use the normal player wrapper, preserving owned-container construction,
    // native leader/context checks, normal packet construction and native pending state.
    // Never write gate flags, monster counts, coordinates or transition success.
    using Move=void (__thiscall*)(void*,int,int,int,unsigned char);
    reinterpret_cast<Move>(addr(0x2D2FEE0))(reinterpret_cast<void*>(player),direction,-1,-1,0);
    pending=0;readmem(manager+0x1ac8,pending);
    logline(pending?"NATIVE pending set; server acceptance NOT observed by this DLL.":
                       "NATIVE returned without pending; a native precondition may have rejected the request.");
}
LRESULT CALLBACK message_hook(int code, WPARAM w, LPARAM l) {
    if(code==HC_ACTION && w==PM_REMOVE && l && !InterlockedCompareExchange(&g_stop,0,0)) {
        const auto* m=reinterpret_cast<const MSG*>(l);
        if(m->hwnd==g_window && m->message==WM_NULL && !InterlockedCompareExchange(&g_inside,1,0)) {
            LONG d=InterlockedExchange(&g_request,-1);
            if(d>=0&&d<4)attempt(static_cast<int>(d));
            InterlockedExchange(&g_inside,0);
        }
    }
    return CallNextHookEx(g_hook,code,w,l);
}
struct WindowChoice{HWND best{};long long area=0;};
BOOL CALLBACK enum_window(HWND h,LPARAM param) {
    DWORD pid=0;GetWindowThreadProcessId(h,&pid);
    if(pid!=GetCurrentProcessId()||!IsWindowVisible(h)||GetWindow(h,GW_OWNER))return TRUE;
    RECT r{};if(!GetClientRect(h,&r))return TRUE;
    auto area=static_cast<long long>(r.right-r.left)*(r.bottom-r.top);
    auto* best=reinterpret_cast<WindowChoice*>(param);
    if(area>best->area){best->best=h;best->area=area;}return TRUE;
}
DWORD WINAPI worker(void*) {
    wchar_t path[32768];if(!GetModuleFileNameW(g_module,path,32768)) {InterlockedExchange(&g_status,-1);return 0;}
    wchar_t* end=std::wcsrchr(path,L'.');if(end)*end=0;
    std::swprintf(g_ini,32768,L"%ls.ini",path);std::swprintf(g_log,32768,L"%ls.log",path);
    logline("ST 0.3 loaded. Native-context actor resolver; full-code validation; gameplay acceptance pending.");
    if(GetPrivateProfileIntW(L"ST",L"Enabled",1,g_ini)==0){InterlockedExchange(&g_status,4);logline("Disabled by ST.ini.");return 0;}
    g_dryRun=GetPrivateProfileIntW(L"ST",L"DryRun",1,g_ini)!=0;
    auto cd=GetPrivateProfileIntW(L"ST",L"CooldownMs",800,g_ini);g_cooldown=cd<300?300:cd>5000?5000:cd;
    if(!version_ok()){InterlockedExchange(&g_status,-2);logline("VERSION REJECTED status=-2; no game hook or move call installed.");return 0;}
    // Keep code valid until process exit, including callbacks during ST_Stop.
    HMODULE pinned{};
    if(!GetModuleHandleExW(GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS|GET_MODULE_HANDLE_EX_FLAG_PIN,
          reinterpret_cast<LPCWSTR>(&worker),&pinned)){InterlockedExchange(&g_status,-3);return 0;}
    for(unsigned n=0;n<1200 && !g_stop;++n) {
        WindowChoice choice{};EnumWindows(enum_window,reinterpret_cast<LPARAM>(&choice));
        if(choice.best){g_window=choice.best;break;}Sleep(100);
    }
    if(!g_window||g_stop){InterlockedExchange(&g_status,4);logline("STOP: no game window or stop requested.");return 0;}
    g_windowThread=GetWindowThreadProcessId(g_window,nullptr);
    g_hook=SetWindowsHookExW(WH_GETMESSAGE,message_hook,g_module,g_windowThread);
    if(!g_hook){InterlockedExchange(&g_status,-4);char msg[128];std::snprintf(msg,sizeof msg,"HOOK FAILED status=-4 Win32=%lu; no native calls enabled.",GetLastError());logline(msg);return 0;}
    InterlockedExchange(&g_status,g_dryRun?1:2);
    logline(g_dryRun?"READY status=1 diagnostic-only; ALT+direction; no move requests.":"READY status=2 active candidate; ALT+direction; native move requests enabled.");
    st::Policy policy;
    while(!InterlockedCompareExchange(&g_stop,0,0) && IsWindow(g_window)) {
        unsigned arrows=0;
        const int keys[]={VK_LEFT,VK_RIGHT,VK_UP,VK_DOWN};
        for(unsigned d=0;d<4;++d)if(GetAsyncKeyState(keys[d])&0x8000)arrows|=1u<<d;
        st::Keys k{(GetAsyncKeyState(VK_MENU)&0x8000)!=0,(GetAsyncKeyState(VK_CONTROL)&0x8000)!=0,
                   (GetAsyncKeyState(VK_SHIFT)&0x8000)!=0,arrows};
        int d=policy.poll(k,focus_ok(),GetTickCount64(),g_cooldown);
        if(d>=0 && !InterlockedCompareExchange(&g_inside,0,0) && InterlockedCompareExchange(&g_request,0,0)==-1) {
            char msg[96];std::snprintf(msg,sizeof msg,"KEY direction=%d; dispatching to window thread.",d);logline(msg);
            g_requestTime=GetTickCount64();InterlockedExchange(&g_request,d);
            if(!PostMessageW(g_window,WM_NULL,0,0)){InterlockedExchange(&g_request,-1);logline("DISPATCH FAILED: PostMessage to game window failed.");}
        }
        Sleep(15);
    }
    InterlockedExchange(&g_stop,1);InterlockedExchange(&g_request,-1);
    if(g_hook){UnhookWindowsHookEx(g_hook);g_hook=nullptr;}
    InterlockedExchange(&g_status,4);logline("STOPPED; hook removed. Module is pinned until process exit.");return 0;
}
}
extern "C" __declspec(dllexport) void __cdecl ST_Stop() {InterlockedExchange(&g_stop,1);}
extern "C" __declspec(dllexport) long __cdecl ST_Status() {return InterlockedCompareExchange(&g_status,0,0);}
extern "C" __declspec(dllexport) unsigned __cdecl ST_Version() {return 0x00030000;}
BOOL WINAPI DllMain(HINSTANCE self,DWORD reason,LPVOID) {
    if(reason==DLL_PROCESS_ATTACH) {
        g_module=self;DisableThreadLibraryCalls(self);
        HANDLE t=CreateThread(nullptr,0,worker,nullptr,0,nullptr);
        if(t)CloseHandle(t);else InterlockedExchange(&g_status,-1);
    }
    return TRUE;
}
