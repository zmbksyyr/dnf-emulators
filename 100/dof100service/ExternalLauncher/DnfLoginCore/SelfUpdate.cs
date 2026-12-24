using System.Diagnostics;
using System.Net;
using System.Net.Cache;
using System.Reflection;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Security.Cryptography;
using System.Text;

namespace DnfLogin;

[DataContract]
internal sealed class UpdateEnvelope
{
    [DataMember(Name = "payload")] public string Payload { get; set; } = "";
    [DataMember(Name = "sig")] public string Sig { get; set; } = "";
}

[DataContract]
internal sealed class UpdatePayload
{
    [DataMember(Name = "v")] public int Version { get; set; }
    [DataMember(Name = "issued")] public long Issued { get; set; }
    [DataMember(Name = "latest")] public UpdateLatest? Latest { get; set; }
    // 1.6.0 起可选：低于这个版本必须更新（旧版登录器不认识就忽略，仍走“立即更新/以后再说”）。
    [DataMember(Name = "minVersion")] public string? MinVersion { get; set; }
}

[DataContract]
internal sealed class UpdateLatest
{
    [DataMember(Name = "version")] public string Version { get; set; } = "";
    [DataMember(Name = "url")] public string Url { get; set; } = "";
    [DataMember(Name = "sha256")] public string Sha256 { get; set; } = "";
    [DataMember(Name = "size")] public long Size { get; set; }
    [DataMember(Name = "notes")] public string Notes { get; set; } = "";
}

internal sealed class UpdateInfo
{
    public long Issued { get; set; }
    public string MinVersion { get; set; } = "";
    public string Version { get; set; } = "";
    public string Url { get; set; } = "";
    public string Sha256 { get; set; } = "";
    public long Size { get; set; }
    public string Notes { get; set; } = "";
}

/// <summary>
/// 外网登录器的自更新协议（从 1.0.0 起冻结）。
///
/// 引导档地址：http://cdn.example.invalid/dnf100-login/bootstrap.json
/// 内容：{"payload":"base64(UTF-8 JSON)","sig":"base64(RSA-SHA256 PKCS#1 v1.5)"}
/// payload：{"v":1,"issued":unix秒,"latest":{"version","url","sha256","size","notes"}}
/// 1.6.0 新增可选顶层字段 minVersion（最低允许版本）；v:1 必填字段保持不变。
///
/// 以后任何版本都必须继续接受这个地址和这个载荷格式；公钥不能改。
/// 这样 1.0.0 的旧登录器也能被未来的新版（哪怕版本号/界面/运行时全变）原地替换。
/// 下载的新 exe 大小和 SHA-256 必须与签名载荷一致，否则一个字节都不替换。
/// </summary>
internal static class SelfUpdate
{
    public const string BootstrapUrl = "http://cdn.example.invalid/dnf100-login/bootstrap.json";

    // 与下载器共用 %USERPROFILE%\.dnf100-updater\update_key.xml 这对 RSA 密钥；私钥只在运营者电脑上。
    private const string PublicXml = "<RSAKeyValue><Modulus>raXYQKYAMSULHbPT4C8fqrY1S74j/2GQPwMppuxvUGpRMjCI/xGXxlwt33+MnXlfsL9+qsQTZcPn62PZpNkWcZroS69rIF/lqd5D0ZYmUe3ohc1ABfEUYVIrdC1M/3EXQANM0c2OvRFbcHRLtOM0RWwzfFnQiywzGD8bUhF4a9kq2vwuQH+2JiZsa4FV3YRbhfQVqvy7aGZYa3+LLlRv75mN8vXlXnm1nX6s/tIdI5LQ1ol+1c0GNQPnjQxAB6m+117p/7o1ijEe2XlErFPzGXwtHk7Od0bj+e6SCvSgeN8+Wbs84+6vjScaR7nrrjH6ZOLTj6dZ/uSfVSMZ9uNwQ5qZb8kuh9o0zycpdZaEpDOvgcHtF4UpA+Cu9PqqEC1+YLKBwQ1F8TJHvpgMvTbk4M4PnTwxApf55HUCjTYlgrakU6nCIEShvVM2Q4ujRXyqaOpF3wBDkdAUf6clO7O9TtIVzD0XxNxOflm66Uo+hCEzM4LVFD9wLf0+504E4bZZ</Modulus><Exponent>AQAB</Exponent></RSAKeyValue>";

