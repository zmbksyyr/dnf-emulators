from pathlib import Path
import re
import sys

source = Path(__file__).resolve().parents[1] / 'src/features.cpp'
root = Path(__file__).resolve().parents[1] / 'build/tests'
root.mkdir(parents=True,exist_ok=True)
text = source.read_text('utf-8-sig')

def function(name):
    found = re.search(r'static void ' + name + r'\(\)\s*\{.*?(?=\nstatic |\n// -)', text, re.S)
    if not found:
        if name == 'PumpStatsQuery':
            return 'static void PumpStatsQuery() {}'
        raise SystemExit('FAIL missing scheduler function: ' + name)
    return found.group()

functions = '\n'.join(function(name) for name in ['ApplyStatsResult', 'QueryStats', 'PumpStatsQuery'])
prefix = r'''#include <cstdio>
#include <cwchar>
#include <cstring>
#include <cstdlib>
using DWORD = unsigned long;
static DWORD now;
static DWORD GetTickCount(){return now;}
static void LogF(const wchar_t*,...){}
static void EnterCriticalSection(int*){}
static void LeaveCriticalSection(int*){}
static long InterlockedExchange(long* p,long v){long old=*p;*p=v;return old;}
struct Panel {int id;};static Panel g_stats={1008};
struct Endpoint {bool valid;};static Endpoint g_endpoint={true};
struct StatsState {bool ready,pending;DWORD pendingSince;int period,scope;wchar_t status[256];};
static StatsState g_statsState={};
static bool g_statsQueryScheduled,g_statsQueryInFlight,g_statsQueryCompleted;
static DWORD g_statsQueryCompletedAt;
constexpr DWORD kStatsQueryCooldownMs=1100;
constexpr int kPanelStats=1;
struct QueryRequest {int kind,period,scope;};
static QueryRequest sent[32];static int sentCount;static bool queueAvailable=true;
static bool EnqueueQuery(const QueryRequest& q){if(!queueAvailable)return false;sent[sentCount++]=q;return true;}
static void RenderStats(){}
static long g_statsResultReady;
static int g_resultLock;
static unsigned char g_statsBody[65536];
static unsigned g_statsBodyLength,g_statsQueryPeriod,g_statsQueryScope;
static bool g_statsOk,g_statsFailed;
static void QueryStats();
static void ParseStatsResponse(const unsigned char*,unsigned){g_statsState.ready=true;}
'''
main = r'''
static void check(bool ok,const char* name){if(!ok){std::printf("FAIL %s\n",name);std::exit(1);}}
static void result(bool ok,int period,int scope){g_statsOk=ok;g_statsFailed=!ok;g_statsResultReady=1;g_statsQueryPeriod=period;g_statsQueryScope=scope;g_statsBodyLength=0;ApplyStatsResult();}
int main(){
 now=0;QueryStats();PumpStatsQuery();check(sentCount==1&&g_statsQueryInFlight,"first request at tick zero");
 now=100;g_statsState.period=1;QueryStats();g_statsState.period=2;QueryStats();PumpStatsQuery();check(sentCount==1,"one request in flight");
 now=200;result(true,0,0);check(g_statsQueryScheduled&&g_statsState.pending&&!g_statsState.ready,"stale result preserves latest selection");
 now=1299;PumpStatsQuery();check(sentCount==1,"cooldown prevents early dispatch");
 now=1300;PumpStatsQuery();check(sentCount==2&&sent[1].period==2,"only final tab is sent");
 now=1350;g_statsState.scope=1;QueryStats();g_statsState.period=0;QueryStats();
 now=1400;result(false,2,0);check(g_statsQueryScheduled&&g_statsState.pending,"stale failure does not clear pending latest request");
 now=2500;PumpStatsQuery();check(sentCount==3&&sent[2].period==0&&sent[2].scope==1,"latest tab and scope coalesced");
 now=2550;result(true,0,1);check(g_statsState.ready&&!g_statsState.pending,"matching result applied");
 now=2600;QueryStats();QueryStats();PumpStatsQuery();check(sentCount==3,"refresh spam throttled");
 now=3650;PumpStatsQuery();check(sentCount==4,"deferred refresh dispatched");
 now=3700;result(false,0,1);check(!g_statsState.pending&&!g_statsState.ready&&g_statsState.status[0],"failure ends loading state");
 now=5000;queueAvailable=false;QueryStats();PumpStatsQuery();check(!g_statsQueryInFlight&&!g_statsState.pending,"queue failure clears scheduler");
 queueAvailable=true;g_endpoint.valid=false;QueryStats();PumpStatsQuery();check(sentCount==4&&!g_statsQueryScheduled,"missing endpoint does not queue");
 g_endpoint.valid=true;g_statsQueryCompletedAt=0xfffffff0UL;now=0x20;QueryStats();PumpStatsQuery();check(sentCount==4,"tick rollover cooldown");
 now=0x500;PumpStatsQuery();check(sentCount==5,"tick rollover releases cooldown");
 puts("PASS stats: coalescing, serial requests, cooldown, stale results, failure state, queue failure, missing endpoint, tick rollover");
}
'''
# Windows DWORD stays 32-bit under MSVC, matching GetTickCount rollover.
(root/'stats_harness.cpp').write_text(prefix+functions+main,'utf-8')
print('Generated regression harness from actual production functions')
