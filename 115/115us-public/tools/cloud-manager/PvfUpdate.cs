using System.Security.Cryptography;
using System.Text;

namespace SshManager;

public sealed partial class PvfOperations
{
    // The fixed Python transaction is sent over stdin encoding, not interpolated shell code.
    public const string CommitScript = """
import os,sys,json,shutil,pathlib
root=pathlib.Path(sys.argv[1]).resolve(strict=True)
stage=pathlib.Path(sys.argv[2]).resolve(strict=True)
assert stage.parent==root and stage.name.startswith('.ssh-pvf-stage-')
data=root/'data'
assert data.is_dir() and not data.is_symlink()
base=root/'.ssh-pvf-history'
if base.is_symlink(): raise RuntimeError('backup directory is a symlink')
base.mkdir(exist_ok=True)
marker=base/'owner.json'
if marker.exists():
 if marker.is_symlink() or json.loads(marker.read_text()).get('owner')!='SSHManager-PVF-v1': raise RuntimeError('unknown backup directory')
else:
 if any(base.iterdir()): raise RuntimeError('backup directory is not owned by this tool')
 marker.write_text(json.dumps({'owner':'SSHManager-PVF-v1'}))
latest=base/'latest'
if latest.is_symlink(): raise RuntimeError('backup latest is a symlink')
if latest.exists() and (latest/'owner.txt').read_text()!='SSHManager-PVF-v1': raise RuntimeError('unknown previous backup')
names=['Script.pvf','Script.inner.pvf']
for n in names:
 for p in [stage/n,data/n]:
  if p.is_symlink(): raise RuntimeError('PVF symlink refused')
 if not (stage/n).is_file() or (stage/n).stat().st_size==0: raise RuntimeError('missing generated PVF')
new=stage/'old-pvf';new.mkdir();(new/'owner.txt').write_text('SSHManager-PVF-v1')
moved=[];installed=[]
try:
 for n in names:
  old=data/n
  if old.exists():
   st=old.stat();os.chown(stage/n,st.st_uid,st.st_gid);os.chmod(stage/n,st.st_mode & 0o777)
   os.replace(old,new/n);moved.append(n)
  os.replace(stage/n,old);installed.append(n)
except BaseException:
 for n in reversed(installed): os.replace(data/n,stage/n)
 for n in reversed(moved): os.replace(new/n,data/n)
 raise
# New pair is installed. Only now discard the previous tool-owned rollback pair.
if latest.exists(): shutil.rmtree(latest)
os.replace(new,latest)
print('PVF pair installed; exactly one previous pair retained at '+str(latest))
""";
}

public sealed partial class RemoteSession
{
    public string UpdatePvf(string source, IProgress<(long, long, string)> progress, CancellationToken cancellation)
    {
        if (config.Services.Length == 0) throw new ArgumentException("PVF更新必须配置需要启停的服务名。");
        string root = Paths.RemoteRoot(config.RemoteDirectory);
        string tool = Paths.RemoteRoot(config.PvfUnwrapTool);
        var client = Sftp(); client.ChangeDirectory(root); root = Paths.RemoteRoot(client.WorkingDirectory);
        string data = root + "/data"; NoLink(client, data);
        if (!client.GetAttributes(data).IsDirectory) throw new IOException("目标 data 目录不存在。");
        foreach (string name in new[] { "DFO.exe", "sk.dat" })
            if (!client.Exists(data + "/" + name)) throw new IOException("缺少解封所需资源：" + name);
        Execute("test -x " + Paths.Quote(tool) + " && command -v python3 >/dev/null");
        long bytes = new FileInfo(source).Length;
        if (bytes == 0) throw new IOException("PVF文件为空。");
        // Two candidate files plus reserve. Old-file backups are renamed without another copy.
        string freeText = Execute("python3 -c " + Paths.Quote("import shutil,sys;print(shutil.disk_usage(sys.argv[1]).free)") + " " + Paths.Quote(root));
        if (!long.TryParse(freeText.Trim(), out long free) || free < checked(bytes * 2 + 8L * 1024 * 1024 * 1024))
            throw new IOException("数据盘不足以容纳新PVF双文件并保留8GiB空间；尚未停服。");
        string stage = root + "/.ssh-pvf-stage-" + Guid.NewGuid().ToString("N");
        client.CreateDirectory(stage);
        bool committed = false;
        try
        {
            string uploaded = stage + "/Script.pvf";
            // Stage/verify while services run, minimizing downtime. Existing PVFs remain untouched.
            using (var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read))
                client.UploadFile(input, uploaded, n => { cancellation.ThrowIfCancellationRequested(); progress.Report(((long)n, bytes, "PVF上传")); });
            cancellation.ThrowIfCancellationRequested();
            using (var input = File.OpenRead(source))
            using (var output = client.OpenRead(uploaded))
                if (!CryptographicOperations.FixedTimeEquals(SHA256.HashData(input), SHA256.HashData(output)))
                    throw new IOException("PVF SHA256校验失败；未停止服务。");
            progress.Report((bytes, bytes, "生成内层PVF（现有服务保持运行）"));
            Execute(Paths.Quote(tool) + " -client " + Paths.Quote(data) + " -source " + Paths.Quote(uploaded)
                + " -out " + Paths.Quote(stage + "/Script.inner.pvf"), cancellation, 600);
            cancellation.ThrowIfCancellationRequested();
            progress.Report((bytes, bytes, "停止服务并替换PVF"));
            Output?.Invoke(Service("stop"));
            // From here any error leaves the configured services stopped for inspection.
            cancellation.ThrowIfCancellationRequested();
            string encoded = Convert.ToBase64String(Encoding.UTF8.GetBytes(PvfOperations.CommitScript));
            string result = Execute("python3 -c " + Paths.Quote("import base64;exec(base64.b64decode('" + encoded + "'))")
                + " " + Paths.Quote(root) + " " + Paths.Quote(stage), cancellation, 120);
            committed = true;
            Output?.Invoke(result + "\r\n");
            // Existing startup paths invalidate GM derived resources by PVF identity.
            cancellation.ThrowIfCancellationRequested();
            Output?.Invoke(Service("start"));
            Output?.Invoke(Service("status"));
            return root + "/.ssh-pvf-history/latest";
        }
        finally
        {
            // Only this invocation's random staging directory; rollback files live separately.
            try
            {
                // A failed commit may retain recoverable originals in old-pvf; never delete them.
                if (committed || !client.Exists(stage + "/old-pvf"))
                    Execute("python3 -c " + Paths.Quote("import pathlib,shutil,sys;p=pathlib.Path(sys.argv[1]);assert p.name.startswith('.ssh-pvf-stage-');shutil.rmtree(p)") + " " + Paths.Quote(stage));
                else Output?.Invoke("保留失败事务目录供检查：" + stage + "\r\n");
            }
            catch { Output?.Invoke("临时目录未清理，请检查：" + stage + "\r\n"); }
        }
    }
}
