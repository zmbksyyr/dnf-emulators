/* Explicit channel-name mojibake only. No codepage writes or cache mutation. */
#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <stdio.h>
#include <stdint.h>
#include <string.h>
#include <wchar.h>
#include <tlhelp32.h>
#include "channel-name-table.h"

static HMODULE self;
static LONG started, drawHits, widthHits;
static wchar_t logPath[MAX_PATH], statusPath[MAX_PATH];
typedef void (__fastcall *DrawFn)(void*,float,float,uint32_t,const wchar_t*,unsigned char);
typedef float (__fastcall *WidthFn)(void*,const wchar_t*,int,const void*);
static DrawFn originalDraw;
static WidthFn originalWidth;

/* Exact NUL-terminated matches only; invalid/protected pointers pass through.
 * Native draw/width ABI established by the existing HUD font evidence. */
static const wchar_t* repair(const wchar_t* text, int count, int* outCount) {
    if (!text || count < -1 || count > 64) return text;
    __try {
        wchar_t first=text[0];
        if (first<128) return text;
        for (size_t i=0;i<sizeof(channelNames)/sizeof(channelNames[0]);++i) {
            const ChannelName* n=&channelNames[i];
            if (first!=n->wrong[0] || (count>=0 && (size_t)count!=n->wrongCount)) continue;
            if (memcmp(text,n->wrong,n->wrongCount*sizeof(wchar_t))==0 &&
                (count>=0 || text[n->wrongCount]==0)) {
                if(outCount) *outCount=count<0?-1:(int)n->rightCount;
                return n->right;
            }
        }
    } __except(EXCEPTION_EXECUTE_HANDLER) { return text; }
    return text;
}
__declspec(dllexport) const wchar_t* WINAPI ChannelRepair(const wchar_t* text,int count,int* outCount) { return repair(text,count,outCount); }
static void hit(const char* kind,LONG n) {
    if(n>4) return;
    FILE* f=NULL; if(_wfopen_s(&f,logPath,L"ab")==0 && f) {fprintf(f,"%s corrected hit=%ld\n",kind,n);fclose(f);}
}
static void __fastcall draw(void* ctx,float x,float y,uint32_t color,const wchar_t* text,unsigned char flag) {
    const wchar_t* fixed=repair(text,-1,NULL);
    if(fixed!=text) hit("draw",InterlockedIncrement(&drawHits));
    originalDraw(ctx,x,y,color,fixed,flag);
}
static float __fastcall width(void* font,const wchar_t* text,int count,const void* style) {
    int actual=count; const wchar_t* fixed=repair(text,count,&actual);
    if(fixed!=text) hit("width",InterlockedIncrement(&widthHits));
    return originalWidth(font,fixed,actual,style);
}
static void jump(BYTE* at,const void* target) {
    at[0]=0xff;at[1]=0x25;memset(at+2,0,4);memcpy(at+6,&target,sizeof(target));
}
static void resumeThreads(HANDLE* threads,unsigned n){while(n){HANDLE h=threads[--n];ResumeThread(h);CloseHandle(h);}}
static int pauseThreads(BYTE* at,size_t size,HANDLE* threads,unsigned* n){
    *n=0;HANDLE snapshot=CreateToolhelp32Snapshot(TH32CS_SNAPTHREAD,0);if(snapshot==INVALID_HANDLE_VALUE)return 0;
    THREADENTRY32 e={sizeof(e)};int ok=1;
    if(Thread32First(snapshot,&e))do{
        if(e.th32OwnerProcessID!=GetCurrentProcessId()||e.th32ThreadID==GetCurrentThreadId())continue;
        if(*n>=256){ok=0;break;}
        HANDLE h=OpenThread(THREAD_SUSPEND_RESUME|THREAD_GET_CONTEXT|THREAD_QUERY_INFORMATION,FALSE,e.th32ThreadID);
        if(!h){ok=0;break;}
        if(SuspendThread(h)==(DWORD)-1){CloseHandle(h);ok=0;break;}
        threads[(*n)++]=h;CONTEXT c={0};c.ContextFlags=CONTEXT_CONTROL;
        if(!GetThreadContext(h,&c)||(c.Rip>=(DWORD64)at&&c.Rip<(DWORD64)(at+size))){ok=0;break;}
    }while(Thread32Next(snapshot,&e));
    CloseHandle(snapshot);if(!ok){resumeThreads(threads,*n);*n=0;}return ok;
}
/* Whole native entry instructions with no relative operands. Trampoline is
 * published before patch. Existing detours or another client build reject. */
