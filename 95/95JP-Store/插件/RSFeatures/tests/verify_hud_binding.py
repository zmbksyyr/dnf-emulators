from pathlib import Path
import re, subprocess, sys
root=Path(__file__).resolve().parents[1] / 'build/tests'
root.mkdir(parents=True,exist_ok=True)
source=(Path(__file__).resolve().parents[1] / 'src/features.cpp').read_text(encoding='utf-8-sig')
m=re.search(r'static void SyncHudEntries\(unsigned char\* manager\).*?(?=\nstatic )',source,re.S)
if not m or 'SyncHudEntries(manager);' not in source:
    print('FAIL: HUD owner subscription missing or not called');sys.exit(1)
fn=m.group().replace('if (!Readable((void*)subscribe, sizeof(expected)) ||\n        memcmp((void*)subscribe, expected, sizeof(expected)) != 0) return;', '(void)expected;')
prefix=r'''#include <windows.h>
#include <cstdio>
#include <cstdint>
#include <cstring>
struct SharedPtr {void* object;void* block;};
struct HudEntryReceiver {void** table;int category;int action;int controlId;void* button;};
static void HudEntryEvent() {}
static HudEntryReceiver g_hudEntryReceivers[]={{nullptr,1,2,65001,nullptr},{nullptr,1,3,65002,nullptr},{nullptr,1,1,65003,nullptr}};
static unsigned char buttons[3][0x140]={};
static int subscriptions[3]={}, releases=0, lookups=0;
static bool present[3]={true,true,true};
static void* expectedContainer;
static void LogF(const wchar_t*,...) {}
static bool Readable(const void* p,size_t n) { MEMORY_BASIC_INFORMATION m={};return p&&n&&VirtualQuery(p,&m,sizeof(m))&&m.State==MEM_COMMIT&&!(m.Protect&(PAGE_GUARD|PAGE_NOACCESS))&&(uintptr_t)p+n<=(uintptr_t)m.BaseAddress+m.RegionSize; }
static void ReleaseShared(SharedPtr& v) {++releases;v={};}
static void __fastcall Lookup(void* self,void*,SharedPtr* out,int id) {++lookups;*out={};int i=id-65001;if(self==expectedContainer&&i>=0&&i<3&&present[i])out->object=buttons[i];}
static void __fastcall Subscribe(void* self,void*,HudEntryReceiver* r) {int i=r->controlId-65001;if(i>=0&&i<3&&self==buttons[i]){++subscriptions[i];*(void**)(buttons[i]+0x134)=(void*)1;}}
static uintptr_t Arad(uintptr_t a) {switch(a){case 0x5583930:return 0x11111111;case 0x2DE2F80:return (uintptr_t)&Lookup;case 0x3C934A0:return (uintptr_t)&Subscribe;}return 0;}
'''
main=r'''
int main(){
static_assert(sizeof(void*)==4,"x86 required");
unsigned char manager[0x54]={},hud[0x58]={},container[0x30]={};
expectedContainer=container;*(void**)(manager+0x50)=hud;*(uintptr_t*)hud=0x11111111;*(void**)(hud+0x54)=container;
SyncHudEntries(manager);
for(int i=0;i<3;++i)if(subscriptions[i]!=1||g_hudEntryReceivers[i].button!=buttons[i])return 10+i;
SyncHudEntries(manager);for(int i=0;i<3;++i)if(subscriptions[i]!=1)return 20+i;
present[1]=false;SyncHudEntries(manager);if(g_hudEntryReceivers[1].button)return 30;
present[1]=true;*(void**)(buttons[1]+0x134)=nullptr;SyncHudEntries(manager);if(subscriptions[1]!=2)return 31;
*(void**)(buttons[2]+0x134)=nullptr;SyncHudEntries(manager);if(subscriptions[2]!=2)return 32;
int before=lookups;*(uintptr_t*)hud=0;SyncHudEntries(manager);if(before!=lookups)return 33;
if(releases!=15)return 34;
printf("PASS HUD: three bindings, repeat-sync idempotence, recreated controls, missing dispatcher, foreign owner, shared-reference releases\n");return 0;
}
'''
(root/'hud_binding_harness.cpp').write_text(prefix+fn+main,encoding='utf-8')
print('PASS source wiring; generated actual-function harness')
