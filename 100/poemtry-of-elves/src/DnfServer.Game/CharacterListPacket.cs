// Op2 subtype-2 (CHARACTER LIST) body builder.
// Verified against HF.pcapng (1568B, 4 chars) and game-24 (528B, 2 chars).
//
// Header (15 bytes):
//   [0]    byte  2              subtype
//   [1:3]  u16   0              GateOrCount1
//   [3:5]  u16   17             slot limit
//   [5:7]  u16   17             Unknown16
//   [7:11] u32   character count
//   [11:13] u16  0
//   [13:15] u16  character count (again)
// Per character:
//   slotIndex u16
//   name: u32 length + GBK bytes
//   7 bytes: 0, 0, job, growType, level, 0, 0
//   appearance count byte
//   appearance rows (25 bytes each; 29 with colors):
//     slot byte, itemId u32, lenfield u32 (4 if colors else 0),
//     [color1 u16 + color2 u16] (only when lenfield=4),
//     enhancementState byte, 0, 0, clearAvatarId u32, 0u, 0u, byte 0
//   63 zero bytes
// Footer (23 bytes): 01 00 + count u16 + 00 + 01 00 + 16 zero bytes.
// The 2nd and later characters are preceded by a 5-byte record header:
//   01 00 <slot> 00 00.

using System.Text;

namespace DnfServer.Game;

public sealed record AppearanceRow(byte Slot, uint ItemId, ushort Color1, ushort Color2, byte State, uint LinkItemId);

public static class CharacterListPacket
{
    public static byte[] Build(IReadOnlyList<Character> characters, IReadOnlyDictionary<int, IReadOnlyList<AppearanceRow>> appearances)
    {
        using var ms = new MemoryStream();
        using var w = new BinaryWriter(ms, Encoding.UTF8, leaveOpen: true);
        w.Write((byte)2);
        w.Write((ushort)0);
        w.Write((ushort)17);
        w.Write((ushort)17);
        w.Write((uint)characters.Count);
        w.Write((ushort)0);
        w.Write((ushort)characters.Count);

        for (int i = 0; i < characters.Count; i++)
        {
            Character c = characters[i];
            if (i > 0)
            {
                // 5-byte record header for the 2nd and later characters.
                w.Write((byte)1);
                w.Write((byte)0);
                w.Write((byte)c.Slot);
                w.Write((byte)0);
                w.Write((byte)0);
            }
            w.Write((ushort)c.Slot);
            byte[] nameBytes = Encoding.GetEncoding("GBK").GetBytes(c.Name);
            w.Write((uint)nameBytes.Length);
            w.Write(nameBytes);
            w.Write((byte)0);
            w.Write((byte)0);
            w.Write(c.Job);
            w.Write(c.GrowType);
            w.Write(c.Level);
            w.Write((byte)0);
            w.Write((byte)0);

            IReadOnlyList<AppearanceRow> rows = appearances.TryGetValue(c.Id, out IReadOnlyList<AppearanceRow>? found)
                ? found
                : Array.Empty<AppearanceRow>();
            w.Write((byte)rows.Count);
            foreach (AppearanceRow row in rows)
                WriteAppearanceRow(w, row);
            w.Write(new byte[63]);
        }

        w.Write((byte)1);
        w.Write((byte)0);
        w.Write((ushort)characters.Count);
        w.Write((byte)0);
        w.Write((byte)1);
        w.Write((byte)0);
        w.Write(new byte[16]);
        return ms.ToArray();
    }

    private static void WriteAppearanceRow(BinaryWriter w, AppearanceRow row)
    {
        bool hasColors = row.Color1 != 0 || row.Color2 != 0;
        w.Write(row.Slot);
        w.Write(row.ItemId);
        w.Write(hasColors ? 4u : 0u);
        if (hasColors)
        {
            w.Write(row.Color1);
            w.Write(row.Color2);
        }
        w.Write(row.State);
        w.Write((byte)0);
        w.Write((byte)0);
        w.Write(row.LinkItemId);
        w.Write(0u);
        w.Write(0u);
        w.Write((byte)0);
    }
}
