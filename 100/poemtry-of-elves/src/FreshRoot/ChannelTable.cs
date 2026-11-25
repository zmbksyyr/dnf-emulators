using System.Globalization;
using System.Text.RegularExpressions;

namespace FreshRoot;

// Channel list parsed from Serve100's OWN channel_info.etc
// (Server100-v1.2.8 runtime/Config/channel_info.etc, 34,738 bytes,
//  copied to channel_info_s100.etc next to this project).
//
// S100 FORMAT (differs from the S4 client's own file):
//   [server] ... [/server] blocks, one per group. The first line of a block
//   is the group id alone; every following line is ONE channel, 16 tokens:
//     id, `name`, type, `[dungeon]`, 11 numbers, `` or `Lv.xx~xx`.
//   The file has 21 groups / 367 channels. Type 22 = 201 rows;
//   types 63/69/71/72/73/74/75 = 1 row each (groups 103-108, 110).
//   [dungeon] sections are display groupings only and are ignored here.
//
// FILTER + PORT RULE — derived from S100's real msg 18 (Directory reply,
// ~/workspace/probe/s100-packets.log line 1935, /tmp/s100_msg18_plain.bin,
// 12,140 bytes, 21 groups / 187 channels). Rebuilding the Directory from
// this rule with online=0 reproduces the msg 18 plaintext BYTE-IDENTICAL.
//   Ports: iterate ALL rows in (group asc, id asc) order. Type 22 rows get
//   ports first: the first gets 10019, the rest 20000, 20001, ... . Then the
//   7 special-type rows (63/69/71/72/73/74/75) in (group, id) order continue
//   the sequence, then group 111 id 1 (魔界大战, not in the .etc, taken from
//   S100's msg 18: port 20207). 209 ports total: 10019 + 20000..20207.
//   NOTE: group 98's 13 Type-22 rows DO consume ports (20164..20176) even
//   though they are not listed; the 9 stormpass Type-22 rows also consume
//   ports (e.g. group 1 id 23 = 20012). Port numbering is over the full
//   Type-22 set, not over the listed set.
//   Directory listing: the 209 port-assigned channels MINUS all of group 98
//   (22 rows, 内部测试) MINUS all dungeon=[stormpass] rows (17 rows:
//   9 x Type 22 + 8 x Type 1, 斯顿雪域) = 187 channels. Everything else
//   that got a port is listed (179 x Type 22 + 7 special + 111/1).
//   Directory group order is S100's msg 18 wire order, NOT numeric order:
//   1,2,3,4,5,6,7,8,9,99,100,101,111,103,104,105,106,107,108,110,102.
//
// GROUP 111: not in the .etc file. S100's Script reply (msg 10 plaintext in
// the same log) ends with a [server] 111 block, so it is appended to
// ScriptText below and parsed as a normal row (type 54, [evildom_war],
// Lv.95~100) so the Script reply matches S100 too.
public sealed record ChanDef(uint Group, uint Id, int Type, string Name, string Dungeon);

public sealed class ChannelTable
{
    public string ScriptText { get; }
    public IReadOnlyList<ChanDef> Channels { get; }
    public IReadOnlyList<ChanEndpoint> Endpoints { get; }
    public IReadOnlyList<ChanEndpoint> DirectoryEndpoints { get; }
    public IReadOnlyList<uint> GroupOrder { get; }

    public sealed record ChanEndpoint(ChanDef Def, int Port);

    private const int FieldsPerChannel = 16;

    // S100 msg 18 wire order (verified 2026-11-24 against s100-packets.log).
    public static readonly uint[] DirectoryGroupOrder =
        { 1, 2, 3, 4, 5, 6, 7, 8, 9, 99, 100, 101, 111, 103, 104, 105, 106, 107, 108, 110, 102 };

    private static readonly HashSet<int> SpecialTypes = new() { 63, 69, 71, 72, 73, 74, 75 };

    private const string Group111Block =
        "[server]\n111\n1 `魔界大战` 54 `[evildom_war]` 0 0 0 0 0 0 0 0 0 0 0 `Lv.95~100`\n[/server]\n";

    // S100's [dungeon] 魔界大战 block (msg 10 plaintext): appended after the
    // main body, LF endings, before the [server] 111 block.
    private const string EvildomDungeonLine =
        "`[evildom_war]` `魔界大战` 5416 5417 5418 5419 5420 5421 5422 5423 5424 5425 5426 5427 5436 5437 5438 5439 5440 5441 100002670 100002671 100002672 100002673 100002674 100002675";

