#include "../src/policy.hpp"
#include <cassert>
#include <cstdio>
int main() {
    unsigned tests=0;
    auto check=[&](bool ok){++tests;assert(ok);};
    for(int d=0;d<4;++d) {
        st::Policy p;
        check(p.poll({true,false,false,1u<<d},true,1000,800)==d);
        check(p.poll({true,false,false,1u<<d},true,2000,800)==-1);
        check(p.poll({false,false,false,0},true,2100,800)==-1);
        check(p.poll({true,false,false,1u<<d},true,2200,800)==d);
        check(st::eligible(d,4,false,st::mask_for(d),true,true,true,true));
        check(st::eligible(d,7,false,st::mask_for(d),true,true,true,true));
        check(!st::eligible(d,4,true,15,true,true,true,true));
        check(!st::eligible(d,4,false,0,true,true,true,true));
        check(!st::eligible(d,4,false,15,false,true,true,true));
        check(!st::eligible(d,4,false,15,true,false,true,true));
        check(!st::eligible(d,4,false,15,true,true,false,true));
        check(!st::eligible(d,4,false,15,true,true,true,false));
        for(int state=0;state<16;++state) if(state!=4 && state!=7)
            check(!st::eligible(d,state,false,15,true,true,true,true));
    }
    st::Policy p;
    check(p.poll({true,false,false,3},true,1000,800)==-1);
    p.poll({false,false,false,0},true,1010,800);
    check(p.poll({true,true,false,1},true,1020,800)==-1);
    check(p.poll({true,false,true,1},true,1030,800)==-1);
    check(p.poll({true,false,false,1},false,1040,800)==-1);
    check(p.poll({true,false,false,1},true,1050,800)==0);
    p.poll({false,false,false,0},true,1060,800);
    check(p.poll({true,false,false,2},true,1100,800)==-1);
    check(p.poll({true,false,false,2},true,2000,800)==-1);
    p.poll({false,false,false,0},true,2010,800);
    check(p.poll({true,false,false,2},true,2020,800)==1);
    check(!st::eligible(-1,4,false,15,true,true,true,true));
    check(!st::eligible(4,4,false,15,true,true,true,true));
    std::printf("PASS %u policy assertions\n",tests);
}
