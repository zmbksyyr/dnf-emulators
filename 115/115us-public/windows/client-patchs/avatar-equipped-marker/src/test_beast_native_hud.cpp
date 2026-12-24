#include "shop115.cpp"
#include <cassert>
#include <cstdio>
using namespace beastcontrol;
static unsigned char nodes[2][1024];
struct Control {uintptr_t table;LONG strong,weak;};
static Control controls[2];
static unsigned created,attached,destroyed;
static bool imagesPresent=true,attachAllowed=true;
static uintptr_t resourceTable[16],managerTable[3];
static Control resource;
static uintptr_t manager;
static void Strong(void*){++destroyed;}
static void WeakDestroy(void*){}
static uintptr_t controlTable[]={(uintptr_t)&Strong,(uintptr_t)&WeakDestroy};
static void ImageDestroy(void*){assert(false&&"resource owner must retain its reference");}
static HudImage* Lookup(void*,HudImage* out,const wchar_t* path){
 assert(wcscmp(path,L"Interface2/115us/beast_controls.img")==0);
 if(imagesPresent){out->value=(uintptr_t)&resource;++resource.strong;}return out;
}
static HudImage* Frame(void*,HudImage* out,int index){
 assert(index>=0&&index<16);out->value=(uintptr_t)&resource;++resource.strong;return out;
}
static Pair* Create(Pair* out){
 assert(created<2);unsigned i=created++;
 memset(nodes[i],0,sizeof(nodes[i]));*(uintptr_t*)nodes[i]=gBase+0xb1c3700;
 nodes[i][140]=nodes[i][141]=1;controls[i]={(uintptr_t)controlTable,1,1};
 *out={(uintptr_t)nodes[i],(uintptr_t)&controls[i]};return out;
}
static void Show(void* node,bool show){((unsigned char*)node)[140]=show;}
static void Size(void* node,const float* size){memcpy((char*)node+152,size,8);}
static int Attach(void* parent,Pair* node){
 assert(parent==(void*)0x123400);
 if(attachAllowed){++attached;InterlockedIncrement((volatile LONG*)(node->control+8));}
 Pair consumed=*node;Release(consumed);return attachAllowed?1:0;
}
static void ResetFixture(){
 for(auto& n:hudNodes)Release(n);
 // Simulate native parent teardown, releasing its separate owning references.
 for(unsigned i=0;i<attached;i++){Pair n{(uintptr_t)nodes[i],(uintptr_t)&controls[i]};Release(n);}
 created=attached=destroyed=0;hudParent=0;hudResourceRetry=0;hudFailed=false;pending=0;
}
int main(){
 auto reserve=(unsigned char*)VirtualAlloc(nullptr,0x10000000,MEM_RESERVE,PAGE_NOACCESS);assert(reserve);gBase=(uintptr_t)reserve;
 auto page=[&](uintptr_t rva){assert(VirtualAlloc(reserve+(rva&~uintptr_t(0xfff)),0x1000,MEM_COMMIT,PAGE_EXECUTE_READWRITE));};
 auto stub=[&](uintptr_t rva,uintptr_t target){page(rva);unsigned char code[]={0x48,0xb8,0,0,0,0,0,0,0,0,0xff,0xe0};memcpy(code+2,&target,8);memcpy(reserve+rva,code,sizeof(code));FlushInstructionCache(GetCurrentProcess(),reserve+rva,sizeof(code));};
 stub(0x6ed0a10,(uintptr_t)&Create);stub(0x6ecf340,(uintptr_t)&Attach);stub(0x6ed39a0,(uintptr_t)&Size);stub(0x6ed3a90,(uintptr_t)&Show);
 stub(0x10000,(uintptr_t)&Lookup);stub(0x11000,(uintptr_t)&Frame);stub(0x12000,(uintptr_t)&ImageDestroy);
 page(0xf1c39c8);managerTable[2]=gBase+0x10000;manager=(uintptr_t)managerTable;*(uintptr_t*)(reserve+0xf1c39c8)=(uintptr_t)&manager;
 resourceTable[1]=gBase+0x12000;resourceTable[15]=gBase+0x11000;resource={(uintptr_t)resourceTable,1,0};
 hudReady=true;imagesPresent=false;
 assert(!HudCreate(0x123400)&&created==0&&attached==0&&resource.strong==1);
 imagesPresent=true;hudResourceRetry=0;
 assert(HudCreate(0x123400)&&created==2&&attached==2&&resource.strong==1);
 for(unsigned i=0;i<2;i++){
  assert(controls[i].strong==2&&nodes[i][140]==0);
  assert(*(float*)(nodes[i]+152)==28&&*(float*)(nodes[i]+156)==28);
  assert(*(HudCallback**)(nodes[i]+512)==&hudDrawCallback);
  assert(*(HudCallback**)(nodes[i]+552)==&hudEventCallback);
  HudShow(hudNodes[i].object,true);
  for(unsigned event:{8u,10u,12u,16u,17u}){HudClick(&hudNodes[i],event,true);assert(pending==0);}
  HudClick(&hudNodes[i],13,false);assert(pending==0);
  HudClick(&hudNodes[i],13,true);assert(pending==LONG(i+1));pending=0;
 }
 Pair old{(uintptr_t)0x112233,0};HudClick(&old,13,true);assert(!pending);
 HudShow(hudNodes[0].object,false);HudClick(&hudNodes[0],13,true);assert(!pending);
 nodes[1][141]=0;HudClick(&hudNodes[1],13,true);assert(!pending);
 pending=2;HudFail("unit test fail closed");assert(hudFailed&&!pending&&!nodes[1][140]);
 ResetFixture();attachAllowed=false;
 assert(!HudCreate(0x123400)&&hudFailed&&created==2&&attached==0);
 assert(controls[0].strong==1&&controls[1].strong==1&&!nodes[0][140]&&!nodes[1][140]);
 // Sync must not repeatedly allocate after an attachment failure.
 SyncNativeHud();assert(created==2);
 ResetFixture();VirtualFree(reserve,0,MEM_RELEASE);gBase=0;
 puts("native HUD: resource gate, ownership, click filtering, visibility and failure guards passed");
}
