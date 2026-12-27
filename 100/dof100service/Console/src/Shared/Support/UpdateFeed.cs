using System.Diagnostics;
using System.Net.Http;
using System.Reflection;
using System.Runtime.Serialization;
using System.Security.Cryptography;

namespace Dnf100;

[DataContract] internal sealed class UpdateEnvelope
{
    [DataMember(Name = "payload")] public string Payload { get; set; } = "";
    [DataMember(Name = "sig")] public string Sig { get; set; } = "";
}
[DataContract] internal sealed class UpdatePayload
{
    [DataMember(Name = "v")] public int Version { get; set; }
    [DataMember(Name = "issued")] public long Issued { get; set; }
    [DataMember(Name = "latest")] public UpdateInfo? Latest { get; set; }
    /// <summary>低于这个版本必须更新。</summary>
    [DataMember(Name = "minVersion")] public string? MinVersion { get; set; }
}
[DataContract] internal sealed class UpdateInfo
{
    [DataMember(Name = "version")] public string Version { get; set; } = "";
    [DataMember(Name = "url")] public string Url { get; set; } = "";
    [DataMember(Name = "sha256")] public string Sha256 { get; set; } = "";
    [DataMember(Name = "size")] public long Size { get; set; }
    [DataMember(Name = "notes")] public string Notes { get; set; } = "";
    [IgnoreDataMember] public long Issued { get; set; }
    [IgnoreDataMember] public string MinVersion { get; set; } = "";
}

/// <summary>
/// 自动更新：读签名引导文件、比版本、下载并校验。控制台和玩家登录器共用。
///
/// 协议从登录器 1.0.0 起冻结：&lt;更新地址&gt;/dnf100-login/bootstrap.json
/// 内容 {"payload":"base64(UTF-8 JSON)","sig":"base64(RSA-SHA256 PKCS#1 v1.5)"}，
/// payload 是 {"v":1,"issued":unix秒,"minVersion","latest":{"version","url","sha256","size","notes"}}。
/// 三合一控制台用同一格式，路径是 dnf100-console-v4/bootstrap.json，下载的是 zip。
/// 旧版「服务端控制台」仍在用 dnf100-console（latest 是可执行文件），不能和三合一共用。
/// 大小或 SHA-256 与签名内容不一致时，一个字节都不替换。
/// </summary>
internal static class UpdateFeed
{
    public const string LoginProduct = "dnf100-login", ConsoleProduct = "dnf100-console-v4";
    static readonly HttpClient Http = new() { Timeout = Timeout.InfiniteTimeSpan };

    static string Meta(string key) =>
        typeof(UpdateFeed).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().FirstOrDefault(a => a.Key == key)?.Value?.Trim() ?? "";

    public static string BaseUrl { get; } = Meta("UpdateBaseUrl").TrimEnd('/');
    /// <summary>编译时没填更新地址和公钥就不检查更新，登录器也不会因此拦住玩家。</summary>
    public static bool Configured => BaseUrl.Length > 0 && Meta("UpdatePublicKey").Length > 0;

    public static Version CurrentVersion { get; } = Normal(typeof(UpdateFeed).Assembly.GetName().Version ?? new Version(0, 0, 0));
    public static string CurrentText => CurrentVersion.ToString(3);
    static Version Normal(Version v) => new(v.Major, v.Minor, Math.Max(v.Build, 0), Math.Max(v.Revision, 0));
    static Version? Parse(string? text) => Version.TryParse(text, out var v) ? Normal(v!) : null;

    public static bool IsNewer(UpdateInfo info) => Parse(info.Version) is { } v && v > CurrentVersion;
    public static bool IsRequired(UpdateInfo info) => IsNewer(info) || Parse(info.MinVersion) is { } min && CurrentVersion < min;

    public static string ExecutablePath => Process.GetCurrentProcess().MainModule?.FileName ?? throw new InvalidOperationException("找不到程序自己的路径。");

    /// <summary>读取、验签并解析引导文件。断网、签名不对、比已接受的旧都会抛异常。</summary>
    public static async Task<UpdateInfo> Fetch(string product, long minIssued)
    {
        byte[] body = await Get($"{BaseUrl}/{product}/bootstrap.json?t={DateTime.UtcNow.Ticks}", 1 << 20);
        return Read(body, minIssued, Meta("UpdatePublicKey"));
    }

