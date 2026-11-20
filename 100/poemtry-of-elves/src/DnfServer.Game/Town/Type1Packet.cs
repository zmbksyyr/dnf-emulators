// op2 subtype-1 (Type1): character stats + equipment + skills.
//
// Wire layout, measured byte-for-byte from game-24 send-0015 (real
// server, test123 Lv.1 job 0, 6 starter equips, 960B body):
//   [0]=1 (subtype) [1:3]=u16 1 [3]=groupId [4]=channelId
//   [5:26]=21 zero bytes
//   [26:28]=serverId u16 [28:36]=Exp u64 [36:40]=stat89 length u32 (89)
//   [40:129]=stat89 (89B): HP u32 at [40:44], MP u32 at [44:48].
//     Base Lv.1: HP=1800, MP=1400.
//   [129]=equipment-slot WireMask (0)
//   [130]=equipment count (1B), then count x 115B equipment records:
//     [0]=slot u8, [1:5]=itemId u32 LE, [5:9]=opaque per-item u32,
//     [9]=0, [10]=opaque per-item byte, [11:45]=0, [45]=0xFF,
//     [46:49]=0, [49]=0x04, [50:57]=0, [57]=0x08, [58:70]=0,
//     [70]=0x05, [71:79]=0, [79]=0x01, [80:84]=0, [84]=0x01,
//     [85:89]=0, [89]=0x01, [90:98]=0, [98]=0x04, [99:106]=0,
//     [106]=0x05, [107:115]=0.
//   After the records: 25 zero bytes (0u, rune count, [0], u16, [0],
//   NameTagItemId u32, NameTagExpireTime u32, 0u, 0u), then 0xFF.
//   Then 2 skill pages: count byte + count x (u16 SkillId + u8 Level).
//   Then a 27B tail: 10 zeros, 0x01, 16 zeros. The 0x01's meaning is
//   unknown (possibly adventure-group level 1 for a fresh account);
//   it is reproduced verbatim from the capture.
//   For 6 equips the body is 960B and the 0xFF separator is at [846].
//   NOTE: the 0xFF at [176] is inside equipment record 0 (offset 45),
//   NOT the separator -- the earlier "0xFF off by 20B ([156] vs [176])"
//   reading compared two different fields. The real gap is the 690B
//   of equipment records (6 x 115B) that the minimal body was missing.
//
// The per-item opaque bytes ([5:9] u32 + [10] byte) are copied from
// the game-24 capture for the same starter item ids (the client only
// stores them); items not in that table get zeros.
//
// Minimal form (no appearances passed, 37.8 path): the old 190B body,
// byte-identical to before -- 0 equipment, 0 skills, 31B tail.
// That path is frozen; S4 callers always pass appearances.

namespace DnfServer.Game.Town;

public static class Type1Packet
{
    private const int EquipmentRecordLength = 115;

    // Per-item opaque bytes measured in game-24 send-0015 for the
    // starter equipment (same 6 item ids every new character gets).
    // [5:9] looks like a per-instance id/hash, [10] a per-item stat
    // byte (weapon 45, armors 33/25/27/20/20). Unknown items get 0.
    private static readonly Dictionary<uint, (uint Opaque, byte Stat)> StarterItemBytes = new()
    {
        [101010912] = (0x158F8CEC, 45),
        [10400] = (0x499EA4FD, 33),
        [14400] = (0x02CC11B2, 25),
        [12400] = (0x3F9DCAFD, 27),
        [18400] = (0x6621C7C8, 20),
        [16400] = (0x61BFDB7A, 20),
    };

    // Lv.1 job-0 skill set, measured in game-24 send-0015. Both pages
    // carry the same 14 skills, all level 1. Per-character skills
    // (SkillStore) are not wired here yet; a fresh character knows
    // exactly this set, so it is the correct default.
    private static readonly ushort[] Level1SkillIds =
    {
        5, 8, 46, 169, 190, 282, 283, 174, 179, 197, 281, 305, 501, 511,
    };

    // Build a Type1 for a character. hp/mp are the max values.
    // appearances: the character's appearance rows (avatar + equipment);
    // equipment slots 12-25 are written as 115B records. Null selects
    // the minimal 190B form (37.8 path, frozen -- do not change).
    public static byte[] Build(
        byte groupId, byte channelId, ushort serverId,
        ulong exp, uint hp, uint mp,
        IReadOnlyList<AppearanceRow>? appearances = null)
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

        if (appearances == null)
        {
            WriteMinimalBody(w);
            return ms.ToArray();
        }

        List<AppearanceRow> equipment = appearances
            .Where(a => a.Slot is >= 12 and <= 25)
            .OrderBy(a => a.Slot)
            .ToList();
        w.Write((byte)equipment.Count);
        foreach (AppearanceRow row in equipment)
            WriteEquipmentRecord(w, row.Slot, row.ItemId);

        // Post-equipment fields, all zero in the capture (0u, rune
        // count, [0], u16, [0], NameTagItemId, NameTagExpireTime,
        // 0u, 0u), then the 0xFF separator.
        w.Write(new byte[25]);
        w.Write(byte.MaxValue);    // 0xFF
        WriteSkillPage(w);
        WriteSkillPage(w);

        // 27B tail, measured: 10 zeros, 0x01, 16 zeros.
        var tail = new byte[27];
        tail[10] = 0x01;
        w.Write(tail);
        return ms.ToArray();
    }

    private static void WriteEquipmentRecord(BinaryWriter w, byte slot, uint itemId)
    {
        var rec = new byte[EquipmentRecordLength];
        rec[0] = slot;
        BitConverter.GetBytes(itemId).CopyTo(rec, 1);
        if (StarterItemBytes.TryGetValue(itemId, out var extra))
        {
            BitConverter.GetBytes(extra.Opaque).CopyTo(rec, 5);
            rec[10] = extra.Stat;
        }
        rec[45] = 0xFF;
        rec[49] = 0x04;
        rec[57] = 0x08;
        rec[70] = 0x05;
        rec[79] = 0x01;
        rec[84] = 0x01;
        rec[89] = 0x01;
        rec[98] = 0x04;
        rec[106] = 0x05;
        w.Write(rec);
    }

    private static void WriteSkillPage(BinaryWriter w)
    {
        w.Write((byte)Level1SkillIds.Length);
        foreach (ushort skillId in Level1SkillIds)
        {
            w.Write(skillId);
            w.Write((byte)1);
        }
    }

    // Old minimal body, byte-identical to the previous Build:
    // 0 equipment, 0 skills, 31B tail. The 37.8 path depends on
    // these exact bytes; the old adventureGroupLevel /
    // growthCapsuleExp parameters were always 0 in practice and
    // are now hardcoded 0 here (they were removed from the
    // signature -- no call site passed them).
    private static void WriteMinimalBody(BinaryWriter w)
    {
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
        w.Write(0u);               // adventureGroupLevel
        w.Write(0u);               // growthCapsuleExp
        w.Write(new byte[3]);
        w.Write(new byte[7]);      // HF tail
    }
}
