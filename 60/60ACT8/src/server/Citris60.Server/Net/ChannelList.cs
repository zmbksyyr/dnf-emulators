using System.Globalization;
using System.Text;

namespace Citris60.Server;

/// <summary>
/// 大区组与频道表行描述（对应 C++ channel_list.h ChannelDescriptor）。
/// </summary>
public sealed class ChannelDescriptor
{
    public string GroupName { get; set; } = string.Empty;
    public string ChannelName { get; set; } = string.Empty;
    public string Host { get; set; } = string.Empty;
    public ushort Port { get; set; }
    public uint LoadPercent { get; set; } = 100;
    public uint Online { get; set; } = 1;
    public uint Active { get; set; } = 1;
}

/// <summary>
/// 频道脚本加载、PVP 规则融合、109 大区组构建与二进制编码（对应 C++ channel_list.h 与 channel_list.cpp）。
/// </summary>
public sealed class ChannelList
{
    public const int GroupCount = 109;

    private static readonly string[] KoreanGroups =
    [
        "cain", "diregie", "siroco", "prey",
        "casillas", "hilder", "ruke", "seria",
    ];

    private readonly byte[] _channelTypes = new byte[256];
    private string _host = string.Empty;
    private List<ushort> _channelPorts = [];
    private List<byte> _channelIds = [];
    private ushort _port;
    private string _channelName = "Local Channel 1";

    public IReadOnlyList<byte> ChannelIds => _channelIds;

    public void Configure(string host, ushort port, string channelName)
    {
        _host = host ?? string.Empty;
        _port = port;
        if (!string.IsNullOrEmpty(channelName))
            _channelName = channelName;
    }

    public byte ChannelType(byte channel) => _channelTypes[channel];

    public void SetChannelPorts(IEnumerable<ushort> ports)
    {
        _channelPorts = ports is null ? [] : [.. ports];
    }

    public static bool ReadServerGroup(ReadOnlySpan<byte> script, out byte group)
    {
        group = 0;
        string text = Encoding.Latin1.GetString(script);
        var scanner = new ScriptStreamScanner(text);
        bool found = false;
        while (scanner.ReadToken(out string token))
        {
            if (token != "[server]")
                continue;
            if (found || !scanner.ReadUInt32(out uint value) || value == 0 || value > byte.MaxValue)
                return false;
            group = (byte)value;
            found = true;
        }
        return found;
    }

    public static bool ReadServerGroup(byte[] script, out byte group) =>
        ReadServerGroup(script.AsSpan(), out group);

