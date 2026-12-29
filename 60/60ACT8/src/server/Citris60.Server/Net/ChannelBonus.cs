using System.Globalization;
using System.Text;

namespace Citris60.Server;

/// <summary>
/// 频道经验/加成规则条目（对应 C++ channel_bonus.h ChannelBonusRule）。
/// </summary>
public sealed class ChannelBonusRule
{
    public string DungeonGroup { get; set; } = string.Empty;
    public byte Percent { get; set; }

    public ChannelBonusRule()
    {
    }

    public ChannelBonusRule(string dungeonGroup, byte percent)
    {
        DungeonGroup = dungeonGroup;
        Percent = percent;
    }

    public ChannelBonusRule Clone() => new(DungeonGroup, Percent);
}

/// <summary>
/// 频道地下城加成配置表（对应 C++ channel_bonus.h ChannelBonusConfig）。
/// </summary>
public sealed class ChannelBonusConfig
{
    public Dictionary<string, List<ushort>> Dungeons { get; set; } = new(StringComparer.Ordinal);
    public Dictionary<uint, ChannelBonusRule> Channels { get; set; } = new();

    public bool Lookup(byte group, byte channel, ushort dungeon, out byte percent)
    {
        percent = 0;
        uint key = ((uint)group << 8) | channel;
        if (!Channels.TryGetValue(key, out ChannelBonusRule? rule))
            return false;
        if (rule.DungeonGroup == "[none]")
            return true;
        if (!Dungeons.TryGetValue(rule.DungeonGroup, out List<ushort>? ids))
            return false;
        if (ids.Contains(dungeon))
            percent = rule.Percent;
        return true;
    }

    public ChannelBonusConfig Clone()
    {
        var copy = new ChannelBonusConfig();
        foreach (var kv in Dungeons)
            copy.Dungeons[kv.Key] = [.. kv.Value];
        foreach (var kv in Channels)
            copy.Channels[kv.Key] = kv.Value.Clone();
        return copy;
    }
}

/// <summary>
/// 频道加成脚本解析与推荐地下城映射覆盖（对应 C++ channel_bonus.h）。
/// </summary>
public static class ChannelBonus
{
    public static bool ApplyRecommendedChannelDungeons(string text, ChannelBonusConfig config)
    {
        if (config is null)
            return false;
        ChannelBonusConfig working = config.Clone();
        if (!ApplyRecommendedChannelDungeons(text, ref working))
            return false;
        config.Dungeons = working.Dungeons;
        config.Channels = working.Channels;
        return true;
    }

    public static bool ApplyRecommendedChannelDungeons(string text, ref ChannelBonusConfig config)
    {
        if (text is null || config is null)
            return false;

        var cleanBuilder = new StringBuilder(text.Length);
        foreach (string rawLine in EnumerateLines(text))
        {
            string line = StripLineComment(rawLine);
            cleanBuilder.Append(line).Append('\n');
        }

        var groups = new Dictionary<string, List<ushort>>(StringComparer.Ordinal);
        var input = new ScriptStreamScanner(cleanBuilder.ToString());
        while (input.ReadToken(out string token))
        {
            if (token != "[channel]")
                return false;

            input.SkipWhitespace();
            if (input.Peek() != '`' || !input.ReadQuoted('`', out string tag, requireQuotes: true))
                return false;

            tag = CanonicalAsciiLower(tag);
            if (!input.ReadUInt32(out uint minimum) ||
                !input.ReadUInt32(out uint maximum) ||
                minimum == 0 ||
                minimum > maximum ||
                maximum > byte.MaxValue ||
                string.IsNullOrEmpty(tag) ||
                groups.ContainsKey(tag))
            {
                return false;
            }

            var ids = new List<ushort>();
            bool closed = false;
            while (input.ReadToken(out token))
            {
                if (token == "[/channel]")
                {
                    closed = true;
                    break;
                }

                if (string.IsNullOrEmpty(token) || !IsAllDigits(token))
                    return false;

                if (!uint.TryParse(token, NumberStyles.None, CultureInfo.InvariantCulture, out uint id) ||
                    id == 0 ||
                    id > ushort.MaxValue)
                {
                    return false;
                }

                ushort uid = (ushort)id;
                if (!ids.Contains(uid))
                    ids.Add(uid);
            }

            if (!closed || ids.Count == 0)
                return false;

            groups.Add(tag, ids);
        }

        if (groups.Count == 0)
            return false;

        ChannelBonusConfig updated = config.Clone();
        updated.Dungeons.Clear();
        foreach (var channel in updated.Channels)
        {
            string name = channel.Value.DungeonGroup;
            if (name == "[none]")
                continue;

            string canon = CanonicalAsciiLower(name);
            if (!groups.TryGetValue(canon, out List<ushort>? found))
                return false;

            var copied = new List<ushort>(found);
            if (canon is "[alfhlyra]" or "[north_myre]")
            {
                if (!groups.TryGetValue("[ancient]", out List<ushort>? ancient))
                    return false;

                foreach (ushort id in ancient)
                {
                    if (!copied.Contains(id))
                        copied.Add(id);
                }
            }

            updated.Dungeons[name] = copied;
        }

        config = updated;
        return true;
    }

