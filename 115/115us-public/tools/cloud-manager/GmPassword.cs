using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace SshManager;

public sealed record GmPasswordSource(string Service, string EnvironmentFile, string Sha256, bool Active);

public sealed partial class RemoteSession
{
    public GmPasswordSource GmPasswordSettings(string service)
    {
        if (!config.Services.Contains(service) || !Regex.IsMatch(service, @"^[a-zA-Z0-9][a-zA-Z0-9_.@:-]*$"))
            throw new ArgumentException("请选择连接配置中的 GM 后台服务。 ");
        // Only metadata leaves the server. Passwords in argv/environ/files are never printed.
        const string script = """
import sys,subprocess,pathlib,re,json,hashlib
unit=sys.argv[1]
def prop(name):
    return subprocess.check_output(['systemctl','show',unit,'-p',name,'--value'],text=True).strip()
pid=int(prop('MainPID') or 0)
if pid:
    args=pathlib.Path('/proc/'+str(pid)+'/cmdline').read_bytes().split(b'\0')
    if any(a in (b'-gm-password',b'--gm-password') or a.startswith((b'-gm-password=',b'--gm-password=')) for a in args):
        raise SystemExit('GM password is overridden by command-line arguments; edit the service first.')
files=re.findall(r'(.*?) \(ignore_errors=(?:yes|no)\)(?: |$)',prop('EnvironmentFiles'))
if not files:
    raise SystemExit('No EnvironmentFile is configured for this service.')
matches=[]
for name in files:
    p=pathlib.Path(name)
    if not p.is_file():
        continue
    if any(x.is_symlink() for x in [p,*p.parents]):
        raise SystemExit('EnvironmentFile symlinks are not supported.')
    if p.stat().st_size>1048576:
        raise SystemExit('EnvironmentFile is larger than 1 MiB.')
    data=p.read_bytes()
    text=data.decode('utf-8')
    keys=list(re.finditer(r'^[ \t]*GM_TOOL_PASSWORD[ \t]*=',text,re.M))
    if keys:
        if len(keys)!=1:
            raise SystemExit('Duplicate password settings; resolve them before changing the password.')
        line=text[keys[0].start():].splitlines()[0].strip()
        value=line.split('=',1)[1].strip()
        if not value or value.endswith('\\') or (value.startswith(('"',"'")) and (len(value)<2 or value[-1]!=value[0])):
            raise SystemExit('Multiline or empty password settings are not supported.')
        matches.append((str(p),hashlib.sha256(data).hexdigest()))
if len(matches)!=1:
    raise SystemExit('Expected exactly one GM_TOOL_PASSWORD EnvironmentFile.')
print(json.dumps(dict(Service=unit,EnvironmentFile=matches[0][0],Sha256=matches[0][1],Active=prop('ActiveState')=='active')))
""";
        return JsonSerializer.Deserialize<GmPasswordSource>(Execute("python3 -c " + Paths.Quote(script) + " " + Paths.Quote(service)))
            ?? throw new IOException("无法读取 GM 密码配置来源。");
    }

    public static void ValidateGmPassword(string password, string confirmation)
    {
        if (password.Length < 6 || password.Length > 128 || password.Any(char.IsControl))
            throw new ArgumentException("新密码须为 6～128 个字符，不能包含换行或控制字符。");
        if (password != confirmation) throw new ArgumentException("两次输入的新密码不一致。");
    }

    public static byte[] ReplaceGmPassword(byte[] original, string password)
    {
        ValidateGmPassword(password, password);
        string text = new UTF8Encoding(false, true).GetString(original);
        var pattern = new Regex(@"^[ \t]*GM_TOOL_PASSWORD[ \t]*=[^\r\n]*", RegexOptions.Multiline);
        if (pattern.Matches(text).Count != 1) throw new IOException("密码配置不是唯一单行设置，拒绝修改。");
        string value = "GM_TOOL_PASSWORD=\"" + password.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";
        return new UTF8Encoding(false).GetBytes(pattern.Replace(text, _ => value));
    }

