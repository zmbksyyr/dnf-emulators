// Client38 USERINFO subtype0. Native dispatcher RVA3363330; row reader RVA336a3a0.
// Header: subtype, u16 count, group/channel, 140 fixed bytes, u16 entity ID,
// then [u32 name length][GBK character name] (client reads it only when
// 0 < len < 31, RVA336a3a0 -> 0x4954440), then job, grow type, level and
// appearance fields. Same layout as 37.8 WriteDstr(name).
using System.Text;

namespace DnfServer.Game.Town;

public static class SelfProfilePacket
{
    public static byte[] Build(
        byte groupId, byte channelId, ushort serverId,
        string characterName, byte job, byte growType, byte level,
        string adventureNickname,
        IReadOnlyList<AppearanceRow> appearances)
    {
        var gbk = Encoding.GetEncoding("GBK");

        byte[] nickBytes = gbk.GetBytes(adventureNickname);

        using var ms = new MemoryStream();
        using var w = new BinaryWriter(ms);
        w.Write((byte)0);          // subtype 0
        w.Write((ushort)1);
        w.Write(groupId);
        w.Write(channelId);

        // 140-byte wire fields.
        var fields = new byte[140];
        fields[0] = 0xFF;
        fields[11] = 0xFF;
        fields[12] = 0xFF;
        fields[13] = 2;
        int nickLen = Math.Min(nickBytes.Length, 140 - 50);
        Array.Copy(nickBytes, 0, fields, 50, nickLen);
        fields[89] = 0xFF;
        fields[94] = 0xFF;
        fields[95] = 0xFF;
        fields[96] = 0xFF;
        fields[132] = 0xFF;        // ride beast key: none
        w.Write(fields);

        w.Write(serverId);

        // Character name: [u32 GBK length][GBK bytes]. The client reads this
        // right after the entity ID (RVA336a3a0) and only then job/grow/level.
        // Without it the client reads job/grow/level as the name length and
        // everything after shifts by 4 bytes (level reads as 0), so the town
        // never finishes loading and op37 is never sent.
        byte[] nameBytes = gbk.GetBytes(characterName ?? "");
        int nameLen = Math.Min(nameBytes.Length, 30);
        w.Write((uint)nameLen);
        w.Write(nameBytes, 0, nameLen);

        w.Write(job);
        w.Write(growType);
        w.Write(level);
        w.Write((byte)0);
        w.Write((byte)0);

        // Appearances: avatar/special slots only, never equipment 12-25.
        var visible = appearances.Where(a => a.Slot < 12 || a.Slot > 25).ToList();
        w.Write((byte)visible.Count);
        foreach (var a in visible)
        {
            w.Write(a.Slot);
            w.Write(a.ItemId);
            bool colored = a.Color1 != 0 || a.Color2 != 0;
            w.Write(colored ? 4u : 0u);
            if (colored)
            {
                w.Write(a.Color1);
                w.Write(a.Color2);
            }
            w.Write(a.State);
            w.Write((byte)0);
            w.Write((byte)0);
            w.Write(a.LinkItemId);
            w.Write(0u);
            w.Write(0u);
            w.Write((byte)0);
        }

        // Tail: 140B fixed structure for a fresh character.
        var tail = new byte[140];
        tail[94] = 1;
        tail[102] = 1;
        tail[108] = 0xFF;
        w.Write(tail);
        return ms.ToArray();
    }
}


