using System.Net;
using System.Security.Cryptography;
using System.Text;
using Renci.SshNet;
namespace SshManager;

public sealed partial class RemoteSession
{
    ForwardedPortLocal? gmPort;
    public string GmUrl(){
        if(!Connected)throw new IOException("请先连接 SSH。");
        if(gmPort?.IsStarted!=true){
            gmPort=new ForwardedPortLocal("127.0.0.1",0,"127.0.0.1",5051);
            ssh!.AddForwardedPort(gmPort);
            gmPort.Start();
        }
        return "http://127.0.0.1:"+gmPort.BoundPort+"/";
    }
    public const string Installer="""
import os,sys,platform,pwd,subprocess,shutil,hashlib,ipaddress,zipfile,time,secrets,socket
from pathlib import Path
os.umask(0o077)
host,stage,digest=sys.argv[1:]
ipaddress.IPv4Address(host)
home=Path('/home/dfo115')
root=home/'current'
units=['dfo115-api.service','dfo115-gm.service','dfo115.service']
unitdir=Path('/etc/systemd/system')
def check(ok,error):
    if not ok: raise SystemExit(error)
def run(*args):subprocess.run(args,check=True,stdout=subprocess.DEVNULL)
check(os.geteuid()==0 and platform.machine()=='x86_64' and platform.freedesktop_os_release()['ID']=='ubuntu','Requires Ubuntu x86_64 with root or sudo -n')
check(Path('/run/systemd/system').exists() and not os.path.lexists(home),'Existing /home/dfo115 or missing systemd. Stopped without replacing files.')
try:pwd.getpwnam('dfo115')
except KeyError:pass
else:raise SystemExit('Existing dfo115 user; fresh installation only')
for unit in units:
    check(not os.path.lexists(unitdir/unit) and subprocess.run(['systemctl','show','-p','LoadState','--value',unit],text=True,stdout=subprocess.PIPE).stdout.strip()=='not-found','Service already exists: '+unit)
check(shutil.disk_usage('/home').free>12*1024**3,'Need at least 12 GiB free on /home')
for port in [5051,5052,7001,*range(7101,7147)]:
    with socket.socket() as s:s.bind(('0.0.0.0',port))
if stage=='check':sys.exit(0)
stage=Path(stage)
check(stage.parent==Path('/tmp') and stage.name.startswith('dfo115-') and not stage.is_symlink(),'Bad stage')
import tempfile
with tempfile.TemporaryFile(dir='/home') as copy:
    h=hashlib.sha256()
    with (stage/'bundle').open('rb') as src:
        while block:=src.read(1048576):h.update(block);copy.write(block)
    check(h.hexdigest()==digest,'SHA256 mismatch')
    with zipfile.ZipFile(copy) as z:
        for n in z.namelist():
            check(not Path(n).is_absolute() and '..' not in Path(n).parts and n.split('/')[0] in ('bin','configs','scripts','data','gm-seeds'),'Bad entry')
        home.mkdir(mode=0o755)
        root.mkdir(mode=0o755)
        z.extractall(root)
run('useradd','--system','--user-group','--home-dir',str(home),'--no-create-home','--shell','/usr/sbin/nologin','dfo115')
uid=pwd.getpwnam('dfo115')
for p in [home,root,*root.rglob('*')]:
    p.chmod(0o755 if p.is_dir() or p.parent==root/'bin' else 0o644)
for d in ['storage','tmp','logs','cache','current/runtime','current/runtime/gm-resources','current/resource-cache','current/data','current/configs']:
    folder=home/d
    folder.mkdir(exist_ok=True)
    for p in [folder,*folder.rglob('*')]:os.chown(p,uid.pw_uid,uid.pw_gid)
    folder.chmod(0o700)
scripts=root/'scripts/linux'
cfg=home/'storage/local.json'
shutil.copyfile(scripts/'local.example.json',cfg)
os.chown(cfg,uid.pw_uid,uid.pw_gid)
secret=(stage/'admin').read_text()
check(len(secret)==32 and all(c in '0123456789ABCDEF' for c in secret),'Invalid GM initialization')
(home/'gm.env').write_text('GM_TOOL_PASSWORD='+secret+'\nGM_BRIDGE_TOKEN='+secrets.token_hex(32)+'\n')
for name in units:
    data=(scripts/name).read_text().replace('@HOST@',host).replace('/home/dfo115/storage/gm.env','/home/dfo115/gm.env')
    with (unitdir/name).open('x') as out:out.write(data)
    (unitdir/name).chmod(0o644)
run('systemctl','daemon-reload')
def wait(ports):
    for _ in range(360):
        listening={int(row.split()[1].split(':')[1],16) for row in Path('/proc/net/tcp').read_text().splitlines()[1:] if row.split()[3]=='0A'}
        if set(ports)<=listening:return
        time.sleep(1)
    raise SystemExit('Timeout waiting for '+str(ports)+'; check journalctl')
try:
    run('systemctl','enable','--now',units[0])
    wait([5051])
    check((home/'storage/dfolan.sqlite3').is_file(),'SQLite was not initialized')
    run('systemctl','enable','--now',*units[1:])
    wait([5051,5052,7001,7101])
    run('systemctl','is-active',*units)
except BaseException:
    subprocess.run(['systemctl','disable','--now',*units])
    raise
print('Installed. Local listeners 5051,5052,7001,7101 ready.')
""";
    public string Install(string admin,IProgress<int> progress,CancellationToken cancel){
        if(!IPAddress.TryParse(config.Host,out var ip)||ip.AddressFamily!=System.Net.Sockets.AddressFamily.InterNetwork||ip.ToString()!=config.Host||IPAddress.IsLoopback(ip))throw new ArgumentException("首装请用云机 IPv4 连接 SSH。");
        string file=Path.Combine(AppContext.BaseDirectory,"Ubuntu.zip");
        using var src=File.OpenRead(file);
        string hash=Convert.ToHexStringLower(SHA256.HashData(src));src.Position=0;
        if(hash!=File.ReadAllText(Path.ChangeExtension(file,"sha256")).Trim())throw new IOException("Ubuntu.zip 校验失败。");
        string cmd=(config.UseSudo?"sudo -n ":"")+"python3 -I -c "+Paths.Quote(Installer.Replace("\r",""))+" "+config.Host+" ";
        Execute(cmd+"check "+hash);
        var client=Sftp();
        var stage="/tmp/dfo115-"+Guid.NewGuid().ToString("N");
        client.CreateDirectory(stage);
        try{
            client.ChangePermissions(stage,700);
            client.UploadFile(src,stage+"/bundle",n=>{cancel.ThrowIfCancellationRequested();progress.Report((int)((long)n*1000/src.Length));});
            using var data=new MemoryStream(Encoding.ASCII.GetBytes(admin));
            client.UploadFile(data,stage+"/admin");
            cancel.ThrowIfCancellationRequested();
            return Execute(cmd+stage+" "+hash,default,1000);
        }finally{
            try{foreach(string name in new[]{"/admin","/bundle"})if(client.Exists(stage+name))client.DeleteFile(stage+name);client.DeleteDirectory(stage);}
            catch{Output?.Invoke("请检查本次上传临时目录 "+stage);}
        }
    }
}
