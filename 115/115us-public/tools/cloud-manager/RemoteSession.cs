using Renci.SshNet;
using Renci.SshNet.Common;
using System.Security.Cryptography;
using System.Text;

namespace SshManager;

public sealed record UploadEntry(string Local, string Relative, long Bytes);
public sealed class UploadPlan
{
    public List<UploadEntry> Files { get; } = [];
    public int Skipped { get; private set; }
    public long Bytes => Files.Sum(f => f.Bytes);
    public static UploadPlan Scan(string root)
    {
        root = Path.GetFullPath(root);
        var plan = new UploadPlan();
        void Walk(string directory)
        {
            if ((File.GetAttributes(directory) & FileAttributes.ReparsePoint) != 0)
                throw new IOException("不上传目录链接/联接点：" + directory);
            foreach (string path in Directory.EnumerateFileSystemEntries(directory))
            {
                string relative = Paths.Relative(root, path);
                if (Paths.Protected(relative)) { plan.Skipped++; continue; }
                var attr = File.GetAttributes(path);
                if ((attr & FileAttributes.ReparsePoint) != 0) throw new IOException("不上传链接：" + path);
                if ((attr & FileAttributes.Directory) != 0) Walk(path);
                else plan.Files.Add(new(path, relative, new FileInfo(path).Length));
            }
        }
        Walk(root);
        if (plan.Files.Count == 0) throw new IOException("所选目录没有可更新文件（存档、凭据和日志会自动跳过）。");
        return plan;
    }
}

public sealed partial class RemoteSession : IDisposable
{
    readonly ServerConfig config;
    readonly string password;
    readonly Func<string, bool> trust;
    SshClient? ssh;
    SftpClient? sftp;
    ShellStream? shell;
    CancellationTokenSource? readerCancel;
    public string? LearnedFingerprint { get; private set; }
    public bool Connected => ssh?.IsConnected == true;
    public event Action<string>? Output;

    public RemoteSession(ServerConfig config, string password, Func<string, bool> trust)
    { this.config = config; this.password = password; this.trust = trust; }

