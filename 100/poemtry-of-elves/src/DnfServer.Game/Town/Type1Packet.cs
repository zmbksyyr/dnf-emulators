// op2 subtype-1 (Type1): character stats + equipment + skills.
// Wire-verified against game-24 send-0015 (real 37.8 client, test123 Lv.1):
//   [0]=1 (subtype) [1:3]=u16 1 [3]=groupId [4]=channelId
//   [5:26]=21 zero bytes (u16 0 + u32 0 + u64 0 + 7 bytes)
//   [26:28]=serverId u16 [28:36]=Exp u64 [36:40]=stat89 length u32 (89)
//   [40:129]=stat89 (89B): HP u32 at [40:44], MP u32 at [44:48].
//     Base Lv.1: HP=1800, MP=1400 (game-24, no premium).
//   Then: equipment-slot WireMask (1B), equipment buffer, u16 0, byte 0,
//   NameTagItemId u32, NameTagExpireTime u32, 0u, 0u, 0xFF,
//   exactly 2 skill pages (count byte + u16 SkillId + u8 Level each),
//   creature Level u32, 5 zero bytes, 0u, adventureGroupLevel u32,
//   growthCapsuleExp u32, 3 zero bytes, 7 zero bytes (HF tail).
// Minimal form: no equipment, no skills. The client reads counts, so
// zero counts parse cleanly. Equipment rendering in town comes from
// subtype-0 (appearance), not from this buffer.

namespace DnfServer.Game.Town;

public static class Type1Packet
{
    // Build a minimal Type1 for a character. hp/mp are the max values.
    public static byte[] Build(
        byte groupId, byte channelId, ushort serverId,
        ulong exp, uint hp, uint mp,
        uint adventureGroupLevel = 0, uint growthCapsuleExp = 0)
    {
        using var ms = new MemoryStream();
        using var w = new BinaryWriter(ms);
        w.Write((byte)1);          // subtype 1
        w.Write((ushort)1);
        w.Write(groupId);
        w.Write(channelId);
        w.Write(new byte[21]);     // zero fields
        w.Write(serverId);
        w.Write(exp);
        w.Write(89u);              // stat89 length
        var stat89 = new byte[89];
        BitConverter.GetBytes(hp).CopyTo(stat89, 0);
        BitConverter.GetBytes(mp).CopyTo(stat89, 4);
        w.Write(stat89);
        w.Write((byte)0);          // equipment-slot WireMask (none)
        // Equipment buffer, empty: count 0, 0u, rune count 0, odd list [0].
        w.Write((byte)0);
        w.Write(0u);
        w.Write((byte)0);
        w.Write((byte)0);
        w.Write((ushort)0);
        w.Write((byte)0);
        w.Write(0u);               // NameTagItemId
        w.Write(0u);               // NameTagExpireTime
        w.Write(0u);
        w.Write(0u);
        w.Write(byte.MaxValue);    // 0xFF
        w.Write((byte)0);          // skill page 1: 0 skills
        w.Write((byte)0);          // skill page 2: 0 skills
        w.Write(0u);               // creature Level
        w.Write(new byte[5]);
        w.Write(0u);
        w.Write(adventureGroupLevel);
        w.Write(growthCapsuleExp);
        w.Write(new byte[3]);
        w.Write(new byte[7]);      // HF tail
        return ms.ToArray();
    }
}