    public static bool ParseChannelBonus(string script, out ChannelBonusConfig result)
    {
        result = new ChannelBonusConfig();
        if (script is null)
            return false;

        var parsed = new ChannelBonusConfig();
        string section = string.Empty;
        string dungeonGroup = string.Empty;
        uint server = 0;
        bool dungeonName = false;

        foreach (string rawLine in EnumerateLines(script))
        {
            string cleanLine = StripLineComment(rawLine);
            var row = new ScriptStreamScanner(cleanLine);
            row.SkipWhitespace();
            if (row.Eof)
                continue;

            if (row.Peek() == '[')
            {
                if (!row.ReadToken(out section))
                    return false;
                if (section is not ("[dungeon]" or "[/dungeon]" or "[server]" or "[/server]"))
                    return false;
                dungeonGroup = string.Empty;
                dungeonName = false;
                server = 0;
                continue;
            }

            if (section == "[dungeon]")
            {
                if (string.IsNullOrEmpty(dungeonGroup))
                {
                    if (row.Peek() != '`' ||
                        !row.ReadQuoted('`', out dungeonGroup, requireQuotes: true) ||
                        string.IsNullOrEmpty(dungeonGroup) ||
                        !parsed.Dungeons.TryAdd(dungeonGroup, []))
                    {
                        return false;
                    }
                }
                else if (!dungeonName)
                {
                    dungeonName = true;
                }
                else
                {
                    if (!row.ReadUInt32(out uint id) || id == 0 || id > ushort.MaxValue)
                        return false;
                    row.SkipWhitespace();
                    if (!row.Eof)
                        return false;
                    parsed.Dungeons[dungeonGroup].Add((ushort)id);
                }
            }
            else if (section == "[server]")
            {
                if (server == 0)
                {
                    if (!row.ReadUInt32(out server) || server == 0 || server > byte.MaxValue)
                        return false;
                    row.SkipWhitespace();
                    if (!row.Eof)
                        return false;
                    continue;
                }

                if (!row.ReadUInt32(out uint channel) ||
                    !row.ReadToken(out string _) ||
                    !row.ReadUInt32(out uint _) ||
                    !row.ReadQuoted('`', out string tag, requireQuotes: false) ||
                    !row.ReadUInt32(out uint percent) ||
                    channel == 0 ||
                    channel > byte.MaxValue ||
                    percent > byte.MaxValue ||
                    string.IsNullOrEmpty(tag))
                {
                    return false;
                }

                uint key = (server << 8) | channel;
                if (!parsed.Channels.TryAdd(key, new ChannelBonusRule(tag, (byte)percent)))
                    return false;
            }
            else
            {
                return false;
            }
        }

        if (parsed.Channels.Count == 0)
            return false;

        foreach (var entry in parsed.Channels)
        {
            if (entry.Value.DungeonGroup != "[none]" &&
                !parsed.Dungeons.ContainsKey(entry.Value.DungeonGroup))
            {
                return false;
            }
        }

        result = parsed;
        return true;
    }

    /// <summary>
    /// 跨行 token 方式读取 channel_info / channel_info_citris 脚本中指定 (group, channel) 的额外经验百分比。
    /// 若该频道绑定 `[none]` 则返回 0%；支持每行单 token 与单行 Tab 分隔两种排版。
    /// </summary>
    public static bool TryReadChannelPercent(string script, byte targetGroup, byte targetChannel, out byte percent)
    {
        percent = 0;
        if (string.IsNullOrEmpty(script) || targetGroup == 0 || targetChannel == 0)
            return false;

        var cleanBuilder = new StringBuilder(script.Length);
        foreach (string rawLine in EnumerateLines(script))
        {
            cleanBuilder.Append(StripLineComment(rawLine)).Append('\n');
        }

        var input = new ScriptStreamScanner(cleanBuilder.ToString());
        while (input.ReadToken(out string token))
        {
            if (token != "[server]")
                continue;

            if (!input.ReadUInt32(out uint server) || server == 0 || server > byte.MaxValue)
                return false;

            while (true)
            {
                input.SkipWhitespace();
                if (input.Eof)
                    return false;
                if (input.Peek() == '[')
                {
                    if (!input.ReadToken(out string endToken) || endToken != "[/server]")
                        return false;
                    break;
                }

                if (!input.ReadUInt32(out uint channel) ||
                    !input.ReadQuoted('`', out string _, requireQuotes: false) ||
                    !input.ReadUInt32(out uint _) ||
                    !input.ReadQuoted('`', out string tag, requireQuotes: false) ||
                    !input.ReadUInt32(out uint extraExp) ||
                    channel == 0 ||
                    channel > byte.MaxValue ||
                    extraExp > byte.MaxValue ||
                    string.IsNullOrEmpty(tag))
                {
                    return false;
                }

                for (int bucket = 0; bucket < 10; bucket++)
                {
                    if (!input.ReadUInt32(out _))
                        return false;
                }

                if (server == targetGroup && channel == targetChannel)
                {
                    percent = string.Equals(tag, "[none]", StringComparison.OrdinalIgnoreCase)
                        ? (byte)0
                        : (byte)extraExp;
                    return true;
                }
            }
        }

        return false;
    }

