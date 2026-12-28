#define WIN32_LEAN_AND_MEAN
#define _CRT_SECURE_NO_WARNINGS
#include <windows.h>
#include <stdio.h>
#include <string.h>

/* Native evidence: DFO.exe SHA256 1ea08a76...7b58e4.
 * Only seven VP UI call sites are changed, never the shared awakening getter.
 * No packet, save, skill definition, awakening button or EXE file is changed.
 * Points and eligibility of individual skills remain server/PVF owned.
 */
typedef struct Patch { DWORD rva; unsigned char before[5]; } Patch;
static const Patch patches[] = {
 {0x5604b10,{0xe8,0xdb,0x9c,0x6e,0x00}},
 {0x561f24a,{0xe8,0xa1,0xf5,0x6c,0x00}},
 {0x5621f13,{0xe8,0xd8,0xc8,0x6c,0x00}},
 {0x562406c,{0xe8,0x7f,0xa7,0x6c,0x00}},
 {0x5624f45,{0xe8,0xa6,0x98,0x6c,0x00}},
 {0x56254fd,{0xe8,0xee,0x92,0x6c,0x00}},
 {0x5631051,{0xe8,0x9a,0xd7,0x6b,0x00}}
};
static const unsigned char replacement[5]={0xb0,0x01,0x90,0x90,0x90};
static const unsigned char gate[]={0x8b,0x81,0xf8,0x75,0,0,0x85,0xd2,0x75,6,0x85,0xc0,0x0f,0x9f,0xc0,0xc3,0x3b,0xc2,0x0f,0x9d,0xc0,0xc3};
static HMODULE self;
static volatile LONG started;

static void report(int ready,const char *reason) {
 wchar_t path[MAX_PATH]; FILE *f; wchar_t *slash;
 if (!GetModuleFileNameW(self,path,MAX_PATH)) return;
 slash=wcsrchr(path,L'\\'); if(!slash)return;
 wcscpy(slash+1,L"vp-linear-growth.status.json");
 f=_wfopen(path,L"wb");
 if(f){fprintf(f,"{\"version\":\"1.0.0\",\"ready\":%s,\"enabled\":%s,\"sites\":7,\"rejectReason\":\"%s\"}\n",ready?"true":"false",ready?"true":"false",reason);fclose(f);}
 wcscpy(slash+1,L"vp-linear-growth.log");
 f=_wfopen(path,L"ab");if(f){fprintf(f,"VP UI ready=%d: %s (awakening state unchanged)\n",ready,reason);fclose(f);}
}

static int readable(const void *p,SIZE_T n) {
 MEMORY_BASIC_INFORMATION m;
 if(!VirtualQuery(p,&m,sizeof(m))||m.State!=MEM_COMMIT||m.Protect&(PAGE_NOACCESS|PAGE_GUARD))return 0;
 return (const unsigned char*)p+n<=(const unsigned char*)m.BaseAddress+m.RegionSize;
}

static int verify(unsigned char *base,SIZE_T size) {
 size_t i;
 if(size<0x5cee7f0+sizeof(gate)||!readable(base+0x5cee7f0,sizeof(gate))||memcmp(base+0x5cee7f0,gate,sizeof(gate)))return 0;
 for(i=0;i<sizeof(patches)/sizeof(patches[0]);i++)
  if(!readable(base+patches[i].rva,5)||memcmp(base+patches[i].rva,patches[i].before,5))return 0;
 return 1;
}

static int write_site(unsigned char *where,const unsigned char *bytes) {
 DWORD old,ignored;
 if(!VirtualProtect(where,5,PAGE_EXECUTE_READWRITE,&old))return 0;
 memcpy(where,bytes,5);FlushInstructionCache(GetCurrentProcess(),where,5);
 return VirtualProtect(where,5,old,&ignored)!=0;
}

__declspec(dllexport) const char *WINAPI ModName(void){return "VP Linear Growth UI 1.0.0";}
__declspec(dllexport) DWORD WINAPI ModStart(void) {
 unsigned char *base; IMAGE_DOS_HEADER *dos; IMAGE_NT_HEADERS64 *nt; size_t i,j;
 if(InterlockedCompareExchange(&started,1,0))return 0;
 base=(unsigned char*)GetModuleHandleW(NULL);dos=(IMAGE_DOS_HEADER*)base;
 if(!base||!readable(dos,sizeof(*dos))||dos->e_magic!=IMAGE_DOS_SIGNATURE||dos->e_lfanew<0){report(0,"bad PE");return 1;}
 nt=(IMAGE_NT_HEADERS64*)(base+dos->e_lfanew);
 if(!readable(nt,sizeof(*nt))||nt->Signature!=IMAGE_NT_SIGNATURE||nt->OptionalHeader.Magic!=IMAGE_NT_OPTIONAL_HDR64_MAGIC||!verify(base,nt->OptionalHeader.SizeOfImage)){report(0,"native byte guard mismatch; no changes");return 2;}
 for(i=0;i<sizeof(patches)/sizeof(patches[0]);i++){
  if(!write_site(base+patches[i].rva,replacement)){
   int restored=1;
   /* Include this site: restoring page protection can fail after the write. */
   for(j=0;j<=i;j++)if(!write_site(base+patches[j].rva,patches[j].before))restored=0;
   report(0,restored?"patch failed; rolled back":"patch failed; rollback incomplete");return 3;
  }
 }
 report(1,"seven VP gates enabled; server owns earned points");return 0;
}

BOOL WINAPI DllMain(HINSTANCE module,DWORD reason,LPVOID reserved){
 (void)reserved;if(reason==DLL_PROCESS_ATTACH){self=module;DisableThreadLibraryCalls(module);}return TRUE;
}

#ifdef VP_SELFTEST
int main(void){
 const SIZE_T size=0x5cee7f0+0x1000;size_t i;
 unsigned char *b=(unsigned char*)VirtualAlloc(NULL,size,MEM_COMMIT|MEM_RESERVE,PAGE_READWRITE);
 if(!b)return 1;
 memcpy(b+0x5cee7f0,gate,sizeof(gate));
 for(i=0;i<sizeof(patches)/sizeof(patches[0]);i++)memcpy(b+patches[i].rva,patches[i].before,5);
 if(!verify(b,size))return 2;
 for(i=0;i<sizeof(patches)/sizeof(patches[0]);i++){
  b[patches[i].rva]^=1;if(verify(b,size))return 3;b[patches[i].rva]^=1;
 }
 b[0x5cee7f0]^=1;if(verify(b,size))return 4;b[0x5cee7f0]^=1;
 for(i=0;i<sizeof(patches)/sizeof(patches[0]);i++){
  if(!write_site(b+patches[i].rva,replacement)||memcmp(b+patches[i].rva,replacement,5))return 5;
  if(!write_site(b+patches[i].rva,patches[i].before))return 6;
 }
 if(!verify(b,size))return 7;
 VirtualFree(b,0,MEM_RELEASE);puts("PASS: all-site guard, each mismatch, native getter guard, memory patch and byte-exact restoration");return 0;
}
#endif
