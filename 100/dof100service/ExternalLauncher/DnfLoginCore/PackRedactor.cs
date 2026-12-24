using System.Text.RegularExpressions;

namespace DnfLogin;

/// <summary>
/// 诊断包的深度脱敏。做法参考 GeZi-downloader 的 PackRedactor / LogRedactor（AGPL-3.0）。
///
/// 运行日志里的盘符 / 文件名是排查证据，但用户名目录、内网地址、邮箱、手机号与令牌不能带出机器。
/// 约束：纯函数、幂等；只替换命中的片段，绝不吞整行；版本号（4.4.5.0）与常见的 10.x 内网段不误伤。
/// </summary>
internal static class PackRedactor
{
    public const string Mask = "***";

    // key=value / key: value 形式的凭据类参数。名字后必须紧跟 = 或 :，避免把普通词打码。
    static readonly Regex QuerySecret = new(
        @"(?<![A-Za-z0-9])(?<name>Signature|sign|st|auth_key|authkey|token|access_token|refresh_token|pan_token|__puus|__pus|ckey|expires_key|ticket|password|passwd|pwd|savedpassword|secret|api_key|apikey)[=:](?<value>[^&\s""'<>]{4,})",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    // 单字母参数 e：只在查询串语境里算参数（前面必须是 ? 或 &），否则会误伤盘符 E:\...
    static readonly Regex QueryExpirySecret = new(
        @"(?<=[?&])e=(?<value>[^&\s""'<>]{4,})",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    // 请求头 / Cookie 串
    static readonly Regex HeaderSecret = new(
        @"(?<![A-Za-z0-9])(?<name>Authorization|Cookie|Set-Cookie|Bearer)\s*[:=]\s*(?<value>[^\r\n，。]{8,})",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    // JWT：三段式 eyJ...
    static readonly Regex JwtSecret = new(
        @"\beyJ[A-Za-z0-9_\-]{8,}\.[A-Za-z0-9_\-]{8,}\.[A-Za-z0-9_\-]{4,}",
        RegexOptions.Compiled);

    // 32 位及以上的连续十六进制串：登录票据（ticket）就是这个形状。
    static readonly Regex LongHexToken = new(
        @"(?<![0-9A-Fa-f])[0-9A-Fa-f]{32,}(?![0-9A-Fa-f])",
        RegexOptions.Compiled);

    // 盘符路径：保留盘符与文件名，中间目录整体打码（D:\***\minilauncher.log）。
    static readonly Regex WindowsPath = new(
        @"(?<![A-Za-z0-9])(?<drive>[A-Za-z]):\\(?:[^\\/:*?""<>|\r\n]+\\)+(?<file>[^\\/:*?""<>|\r\n]+)",
        RegexOptions.Compiled);

    // UNC 路径
    static readonly Regex UncPath = new(
        @"\\\\[^\\/:*?""<>|\r\n]+(?:\\[^\\/:*?""<>|\r\n]+)+",
        RegexOptions.Compiled);

    // 邮箱：保留域名，本地部分打码。
    static readonly Regex Email = new(
        @"(?<![A-Za-z0-9._%+-])[A-Za-z0-9._%+-]{1,64}@(?<domain>[A-Za-z0-9-]+(?:\.[A-Za-z0-9-]+)+)",
        RegexOptions.Compiled);

    // 中国大陆手机号（11 位，1 开头）。
    static readonly Regex Phone = new(
        @"(?<!\d)1[3-9]\d{9}(?!\d)",
        RegexOptions.Compiled);

    // IPv4：首段必须 >= 11，版本号（4.4.5.0）和 10.x 不会被误伤。
    static readonly Regex Ipv4 = new(
        @"(?<![\d.])(?:1[1-9]|[2-9]\d|1\d{2}|2[0-4]\d|25[0-5])\.\d{1,3}\.\d{1,3}\.\d{1,3}(?![\d.])",
        RegexOptions.Compiled);

    /// <summary>
    /// 深度脱敏。literalSecrets 是调用方已知的密码 / 密文 / 票据等原样值（只处理长度 >= 4 的，避免一个字符把整篇日志打烂）。
    /// </summary>
    public static string Redact(string text, IEnumerable<string>? literalSecrets = null)
    {
        if (string.IsNullOrEmpty(text)) return text;
        string s = text;

        if (literalSecrets != null)
        {
            foreach (string secret in literalSecrets)
            {
                if (string.IsNullOrEmpty(secret) || secret.Length < 4) continue;
                s = s.Replace(secret, Mask);
            }
        }

        s = QuerySecret.Replace(s, m =>
            m.Groups["name"].Value + "=" + MaskValue(m.Groups["value"].Value));
        s = QueryExpirySecret.Replace(s, m => "e=" + MaskValue(m.Groups["value"].Value));
        s = HeaderSecret.Replace(s, m => m.Groups["name"].Value + "=" + Mask);
        s = JwtSecret.Replace(s, Mask);
        s = LongHexToken.Replace(s, Mask);

        s = WindowsPath.Replace(s, m =>
            m.Groups["drive"].Value + @":\***\" + m.Groups["file"].Value);
        s = UncPath.Replace(s, @"\\***");
        s = Email.Replace(s, m => "***@" + m.Groups["domain"].Value);
        s = Phone.Replace(s, "1**********");
        s = Ipv4.Replace(s, "***.***.***.***");

        return s;
    }

    /// <summary>保留前 4 位便于分辨是不是同一个令牌，其余打码；已经打过码的原样返回（幂等）。</summary>
    static string MaskValue(string v)
    {
        if (string.IsNullOrEmpty(v)) return v;
        if (v.IndexOf(Mask, StringComparison.Ordinal) >= 0) return v;
        if (v.Length < 8) return Mask;
        return v.Substring(0, 4) + Mask;
    }
}