    internal static UpdateInfo Read(byte[] body, long minIssued, string modulus)
    {
        var envelope = Json.Read<UpdateEnvelope>(body) ?? throw new InvalidDataException("更新文件格式不对。");
        byte[] payload = Convert.FromBase64String(envelope.Payload ?? ""), signature = Convert.FromBase64String(envelope.Sig ?? "");
        using (var rsa = RSA.Create())
        {
            rsa.ImportParameters(new RSAParameters { Modulus = Convert.FromBase64String(modulus), Exponent = new byte[] { 1, 0, 1 } });
            if (!rsa.VerifyData(payload, signature, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1))
                throw new CryptographicException("更新文件的签名不对，已拒绝。");
        }
        var data = Json.Read<UpdatePayload>(payload) ?? throw new InvalidDataException("更新文件内容不对。");
        if (data.Version != 1) throw new InvalidDataException("不认识的更新文件版本：" + data.Version);
        if (data.Issued < minIssued) throw new InvalidDataException("拿到的更新文件比上次的旧，已忽略。");
        var latest = data.Latest;
        if (latest == null || string.IsNullOrEmpty(latest.Version)) throw new InvalidDataException("更新文件里没有版本信息。");
        latest.Issued = data.Issued;
        latest.MinVersion = data.MinVersion ?? "";
        latest.Notes ??= "";
        return latest;
    }

    public static async Task<byte[]> Get(string url, int max)
    {
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var response = await Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, stop.Token).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        using var stream = await response.Content.ReadAsStreamAsync().ConfigureAwait(false);
        using var data = new MemoryStream();
        var buffer = new byte[16384];
        int n;
        while ((n = await stream.ReadAsync(buffer, 0, buffer.Length, stop.Token).ConfigureAwait(false)) > 0)
        {
            data.Write(buffer, 0, n);
            if (data.Length > max) throw new InvalidDataException("返回内容过大。");
        }
        return data.ToArray();
    }

    /// <summary>下载到 target 并核对签名里的大小和 SHA-256；不对就删掉。</summary>
    public static async Task Download(UpdateInfo info, string target, Action<long, long> progress, CancellationToken cancel)
    {
        if (info.Size <= 0 || string.IsNullOrEmpty(info.Sha256) || !Uri.TryCreate(info.Url, UriKind.Absolute, out var uri) || uri!.Scheme is not ("http" or "https"))
            throw new InvalidDataException("更新信息不完整。");
        try
        {
            using var response = await Http.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, cancel).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            long done = 0;
            using (var from = await response.Content.ReadAsStreamAsync().ConfigureAwait(false))
            using (var to = new FileStream(target, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16))
            {
                var buffer = new byte[1 << 16];
                while (true)
                {
                    // 30 秒没有任何数据就算断了，交给调用方重试
                    var read = from.ReadAsync(buffer, 0, buffer.Length, cancel);
                    if (await Task.WhenAny(read, Task.Delay(30000, cancel)).ConfigureAwait(false) != read) { cancel.ThrowIfCancellationRequested(); throw new IOException("下载中断了。"); }
                    int n = await read.ConfigureAwait(false);
                    if (n <= 0) break;
                    done += n;
                    if (done > info.Size) throw new InvalidDataException("下载的文件比签名里写的大。");
                    to.Write(buffer, 0, n);
                    hash.AppendData(buffer, 0, n);
                    progress(done, info.Size);
                }
            }
            if (done != info.Size) throw new InvalidDataException("下载的文件不完整。");
            string actual = BitConverter.ToString(hash.GetHashAndReset()).Replace("-", "");
            if (!actual.Equals(info.Sha256.Trim(), StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("下载的文件校验不通过，已删除。");
        }
        catch { TryDelete(target); throw; }
    }

    /// <summary>运行中的 exe 换成新的：自己改名 .old 让位，新的放上来；放不上就换回去。</summary>
    public static void ReplaceExecutable(string fresh, string exe)
    {
        string old = exe + ".old";
        if (!TryDelete(old)) throw new IOException("旧版本还在运行，请先关掉其他窗口。");
        File.Move(exe, old);
        try { File.Move(fresh, exe); }
        catch { File.Move(old, exe); throw; }
    }

    /// <summary>上次更新留下的旧文件，等旧进程退出后删掉。</summary>
    public static void CleanupStale(string exe)
    {
        TryDelete(exe + ".new");
        for (int i = 0; i < 40 && !TryDelete(exe + ".old"); i++) Thread.Sleep(250);
    }

    public static bool TryDelete(string path)
    {
        try { File.Delete(path); return !File.Exists(path); } catch { return false; }
    }

    /// <summary>按 Windows 规则给命令行参数加引号（net48 没有 ArgumentList）。</summary>
    public static string Arguments(params string[] args) => string.Join(" ", args.Select(arg =>
    {
        if (arg.Length > 0 && arg.IndexOfAny(new[] { ' ', '\t', '"' }) < 0) return arg;
        var text = new System.Text.StringBuilder("\"");
        int slashes = 0;
        foreach (char c in arg)
        {
            if (c == '\\') { slashes++; continue; }
            text.Append('\\', c == '"' ? slashes * 2 + 1 : slashes).Append(c);
            slashes = 0;
        }
        return text.Append('\\', slashes * 2).Append('"').ToString();
    }));
}
