using System.Net;
using System.Net.Cache;
using System.Runtime.Serialization.Json;

namespace DnfLogin;

/// <summary>
/// 七牛上的公开展示配置（dnf100-login/ui.json）。只影响文案：
/// brand / gameName / zoneName / subtitle / notices。拉取失败就用上次成功的缓存，再不行用内置默认值；
/// 它和自动更新的 bootstrap.json 完全无关（bootstrap 有签名且格式冻结，不能拿来改文案）。
/// 测试时可用环境变量 DNF100_UI_URL 指向本地 HTTP 服务。
/// </summary>
internal static class RemoteUi
{
    public const string DefaultUrl = "http://cdn.example.invalid/dnf100-login/ui.json";
    public const int MaxBytes = 64 * 1024;

    public static string Url
    {
        get
        {
            string? over = Environment.GetEnvironmentVariable("DNF100_UI_URL");
            return string.IsNullOrWhiteSpace(over) ? DefaultUrl : over!.Trim();
        }
    }

    /// <summary>同步 GET + 解析；调用方放到 Task.Run 里。失败抛异常，由调用方安静地回退。</summary>
    public static UiConfigDto? Fetch(string baseUrl)
    {
        string url = baseUrl + (baseUrl.Contains("?") ? "&" : "?") + "t=" + DateTime.UtcNow.Ticks;
        var req = (HttpWebRequest)WebRequest.Create(url);
        req.Method = "GET";
        req.Timeout = 5000;
        req.ReadWriteTimeout = 5000;
        req.UserAgent = "DNF100Login/" + Program.Version;
        req.CachePolicy = new HttpRequestCachePolicy(HttpRequestCacheLevel.NoCacheNoStore);
        req.AutomaticDecompression = DecompressionMethods.Deflate | DecompressionMethods.GZip;

        using var resp = (HttpWebResponse)req.GetResponse();
        if (resp.StatusCode != HttpStatusCode.OK) return null;
        if (resp.ContentLength > MaxBytes) throw new InvalidDataException("远端界面配置过大。");
        using var stream = resp.GetResponseStream();
        using var ms = new MemoryStream();
        var buf = new byte[8192];
        int n;
        while ((n = stream.Read(buf, 0, buf.Length)) > 0)
        {
            ms.Write(buf, 0, n);
            if (ms.Length > MaxBytes) throw new InvalidDataException("远端界面配置过大。");
        }
        return Parse(ms.ToArray());
    }

    public static UiConfigDto? LoadCache(string path)
    {
        try
        {
            if (!File.Exists(path)) return null;
            var bytes = File.ReadAllBytes(path);
            if (bytes.Length == 0 || bytes.Length > MaxBytes) return null;
            return Parse(bytes);
        }
        catch { return null; }
    }

    public static void SaveCache(string path, UiTexts ui)
    {
        try
        {
            var serializer = new DataContractJsonSerializer(typeof(UiConfigDto));
            using var ms = new MemoryStream();
            serializer.WriteObject(ms, ui.ToDto());
            File.WriteAllBytes(path, ms.ToArray());
        }
        catch { /* 缓存写不了不影响使用 */ }
    }

    static UiConfigDto? Parse(byte[] bytes)
    {
        try
        {
            var serializer = new DataContractJsonSerializer(typeof(UiConfigDto));
            using var ms = new MemoryStream(bytes);
            return serializer.ReadObject(ms) as UiConfigDto;
        }
        catch { return null; }
    }
}
