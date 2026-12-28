#pragma once
#include <cmath>
// Native UI tree, not an HWND overlay. See README for the verified 115 ABI.
namespace beastcontrol {
static HWND gameWindow;
static Pair hudNodes[2]{};
static uintptr_t hudParent;
static bool hudReady, hudFailed;
static DWORD hudResourceRetry;
static bool hudResourceReported;
struct HudImage {uintptr_t value;};
struct HudCallback {const uintptr_t* table;};
static BOOL CALLBACK FindGame(HWND w,LPARAM) {
 DWORD pid=0;GetWindowThreadProcessId(w,&pid);RECT r{};
 if(pid==GetCurrentProcessId()&&IsWindowVisible(w)&&!GetWindow(w,GW_OWNER)&&GetClientRect(w,&r)&&r.right>=400&&r.bottom>=300){gameWindow=w;return FALSE;}return TRUE;
}
static bool HudCode(uintptr_t p) {
 MEMORY_BASIC_INFORMATION m{};
 if(p<gBase||p>=gBase+0x8b00000||!VirtualQuery((void*)p,&m,sizeof(m))||m.State!=MEM_COMMIT||m.Protect&(PAGE_GUARD|PAGE_NOACCESS))return false;
 DWORD protection=m.Protect&0xff;
 return protection==PAGE_EXECUTE||protection==PAGE_EXECUTE_READ||protection==PAGE_EXECUTE_READWRITE||protection==PAGE_EXECUTE_WRITECOPY;
}
static void HudReleaseImage(HudImage& ref) {
 uintptr_t p=ref.value;ref.value=0;if(!p)return;
 uintptr_t table=0,destroy=0;LONG count=0;
 if(!Read(p,table)||!Read(p+8,count)||count<=0||!Read(table+8,destroy)||!HudCode(destroy))return;
 if(InterlockedDecrement((volatile LONG*)(p+8))==0)((void(__fastcall*)(void*))destroy)((void*)p);
}
static bool HudFrame(unsigned index,HudImage& pack,HudImage& frame) {
 uintptr_t manager=0,table=0,lookup=0,getFrame=0;
 if(!Read(gBase+0xf1c39c8,manager)||!Read(manager,table)||!Read(table+0x10,lookup)||!HudCode(lookup))return false;
 ((HudImage*(__fastcall*)(void*,HudImage*,const wchar_t*))lookup)((void*)manager,&pack,L"Interface2/115us/beast_controls.img");
 if(!pack.value||!Read(pack.value,table)||!Read(table+0x78,getFrame)||!HudCode(getFrame))return false;
 ((HudImage*(__fastcall*)(void*,HudImage*,int))getFrame)((void*)pack.value,&frame,(int)index);
 return frame.value!=0;
}
static bool HudAllowed() {
 DWORD draw=(DWORD)InterlockedCompareExchange(&townDrawTime,0,0);
 return !hudFailed&&!disabled&&InterlockedCompareExchange(&hudVisible,0,0)&&draw&&GetTickCount()-draw<=350&&
        owner&&Town()==owner&&Scene(owner)==ownerScene&&!ShopDisplayed()&&
        IsWindow(gameWindow)&&GetForegroundWindow()==gameWindow&&!IsIconic(gameWindow);
}
static void HudShow(uintptr_t node,bool show) {
 unsigned char current=0;
 if(Read(node+140,current)&&current!=(unsigned char)show)
  ((void(__fastcall*)(void*,bool))(gBase+0x6ed3a90))((void*)node,show);
}
static void HudHide() {for(auto& node:hudNodes)if(node.object)HudShow(node.object,false);}
static void HudFail(const char* reason) {
 hudFailed=true;InterlockedExchange(&pending,0);
 // Do not call an unverified native visibility method after a fingerprint failure.
 if(hudReady){__try {HudHide();} __except(EXCEPTION_EXECUTE_HANDLER){}}
 Log("BEAST_HUD disabled: %s",reason);
}
static int HudNodeIndex(const Pair* node) {
 if(!node)return -1;
 for(int i=0;i<2;i++)if(node->object&&node->object==hudNodes[i].object)return i;
 return -1;
}
static uintptr_t __fastcall HudNoop(){return 0;}
static void HudClick(const Pair* node,unsigned event,bool allowed) {
 // Native event 13 is a completed left click (same native control pressed/released).
 // The native tree has already selected the topmost eligible control.
 unsigned char visible=0,enabled=0;
 if(event!=13||HudNodeIndex(node)<0||!allowed||
    !Read(node->object+140,visible)||!visible||!Read(node->object+141,enabled)||!enabled)return;
 InterlockedExchange(&pending,HudNodeIndex(node)+1);
}
static void __fastcall HudEvent(void*,const Pair* node,unsigned event,uintptr_t,uintptr_t) {
 if(event!=13)return;
 __try {HudClick(node,event,HudAllowed());} __except(EXCEPTION_EXECUTE_HANDLER){HudFail("native input exception");}
}
static void HudPaintImpl(const Pair* node) {
 int index=HudNodeIndex(node);if(index<0)return;
 if(!HudAllowed()){HudShow(node->object,false);return;}
 HudImage pack{},frame{};
 __try {
  float x=0,y=0;int id=-1,hover=-2,press=-2;
  if(!Read(node->object+168,x)||!Read(node->object+172,y)||!std::isfinite(x)||!std::isfinite(y))return;
  Read(node->object+496,id);Read(gBase+0xdc6b648,hover);Read(gBase+0xdc6b664,press);
  unsigned base=index?(InterlockedCompareExchange(&hudMounted,0,0)?12u:8u):(InterlockedCompareExchange(&hudSummoned,0,0)?4u:0u);
  unsigned state=hover==id?(press==id?2u:1u):0u;
  if(HudFrame(base+state,pack,frame))
   ((void(__fastcall*)(void*,float,float,const HudImage*,const void*,unsigned,float,float))(gBase+0x6ebbd30))
    ((void*)(node->object+856),x,y,&frame,nullptr,0xffffffff,1.0f,1.0f);
  else HudFail("button image unavailable during drawing");
 } __finally {HudReleaseImage(frame);HudReleaseImage(pack);}
}
static void __fastcall HudPaint(void*,const Pair* node) {
 __try {HudPaintImpl(node);} __except(EXCEPTION_EXECUTE_HANDLER){HudFail("native draw exception");}
}
// +512 is a borrowed drawing observer. +552 owns a listener through a virtual
// destructor; our no-op destructor is intentional for module-lifetime statics.
static const uintptr_t hudDrawTable[]={(uintptr_t)&HudNoop,(uintptr_t)&HudPaint,(uintptr_t)&HudNoop};
static const uintptr_t hudEventTable[]={(uintptr_t)&HudNoop,(uintptr_t)&HudEvent,(uintptr_t)&HudNoop,(uintptr_t)&HudNoop,(uintptr_t)&HudNoop,(uintptr_t)&HudNoop};
static HudCallback hudDrawCallback{hudDrawTable},hudEventCallback{hudEventTable};
static bool HudValidate() {
 struct Fingerprint {uintptr_t rva;unsigned char bytes[16];};
 static const Fingerprint expected[]={
  {0x6ed0a10,{0x48,0x89,0x4c,0x24,0x08,0x55,0x56,0x57,0x48,0x83,0xec,0x30,0x48,0xc7,0x44,0x24}},
  {0x6ecf340,{0x48,0x8b,0xc4,0x48,0x89,0x50,0x10,0x56,0x57,0x41,0x56,0x48,0x83,0xec,0x60,0x48}},
  {0x6ecccd0,{0x48,0x83,0xec,0x28,0x48,0x8b,0x01,0x48,0x8d,0x54,0x24,0x30,0xf3,0x0f,0x11,0x4c}},
  {0x6ed39a0,{0x48,0x89,0x5c,0x24,0x10,0x57,0x48,0x83,0xec,0x20,0x48,0x83,0xb9,0x58,0x01,0x00}},
  {0x6ed3a90,{0x4c,0x8b,0xdc,0x57,0x48,0x83,0xec,0x60,0x49,0xc7,0x43,0xc8,0xfe,0xff,0xff,0xff}},
  {0x6ed2f20,{0x48,0x89,0x5c,0x24,0x10,0x57,0x48,0x83,0xec,0x20,0x48,0x8b,0xd9,0xe8,0xde,0x88}},
  {0x6ebbd30,{0x48,0x8b,0xc4,0x57,0x48,0x83,0xec,0x70,0x48,0xc7,0x40,0xc8,0xfe,0xff,0xff,0xff}},
  // Observer +512 and listener +552, including their native vtable slots.
  {0x6ed25ef,{0x49,0x8b,0xbe,0x00,0x02,0x00,0x00,0x48,0x85,0xff,0x74,0x57,0x48,0x8b,0x07,0x48}},
  {0x6ed2120,{0x49,0x8b,0x8e,0x28,0x02,0x00,0x00,0x48,0x85,0xc9,0x74,0x06,0x48,0x8b,0x01,0xff}}
 };
 for(const auto& f:expected){unsigned char got[16]{};SIZE_T read=0;
  if(!ReadProcessMemory(GetCurrentProcess(),(void*)(gBase+f.rva),got,16,&read)||read!=16||memcmp(got,f.bytes,16)){
   Log("BEAST_HUD rejected native fingerprint rva=%zx",f.rva);return false;
  }
 }
 return true;
}
static bool HudCreate(uintptr_t parent) {
 // Check all resources before adding any hit area; missing images cannot create
 // invisible buttons. Retry at most once per second while native packs load.
 DWORD now=GetTickCount();if(hudResourceRetry&&now-hudResourceRetry<1000)return false;
 hudResourceRetry=now;
 for(unsigned i=0;i<16;i++){
  HudImage pack{},frame{};bool ok=false;
  __try {ok=HudFrame(i,pack,frame);} __finally {HudReleaseImage(frame);HudReleaseImage(pack);}
  if(!ok){if(!hudResourceReported){Log("BEAST_HUD waiting for Interface2/115us/beast_controls.img; buttons disabled, F9/F10 retained");hudResourceReported=true;}return false;}
 }
 for(auto& node:hudNodes){
  ((Pair*(__fastcall*)(Pair*))(gBase+0x6ed0a10))(&node);
  uintptr_t table=0;unsigned char context=2;
  if(!node.object||!node.control||!Read(node.object,table)||table!=gBase+0xb1c3700||
     !Read(node.object+856+0x30,context)||context>1){HudFail("unexpected native node layout");return false;}
  HudShow(node.object,false);
  *(HudCallback**)(node.object+512)=&hudDrawCallback;
  *(HudCallback**)(node.object+552)=&hudEventCallback;
  float size[2]={28,28};
  ((void(__fastcall*)(void*,const float*))(gBase+0x6ed39a0))((void*)node.object,size);
 }
 for(auto& node:hudNodes){
  Pair copy=node;InterlockedIncrement((volatile LONG*)(copy.control+8));
  // Native AddChild consumes its by-value shared_ptr argument. Keep our own
  // reference until a parent change, and let the native parent own its copy.
  if(((int(__fastcall*)(void*,Pair*))(gBase+0x6ecf340))((void*)parent,&copy)!=1){HudFail("native attachment rejected");return false;}
 }
 hudParent=parent;
 Log("BEAST_HUD native controls attached parent=%p; native z-order/input/cursor; no overlay HWND",(void*)parent);
 return true;
}
static void SyncNativeHudImpl() {
 if(hudFailed)return;
 if(!hudReady){if(!HudValidate()){hudFailed=true;return;}hudReady=true;}
 if(!IsWindow(gameWindow)){gameWindow=nullptr;EnumWindows(FindGame,0);}
 if(!HudAllowed()){InterlockedExchange(&pending,0);HudHide();return;}
 uintptr_t manager=0,parent=0,table=0;
 if(!Read(gBase+0xe683c78,manager)||!Read(manager+392,parent)||!Read(parent,table)||table!=gBase+0xa546138){HudHide();return;}
 if(parent!=hudParent){
  HudHide();for(auto& node:hudNodes)Release(node);hudParent=0;
  if(!HudCreate(parent))return;
 }
 int width=0,height=0;
 if(!Read(gBase+0xdc6d8f0,width)||!Read(gBase+0xdc6d8f4,height)||width<400||width>16384||height<300||height>16384){HudHide();return;}
 for(int i=0;i<2;i++){
  uintptr_t node=hudNodes[i].object;
  ((void(__fastcall*)(void*,float,float))(gBase+0x6ecccd0))((void*)node,(width-800)*0.5f+144.0f,(float)(height-145+i*31));
  ((void(__fastcall*)(void*))(gBase+0x6ed2f20))((void*)node);
  HudShow(node,true);
 }
}
static void SyncNativeHud() {
 __try {SyncNativeHudImpl();}
 __except(EXCEPTION_EXECUTE_HANDLER){HudFail("native UI update exception");}
}
}
