from pathlib import Path
import re, subprocess, sys
root=Path(__file__).resolve().parents[1] / 'build/tests';root.mkdir(parents=True,exist_ok=True)
src=(Path(__file__).resolve().parents[1] / 'src/features.cpp')
s=src.read_text('utf-8-sig')
f=re.search(r'static void ReopenPanel\(Panel& panel\).*?(?=\nstatic )',s,re.S).group()
prefix='''#include <cstdio>
struct Panel {bool open;void* window;int kind;int id;};
static bool registered=false;static int opens=0,closes=0;
static bool IsOpen(Panel&){return registered;}
static void ClosePanel(Panel& p){++closes;p.open=false;registered=false;}
static void OpenPanel(Panel& p){++opens;p.window=(void*)1;p.open=true;registered=true;}
static void LogF(const wchar_t*,...){}
'''
main='''
int main(){
Panel p={true,(void*)1,0,1008};
ReopenPanel(p);
if(opens||closes||p.open){puts("FAIL stale cached-open state reopened a closed panel");return 1;}
registered=true;p.open=false;
ReopenPanel(p);
if(opens!=1||closes!=1||!p.open){puts("FAIL live registered panel was not repositioned");return 2;}
registered=false;p.open=false;
ReopenPanel(p);
if(opens!=1||closes!=1){puts("FAIL closed panel reopened");return 3;}
puts("PASS resize: stale cache stays closed; live registered panel reopens; closed panel stays closed");return 0;
}
'''
(root/'resize_harness.cpp').write_text(prefix+f+main,'utf-8')
print('Generated actual ReopenPanel regression harness')
