// Quest wire formats, measured from captures (see Quest.cs header).
//
// S2C op21 ACCEPTABLE_QUEST_LIST body:
//   [u32 protobufLen][protobuf]
//   protobuf: field 2 varint = character level
//             field 4 (length-delimited, packed varints) = acceptable quest ids
//   Proven by two samples: game-24 send-0071 (Lv.1, 8 ids 3105-3112,
//   body 24B) and HF.pcapng S2C frame #76 (Lv.100, 169 ids, body 376B).
//   Field 2 = level is inferred from exactly two samples (1 and 100)
//   -- it matches the character level in both; treat as strong but
//   not absolute until a mid-level character is captured.
//
// C2S op31 ACCEPT_QUEST body (4B): [u16 31][u16 questId LE]
//   One sample: game-24 recv-0042, questId 3145. The leading u16 echoes
//   the opcode (or is a subtype); the quest id is at [2:4].
//
// C2S op34 FINISH_QUEST / op32 GIVEUP_QUEST: NOT in any capture
// (neither game-24 nor HF shows the client finishing or giving up a
// quest). Assumed the same 4B shape [u16 opcode][u16 questId] by
// analogy with op31 -- INFERRED, unproven; a real client test must
// confirm it. If the real client sends a different shape, the parse
// fails closed (log + no reply) and the capture settles it.
//
// C2S op33 SET_QUEST_TRIGGER: body unknown (not in any capture).
// Log-only, no reply, no parse.

using DnfServer.Protocol;

namespace DnfServer.Game.Quests;

public static class QuestPackets
{
    // S2C op21 acceptable quest list for one character.
    public static byte[] AcceptableQuestList(byte level, IReadOnlyList<int> questIds)
    {
        var pb = new List<byte>();
        WriteVarint(pb, (2 << 3) | 0); // field 2, varint: level
        WriteVarint(pb, level);
        var packed = new List<byte>();
        foreach (int id in questIds)
            WriteVarint(packed, (uint)id);
        WriteVarint(pb, (4 << 3) | 2); // field 4, length-delimited: packed ids
        WriteVarint(pb, (uint)packed.Count);
        pb.AddRange(packed);

        var w = new PacketWriter();
        w.U32((uint)pb.Count);
        w.Bytes(pb.ToArray());
        return w.ToArray();
    }

    // Parse a 4B quest action body [u16 opcode][u16 questId LE].
    // Returns false (and questId 0) when the body is too short or the
    // leading u16 does not match the expected opcode -- fail closed.
    public static bool TryParseQuestAction(byte[] body, ushort expectedOpcode, out ushort questId)
    {
        questId = 0;
        if (body.Length < 4)
            return false;
        if (BitConverter.ToUInt16(body, 0) != expectedOpcode)
            return false;
        questId = BitConverter.ToUInt16(body, 2);
        return true;
    }

    // Decode an op21 body back into (level, quest ids) -- used by tests
    // and by any future server-side re-read of the list.
    public static (byte Level, List<int> QuestIds) ParseAcceptableQuestList(byte[] body)
    {
        if (body.Length < 4)
            throw new InvalidDataException("op21 body too short.");
        uint len = BitConverter.ToUInt32(body, 0);
        if (len != body.Length - 4)
            throw new InvalidDataException($"op21 protobuf length {len} != body {body.Length - 4}.");
        byte level = 0;
        var ids = new List<int>();
        int i = 4;
        while (i < body.Length)
        {
            uint tag = ReadVarint(body, ref i);
            int field = (int)(tag >> 3);
            int wt = (int)(tag & 7);
            if (field == 2 && wt == 0)
            {
                level = (byte)ReadVarint(body, ref i);
            }
            else if (field == 4 && wt == 2)
            {
                uint packedLen = ReadVarint(body, ref i);
                int end = i + (int)packedLen;
                while (i < end)
                    ids.Add((int)ReadVarint(body, ref i));
            }
            else
            {
                throw new InvalidDataException($"op21 unexpected protobuf field {field} wt {wt}.");
            }
        }
        return (level, ids);
    }

    private static void WriteVarint(List<byte> buf, uint value)
    {
        do
        {
            byte b = (byte)(value & 0x7F);
            value >>= 7;
            if (value != 0)
                b |= 0x80;
            buf.Add(b);
        }
        while (value != 0);
    }

    private static uint ReadVarint(byte[] buf, ref int i)
    {
        uint result = 0;
        int shift = 0;
        while (true)
        {
            if (i >= buf.Length)
                throw new InvalidDataException("op21 truncated varint.");
            byte b = buf[i++];
            result |= (uint)(b & 0x7F) << shift;
            if ((b & 0x80) == 0)
                break;
            shift += 7;
            if (shift > 28)
                throw new InvalidDataException("op21 varint too long.");
        }
        return result;
    }
}