    public string SaveGmPassword(GmPasswordSource expected, string newPassword)
    {
        ValidateGmPassword(newPassword, newPassword);
        var current = GmPasswordSettings(expected.Service);
        if (current.EnvironmentFile != expected.EnvironmentFile || current.Sha256 != expected.Sha256)
            throw new IOException("远端密码配置已发生变化，请重新打开修改窗口。");
        var client = Sftp();
        string path = current.EnvironmentFile;
        NoLink(client, path);
        var attr = client.GetAttributes(path);
        if (!attr.IsRegularFile || attr.Size > 1048576) throw new IOException("密码配置必须是小于 1 MiB 的普通文件。");
        byte[] original;
        using (var input = client.OpenRead(path))
        using (var memory = new MemoryStream()) { input.CopyTo(memory); original = memory.ToArray(); }
        string hash = Convert.ToHexString(SHA256.HashData(original)).ToLowerInvariant();
        if (hash != expected.Sha256) throw new IOException("密码配置已变化，请重新读取。");
        byte[] replacement = ReplaceGmPassword(original, newPassword);
        string id = DateTime.UtcNow.ToString("yyyyMMdd-HHmmss") + "-" + Guid.NewGuid().ToString("N");
        string directory = path[..path.LastIndexOf('/')];
        string backupDirectory = directory + "/.ssh-gm-password-backups";
        string backup = backupDirectory + "/gm.env-" + id;
        string temp = directory + "/.gm-password-" + id;
        try
        {
            NoLink(client, backupDirectory);
            if (!client.Exists(backupDirectory)) client.CreateDirectory(backupDirectory);
            if (!client.GetAttributes(backupDirectory).IsDirectory) throw new IOException("密码备份路径不是目录。");
            client.ChangePermissions(backupDirectory, SftpPermissions.PrivateDirectory);
            // Create empty files with restrictive permissions before sending secret bytes.
            using (client.Create(backup)) { }
            client.ChangePermissions(backup, SftpPermissions.PrivateFile);
            using (var data = new MemoryStream(original)) client.UploadFile(data, backup, true);
            using (var check = client.OpenRead(backup))
                if (!CryptographicOperations.FixedTimeEquals(SHA256.HashData(original), SHA256.HashData(check)))
                    throw new IOException("旧密码配置备份校验失败，未修改原文件。");
            using (client.Create(temp)) { }
            client.ChangePermissions(temp, SftpPermissions.PrivateFile);
            using (var data = new MemoryStream(replacement)) client.UploadFile(data, temp, true);
            using (var check = client.OpenRead(temp))
                if (!CryptographicOperations.FixedTimeEquals(SHA256.HashData(replacement), SHA256.HashData(check)))
                    throw new IOException("新密码配置校验失败，未修改原文件。");
            using (var check = client.OpenRead(path))
                if (!CryptographicOperations.FixedTimeEquals(SHA256.HashData(original), SHA256.HashData(check)))
                    throw new IOException("保存前发现配置被其他操作修改，已中止。");
            // OpenSSH POSIX rename replaces the file atomically; failure leaves the old file intact.
            client.RenameFile(temp, path, true);
            return backup;
        }
        catch (Exception error)
        {
            throw new IOException(error.Message.Replace(newPassword, "[已隐藏]"));
        }
        finally
        {
            try { if (client.Exists(temp)) client.DeleteFile(temp); } catch { }
            CryptographicOperations.ZeroMemory(original);
            CryptographicOperations.ZeroMemory(replacement);
        }
    }

    public string RestartGmService(string service)
    {
        if (!config.Services.Contains(service)) throw new ArgumentException("服务不在连接配置中。");
        string prefix = config.UseSudo ? "sudo -n " : "";
        Execute(prefix + "systemctl restart -- " + Paths.Quote(service));
        return Execute(prefix + "systemctl show --no-pager -p Id -p ActiveState -p SubState -- " + Paths.Quote(service));
    }
}