static int install(BYTE* at,const BYTE* expected,size_t size,void* hook,void** original) {
    BYTE bytes[32];SIZE_T got=0;
    if(!ReadProcessMemory(GetCurrentProcess(),at,bytes,size,&got)||got!=size||memcmp(bytes,expected,size))return 0;
    BYTE* trampoline=VirtualAlloc(NULL,size+14,MEM_COMMIT|MEM_RESERVE,PAGE_READWRITE);
    if(!trampoline)return 0;
    memcpy(trampoline,bytes,size);jump(trampoline+size,at+size);
    DWORD old;
    if(!VirtualProtect(trampoline,size+14,PAGE_EXECUTE_READ,&old)){VirtualFree(trampoline,0,MEM_RELEASE);return 0;}
    FlushInstructionCache(GetCurrentProcess(),trampoline,size+14);
    BYTE patch[32];memset(patch,0x90,size);jump(patch,hook);
    HANDLE threads[256];unsigned count=0;
    if(!pauseThreads(at,size,threads,&count)){VirtualFree(trampoline,0,MEM_RELEASE);return 0;}
    if(memcmp(at,expected,size)||!VirtualProtect(at,size,PAGE_EXECUTE_READWRITE,&old)){resumeThreads(threads,count);VirtualFree(trampoline,0,MEM_RELEASE);return 0;}
    *original=trampoline;
    memcpy(at,patch,size);
    FlushInstructionCache(GetCurrentProcess(),at,size);
    DWORD ignored;VirtualProtect(at,size,old,&ignored);
    resumeThreads(threads,count);
    return 1;
}
static int testDrawOK,testWidthOK;
static void __fastcall testDraw(void* c,float x,float y,uint32_t color,const wchar_t* t,unsigned char flag){
    testDrawOK=c==(void*)0x1234&&x==1.25f&&y==-2.5f&&color==0x12345678&&flag==3&&!wcscmp(t,channelNames[0].right);
}
static float __fastcall testWidth(void* font,const wchar_t* t,int count,const void* style){
    testWidthOK=font==(void*)0x5678&&style==(void*)0x9abc&&count==(int)channelNames[0].rightCount&&!wcscmp(t,channelNames[0].right);
    return 12.5f;
}
static int WINAPI testReplacement(void){return 7;}
/* Self-process offline only: ABI forwarding and executable trampoline proof. */
__declspec(dllexport) int WINAPI ChannelSelfTest(void){
    if(started)return 0;
    originalDraw=testDraw;originalWidth=testWidth;
    draw((void*)0x1234,1.25f,-2.5f,0x12345678,channelNames[0].wrong,3);
    float result=width((void*)0x5678,channelNames[0].wrong,(int)channelNames[0].wrongCount,(void*)0x9abc);
    originalDraw=NULL;originalWidth=NULL;
    if(!testDrawOK||!testWidthOK||result!=12.5f)return 0;
    BYTE* code=VirtualAlloc(NULL,4096,MEM_COMMIT|MEM_RESERVE,PAGE_EXECUTE_READWRITE);if(!code)return 0;
    BYTE expected[16];memset(expected,0x90,16);memcpy(code,expected,16);
    const BYTE tail[]={0xb8,42,0,0,0,0xc3};memcpy(code+16,tail,sizeof(tail));
    FlushInstructionCache(GetCurrentProcess(),code,22);void* trampoline=NULL;
    int ok=install(code,expected,16,(void*)testReplacement,&trampoline);
    if(ok){ok=((int(WINAPI*)(void))code)()==7&&((int(WINAPI*)(void))trampoline)()==42;
        void* untouched=NULL;if(install(code,expected,16,(void*)testReplacement,&untouched)||untouched)ok=0;
        memcpy(code,expected,16);FlushInstructionCache(GetCurrentProcess(),code,22);
        if(((int(WINAPI*)(void))code)()!=42)ok=0;
        VirtualFree(trampoline,0,MEM_RELEASE);
    }
    VirtualFree(code,0,MEM_RELEASE);return ok;
}
static DWORD WINAPI worker(void* unused) {
    (void)unused;
    static const BYTE drawBytes[]={0x48,0x89,0x5c,0x24,0x08,0x57,0x48,0x83,0xec,0x50,0x0f,0x29,0x74,0x24,0x40};
    static const BYTE widthBytes[]={0x48,0x8b,0xc4,0x41,0x56,0x48,0x83,0xec,0x60,0x48,0xc7,0x40,0xc8,0xfe,0xff,0xff,0xff};
    BYTE* base=(BYTE*)GetModuleHandleW(NULL);
    int d=0,w=0;
    for(unsigned i=0;i<900 && (!d||!w);++i) {
        if(!d)d=install(base+0x6ebded0,drawBytes,sizeof(drawBytes),(void*)draw,(void**)&originalDraw);
        if(!w)w=install(base+0x7044c90,widthBytes,sizeof(widthBytes),(void*)width,(void**)&originalWidth);
        if(!d||!w)Sleep(200);
    }
    FILE* f=NULL;if(_wfopen_s(&f,statusPath,L"wb")==0&&f){fprintf(f,"{\"ready\":%s,\"draw\":%d,\"width\":%d,\"scope\":\"exact-channel-mojibake\"}\n",d&&w?"true":"false",d,w);fclose(f);}
    return 0;
}
__declspec(dllexport) DWORD WINAPI ModStart(void) {
    if(InterlockedCompareExchange(&started,1,0))return 0;
    GetModuleFileNameW(self,logPath,MAX_PATH);wchar_t* slash=wcsrchr(logPath,L'\\');if(!slash)return 1;
    wcscpy_s(slash+1,MAX_PATH-(size_t)(slash+1-logPath),L"channel-names.log");
    wcscpy_s(statusPath,MAX_PATH,logPath);slash=wcsrchr(statusPath,L'\\');wcscpy_s(slash+1,MAX_PATH-(size_t)(slash+1-statusPath),L"channel-names.status.json");
    HANDLE thread=CreateThread(NULL,0,worker,NULL,0,NULL);if(!thread)return 1;CloseHandle(thread);return 0;
}
__declspec(dllexport) const char* WINAPI ModName(void){return "Exact channel name UTF8/CP437 display repair candidate 0.1.0";}
BOOL WINAPI DllMain(HINSTANCE module,DWORD reason,LPVOID reserved){(void)reserved;if(reason==DLL_PROCESS_ATTACH){self=module;DisableThreadLibraryCalls(module);}return TRUE;}