    private static readonly UTF8Encoding Utf8NoBom = new(false);

    public static Version CurrentVersion
    {
        get
        {
            var v = Assembly.GetExecutingAssembly().GetName().Version ?? new Version(0, 0, 0, 0);
            return new Version(v.Major, v.Minor, Math.Max(v.Build, 0), Math.Max(v.Revision, 0));
        }
    }

    public static string CurrentText => CurrentVersion.ToString(3);

    public static bool IsNewer(string? latest)
    {
        if (!Version.TryParse(latest, out var v)) return false;
        return new Version(v.Major, v.Minor, Math.Max(v.Build, 0), Math.Max(v.Revision, 0)) > CurrentVersion;
    }

    static Version? ParseVersion(string? text)
    {
        if (!Version.TryParse(text, out var v)) return null;
        return new Version(v.Major, v.Minor, Math.Max(v.Build, 0), Math.Max(v.Revision, 0));
    }

    /// <summary>1.6.0 起：当前版本低于引导檔的 minVersion 时也必须更新。</summary>
    public static bool IsBelowMinimum(UpdateInfo info)
    {
        var min = ParseVersion(info.MinVersion);
        return min != null && CurrentVersion < min;
    }

    /// <summary>新版本或低于最低允许版本都算必须更新。</summary>
    public static bool IsUpdateRequired(UpdateInfo info) =>
        IsNewer(info.Version) || IsBelowMinimum(info);

    /// <summary>下載登入視窗 exe 的路徑；更新時替換的就是這個檔案。</summary>
    public static string ExecutablePath
    {
        get
        {
            string? path = Process.GetCurrentProcess().MainModule?.FileName;
            if (string.IsNullOrEmpty(path)) path = Assembly.GetEntryAssembly()?.Location;
            if (string.IsNullOrEmpty(path)) throw new InvalidOperationException("找不到目前登入器的 exe 路徑。");
            return path!;
        }
    }

    /// <summary>
    /// 讀取、驗簽並解析引導檔。失敗（斷網、簽名不對、格式錯、issued 比已接受的舊）會拋出例外，
    /// 由自動檢查吞掉、手動「檢查更新」如實顯示。
    /// </summary>
    public static UpdateInfo Fetch(long minIssued)
    {
        var req = (HttpWebRequest)WebRequest.Create(BootstrapUrl + "?t=" + DateTime.UtcNow.Ticks);
        req.Method = "GET";
        req.Timeout = 8000;
        req.ReadWriteTimeout = 8000;
        req.UserAgent = "DNF100Login/" + CurrentText;
        req.CachePolicy = new HttpRequestCachePolicy(HttpRequestCacheLevel.NoCacheNoStore);

        byte[] body;
        using (var resp = (HttpWebResponse)req.GetResponse())
        using (var stream = resp.GetResponseStream())
        using (var ms = new MemoryStream())
        {
            var buffer = new byte[8192];
            int n;
            while ((n = stream.Read(buffer, 0, buffer.Length)) > 0)
            {
                ms.Write(buffer, 0, n);
                if (ms.Length > 1024 * 1024) throw new InvalidDataException("更新引導檔過大。");
            }
            body = ms.ToArray();
        }

        var envelope = ReadJson<UpdateEnvelope>(body) ?? throw new InvalidDataException("更新引導檔格式錯誤。");
        if (string.IsNullOrEmpty(envelope.Payload) || string.IsNullOrEmpty(envelope.Sig))
            throw new InvalidDataException("更新引導檔缺少 payload 或 sig。");
        byte[] payloadBytes = Convert.FromBase64String(envelope.Payload);
        byte[] signature = Convert.FromBase64String(envelope.Sig);

        using (var rsa = RSA.Create())
        {
            rsa.FromXmlString(PublicXml);
            if (!rsa.VerifyData(payloadBytes, signature, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1))
                throw new CryptographicException("更新引導檔簽名無效，已拒絕。");
        }

        var payload = ReadJson<UpdatePayload>(payloadBytes) ?? throw new InvalidDataException("更新引導檔內容錯誤。");
        if (payload.Version != 1) throw new InvalidDataException("不認識的更新引導檔版本：" + payload.Version);
        if (payload.Issued < minIssued) throw new InvalidDataException("更新引導檔比本機已接受的舊，已忽略。");
        var latest = payload.Latest;
        if (latest == null || string.IsNullOrEmpty(latest.Version)) throw new InvalidDataException("更新引導檔沒有版本資訊。");

        return new UpdateInfo
        {
            Issued = payload.Issued,
            MinVersion = payload.MinVersion ?? "",
            Version = latest.Version,
            Url = latest.Url ?? "",
            Sha256 = latest.Sha256 ?? "",
            Size = latest.Size,
            Notes = latest.Notes ?? "",
        };
    }

