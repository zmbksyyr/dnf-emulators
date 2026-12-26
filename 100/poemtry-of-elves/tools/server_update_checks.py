from pathlib import Path
import sys,shutil,runpy,json,subprocess,tempfile
def command(*args, cwd=None, success=True):
    p=subprocess.run(args,cwd=cwd,stdout=subprocess.PIPE,stderr=subprocess.STDOUT,timeout=100)
    t=p.stdout.decode('utf8','replace')
    if (p.returncode==0) != success: raise RuntimeError(t[-900:])
    return t.strip()
def ok(b,msg):
    assert b,msg
    print("PASS",msg,flush=True)
project=Path(__file__).resolve().parents[1]
with tempfile.TemporaryDirectory(prefix="server-update-") as folder:
 tmp=Path(folder).resolve()
 origin=tmp/'origin'
 live=tmp/'live'
 src=origin/'src/FreshRoot'
 src.mkdir(parents=True)
 def git(*args):return command("git",*args,cwd=origin)
 git("init","-b","main")
 git("config","user.name","UpdateTest")
 git("config","user.email","local@example.invalid")
 def commit():
    git("add","-A")
    git("commit","-m","test")
    return git("rev-parse","HEAD")
 f=src/'Program.cs'
 f.write_text('''using FreshRoot;
using System;
using System.IO;
var log = new FileLog();
if(args.Length>0 && args[0]=="monitor")
{
    using var stop = new System.Threading.CancellationTokenSource(TimeSpan.FromSeconds(15));
    log.Done = () => stop.Cancel();
    await ServerUpdates.Monitor(Directory.GetCurrentDirectory(),log,stop.Token);
    return 0;
}
if(await ServerUpdates.BeforeStart(Directory.GetCurrentDirectory(),log,args) is int result)return result;
Console.WriteLine("VERSION-1");
Console.WriteLine(string.Join(" ",args));
return 0;
namespace FreshRoot{
public class FileLog {public Action Done;public void Write(string s){Console.WriteLine(s);Done?.Invoke();}}
}
// ----
// ----
// ----
// local feature
''','utf8')
 (src/'FreshRoot.csproj').write_text('<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>net10.0</TargetFramework><OutputType>Exe</OutputType></PropertyGroup></Project>')
 shutil.copyfile(project/'src/FreshRoot/ServerUpdates.cs',src/'ServerUpdates.cs')
 base=commit()
 shutil.copytree(origin,live,ignore=shutil.ignore_patterns('.git'))
 (live/'tools').mkdir()
 tool=live/'tools/server_update.py'
 template=(project/'tools/server_update.py').read_text('utf8')
 m=runpy.run_path(str(project/'tools/server_update.py'))
 tool.write_text(template.replace(m["REMOTE"],origin.as_uri()).replace(m["BASE"],base),'utf8')
 def check(success=True):
    return command(sys.executable,'-I',str(tool),'check',cwd=live,success=success)
 def apply(success=True):
    return command(sys.executable,'-I',str(tool),'apply',cwd=live,success=success)
 file=live/'src/FreshRoot/Program.cs'
 file.write_text(file.read_text().replace('local feature','preserved change'))
 protected=('config.json','src/FreshRoot/config.json','src/FreshRoot/blade2021.json','server-ip.txt','state/store.json')
 for name in protected:
    (live/name).parent.mkdir(exist_ok=True,parents=True)
    (live/name).write_text("local")
    (origin/name).parent.mkdir(exist_ok=True,parents=True)
    (origin/name).write_text("remote")
 command("dotnet","build","src/FreshRoot","-c","Release","-p:NuGetAudit=false",cwd=live)
 dll=live/'src/FreshRoot/bin/Release/net10.0/FreshRoot.dll'
 old=dll.read_bytes()
 storage=live/'runtime/server-update'
 pending=storage/'pending.json'
 ok(check().startswith('CURRENT'),'unchanged branch')
 f.write_text(f.read_text().replace('VERSION-1','VERSION-2'))
 target=commit()
 out=command("dotnet",str(dll),"monitor",cwd=live)
 ok('server-update check exit=0' in out,'running server triggers automatic check')
 ok('STAGED' in out and dll.read_bytes()==old and 'VERSION-1' in file.read_text(),'background build isolated, live files unchanged')
 ok('STAGED' in check() and pending.exists(),'repeat check')
 cfg=live/'server-update.json'
 cfg.write_text('{"enabled":false}')
 def launch(): return command('dotnet',str(dll),'run','--game-ip','192.0.2.10',cwd=live)
 ok('VERSION-1' in launch() and pending.exists(),'disabled update')
 cfg.write_text('{"enabled":true}')
 out=launch()
 ok('VERSION-2' in out and 'run --game-ip 192.0.2.10' in out and 'VERSION-1' not in out and not pending.exists(),'startup swaps mapped DLL and reloads with original arguments: '+out[:120])
 ok('preserved change' in file.read_text() and all((live/n).read_text()=='local' for n in protected),'local changes, config, IP, Blade and saves preserved')
 status=json.loads((storage/'applied.json').read_text())
 ok(status['commit']==target and (storage/status['backup']/dll.relative_to(live)).read_bytes()==old,'baseline and original DLL backup')
 old=dll.read_bytes()
 f.write_text(f.read_text().replace('VERSION-2','VERSION-3'))
 commit()
 check()
 file.write_text(file.read_text()+'// live edit\n')
 ok('local sources changed' in apply(False) and '// live edit' in file.read_text() and not pending.exists(),'late local edit cancels install')
 check()
 staged=json.loads(pending.read_text())
 (storage/staged['stage']/dll.relative_to(live)).write_bytes(b'damaged')
 ok('file changed' in apply(False) and dll.read_bytes()==old,'damaged staged DLL rejected')
 check()
 m=runpy.run_path(str(tool))
 g=m['apply'].__globals__
 real=g['replace']
 def fail(src,dest,expected):
    if dest==dll and 'stage-' in str(src):raise OSError("test failure")
    real(src,dest,expected)
 g['replace']=fail
 try:
    m['main']('apply')
    raise AssertionError('failure not injected')
 except OSError: pass
 ok(dll.read_bytes()==old and 'VERSION-2' in file.read_text() and not pending.exists() and not (storage/'installing.json').exists(),'mid-install exception rolls back')
 check()
 def interrupt(src,dest,expected):
    if dest==dll:raise KeyboardInterrupt
    real(src,dest,expected)
 g['replace']=interrupt
 try:m['main']('apply')
 except KeyboardInterrupt:pass
 ok((storage/'installing.json').exists() and 'ROLLED_BACK' in apply() and dll.read_bytes()==old and 'VERSION-2' in file.read_text(),'journal recovers interrupted install')
 f.write_text('invalid csharp!\n'+f.read_text())
 commit()
 err=check(False)
 print(err)
 ok('dotnet build' in err and dll.read_bytes()==old and not pending.exists(),'failed build leaves current release intact')
 f.write_text(f.read_text().replace('invalid csharp!\n','').replace('local feature','conflicting update'))
 commit()
 ok('local conflict' in check(False) and not pending.exists() and dll.read_bytes()==old,'merge conflict preserves local version')
