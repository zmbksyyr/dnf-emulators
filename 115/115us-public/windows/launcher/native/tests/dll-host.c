// A synthetic DFO.exe fixture. It never launches or changes the real game.
#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <stdint.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <dinput.h>
#define ATTR_XOR 0x1F2A015C4BFA2B1CULL

static uintptr_t image;
static void reserve_at(uint64_t va, const unsigned char *data, size_t n) {
    uintptr_t target=image+(uintptr_t)(va-0x140000000ULL);
    uintptr_t block=target&~(uintptr_t)0xffff;
    MEMORY_BASIC_INFORMATION info;
    VirtualQuery((void*)block,&info,sizeof(info));
    if(info.State!=MEM_COMMIT && !VirtualAlloc((void*)block,0x10000,MEM_RESERVE|MEM_COMMIT,PAGE_READWRITE)) {
        fprintf(stderr,"fixture alloc failed %llx %lu\n",(unsigned long long)va,GetLastError());exit(2);
    }
    memcpy((void*)target,data,n);
}
static void put64(void *p,uint64_t v){memcpy(p,&v,8);}
static void put32(void *p,uint32_t v){memcpy(p,&v,4);}
static uint64_t encoded(uint64_t v){return (v+8)^ATTR_XOR;}
static void pair(void *p,uint32_t v){uint32_t s=(v+4)^0x1f2a025c;put32(p,s);put32((char*)p+4,s+v+0xc4);}
#include "fingerprints.inc"

static unsigned char *actor(unsigned rank) {
    unsigned char *a=calloc(1,0xb000),*vt=calloc(1,0x1320),*rs=calloc(1,0x50);
    put64(a,(uintptr_t)vt);put64(vt+0x12c8,image+0x5c14140);
    put32(a+0x15c,0x211);put32(a+0x66c0,rank);
    put32(a+0x1970,20);put64(a+0x1978,(uintptr_t)rs);put32(rs+0x38,1000);put32(rs+0x3c,2000);
    put32(rs+0x40,7);put32(rs+0x44,11);
    put32(a+0x75ac,1000);put32(a+0x8dc0,20);put32(a+0x8dcc,1500);
    int32_t *cool=calloc(2,4);cool[0]=2000;cool[1]=0;
    unsigned char *actions=calloc(2,0x68);
    put64(a+0x8670,(uintptr_t)cool);put64(a+0x8678,(uintptr_t)(cool+2));
    put64(a+0x7658,(uintptr_t)actions);put64(a+0x7660,(uintptr_t)(actions+2*0x68));
    for(int i=0;i<4;i++) {
        unsigned char *d=a+0x2368+i*0xc38;
        put64(d,encoded(143));
        for(int j=0;j<4;j++)pair(d+0x10+j*8,0x3f800000);
        pair(d+0x30,0);put64(d+0x48,encoded(0));pair(d+0x60,0);
        const unsigned offs[]={0x2e0,0x300,0x348,0x398,0x3b8,0x3a8,0x3c8};
        for(unsigned j=0;j<sizeof(offs)/sizeof(offs[0]);j++)pair(d+offs[j],100);
    }
    put64(a+0x5448,encoded(143));return a;
}

int main(int argc,char **argv) {
    if(argc!=2)return 2;
    image=(uintptr_t)GetModuleHandleW(NULL);install_fingerprints();
    unsigned char *root=calloc(1,0xa0),*vt=calloc(1,0xe0),*scene=calloc(1,0x120),*manager=calloc(1,0x90);
    unsigned char *game=calloc(1,0x130),*ctx=calloc(1,0x57f000),*ctrl=calloc(1,16);
    unsigned char *sentinel=calloc(1,0x40),*n1=calloc(1,0x40),*n2=calloc(1,0x40),*n3=calloc(1,0x40);
    unsigned char *a1=actor(0),*a2=actor(3),*a3=actor(0);
    put64(root,(uintptr_t)vt);put64(vt+0xd8,image+0x4ed9c60);put64(root+0x90,(uintptr_t)scene);
    put64(game+0x120,(uintptr_t)ctx);put32(ctx+0x57ef58,3);put32(ctrl+8,1);
    put64(scene+0x108,(uintptr_t)ctrl);put64(scene+0x110,(uintptr_t)manager);put64(manager+0x78,(uintptr_t)sentinel);
    put64(sentinel,(uintptr_t)n1);put64(n1,(uintptr_t)n2);put64(n2,(uintptr_t)sentinel);put64(n3,(uintptr_t)sentinel);
    unsigned char *nodes[]={n1,n2,n3},*actors[]={a1,a2,a3};
    for(unsigned i=0;i<3;i++){put32(nodes[i]+0x10,0x30001+i);put64(nodes[i]+0x20,(uintptr_t)ctrl);put64(nodes[i]+0x28,(uintptr_t)(actors[i]+0x30));}
    uint64_t p=(uintptr_t)root;reserve_at(0x14e6839f0ULL,(unsigned char*)&p,8);p=(uintptr_t)game;reserve_at(0x14e66c090ULL,(unsigned char*)&p,8);
    // Exercise the real proxy export, in addition to its auto-load thread.
    const GUID iid={0xbf798031,0x483a,0x4da2,{0xaa,0x99,0x5d,0x64,0xed,0x36,0x97,0x00}};
    void *di=NULL;HRESULT hr=DirectInput8Create(GetModuleHandleW(NULL),0x800,&iid,&di,NULL);
    FILE *f=fopen(argv[1],"wb");if(!f)return 2;
    fprintf(f,"{\"pid\":%lu,\"small\":%llu,\"boss\":%llu,\"newActor\":%llu,\"tail\":%llu,\"newNode\":%llu,\"context\":%llu,\"directInputResult\":%ld}",GetCurrentProcessId(),(unsigned long long)(uintptr_t)a1,(unsigned long long)(uintptr_t)a2,(unsigned long long)(uintptr_t)a3,(unsigned long long)(uintptr_t)n2,(unsigned long long)(uintptr_t)n3,(unsigned long long)(uintptr_t)ctx,(long)hr);fclose(f);
    Sleep(180000);return 0;
}