    public ChannelTable(string scriptText)
    {
        // Parse channels from the raw .etc + group-111 block (type 54).
        // Ports are assigned over the FULL row set (including group 98 and
        // stormpass rows) — that is what makes the Directory byte-identical.
        var parseText = scriptText;
        if (!Regex.IsMatch(parseText, @"\[server\]\s*111\s*\r?\n", RegexOptions.IgnoreCase))
        {
            parseText = parseText.TrimEnd() + "\n\n" + Group111Block;
        }
        // The op10 Script reply is a different text from the parse input:
        // filtered + S100 line endings (see BuildScriptText).
        ScriptText = BuildScriptText(parseText);

        var list = new List<ChanDef>();
        foreach (Match block in Regex.Matches(parseText, @"\[server\](.*?)\[/server\]",
                     RegexOptions.IgnoreCase | RegexOptions.Singleline))
        {
            var lines = block.Groups[1].Value.Split('\n')
                .Select(l => l.Trim().TrimEnd('\r'))
                .Where(l => l.Length > 0).ToArray();
            if (lines.Length < 2) continue;
            if (!uint.TryParse(lines[0], NumberStyles.None, CultureInfo.InvariantCulture, out var group)) continue;
            foreach (var line in lines.Skip(1))
            {
                var tokens = Regex.Matches(line, @"`[^`]*`|\S+").Select(m => m.Value).ToArray();
                if (tokens.Length != FieldsPerChannel) continue;
                if (!uint.TryParse(tokens[0], NumberStyles.None, CultureInfo.InvariantCulture, out var id)) continue;
                if (!int.TryParse(tokens[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out var type)) continue;
                var name = tokens[1].Trim('`');
                var dungeon = tokens[3].Trim('`');
                if (name.Length == 0) continue;
                bool numbersOk = true;
                for (int j = 4; j <= 14; j++)
                {
                    if (!double.TryParse(tokens[j], NumberStyles.Float, CultureInfo.InvariantCulture, out _))
                    {
                        numbersOk = false;
                        break;
                    }
                }
                if (!numbersOk) continue;
                if (list.Any(d => d.Group == group && d.Id == id)) continue;
                list.Add(new ChanDef(group, id, type, name, dungeon));
            }
        }
        Channels = list;

        // Ports (msg 18 rule): Type 22 in (group, id) order first, then the
        // 7 special types + group 111 in (group, id) order. First = 10019,
        // then 20000, 20001, ... . 209 ports with the S100 file.
        var endpoints = new List<ChanEndpoint>();
        int next = 20000;
        bool first = true;
        int Assign(ChanDef c)
        {
            int port;
            if (first) { port = 10019; first = false; }
            else
            {
                if (next >= 49152) throw new InvalidDataException("Channel endpoint capacity exceeded");
                port = next++;
            }
            return port;
        }
        var ordered = list.OrderBy(d => d.Group).ThenBy(d => d.Id).ToArray();
        foreach (var c in ordered.Where(d => d.Type == 22))
            endpoints.Add(new ChanEndpoint(c, Assign(c)));
        foreach (var c in ordered.Where(d => SpecialTypes.Contains(d.Type) || d.Group == 111))
            endpoints.Add(new ChanEndpoint(c, Assign(c)));
        Endpoints = endpoints;

        // Directory listing: drop group 98 (内部测试) and stormpass rows.
        DirectoryEndpoints = endpoints
            .Where(e => e.Def.Group != 98 && e.Def.Dungeon != "[stormpass]")
            .ToArray();
        GroupOrder = DirectoryGroupOrder
            .Where(g => DirectoryEndpoints.Any(e => e.Def.Group == g)).ToArray();
    }

    // S100's op10 Script plaintext, byte-identical to s100-packets.log line 7
    // (30756 bytes incl. the trailing zero, GBK-encoded). Built from the .etc
    // text (which is all LF on disk):
    //  - [dungeon] blocks: every line CRLF.
    //  - [server] groups 1-9: interior lines LF; '[/server]' + blank CRLF.
    //  - [server] groups >= 99: every line CRLF.
    //  - stormpass channel rows are dropped from [server] blocks (the
    //    [dungeon] stormpass group line is kept); the whole group-98 block
    //    is replaced by a single blank line (CRLF).
    //  - appended (LF): blank line, [dungeon] evildom_war block, [server]
    //    111 block (type 54). The trailing zero byte is added by the sender.
    public static string BuildScriptText(string raw)
    {
        var lines = raw.Split('\n').Select(l => l.TrimEnd('\r')).ToList();
        while (lines.Count > 0 && lines[^1].Length == 0) lines.RemoveAt(lines.Count - 1);
        // The [server] 111 block is appended at the end (LF), not in place:
        // drop it (and one preceding blank line) from the main body.
        for (int i = 0; i + 1 < lines.Count; i++)
        {
            if (lines[i] == "[server]" && lines[i + 1] == "111")
            {
                int j = lines.IndexOf("[/server]", i);
                if (j < 0) j = lines.Count - 1;
                int from = (i > 0 && lines[i - 1].Length == 0) ? i - 1 : i;
                lines.RemoveRange(from, j - from + 1);
                break;
            }
        }
        var w = new System.Text.StringBuilder();
        void Line(string text, string ending) { w.Append(text); w.Append(ending); }
        int k = 0;
        while (k < lines.Count)
        {
            var line = lines[k];
            if (line == "[dungeon]")
            {
                int j = lines.IndexOf("[/dungeon]", k);
                if (j < 0) j = lines.Count - 1;
                for (int m = k; m <= j; m++) Line(lines[m], "\r\n");
                k = j + 1;
            }
            else if (line == "[server]")
            {
                int j = lines.IndexOf("[/server]", k);
                if (j < 0) j = lines.Count - 1;
                uint group = 0;
                if (k + 1 < lines.Count) uint.TryParse(lines[k + 1], out group);
                if (group == 98)
                {
                    Line("", "\r\n");
                }
                else
                {
                    bool allCrlf = group >= 99;
                    for (int m = k; m <= j; m++)
                    {
                        var l = lines[m];
                        if (l.Contains("[stormpass]")) continue;
                        var ending = allCrlf ? "\r\n" : (l == "[/server]" ? "\r\n" : "\n");
                        Line(l, ending);
                    }
                }
                k = j + 1;
            }
            else if (line.Length == 0)
            {
                Line("", "\r\n");
                k++;
            }
            else
            {
                Line(line, "\n");
                k++;
            }
        }
        Line("", "\n");
        Line("[dungeon]", "\n");
        Line(EvildomDungeonLine, "\n");
        Line("[/dungeon]", "\n");
        Line("[server]", "\n");
        Line("111", "\n");
        Line("1 `魔界大战` 54 `[evildom_war]` 0 0 0 0 0 0 0 0 0 0 0 `Lv.95~100`", "\n");
        Line("[/server]", "\n");
        return w.ToString();
    }

    public static ChannelTable Load(string path, FileLog log)
    {
        if (!File.Exists(path))
        {
            log.Write("channel script missing, using built-in default: " + path);
            return new ChannelTable(DefaultScript());
        }
        return new ChannelTable(File.ReadAllText(path));
    }

    public static string DefaultScript() =>
        "[server]\n1\n1 `洛兰` 2 `[elven_guard]` 10 0 0 0 0 0 0 0 0 0 0 ``\n" +
        "10 `格兰之森` 22 `[granfloris]` 5 0 0 0 0 0 0 0 0 0 0 `Lv.01~16`\n[/server]\n" +
        "[dungeon]\n`[elven_guard]` `艾尔文防线` 1 2\n[/dungeon]\n";

    // Directory plaintext: U32 group count; per group U32 group id, U32 channel count;
    // per channel Fixed("#ch.{id}",20), U32 500, U32 online, Fixed(IP,32), U32 port.
    // Groups are emitted in S100 msg 18 wire order (see DirectoryGroupOrder).
    // With online=0 this reproduces S100's msg 18 plaintext byte-identical.
    public byte[] BuildDirectoryPlain(string publicIp, Func<ChanDef, uint> online)
    {
        var w = new List<byte>();
        var groups = GroupOrder.ToArray();
        Wire.PutU32(w, (uint)groups.Length);
        foreach (var g in groups)
        {
            var chans = DirectoryEndpoints.Where(e => e.Def.Group == g).OrderBy(e => e.Def.Id).ToArray();
            Wire.PutU32(w, g);
            Wire.PutU32(w, (uint)chans.Length);
            foreach (var e in chans)
            {
                Wire.PutFixed(w, "#ch." + e.Def.Id, 20);
                Wire.PutU32(w, 500);
                Wire.PutU32(w, online(e.Def));
                // IP field is 32 bytes (64-byte entries), matching S100's
                // log byte-for-byte: the S100 client parses 64-byte entries.
                // The 48-byte variant was tried and falsified live (2026-11-24
                // 22:02: S4 client still closed after op18 with 48B).
                Wire.PutFixed(w, publicIp, 32);
                Wire.PutU32(w, (uint)e.Port);
            }
        }
        return w.ToArray();
    }
}