    public bool LoadScript(string text, out byte[] payload, string pvpRules = "")
    {
        payload = [];
        _channelIds.Clear();
        _channelPorts.Clear();
        Array.Clear(_channelTypes, 0, _channelTypes.Length);

        if (text is null)
            return false;

        var rules = new SortedDictionary<uint, uint[]>();
        if (!string.IsNullOrEmpty(pvpRules))
        {
            foreach (string rawRuleLine in ChannelBonus.EnumerateLines(pvpRules))
            {
                string cleanRule = ChannelBonus.StripLineComment(rawRuleLine);
                var row = new ScriptStreamScanner(cleanRule);
                row.SkipWhitespace();
                if (row.Eof)
                    continue;

                if (!row.ReadUInt32(out uint channel) || channel == 0 || channel > byte.MaxValue)
                    return false;

                var fields = new uint[8];
                for (int f = 0; f < 8; f++)
                {
                    if (!row.ReadUInt32(out uint field) || field > byte.MaxValue)
                        return false;
                    fields[f] = field;
                }

                row.SkipWhitespace();
                if (!row.Eof ||
                    fields[0] > fields[1] ||
                    fields[4] == 0 ||
                    fields[4] > fields[5] ||
                    fields[3] > 1 ||
                    fields[6] > 5 ||
                    fields[7] > 4 ||
                    (fields[2] > 6 && fields[2] != 10 && fields[2] != 11) ||
                    !rules.TryAdd(channel, fields))
                {
                    return false;
                }
            }
        }

        int appliedRules = 0;

        // 还原旧版逐行单 token 脚本为固定 15 字段频道记录行
        List<string> tokens = PvfScriptHelpers.ItemScriptTokens(text);
        var recordsBuilder = new StringBuilder(text.Length + 64);
        for (int i = 0; i < tokens.Count;)
        {
            string sec = tokens[i++];
            if (sec is not ("[dungeon]" or "[server]"))
                return false;

            recordsBuilder.Append(sec).Append('\n');
            string close = sec == "[dungeon]" ? "[/dungeon]" : "[/server]";
            if (sec == "[server]")
            {
                if (i == tokens.Count || tokens[i].Length == 0 || tokens[i][0] == '[')
                    return false;

                recordsBuilder.Append(tokens[i++]).Append('\n');
                while (i < tokens.Count && tokens[i] != close)
                {
                    if (tokens.Count - i < 15)
                        return false;

                    for (int field = 0; field < 15; field++)
                    {
                        if (tokens[i].Length == 0 || tokens[i][0] == '[')
                            return false;
                        recordsBuilder.Append(tokens[i++]).Append(field == 14 ? '\n' : '\t');
                    }
                }
            }
            else
            {
                while (i < tokens.Count && tokens[i] != close)
                    recordsBuilder.Append(tokens[i++]).Append('\n');
            }

            if (i == tokens.Count)
                return false;
            recordsBuilder.Append(tokens[i++]).Append('\n');
        }

        var normalizedBuilder = new StringBuilder(recordsBuilder.Length);
        var ids = new List<byte>();
        string section = string.Empty;
        bool serverSeen = false;
        bool selected = false;
        bool expectGroup = false;

        foreach (string rawLine in ChannelBonus.EnumerateLines(recordsBuilder.ToString()))
        {
            string line = ChannelBonus.StripLineComment(rawLine).Trim(' ', '\t', '\r');
            if (line.Length == 0)
                continue;

            if (line is "[dungeon]" or "[server]")
            {
                if (!string.IsNullOrEmpty(section))
                    return false;
                section = line;
                if (section == "[server]")
                {
                    selected = !serverSeen;
                    serverSeen = true;
                    expectGroup = true;
                }
            }
            else if (line is "[/dungeon]" or "[/server]")
            {
                if ((line == "[/dungeon]" && section != "[dungeon]") ||
                    (line == "[/server]" && (section != "[server]" || expectGroup)))
                {
                    return false;
                }

                if (section == "[dungeon]" || selected)
                    normalizedBuilder.Append(line).Append('\n');

                section = string.Empty;
                selected = false;
                continue;
            }
            else if (string.IsNullOrEmpty(section))
            {
                return false;
            }
            else if (section == "[server]")
            {
                var row = new ScriptStreamScanner(line);
                if (!row.ReadUInt32(out uint value) || value == 0 || value > byte.MaxValue)
                    return false;

                if (expectGroup)
                {
                    expectGroup = false;
                }
                else if (selected)
                {
                    var descriptor = new ScriptStreamScanner(line);
                    if (!descriptor.ReadUInt32(out uint _) ||
                        !descriptor.ReadToken(out string _) ||
                        !descriptor.ReadUInt32(out uint channelType) ||
                        channelType > byte.MaxValue)
                    {
                        return false;
                    }

                    _channelTypes[value] = (byte)channelType;
                    ids.Add((byte)value);

                    if (rules.TryGetValue(value, out uint[]? ruleFields))
                    {
                        if (!row.ReadToken(out string name) ||
                            !row.ReadUInt32(out uint category) ||
                            !row.ReadQuoted('`', out string tag, requireQuotes: false) ||
                            !row.ReadUInt32(out uint bonus) ||
                            category is not (4 or 5 or 6))
                        {
                            return false;
                        }

                        var previous = new float[10];
                        for (int f = 0; f < 10; f++)
                        {
                            if (!row.ReadFloat(out previous[f]))
                                return false;
                        }

                        row.SkipWhitespace();
                        if (!row.Eof)
                            return false;

                        var updated = new StringBuilder(128);
                        updated.Append(value.ToString(CultureInfo.InvariantCulture))
                               .Append('\t')
                               .Append(name)
                               .Append('\t')
                               .Append(category.ToString(CultureInfo.InvariantCulture))
                               .Append('\t')
                               .Append(ChannelBonus.FormatQuotedBacktick(tag))
                               .Append('\t')
                               .Append(bonus.ToString(CultureInfo.InvariantCulture));

                        for (int f = 0; f < 8; f++)
                            updated.Append('\t').Append(ruleFields[f].ToString(CultureInfo.InvariantCulture));

                        updated.Append('\t')
                               .Append(FormatCppFloat(previous[8]))
                               .Append('\t')
                               .Append(FormatCppFloat(previous[9]));

                        line = updated.ToString();
                        appliedRules++;
                    }
                }
            }

            if (section == "[dungeon]" || selected)
                normalizedBuilder.Append(line).Append('\n');
        }

        if (!string.IsNullOrEmpty(section) ||
            ids.Count == 0 ||
            ids.Count > byte.MaxValue ||
            appliedRules != rules.Count)
        {
            return false;
        }

        string normalized = normalizedBuilder.ToString();
        if (!ChannelBonus.ParseChannelBonus(normalized, out _))
            return false;

        byte[] candidate = Encoding.UTF8.GetBytes(normalized);
        if (!ReadServerGroup(candidate, out _))
            return false;

        _channelIds = ids;
        payload = candidate;
        return true;
    }