    ConnectionInfo Connection()
    {
        AuthenticationMethod auth = config.PrivateKeyPath.Length == 0
            ? new PasswordAuthenticationMethod(config.User, password)
            : new PrivateKeyAuthenticationMethod(config.User,
                password.Length == 0 ? new PrivateKeyFile(config.PrivateKeyPath)
                : new PrivateKeyFile(config.PrivateKeyPath, password));
        return new ConnectionInfo(config.Host, config.Port, config.User, auth) { Timeout = TimeSpan.FromSeconds(15) };
    }
    void Verify(object? sender, HostKeyEventArgs e)
    {
        string fingerprint = "SHA256:" + Convert.ToBase64String(SHA256.HashData(e.HostKey)).TrimEnd('=');
        string expected = LearnedFingerprint ?? config.HostKeySha256;
        if (expected.Length > 0) e.CanTrust = string.Equals(expected, fingerprint, StringComparison.Ordinal);
        else { e.CanTrust = trust(fingerprint); if (e.CanTrust) LearnedFingerprint = fingerprint; }
        if (!e.CanTrust) Output?.Invoke("主机密钥未被信任，连接已拒绝。\r\n");
    }
    public void Connect(bool terminal = true)
    {
        config.Validate();
        ssh = new SshClient(Connection());
        ssh.HostKeyReceived += Verify;
        ssh.KeepAliveInterval = TimeSpan.FromSeconds(20);
        ssh.Connect();
        if (!terminal) return;
        shell = ssh.CreateShellStream("xterm", 120, 36, 1200, 720, 65536);
        readerCancel = new CancellationTokenSource();
        var cancellation = readerCancel.Token;
        var stream = shell;
        _ = Task.Run(async () =>
        {
            var decoder = Encoding.UTF8.GetDecoder();
            byte[] bytes = new byte[8192]; char[] chars = new char[8192];
            try
            {
                while (!cancellation.IsCancellationRequested && Connected)
                {
                    if (stream.DataAvailable)
                    {
                        int count = stream.Read(bytes, 0, bytes.Length);
                        if (count == 0) break;
                        int length = decoder.GetChars(bytes, 0, count, chars, 0);
                        Output?.Invoke(new string(chars, 0, length));
                    }
                    else await Task.Delay(60, cancellation);
                }
            }
            catch (OperationCanceledException) { }
            catch (Exception) { if (!cancellation.IsCancellationRequested) Output?.Invoke("\r\n终端连接已断开，请重新连接。\r\n"); }
        });
    }
    public void Send(string command) => (shell ?? throw new IOException("终端未连接。")).WriteLine(command);
    public void Interrupt() => (shell ?? throw new IOException("终端未连接。")).Write("\x03");
    public string Execute(string command, CancellationToken cancellation = default, int timeoutSeconds = 90)
    {
        cancellation.ThrowIfCancellationRequested();
        if (!Connected) throw new IOException("SSH 未连接。");
        using var cmd = ssh!.CreateCommand(command);
        cmd.CommandTimeout = TimeSpan.FromSeconds(timeoutSeconds);
        string result = cmd.Execute();
        if (cmd.ExitStatus != 0) throw new IOException("远程命令失败（" + cmd.ExitStatus + "）\n" + cmd.Error.Trim() + "\n" + result.Trim());
        return result + (cmd.Error.Length > 0 ? "\n" + cmd.Error : "");
    }
    public string Service(string action)
    {
        if (config.Services.Length == 0) throw new ArgumentException("请在配置中填写 systemd 服务名。");
        if (action is not ("start" or "stop" or "restart" or "status")) throw new ArgumentException("未知服务操作。");
        string prefix = config.UseSudo ? "sudo -n " : "";
        string services = string.Join(" ", config.Services.Select(Paths.Quote));
        string command = action == "status"
            ? prefix + "systemctl show --no-pager -p Id -p ActiveState -p SubState -p NRestarts -p MemoryCurrent -- " + services
            : prefix + "systemctl " + action + " -- " + services;
        return Execute(command);
    }
    public string ServerStatus()
    {
        const string script = "import os,platform,shutil,datetime;print('时间 UTC:',datetime.datetime.now(datetime.timezone.utc).isoformat());print('系统:',platform.platform());print('CPU 核心:',os.cpu_count(),'负载(1/5/15分钟):',os.getloadavg());m={k:int(v.split()[0]) for k,v in (l.split(':',1) for l in open('/proc/meminfo'))};print('内存 MiB: 总计',m['MemTotal']//1024,'可用',m.get('MemAvailable',0)//1024,'使用', (m['MemTotal']-m.get('MemAvailable',0))//1024);print('Swap MiB: 总计',m.get('SwapTotal',0)//1024,'空闲',m.get('SwapFree',0)//1024);[(print('磁盘',p,'GiB: 总计',round(shutil.disk_usage(p).total/2**30,2),'已用',round(shutil.disk_usage(p).used/2**30,2),'剩余',round(shutil.disk_usage(p).free/2**30,2))) for p in ['/', '/home'] if os.path.exists(p)];print('运行时间(秒):',open('/proc/uptime').read().split()[0])";
        return Execute("python3 -c " + Paths.Quote(script) + " && df -hT && ps -eo pid,comm,%cpu,%mem,rss --sort=-rss | head -n 12");
    }
    SftpClient Sftp()
    {
        if (sftp?.IsConnected == true) return sftp;
        sftp?.Dispose();
        sftp = new SftpClient(Connection()); sftp.HostKeyReceived += Verify;
        sftp.OperationTimeout = TimeSpan.FromSeconds(60); sftp.KeepAliveInterval = TimeSpan.FromSeconds(20);
        sftp.Connect(); return sftp;
    }
    static void NoLink(SftpClient client, string path)
    {
        // Directory entries carry lstat attributes, including dangling links.
        string parent = path[..path.LastIndexOf('/')];
        string name = path[(path.LastIndexOf('/') + 1)..];
        if (client.ListDirectory(parent.Length == 0 ? "/" : parent).Any(f => f.Name == name && f.IsSymbolicLink))
            throw new IOException("更新路径包含符号链接：" + path);
    }
    static void DirectoryTree(SftpClient client, string path)
    {
        string current = "";
        foreach (string part in path.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            current += "/" + part;
            NoLink(client, current);
            if (!client.Exists(current)) client.CreateDirectory(current);
            var attr = client.GetAttributes(current);
            if (attr.IsSymbolicLink || !attr.IsDirectory) throw new IOException("更新路径不是普通目录：" + current);
        }
    }
    public string Upload(UploadPlan plan, string remoteRoot, IProgress<(long, long, string)> progress, CancellationToken cancel)
    {
        remoteRoot = Paths.RemoteRoot(remoteRoot);
        var client = Sftp();
        // Resolve only the explicitly selected release root (e.g. current -> releases/...);
        // descendants are never followed. Reject upload roots outside that resolution.
        client.ChangeDirectory(remoteRoot);
        string resolved = client.WorkingDirectory;
        Paths.RemoteRoot(resolved);
        if (!client.GetAttributes(resolved).IsDirectory) throw new IOException("远程更新目录不存在或不是目录。");
        remoteRoot = resolved.TrimEnd('/');
        string backupRoot = remoteRoot + "/.ssh-manager-backups/" + DateTime.UtcNow.ToString("yyyyMMdd-HHmmss") + "-" + Guid.NewGuid().ToString("N")[..8];
        long complete = 0;
        foreach (var file in plan.Files)
        {
            cancel.ThrowIfCancellationRequested();
            string target = remoteRoot + "/" + file.Relative;
            string temp = target + ".upload-" + Guid.NewGuid().ToString("N");
            string parent = target[..target.LastIndexOf('/')];
            DirectoryTree(client, parent);
            NoLink(client, target);
            string? backup = null;
            try
            {
                using (var input = new FileStream(file.Local, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    if (input.Length != file.Bytes) throw new IOException("本地文件在扫描后发生变化，请重新上传：" + file.Relative);
                    client.UploadFile(input, temp, uploaded =>
                    { cancel.ThrowIfCancellationRequested(); progress.Report((complete + (long)uploaded, plan.Bytes, file.Relative)); });
                }
                if (client.GetAttributes(temp).Size != file.Bytes) throw new IOException("上传大小校验失败：" + file.Relative);
                // Check content without depending on remote sha256sum or shell interpolation.
                using (var input = File.OpenRead(file.Local))
                using (var remote = client.OpenRead(temp))
                    if (!CryptographicOperations.FixedTimeEquals(SHA256.HashData(input), SHA256.HashData(remote)))
                        throw new IOException("上传 SHA256 校验失败：" + file.Relative);
                cancel.ThrowIfCancellationRequested();
                if (client.Exists(target))
                {
                    NoLink(client, target);
                    var attributes = client.GetAttributes(target);
                    if (attributes.IsDirectory) throw new IOException("同名目标是目录：" + target);
                    short mode = SftpPermissions.FromAttributes(attributes);
                    client.ChangePermissions(temp, mode);
                    backup = backupRoot + "/" + file.Relative;
                    DirectoryTree(client, backup[..backup.LastIndexOf('/')]);
                    client.RenameFile(target, backup);
                }
                else
                {
                    // Go server binaries and scripts need an executable bit on Linux.
                    bool executable = file.Relative.StartsWith("bin/") || file.Relative.EndsWith(".sh") || file.Relative.EndsWith(".py");
                    client.ChangePermissions(temp, executable ? SftpPermissions.ExecutableFile : SftpPermissions.RegularFile);
                }
                try { client.RenameFile(temp, target); }
                catch { if (backup != null && !client.Exists(target)) client.RenameFile(backup, target); throw; }
                complete += file.Bytes;
                progress.Report((complete, plan.Bytes, file.Relative));
            }
            finally { if (client.IsConnected && client.Exists(temp)) client.DeleteFile(temp); }
        }
        return backupRoot;
    }
    public void Dispose()
    {
        readerCancel?.Cancel(); shell?.Dispose(); sftp?.Dispose(); ssh?.Dispose(); readerCancel?.Dispose();
    }
}
