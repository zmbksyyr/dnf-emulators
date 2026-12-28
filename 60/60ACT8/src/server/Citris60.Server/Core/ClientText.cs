using System.Text;

namespace Citris60.Server;

/// <summary>
/// 客户端多字节文本编解码（CP936 GBK / CP949 韩文 / UTF-8 BOM 剥离，对应 C++ core/client_text.h）。
/// </summary>
public static class ClientText
{
    private static readonly Encoding StrictUtf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);
    private static readonly Lazy<Encoding> StrictCp936 = new(() =>
        Encoding.GetEncoding(936, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback));
    private static readonly Lazy<Encoding> StrictCp949 = new(() =>
        Encoding.GetEncoding(949, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback));

    static ClientText()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
    }

    public static bool DecodeClientText(ReadOnlySpan<byte> encoded, out string utf8Text)
    {
        utf8Text = string.Empty;
        if (encoded.IsEmpty) return true;
        if (encoded.IndexOf((byte)0) >= 0) return false;

        // 优先识别并剥离 UTF-8 BOM (EF BB BF)，避免落入 CP936/CP949 误解码导致幽灵角色名。
        if (encoded.Length >= 3 && encoded[0] == 0xEF && encoded[1] == 0xBB && encoded[2] == 0xBF)
        {
            var body = encoded[3..];
            if (body.IsEmpty) return true;
            try
            {
                string decoded = StrictUtf8.GetString(body);
                if (decoded.Length > 0 && decoded[0] == '\uFEFF') return false;
                utf8Text = decoded;
                return true;
            }
            catch
            {
                return false;
            }
        }

        Encoding[] candidates = [StrictCp936.Value, StrictCp949.Value, StrictUtf8];
        foreach (var enc in candidates)
        {
            try
            {
                string decoded = enc.GetString(encoded);
                if (decoded.Length > 0 && decoded[0] == '\uFEFF')
                    decoded = decoded[1..];
                utf8Text = decoded;
                return true;
            }
            catch
            {
                // 尝试下一个代码页
            }
        }
        return false;
    }

    public static bool EncodeClientText(string text, int limit, out byte[] encoded)
    {
        encoded = [];
        if (string.IsNullOrEmpty(text)) return true;

        string clean = text;
        while (clean.Length > 0 && clean[0] == '\uFEFF')
            clean = clean[1..];

        if (clean.Length == 0) return true;

        Encoding[] candidates = [StrictCp936.Value, StrictCp949.Value];
        foreach (var enc in candidates)
        {
            try
            {
                byte[] bytes = enc.GetBytes(clean);
                if (bytes.Length > 0 && bytes.Length < limit)
                {
                    encoded = bytes;
                    return true;
                }
            }
            catch
            {
                // 当前代码页无法无损表示，继续尝试下一个
            }
        }
        return false;
    }

    /// <summary>
    /// 聊天正文按客户端代码页（CP936）安全切分（s221b）：EncodeClientText 在遇到「代码页无法表示的字符」或「超长」时
    /// 返回 false，旧 sendChat 会回退 UTF-8 导致客户端聊天栏整行乱码。这里先逐字符清洗（不可编码字符按映射替换为安全字符），
    /// 再按字节预算切成多条（每条 &lt; limit 字节，优先在标点后断行），保证每条都能以 CP936 正常显示。
    /// </summary>
    public static List<byte[]> EncodeClientChatLines(string text, int limit = 256, int maxLines = 6)
    {
        var lines = new List<byte[]>();
        if (string.IsNullOrEmpty(text) || maxLines <= 0 || limit < 8) return lines;
        int budget = limit - 1;

        var clean = new StringBuilder(text.Length);
        foreach (char ch in text)
        {
            if (ch is '\r' or '\n' or '\t') { clean.Append(' '); continue; }
            if (TryEncodeStrictCp936(ch, out _)) { clean.Append(ch); continue; }
            string? mapped = ch switch
            {
                '⇒' => "→",
                '➜' or '➔' or '⟶' => "→",
                '✔' or '✓' => "√",
                '✘' or '✗' => "×",
                '\u00A0' or '\u3000' => " ",
                _ => null,
            };
            if (mapped is not null) clean.Append(mapped);
            else clean.Append('?');
        }
        string s = clean.ToString().Trim();
        if (s.Length == 0) return lines;

        int pos = 0;
        while (pos < s.Length && lines.Count < maxLines)
        {
            while (pos < s.Length && s[pos] == ' ') pos++;
            if (pos >= s.Length) break;

            int bytes = 0, end = pos, lastBreak = -1;
            while (end < s.Length)
            {
                TryEncodeStrictCp936(s[end], out int n);
                if (bytes + n > budget) break;
                bytes += n;
                end++;
                if (IsChatBreakChar(s[end - 1])) lastBreak = end;
            }
            if (end == pos)
            {
                pos++; // 理论上不会出现（单字符 > budget），跳过防死循环
                continue;
            }
            int cut = end;
            if (end < s.Length && lastBreak > pos && lastBreak - pos >= (end - pos) / 2)
                cut = lastBreak;
            string part = s[pos..cut].Trim();
            pos = cut;
            if (part.Length == 0) continue;
            try
            {
                byte[] bytesLine = StrictCp936.Value.GetBytes(part);
                if (bytesLine.Length > 0 && bytesLine.Length < limit)
                    lines.Add(bytesLine);
            }
            catch
            {
                // 清理后仍编码失败：跳过该段（正常不会发生）
            }
        }
        return lines;
    }

    private static bool TryEncodeStrictCp936(char ch, out int byteCount)
    {
        byteCount = 0;
        try
        {
            byteCount = StrictCp936.Value.GetByteCount(new[] { ch });
            return byteCount > 0;
        }
        catch
        {
            return false;
        }
    }

    private static bool IsChatBreakChar(char ch) =>
        ch is '；' or ';' or '，' or ',' or '。' or '！' or '!' or '、' or ' ' or '）' or ')';
}