    public List<ChannelDescriptor> Build()
    {
        var groups = new List<ChannelDescriptor>(GroupCount);
        foreach (string name in KoreanGroups)
        {
            groups.Add(new ChannelDescriptor
            {
                GroupName = name,
                ChannelName = _channelName,
                Host = _host,
                Port = _port,
            });
        }

        for (int i = 1; i <= GroupCount - KoreanGroups.Length; i++)
        {
            groups.Add(new ChannelDescriptor
            {
                GroupName = $"china_{i}",
                ChannelName = _channelName,
                Host = _host,
                Port = _port,
            });
        }

        return groups;
    }

    public byte[] Encode()
    {
        List<ChannelDescriptor> groups = Build();
        var outBuf = new ByteBuffer(4 + groups.Count * 72);
        outBuf.U32((uint)groups.Count);
        foreach (ChannelDescriptor g in groups)
        {
            outBuf.AsciiFixed(g.GroupName, 20);
            outBuf.U32(g.Active);
            outBuf.AsciiFixed(g.ChannelName, 20);
            outBuf.U32(g.LoadPercent);
            outBuf.U32(g.Online);
            outBuf.AsciiFixed(g.Host, 16);
            outBuf.U32(g.Port);
        }
        return outBuf.Raw();
    }

    public static byte[] BuiltinChannelScript()
    {
        const string script =
            "[dungeon]\n" +
            "`[elven_guard]`\n" +
            "<4::channel_info_dname_0>\n" +
            "1\n" +
            "2\n" +
            "[/dungeon]\n" +
            "\n" +
            "[dungeon]\n" +
            "`[granfloris]`\n" +
            "<4::channel_info_dname_1>\n" +
            "3\n" +
            "4\n" +
            "5\n" +
            "6\n" +
            "7\n" +
            "8\n" +
            "9\n" +
            "[/dungeon]\n" +
            "\n" +
            "[server]\n" +
            "1\n" +
            "1\t<4::channel_info_cname_1>\t2\t`[elven_guard]`\t10\t21\t22\t23\t24\t25\t26\t27\t28\t29\t30\n" +
            "6\t<4::channel_info_cname_6>\t3\t`[none]`\t0\t0\t0\t0\t0\t0\t0\t0\t0\t0\t0\n" +
            "10\t<4::channel_info_cname_11>\t0\t`[granfloris]`\t5\t0\t0\t0\t0\t0\t0\t0\t0\t0\t0\n" +
            "11\t<4::channel_info_cname_12>\t0\t`[granfloris]`\t5\t0\t0\t0\t0\t0\t0\t0\t0\t0\t0\n" +
            "12\t<4::channel_info_cname_13>\t0\t`[granfloris]`\t5\t0\t0\t0\t0\t0\t0\t0\t0\t0\t0\n" +
            "13\t<4::channel_info_cname_14>\t0\t`[granfloris]`\t5\t0\t0\t0\t0\t0\t0\t0\t0\t0\t0\n" +
            "14\t<4::channel_info_cname_15>\t0\t`[granfloris]`\t5\t0\t0\t0\t0\t0\t0\t0\t0\t0\t0\n" +
            "[/server]\n";

        return Encoding.ASCII.GetBytes(script);
    }

    public byte[] BuildGroupTable(ushort groupIndex, uint rows)
    {
        int idCount = _channelIds.Count;
        if (_channelPorts.Count != idCount || _channelPorts.Contains(0))
            return [];

        if (rows > (uint)idCount)
            rows = (uint)idCount;

        var outBuf = new ByteBuffer(6 + (int)rows * 48);
        outBuf.U16(groupIndex);
        outBuf.U32(rows);
        for (int r = 0; r < (int)rows; r++)
        {
            string name = $"Channel {_channelIds[r]}";
            outBuf.AsciiFixed(name, 20);
            outBuf.U32(1000);
            outBuf.U32(1);
            outBuf.AsciiFixed(_host, 16);
            outBuf.U32(_channelPorts[r]);
        }
        return outBuf.Raw();
    }

    private static string FormatCppFloat(float value)
    {
        if (value == 0f)
            return "0";
        return ((double)value).ToString("G6", CultureInfo.InvariantCulture).Replace("E", "e", StringComparison.Ordinal);
    }
}
