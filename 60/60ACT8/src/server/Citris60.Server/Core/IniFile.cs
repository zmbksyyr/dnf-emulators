using System.Globalization;
using System.Text;

namespace Citris60.Server;

/// <summary>
/// 统一托管 INI 解析器：兼容 UTF-8（无 BOM / 带 BOM）、UTF-16（LE / BE）与系统 ANSI / GB18030，
/// 彻底规避 Win32 GetPrivateProfile* 在 UTF-8 中文路径下的 ANSI 误解码乱码缺陷。
/// </summary>
internal sealed class IniFile
{
    private static readonly Encoding StrictUtf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);
    private static readonly Encoding StrictGb18030;
    private static readonly Encoding StrictSystemAnsi;
    private static readonly Encoding LossySystemAnsi;

    private readonly Dictionary<string, Dictionary<string, string>> _sections;

    static IniFile()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        StrictGb18030 = Encoding.GetEncoding(54936, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
        int ansiCp = Encoding.GetEncoding(0).CodePage;
        StrictSystemAnsi = Encoding.GetEncoding(ansiCp, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
        LossySystemAnsi = Encoding.GetEncoding(ansiCp);
    }

    private IniFile(Dictionary<string, Dictionary<string, string>> sections)
    {
        _sections = sections;
    }

    public static IniFile Empty { get; } = new(new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase));

    public static IniFile Load(string? filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
            return Empty;

        string content = ReadAllTextAutoEncoding(filePath);
        if (string.IsNullOrEmpty(content))
            return Empty;

        var sections = new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase);
        Dictionary<string, string>? currentSection = null;

        using var reader = new StringReader(content);
        string? rawLine;
        while ((rawLine = reader.ReadLine()) is not null)
        {
            string line = rawLine.Trim();
            if (line.Length == 0 || line[0] == ';' || line[0] == '#')
                continue;

            if (line[0] == '[')
            {
                int closeIdx = line.IndexOf(']');
                if (closeIdx > 0)
                {
                    string sectionName = line[1..closeIdx].Trim();
                    if (!sections.TryGetValue(sectionName, out currentSection))
                    {
                        currentSection = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                        sections[sectionName] = currentSection;
                    }
                }
                continue;
            }

            if (currentSection is null)
                continue;

            int eqIdx = line.IndexOf('=');
            if (eqIdx <= 0)
                continue;

            string key = line[..eqIdx].Trim();
            if (key.Length == 0)
                continue;

            string val = line[(eqIdx + 1)..].Trim();
            if (val.Length >= 2 &&
                ((val[0] == '"' && val[^1] == '"') || (val[0] == '\'' && val[^1] == '\'')))
            {
                val = val[1..^1];
            }

            currentSection.TryAdd(key, val);
        }

        return new IniFile(sections);
    }

    public string GetString(string section, string key, string defaultValue = "")
    {
        if (string.IsNullOrEmpty(section) || string.IsNullOrEmpty(key))
            return defaultValue;

        if (_sections.TryGetValue(section, out var entries) && entries.TryGetValue(key, out string? value))
            return value;

        return defaultValue;
    }

    public uint GetUInt(string section, string key, int defaultValue)
    {
        if (string.IsNullOrEmpty(section) || string.IsNullOrEmpty(key))
            return unchecked((uint)defaultValue);

        if (!_sections.TryGetValue(section, out var entries) || !entries.TryGetValue(key, out string? raw))
            return unchecked((uint)defaultValue);

        return ParseIniUInt(raw);
    }

    public static string ReadString(string? filePath, string section, string key, string defaultValue = "")
        => Load(filePath).GetString(section, key, defaultValue);

    public static uint ReadUInt(string? filePath, string section, string key, int defaultValue)
        => Load(filePath).GetUInt(section, key, defaultValue);

    internal static string ReadAllTextAutoEncoding(string filePath)
    {
        byte[] bytes;
        using (var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
        {
            long len = fs.Length;
            if (len == 0)
                return string.Empty;

            bytes = new byte[len];
            int offset = 0;
            while (offset < bytes.Length)
            {
                int n = fs.Read(bytes, offset, bytes.Length - offset);
                if (n <= 0)
                    break;
                offset += n;
            }
            if (offset < bytes.Length)
                bytes = bytes[..offset];
        }

        if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE)
            return Encoding.Unicode.GetString(bytes, 2, bytes.Length - 2);

        if (bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF)
            return Encoding.BigEndianUnicode.GetString(bytes, 2, bytes.Length - 2);

        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
        {
            try
            {
                return StrictUtf8.GetString(bytes, 3, bytes.Length - 3);
            }
            catch (DecoderFallbackException)
            {
                return Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3);
            }
        }

        try
        {
            return StrictUtf8.GetString(bytes);
        }
        catch (DecoderFallbackException)
        {
            // 非 UTF-8 时回退严格系统 ANSI / GB18030
        }

        try
        {
            return StrictSystemAnsi.GetString(bytes);
        }
        catch (DecoderFallbackException)
        {
            // 回退严格 GB18030
        }

        try
        {
            return StrictGb18030.GetString(bytes);
        }
        catch (DecoderFallbackException)
        {
            return LossySystemAnsi.GetString(bytes);
        }
    }

    private static uint ParseIniUInt(string raw)
    {
        if (string.IsNullOrEmpty(raw))
            return 0u;

        int i = 0;
        while (i < raw.Length && char.IsWhiteSpace(raw[i]))
            i++;

        if (i >= raw.Length)
            return 0u;

        bool negative = false;
        if (raw[i] == '-')
        {
            negative = true;
            i++;
        }
        else if (raw[i] == '+')
        {
            i++;
        }

        int numberBase = 10;
        if (i + 2 < raw.Length && raw[i] == '0' && (raw[i + 1] == 'x' || raw[i + 1] == 'X') &&
            Uri.IsHexDigit(raw[i + 2]))
        {
            numberBase = 16;
            i += 2;
        }

        int start = i;
        while (i < raw.Length)
        {
            char c = raw[i];
            bool ok = numberBase == 16 ? Uri.IsHexDigit(c) : (c >= '0' && c <= '9');
            if (!ok)
                break;
            i++;
        }

        if (i == start)
            return 0u;

        string digits = raw[start..i];
        NumberStyles style = numberBase == 16 ? NumberStyles.AllowHexSpecifier : NumberStyles.None;
        if (!ulong.TryParse(digits, style, CultureInfo.InvariantCulture, out ulong mag))
            return negative ? unchecked((uint)(-(long)int.MaxValue - 1)) : uint.MaxValue;

        if (negative)
            return unchecked((uint)(-(long)mag));

        return unchecked((uint)mag);
    }
}