    private static T? ReadJson<T>(byte[] bytes) where T : class
    {
        try
        {
            var serializer = new DataContractJsonSerializer(typeof(T));
            using var ms = new MemoryStream(bytes);
            return serializer.ReadObject(ms) as T;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>下載到 exe 同目錄的 .new，逐一核對簽名檔裡的大小與 SHA-256。回傳 .new 的完整路徑。</summary>
    public static string DownloadAndVerify(UpdateInfo info, Action<long, long>? progress, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(info.Url) || info.Size <= 0 || string.IsNullOrEmpty(info.Sha256))
            throw new InvalidDataException("更新資訊不完整。");
        if (!Uri.TryCreate(info.Url, UriKind.Absolute, out var uri) || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
            throw new InvalidDataException("更新下載地址不是 http/https。");

        string exe = ExecutablePath;
        string staged = exe + ".new";
        TryDelete(staged);
        try
        {
            var req = (HttpWebRequest)WebRequest.Create(uri);
            req.Method = "GET";
            req.Timeout = 20000;
            req.ReadWriteTimeout = 30000;
            req.UserAgent = "DNF100Login/" + CurrentText;
            using (ct.Register(() => { try { req.Abort(); } catch { } }))
            using (var resp = (HttpWebResponse)req.GetResponse())
            using (var src = resp.GetResponseStream())
            using (var dst = new FileStream(staged, FileMode.Create, FileAccess.Write, FileShare.None, 81920, FileOptions.SequentialScan))
            {
                var buffer = new byte[81920];
                long done = 0;
                int n;
                while ((n = src.Read(buffer, 0, buffer.Length)) > 0)
                {
                    ct.ThrowIfCancellationRequested();
                    done += n;
                    if (done > info.Size) throw new InvalidDataException("下載的更新檔比簽名大小大。");
                    dst.Write(buffer, 0, n);
                    progress?.Invoke(done, info.Size);
                }
            }
            if (ct.IsCancellationRequested) throw new OperationCanceledException(ct);

            var fi = new FileInfo(staged);
            if (fi.Length != info.Size)
                throw new InvalidDataException($"更新檔大小不符（應為 {info.Size}，實得 {fi.Length}）。");
            string actual = Sha256Hex(staged);
            if (!string.Equals(actual, info.Sha256.Trim(), StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("更新檔 SHA-256 不符，已刪除下載檔。");
            return staged;
        }
        catch (WebException) when (ct.IsCancellationRequested)
        {
            TryDelete(staged);
            throw new OperationCanceledException(ct);
        }
        catch
        {
            TryDelete(staged);
            throw;
        }
    }

    /// <summary>
    /// 下載→驗證→把目前 exe 改名 .old→把 .new 放到位→啟動新版。成功回傳時新版已啟動，呼叫端要關閉舊視窗。
    /// 替換或啟動失敗會嘗試把 .old 復原，舊版繼續可用。
    /// </summary>
    public static void Apply(UpdateInfo info, string[] restartArgs, Action<long, long>? progress, CancellationToken ct)
    {
        string exe = ExecutablePath;
        if (string.Equals(Path.GetFileName(exe), "dotnet.exe", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("目前不是以登入器 exe 執行，不能自我替換（請執行 DNF100登录器.exe）。");

        string staged = DownloadAndVerify(info, progress, ct);
        ct.ThrowIfCancellationRequested();

        string old = exe + ".old";
        if (File.Exists(old) && !TryDelete(old))
            throw new IOException("舊的 .old 檔案仍在被使用，請關閉其他登入器後重試。");
        try
        {
            File.Move(exe, old);
        }
        catch (Exception ex)
        {
            TryDelete(staged);
            throw new IOException("無法改名目前的登入器（可能沒有寫入權限）：" + ex.Message, ex);
        }
        try
        {
            File.Move(staged, exe);
        }
        catch
        {
            RestoreOld(exe, old);
            throw new IOException("無法把新版登入器放到原位置，已還原舊版。");
        }
        try
        {
            StartUpdatedProcess(exe, restartArgs);
        }
        catch (Exception ex)
        {
            TryDelete(exe);
            RestoreOld(exe, old);
            throw new IOException("新版已就位但啟動失敗，已還原舊版：" + ex.Message, ex);
        }
    }

    private static void RestoreOld(string exe, string old)
    {
        try { if (File.Exists(old)) File.Move(old, exe); } catch { }
    }

    private static void StartUpdatedProcess(string exe, string[] originalArgs)
    {
        var args = new List<string>();
        foreach (var a in originalArgs ?? Array.Empty<string>())
            if (!string.Equals(a, "--updated", StringComparison.Ordinal)) args.Add(a);
        args.Add("--updated");
        var psi = new ProcessStartInfo(exe, JoinArguments(args))
        {
            UseShellExecute = false,
            WorkingDirectory = Path.GetDirectoryName(exe) ?? AppDomain.CurrentDomain.BaseDirectory,
        };
        var p = Process.Start(psi);
        if (p == null) throw new InvalidOperationException("Process.Start 回傳 null。");
    }

    /// <summary>依 Windows 命令列規則加引號，保留含有空白的客戶端目錄等參數。</summary>
    internal static string JoinArguments(IEnumerable<string> args)
    {
        return string.Join(" ", args.Select(QuoteArgument));
    }

    private static string QuoteArgument(string arg)
    {
        if (arg.Length > 0 && arg.IndexOfAny(new[] { ' ', '\t', '\n', '\v', '"' }) < 0) return arg;
        var sb = new StringBuilder("\"");
        int backslashes = 0;
        foreach (char c in arg)
        {
            if (c == '\\') { backslashes++; continue; }
            if (c == '"')
            {
                sb.Append('\\', backslashes * 2 + 1);
                sb.Append('"');
            }
            else
            {
                sb.Append('\\', backslashes);
                sb.Append(c);
            }
            backslashes = 0;
        }
        sb.Append('\\', backslashes * 2);
        sb.Append('"');
        return sb.ToString();
    }

    /// <summary>上次更新留下的 .old / 未完成的 .new：啟動時背景清理；舊行程還沒退完時重試。</summary>
    public static void CleanupStale()
    {
        try
        {
            string exe = ExecutablePath;
            TryDelete(exe + ".new");
            string old = exe + ".old";
            for (int i = 0; i < 40 && File.Exists(old); i++)
            {
                if (TryDelete(old)) break;
                Thread.Sleep(250);
            }
        }
        catch { }
    }

    private static bool TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); return !File.Exists(path); }
        catch { return false; }
    }

    private static string Sha256Hex(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        using var sha = SHA256.Create();
        return ToHex(sha.ComputeHash(stream));
    }

    private static string Sha256Hex(byte[] data)
    {
        using var sha = SHA256.Create();
        return ToHex(sha.ComputeHash(data));
    }

    private static string ToHex(byte[] data)
    {
        var sb = new StringBuilder(data.Length * 2);
        foreach (byte b in data) sb.Append(b.ToString("x2"));
        return sb.ToString();
    }

    /// <summary>--update-check：唯讀查線上引導檔並印版本，讓發布後可從命令列核對 CDN，不替換任何檔案。</summary>
    public static int CheckFromCommandLine()
    {
        try
        {
            var info = Fetch(0);
            Console.WriteLine("current=" + CurrentText);
            Console.WriteLine("latest=" + info.Version);
            Console.WriteLine("minVersion=" + info.MinVersion);
            Console.WriteLine("isNewer=" + (IsNewer(info.Version) ? "yes" : "no"));
            Console.WriteLine("required=" + (IsUpdateRequired(info) ? "yes" : "no"));
            Console.WriteLine("issued=" + info.Issued);
            Console.WriteLine("url=" + info.Url);
            Console.WriteLine("sha256=" + info.Sha256);
            Console.WriteLine("size=" + info.Size);
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("update-check failed: " + ex.Message);
            return 1;
        }
    }
}
