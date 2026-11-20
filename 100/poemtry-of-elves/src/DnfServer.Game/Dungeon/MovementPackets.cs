// Room movement + state sync, measured from game-19-10.
//
// CORRECTION to the earlier assumption (also stated in Opcodes.cs and
// RoomInteractionPackets.cs): C2S op1930 does NOT get an S2C op38
// reply. The capture proves it three ways:
//   * Session 9fea80c7 (the long dungeon/town session): 17 C2S
//     op1930 -> 0 S2C op38. What follows each op1930 is an unrelated
//     server notification (op13/op1363/op1734/op36/op2055/op1800/
//     op120/op1715/op9/op19/op2...), i.e. the server's normal stream,
//     not a reply.
//   * The only two S2C op38 in the whole capture (4473b9b6 seq100,
//     84c676a7 seq93) come ~5 frames after a room-2 StartMap, not
//     after any op1930 (the last op1930 in 4473b9b6 was seq61, town).
//   * S4 CSV settles the names: cmd 38 = USE_SKILL, noti 38 =
//     DIE_MONSTER. S2C op38 is a monster-death notice, not a movement
//     echo; C2S op38 is the client using a skill.
// So op1930 is fire-and-forget client state sync: the client moves
// locally and tells the server its state; the server logs it and
// sends nothing back.
//
// What op1930 actually is (24 samples, 96-212B, all multiples of 4):
//   22-byte fixed prefix + high-entropy blob. Prefix, 100% consistent:
//     [0:4]  u32 = body length - 4
//     [4]    00
//     [5]    (body length - 4) low byte
//     [6]    00
//     [7]    0x12 = 18 (constant)
//     [8:10] 00 00
//     [10:12] u16 = body length - 9
//     [12:14] u16 = 0x10 = 16 (bytes 10 00)
//     [14:16] u16, varying, high entropy
//     [16:18] u16, varying, high entropy
//     [18:20] 00 00
//     [20]   00 (constant)
//     [21]   small value 1..18 (distribution over 24 samples:
//            1x4, 2x2, 3x2, 4x1, 5x1, 6x1, 7x4, 8x2, 10x2, 12x1,
//            13x2, 14x1, 18x1) -- meaning unknown
//     [22:]  high-entropy blob (opaque: looks encrypted/compressed).
//   No town coordinates (1677/222) appear anywhere in any body, and
//   the [14:18] u16s do not match any position. The position is NOT
//   decodable from op1930, so no session position is updated from it.
//   The parser below only validates the prefix and logs it.
//
// C2S op36 = SET_USER_AREA (S4 CSV cmd 36), 21B, one sample
// (9fea80c7 seq47, town phase):
//   01 00 00 00 01 cd 00 7c 01 05 02 00 00 00 01 00 00 00 00 00 00
//   No S2C reply follows it (next frame is the periodic op1018).
//   Fields are unconfirmed with a single sample ([5:7]=205 and
//   [7:9]=380 are candidate coordinates, but that is a guess --
//   NOT parsed as position). Log only.
// S2C op36 = FATIGUE (S4 CSV noti 36), two forms:
//   16B type 0: 00 00 <fatigue u16> 00... -- fatigue 156 (full) in
//   all 3 samples (4473b9b6 seq73, 84c676a7 seq67, 9fea80c7 seq82).
//   8B type 1: 01 00 00 00 00 00 00 00 (9fea80c7 seq107) -- subtype
//   unknown. Trigger unknown (town phase, roughly periodic); the
//   builder exists, but it is NOT wired into any flow yet.
// C2S op38 = USE_SKILL (S4 CSV cmd 38), 15B, 5 samples:
//   [0]=00, [1:3]=skill id u16 (25/4/11/25/14), [3:5]=u16,
//   [5:9]=u32, [9]=01, [10]=00, [11:15]=u32. No S2C reply follows
//   (next frames are op342/op344/op1546...). Log only.
// S2C op38 = DIE_MONSTER (S4 CSV noti 38), 172B, type 0, 2 samples
// (4473b9b6 seq100, 84c676a7 seq93). Only 6 bytes differ:
//   [0] 09 vs 07, [14:18] 9a44605a vs 83cd9c03, [163] 04 vs 02.
//   Fixed: [2]=01, [4]=01, [10]=01, [11:14]=68 dc 17, [101]=ff,
//   [161]=ff, [162]=ff, [167]=ff. [0] and [163] read like counts
//   (9 kills/4 drops vs 7 kills/2 drops -- guess, unproven); [14:18]
//   is unknown. The builder takes them as parameters. NOT wired to
//   a trigger yet: there is no combat, so no monster can die yet.