    internal static IEnumerable<string> EnumerateLines(string text)
    {
        int start = 0;
        for (int i = 0; i < text.Length; i++)
        {
            if (text[i] == '\n')
            {
                int len = i - start;
                if (len > 0 && text[i - 1] == '\r')
                    len--;
                yield return text.Substring(start, len);
                start = i + 1;
            }
        }

        if (start < text.Length)
        {
            int len = text.Length - start;
            if (len > 0 && text[^1] == '\r')
                len--;
            yield return text.Substring(start, len);
        }
    }

    internal static string StripLineComment(string line)
    {
        int comment = line.IndexOf("//", StringComparison.Ordinal);
        return comment >= 0 ? line[..comment] : line;
    }

    internal static string FormatQuotedBacktick(string value)
    {
        var sb = new StringBuilder(value.Length + 4);
        sb.Append('`');
        foreach (char ch in value)
        {
            if (ch is '`' or '\\')
                sb.Append('\\');
            sb.Append(ch);
        }
        sb.Append('`');
        return sb.ToString();
    }

    private static string CanonicalAsciiLower(string tag)
    {
        var sb = new StringBuilder(tag.Length);
        foreach (char ch in tag)
            sb.Append(ch is >= 'A' and <= 'Z' ? (char)(ch + ('a' - 'A')) : ch);
        return sb.ToString();
    }

    private static bool IsAllDigits(string s)
    {
        foreach (char ch in s)
        {
            if (ch is < '0' or > '9')
                return false;
        }
        return true;
    }
}

/// <summary>
/// 精确模拟 C++ std::istringstream 空白切分、std::quoted(s, '`') 与数值提取游标行为。
/// </summary>
internal ref struct ScriptStreamScanner
{
    private readonly ReadOnlySpan<char> _text;
    private int _pos;

    public ScriptStreamScanner(string text)
    {
        _text = text.AsSpan();
        _pos = 0;
    }

    public bool Eof => _pos >= _text.Length;

    public int Peek() => _pos < _text.Length ? _text[_pos] : -1;

    public void SkipWhitespace()
    {
        while (_pos < _text.Length && IsAsciiSpace(_text[_pos]))
            _pos++;
    }

    public bool ReadToken(out string token)
    {
        SkipWhitespace();
        if (_pos >= _text.Length)
        {
            token = string.Empty;
            return false;
        }

        int start = _pos;
        while (_pos < _text.Length && !IsAsciiSpace(_text[_pos]))
            _pos++;

        token = _text[start.._pos].ToString();
        return true;
    }

    public bool ReadQuoted(char delim, out string result, bool requireQuotes)
    {
        result = string.Empty;
        SkipWhitespace();
        if (_pos >= _text.Length)
            return false;

        if (_text[_pos] != delim)
        {
            if (requireQuotes)
                return false;
            return ReadToken(out result);
        }

        _pos++; // 消费开头的分隔符
        var sb = new StringBuilder();
        while (_pos < _text.Length)
        {
            char ch = _text[_pos++];
            if (ch == '\\')
            {
                if (_pos >= _text.Length)
                    return false;
                sb.Append(_text[_pos++]);
            }
            else if (ch == delim)
            {
                result = sb.ToString();
                return true;
            }
            else
            {
                sb.Append(ch);
            }
        }

        return false;
    }

    public bool ReadUInt32(out uint value)
    {
        value = 0;
        SkipWhitespace();
        if (_pos >= _text.Length)
            return false;

        int cursor = _pos;
        if (_text[cursor] == '+')
            cursor++;

        if (cursor >= _text.Length || _text[cursor] is < '0' or > '9')
            return false;

        ulong acc = 0;
        while (cursor < _text.Length && _text[cursor] is >= '0' and <= '9')
        {
            acc = acc * 10 + (uint)(_text[cursor] - '0');
            if (acc > uint.MaxValue)
                return false;
            cursor++;
        }

        _pos = cursor;
        value = (uint)acc;
        return true;
    }

    public bool ReadFloat(out float value)
    {
        value = 0f;
        if (!ReadToken(out string token))
            return false;

        if (!float.TryParse(token, NumberStyles.Float, CultureInfo.InvariantCulture, out value) ||
            float.IsNaN(value) ||
            float.IsInfinity(value))
        {
            return false;
        }

        return true;
    }

    private static bool IsAsciiSpace(char c) =>
        c == ' ' || (c >= '\t' && c <= '\r');
}
