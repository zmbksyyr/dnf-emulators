// Channel list (msg 18 plaintext) and channel script (msg 10 plaintext).
// List layout PROVEN by decrypting the old server's working channel packet
// (91 sessions, all byte-identical): 12-byte header [u32 1][u32 0][u32 count],
// then 48 bytes per channel: name[20] | maxUser u32 | 0 u32 | ip[16] | port u32.
// 20 channels in this exact order; MaxUserNum 500; port = 10000+id except 111 -> 11011.

using System.Text;

namespace DnfServer.Protocol;

public sealed record ChannelEntry(int Id, int Port, string Name, int MaxUsers = 500);

public static class ChannelCatalog
{
    // Look up a channel by its game port.
    public static ChannelEntry ByPort(int port)
    {
        ChannelEntry? channel = Channels.FirstOrDefault(c => c.Port == port);
        return channel ?? new ChannelEntry(0, port, "ch.0");
    }

    // The 20 proven channels, in the exact order the client expects.
    public static readonly ChannelEntry[] Channels =
    {
        new(11, 10011, "ch.11"),
        new(15, 10015, "ch.15"),
        new(20, 10020, "ch.20"),
        new(23, 10023, "ch.23"),
        new(24, 10024, "ch.24"),
        new(56, 10056, "ch.56"),
        new(6, 10006, "ch.6"),
        new(69, 10069, "ch.69"),
        new(115, 10115, "ch.115"),
        new(50, 10050, "ch.50"),
        new(63, 10063, "ch.63"),
        new(67, 10067, "ch.67"),
        new(54, 10054, "ch.54"),
        new(76, 10076, "ch.76"),
        new(39, 10039, "ch.39"),
        new(111, 11011, "ch.111"),
        new(53, 10053, "ch.53"),
        new(45, 10045, "ch.45"),
        new(78, 10078, "ch.78"),
        new(74, 10074, "ch.74"),
    };

    // msg 18 plaintext: 12-byte header + 48B per channel.
    public static byte[] BuildChannelList(string gameIp, IReadOnlyList<ChannelEntry>? channels = null)
    {
        var list = channels ?? Channels;
        var w = new PacketWriter();
        w.U32(1);
        w.U32(0);
        w.U32((uint)list.Count);
        foreach (ChannelEntry ch in list)
        {
            WriteFixed(w, ch.Name, 20, Encoding.GetEncoding("GBK"));
            w.U32((uint)ch.MaxUsers);
            w.U32(0);
            WriteFixed(w, gameIp, 16, Encoding.ASCII);
            w.U32((uint)ch.Port);
        }
        return w.ToArray();
    }

    // msg 10 plaintext: channel_info text, one line per channel.
    // Format: [server]\n0\n<id> `<name>` <type> `<tag>` <11 numbers> ``\n...\n[/server]\n
    public static byte[] BuildChannelScript(IReadOnlyList<ChannelEntry>? channels = null)
    {
        var list = channels ?? Channels;
        var sb = new StringBuilder();
        sb.Append("[server]\n0\n");
        foreach (ChannelEntry ch in list)
        {
            sb.Append(ch.Id);
            sb.Append(" `");
            sb.Append(ch.Name);
            sb.Append("` 22 `[none]` 0 0 0 0 0 0 100 0 0 0 0 ``\n");
        }
        sb.Append("[/server]\n");
        return Encoding.ASCII.GetBytes(sb.ToString());
    }

    private static void WriteFixed(PacketWriter w, string value, int size, Encoding encoding)
    {
        byte[] raw = encoding.GetBytes(value);
        int n = Math.Min(raw.Length, size);
        w.Bytes(raw.AsSpan(0, n));
        w.Zeros(size - n);
    }
}