using DnfServer.Protocol;

namespace DnfServer.Game.Dungeon;

public static class MovementPackets
{
    // Parsed op1930 fixed prefix. The blob after offset 22 is opaque.
    public readonly record struct State1930Header(
        int BodyLength,
        uint LengthField,      // [0:4], should equal BodyLength - 4
        ushort InnerLength,    // [10:12], should equal BodyLength - 9
        ushort Opaque1416,     // [14:16], varying
        ushort Opaque1618,     // [16:18], varying
        byte Field21,          // [21], small value 1..18
        bool IsWellFormed);    // length fields + constants all match

    // Parse the 22-byte op1930 fixed prefix. Lenient by design: returns
    // false only when the body is too short to hold a header; a
    // malformed header still yields a header with IsWellFormed=false
    // (the server must never drop the connection over this packet).
    public static bool TryParseState1930(byte[] body, out State1930Header header)
    {
        header = default;
        if (body.Length < 22)
            return false;
        uint lengthField = BitConverter.ToUInt32(body, 0);
        ushort innerLength = BitConverter.ToUInt16(body, 10);
        bool wellFormed = lengthField == (uint)(body.Length - 4)
            && body[7] == 0x12
            && innerLength == (ushort)(body.Length - 9)
            && body[12] == 0x10 && body[13] == 0x00
            && body[20] == 0x00;
        header = new State1930Header(
            BodyLength: body.Length,
            LengthField: lengthField,
            InnerLength: innerLength,
            Opaque1416: BitConverter.ToUInt16(body, 14),
            Opaque1618: BitConverter.ToUInt16(body, 16),
            Field21: body[21],
            IsWellFormed: wellFormed);
        return true;
    }

    // C2S op38 USE_SKILL (15B): skill id is the u16 at [1:3].
    public static bool TryParseUseSkill(byte[] body, out ushort skillId)
    {
        skillId = 0;
        if (body.Length < 3)
            return false;
        skillId = BitConverter.ToUInt16(body, 1);
        return true;
    }

    // S2C op38 DIE_MONSTER, type 0, 172B. Template from game-19-10
    // (4473b9b6 seq100 / 84c676a7 seq93); only the documented bytes
    // vary between the two samples. field1418 defaults to 0 -- its
    // meaning is unknown, pass the real value when combat knows it.
    public static byte[] DieMonster(byte firstByte = 9, uint field1418 = 0, byte tailCount = 4)
    {
        var body = new byte[172];
        body[0] = firstByte;
        body[2] = 1;
        body[4] = 1;
        body[10] = 1;
        body[11] = 0x68;
        body[12] = 0xdc;
        body[13] = 0x17;
        BitConverter.GetBytes(field1418).CopyTo(body, 14);
        body[101] = 0xff;
        body[161] = 0xff;
        body[162] = 0xff;
        body[163] = tailCount;
        body[167] = 0xff;
        return body;
    }

    // S2C op36 FATIGUE, type 0, 16B: [2:4] = current fatigue u16
    // (156 = full, the value in all 3 captured samples).
    public static byte[] Fatigue(ushort fatigue = 156)
    {
        var body = new byte[16];
        BitConverter.GetBytes(fatigue).CopyTo(body, 2);
        return body;
    }

    // S2C op36 FATIGUE short form, type 1, 8B: [0]=01, rest zeros
    // (9fea80c7 seq107). Subtype meaning unknown.
    public static byte[] FatigueShort()
    {
        var body = new byte[8];
        body[0] = 1;
        return body;
    }
}
