namespace FreshRoot;

// Packet bodies for M1-M4. Items 1-4 below are BYTE-IDENTICAL to the S100 log
// (~/workspace/probe/s100-packets.log) for the logged cases; the rest keep the
// project's own documented layout and are NOT claimed byte-identical.
//   Roster (noti 2, S100 request=33, 186B for 1 char "test" Lv1 job 0):
//     U8 2, U8 count, U8 5, U16 cap 32, U16 cap 32, U16 count, U32 0, U16 count;
//     per char: U16 index, Str32-GBK name, Z(2), U8 job, U8 grow 0, U8 level,
//     Z(2), U8 3 + 3 equip rows (slot 12/id 101030782, slot 14/id 10400,
//     slot 16/id 12400, each U8 slot, U32 id, U32 colorLen 0, U8 0, Z(2),
//     U32 0, U32 0, U32 0, U8 0), then U32 0, Z(4), U64 0, U32 0, U32 0,
//     U8 0, U32 0, U32 0, U8 0, U8 0, U8 0, U8 sceneFlags 4, Z(17), U8 0,
//     Z(4), U32 0, U16 aura 1, U8 favorite 0, Z(2); trailer U8 1, U8 0,
//     U32 0, U32 0. Equip rows / sceneFlags / aura are the observed
//     fresh-character values from the log; FreshRoot has no equipment
//     model yet, so every char currently gets these same rows.
//   SkillInfo (noti 19): S100 73B protobuf, see SkillInfo().
//   DungeonInfo (noti 28): S100 38B, see DungeonInfo().
//   StartMap (noti 29): S100 89B, see StartMap().
//   FINISH_LOADING (noti 37): S100 class-0 91B body, see FinishLoadingBody().
//   QuestList (noti 21): S100 16B protobuf (log request=127).
//   AcceptQuestAck (class 1 op31): S100 8B. QuestNoti561: S100 10B.
//   QuestSnapshot342: exact 55B compressed log bytes (S100LogBytes).
//   ItemList (noti 13): S100 log pieces (log request=121), see S100LogBytes.
//   UserArea (noti 23): S100 13B (log request=121).
//   AreaUsers (noti 24): S100 16B self-user template (log request=121).
//   DungeonList (noti 27): U32 count; per dungeon U32 dungeonId, Str name. (not byte-verified)
//   PartyInfo (noti 9): U32 partyId, U32 memberCount; per member Str account, U32 charId. (not byte-verified)
//   Ack (class 1, same opcode): [0x01] + optional payload. Fail: [0x00, code, 0x00].
public static class Packets
{
    static Packets() => System.Text.Encoding.RegisterProvider(System.Text.CodePagesEncodingProvider.Instance);

    private static void PutU8(List<byte> b, byte v) => b.Add(v);
    private static void PutU64(List<byte> b, ulong v) { for (int i = 0; i < 8; i++) b.Add((byte)(v >> (8 * i))); }
    private static void PutZ(List<byte> b, int n) { for (int i = 0; i < n; i++) b.Add(0); }
    // S100 Str: U32 byte-length + GBK (code page 54936) bytes.
    private static void PutStr32Gbk(List<byte> b, string s)
    {
        var bytes = System.Text.Encoding.GetEncoding(54936).GetBytes(s ?? "");
        Wire.PutU32(b, (uint)bytes.Length);
        b.AddRange(bytes);
    }

    public static byte[] Ack(params byte[] payload)
    {
        var b = new List<byte> { 1 };
        b.AddRange(payload);
        return b.ToArray();
    }
    public static byte[] AckU32(uint v) { var b = new List<byte> { 1 }; Wire.PutU32(b, v); return b.ToArray(); }
    public static byte[] Fail(byte code) => new byte[] { 0, code, 0 };

    // S2C LOGIN 54-byte body (protocol fact): 01 01 01, type 22, 01,
    // U32 peerIdentity, Str(ip) as U32 len + ASCII, U32 port, U32 0,
    // 2 zero bytes, 01 01, 20 zero bytes.
    public static byte[] LoginBody(int peerId, string ip, int port)
    {
        var b = new List<byte> { 1, 1, 1, 22, 1 };
        Wire.PutU32(b, (uint)peerId);
        var ipBytes = System.Text.Encoding.ASCII.GetBytes(ip);
        Wire.PutU32(b, (uint)ipBytes.Length);
        b.AddRange(ipBytes);
        Wire.PutU32(b, (uint)port);
        Wire.PutU32(b, 0);
        b.Add(0); b.Add(0);
        b.Add(1); b.Add(1);
        for (int i = 0; i < 20; i++) b.Add(0);
        return b.ToArray();
    }

    public static byte[] Roster(IReadOnlyList<CharRow> chars)
    {
        var b = new List<byte>();
        PutU8(b, 2);
        PutU8(b, (byte)chars.Count);
        PutU8(b, 5);
        Wire.PutU16(b, 32);
        Wire.PutU16(b, 32);
        Wire.PutU16(b, (ushort)chars.Count);
        Wire.PutU32(b, 0);
        Wire.PutU16(b, (ushort)chars.Count);
        for (int i = 0; i < chars.Count; i++)
        {
            var c = chars[i];
            Wire.PutU16(b, (ushort)i);
            PutStr32Gbk(b, c.Name);
            PutZ(b, 2);
            PutU8(b, (byte)c.Job);
            PutU8(b, 0); // grow_type
            PutU8(b, (byte)c.Level);
            PutZ(b, 2);
            // Equipment summary: observed fresh-character rows from the S100 log.
            PutU8(b, 3);
            foreach (var (slot, id) in FreshEquipRows)
            {
                PutU8(b, slot);
                Wire.PutU32(b, id);
                Wire.PutU32(b, 0); // color blob length
                PutU8(b, 0); // summary packed
                PutZ(b, 2);
                Wire.PutU32(b, 0); // linked id
                Wire.PutU32(b, 0); // random avatar selected
                Wire.PutU32(b, 0);
                PutU8(b, 0);
            }
            Wire.PutU32(b, 0);
            PutZ(b, 4);
            PutU64(b, 0);
            Wire.PutU32(b, 0);
            Wire.PutU32(b, 0);
            PutU8(b, 0);
            Wire.PutU32(b, 0);
            Wire.PutU32(b, 0);
            PutU8(b, 0);
            PutU8(b, 0);
            PutU8(b, 0);
            PutU8(b, 4); // scene flags (observed)
            PutZ(b, 17);
            PutU8(b, 0); // exile unlocked
            PutZ(b, 4);
            Wire.PutU32(b, 0);
            Wire.PutU16(b, 1); // aura visible
            PutU8(b, 0); // roster favorite slot
            PutZ(b, 2);
        }
        PutU8(b, 1);
        PutU8(b, 0);
        Wire.PutU32(b, 0);
        Wire.PutU32(b, 0);
        return b.ToArray();
    }

    // Fresh-character equipment rows observed in the S100 roster log
    // (request=33): (actorSlot, itemId).
    private static readonly (byte Slot, uint Id)[] FreshEquipRows =
        { (12, 101030782u), (14, 10400u), (16, 12400u) };

    public static readonly (ushort Slot, uint Skill, ushort Level)[] DefaultSkills =
        { (0, 5, 1), (1, 46, 1), (2, 169, 1), (6, 190, 1), (102, 174, 1), (103, 179, 7), (104, 511, 1) };

    // S100 SKILLINFO, 73B protobuf (log request=79 and 100, identical):
    //   U32 69, then protobuf: field1 varint 19, field2 len-delimited 65B:
    //   sub field1 varint 0, sub field2 varint 0, then repeated sub field3
    //   skill entries: field1 varint slot, field2 varint skillId,
    //   field3 varint level. The two leading 0 varints are the observed
    //   values for a fresh character.
    private static void PutVarint(List<byte> b, uint v)
    {
        do { byte x = (byte)(v & 0x7F); v >>= 7; if (v != 0) x |= 0x80; b.Add(x); } while (v != 0);
    }

    public static byte[] SkillInfo()
    {
        var inner = new List<byte>();
        inner.Add(0x08); PutVarint(inner, 0); // field1 varint 0 (observed)
        inner.Add(0x10); PutVarint(inner, 0); // field2 varint 0 (observed)
        foreach (var (slot, skill, level) in DefaultSkills)
        {
            var entry = new List<byte>();
            entry.Add(0x08); PutVarint(entry, slot);  // field1 slot
            entry.Add(0x10); PutVarint(entry, skill); // field2 skillId
            entry.Add(0x18); PutVarint(entry, level); // field3 level
            // wrap as field3 (tag 0x1A) of the inner message
            inner.Add(0x1A);
            PutVarint(inner, (uint)entry.Count);
            inner.AddRange(entry);
        }
        // wrap inner as field2 (tag 0x12) of the outer message, field1 = 19
        var outer = new List<byte>();
        outer.Add(0x08); PutVarint(outer, 19);
        outer.Add(0x12); PutVarint(outer, (uint)inner.Count);
        outer.AddRange(inner);
        var b = new List<byte>();
        Wire.PutU32(b, (uint)outer.Count);
        b.AddRange(outer);
        return b.ToArray();
    }

    // Town variant of SkillInfo (noti 19), 73B. S100's TOWN op19 differs
    // from its DUNGEON op19 in exactly two bytes: [9]=0x1E (inner field 1;
    // dungeon: 0x00) and [54]=0x02 (skill 174's level byte; dungeon: 0x01).
    // [9]'s meaning is unconfirmed (possibly SP-related); the values are
    // copied from the S100 log, not derived. Offsets are stable because
    // DefaultSkills is fixed (verified: built bytes have [9]=0, [54]=1).
    public static byte[] SkillInfoTown()
    {
        var b = SkillInfo();
        b[9] = 0x1E;
        b[54] = 0x02;
        return b;
    }

    // S100 EXP (noti 37), 91B (log: after each C2S op39 kill, requests 62-64):
    //   U8 level, U64 totalExp, U32 0, U16 sp, U16 sp, U16 tp, U16 tp,
    //   Z(13), U32 growthContractExp 0, Z(21), U32 honorLevel 0,
    //   U64 honorExp 0, Z(20). Log counters: 46, 92, 138 (46 per kill,
    //   cumulative); rest all zero for a fresh Lv1 character.
    // NOTE: noti 37 is EXP, not FINISH_LOADING (that is noti 30 in S2C).
    public static byte[] ExpBody(byte level, ulong totalExp)
    {
        var b = new List<byte>();
        PutU8(b, level);
        PutU64(b, totalExp);
        Wire.PutU32(b, 0);
        Wire.PutU16(b, 0); // sp
        Wire.PutU16(b, 0); // sp
        Wire.PutU16(b, 0); // tp
        Wire.PutU16(b, 0); // tp
        PutZ(b, 13);
        Wire.PutU32(b, 0); // growth contract exp
        PutZ(b, 21);
        Wire.PutU32(b, 0); // honor level
        PutU64(b, 0); // honor exp
        PutZ(b, 20);
        return b.ToArray();
    }

    // S100 quest flow (log request=127, accept 3145):
    //   S2C op31 ack class 1, 8B: 01, U16 questId, 01, Z(4).
    //   S2C op561, 10B: 01, Z(3), U16 questId, 01, Z(3).
    //   S2C op342: 55B compressed snapshot, see S100LogBytes (decompressed
    //     30004B: bytes [0]=0x30 [1]=0x75, rest zero).
    //   S2C op21, 16B protobuf for ids [3145, 9758]:
    //     U32 len 12, 08 15 (field1=21), 10 count, 18 count,
    //     per id: 20 varint(id). Counters equal the accepted count here.
    public static byte[] AcceptQuestAck(uint questId)
    {
        var b = new List<byte> { 1 };
        Wire.PutU16(b, (ushort)questId);
        b.Add(1);
        PutZ(b, 4);
        return b.ToArray();
    }

    public static byte[] QuestNoti561(uint questId)
    {
        var b = new List<byte> { 1 };
        PutZ(b, 3);
        Wire.PutU16(b, (ushort)questId);
        b.Add(1);
        PutZ(b, 3);
        return b.ToArray();
    }

    public static byte[] QuestList(IReadOnlyList<uint> questIds)
    {
        var inner = new List<byte>();
        inner.Add(0x08); PutVarint(inner, 21); // field1 = 21
        inner.Add(0x10); PutVarint(inner, (uint)questIds.Count); // field2 = count
        inner.Add(0x18); PutVarint(inner, (uint)questIds.Count); // field3 = count
        foreach (var q in questIds)
        {
            inner.Add(0x20); // field4, varint quest id
            PutVarint(inner, q);
        }
        var b = new List<byte>();
        Wire.PutU32(b, (uint)inner.Count);
        b.AddRange(inner);
        return b.ToArray();
    }

    // S100 inventory (log request=121, fresh Lv1 char, gold 0).
    // op13 pieces and op14 bodies are verbatim log bytes, see S100LogBytes.
    public static byte[] ItemHead13() => S100LogBytes.ItemHead13.ToArray();
    public static byte[] ItemContainer13(uint containerId) => new byte[] { (byte)containerId, 0, 0 };
    public static byte[] ItemMain13() => S100LogBytes.ItemMain13.ToArray();
    public static byte[] ItemUpdate14A() => S100LogBytes.ItemUpdate14A.ToArray();
    public static byte[] ItemUpdate14B() => S100LogBytes.ItemUpdate14B.ToArray();

    // S100 USER_AREA (noti 23), 13B (log request=121, town 38, x 1677, y 222):
    //   U8 charId, U8 0, U8 town, U32 area, U16 x, U16 y, U8 dir, U8 0.
    // [0] is the CHARACTER Id (S100 old log Id=1: `01 ...`; fresh log
    // Id=8: `08 ...`), NOT a constant 1.
    public static byte[] UserArea(uint charId, uint town, uint area, int x, int y, byte dir = 5)
    {
        var b = new List<byte>();
        PutU8(b, (byte)charId);
        PutU8(b, 0);
        PutU8(b, (byte)town);
        Wire.PutU32(b, area);
        Wire.PutU16(b, (ushort)x);
        Wire.PutU16(b, (ushort)y);
        PutU8(b, dir);
        PutU8(b, 0);
        return b.ToArray();
    }

    // S100 AREA_USERS (noti 24), 16B (log request=121, 1 user, charId 1):
    //   U32 town, U8 0, U16 count, U16 charId, U16 x, U16 y, U8 dir, U8 0, U8 1.
    // Only the single-self-user case is log-verified; the trailing fields are
    // the observed values, not a parsed multi-user structure.
    public static byte[] AreaUsersSelf(uint town, uint charId, int x, int y, byte dir = 5)
    {
        var b = new List<byte>();
        Wire.PutU32(b, town);
        PutU8(b, 0);
        Wire.PutU16(b, 1); // count
        Wire.PutU16(b, (ushort)charId);
        Wire.PutU16(b, (ushort)x);
        Wire.PutU16(b, (ushort)y);
        PutU8(b, dir);
        PutU8(b, 0);
        PutU8(b, 1);
        return b.ToArray();
    }

    public static byte[] AreaUsers(IReadOnlyList<(string Account, uint CharId)> users)
    {
        var b = new List<byte>();
        Wire.PutU32(b, (uint)users.Count);
        foreach (var (a, c) in users) { Wire.PutStr(b, a); Wire.PutU32(b, c); }
        return b.ToArray();
    }

    public static byte[] DungeonList()
    {
        var b = new List<byte>();
        Wire.PutU32(b, 2);
        Wire.PutU32(b, 53127); Wire.PutStr(b, "Tutorial");
        Wire.PutU32(b, 53128); Wire.PutStr(b, "Elvenguard");
        return b.ToArray();
    }

    // S100 DUNGEON_INFO, 38B (log request=45, dungeon 7115):
    //   U32 dungeonId, U8 difficulty 0, U16 0, U8 mazeIndex 0, U8 bossX,
    //   U8 bossY, U8 hellX 255, U8 hellY 255, U8 exercise 0, U8 0, U16 0,
    //   U16 12, Z(2), U32 0xFFFFFFFF, Z(6), U8 0, U8 0, Z(6).
    // Boss room for 7115 is (3,0) (PVF .dgn: 4x1, boss (3,0)).
    // Only 7115 is log-verified; other dungeons get boss (0,0).
    public static byte[] DungeonInfo(uint dungeonId)
    {
        var b = new List<byte>();
        Wire.PutU32(b, dungeonId);
        PutU8(b, 0); // difficulty
        Wire.PutU16(b, 0);
        PutU8(b, 0); // maze index
        PutU8(b, dungeonId == 7115 ? (byte)3 : (byte)0); // bossX
        PutU8(b, 0); // bossY
        PutU8(b, 255); // hell room X: none
        PutU8(b, 255); // hell room Y: none
        PutU8(b, 0); // exercise
        PutU8(b, 0);
        Wire.PutU16(b, 0);
        Wire.PutU16(b, 12);
        PutZ(b, 2);
        Wire.PutU32(b, 0xFFFFFFFF);
        PutZ(b, 6);
        PutU8(b, 0);
        PutU8(b, 0);
        PutZ(b, 6);
        return b.ToArray();
    }

    // Log-verified StartMap rooms: (roomX, roomY, [(actorId, code)...]).
    // 53127 = room (0,0): 402/403/404, code 62969 x3 (log request=45).
    // 53128 = room (1,0): 405/406/407, codes 62965/62965/62970 (request=67).
    // This resolves the 402-vs-405 conflict: both are right, different rooms.
    private static readonly Dictionary<uint, (byte X, byte Y, (ushort Actor, uint Code)[] Monsters)> StartMapRooms = new()
    {
        [53127] = (0, 0, new (ushort, uint)[] { (402, 62969), (403, 62969), (404, 62969) }),
        [53128] = (1, 0, new (ushort, uint)[] { (405, 62965), (406, 62965), (407, 62970) }),
    };

    // S100 START_MAP, 89B (log request=45/67):
    //   U8 roomX, U8 roomY, U8 physicalLayer 0, U32 seed, U8 2, U8 0,
    //   U32 1, U8 createRoom 1, U32 mapId, U8 monsterCount,
    //   per monster (22B): U16 0, U32 packetIndex, U16 actorId, U32 code,
    //   U8 level 1, U8 wireType 0, U8 0, U8 hasSpecial 0, U8 specialIdx 255,
    //   U32 team 0, U8 blocksRoom 0; trailer Z(3), U8 255.
    // Seed is random per run in the log (FAADFD1F); caller supplies it.
    // Unknown maps get monsterCount 0 (no verified monster data to emit).
    public static byte[] StartMap(uint mapId, uint seed)
    {
        var b = new List<byte>();
        (byte X, byte Y, (ushort Actor, uint Code)[] Monsters) room = StartMapRooms.TryGetValue(mapId, out var r)
            ? r : ((byte)0, (byte)0, System.Array.Empty<(ushort, uint)>());
        PutU8(b, room.X);
        PutU8(b, room.Y);
        PutU8(b, 0); // physical layer
        Wire.PutU32(b, seed);
        PutU8(b, 2);
        PutU8(b, 0);
        Wire.PutU32(b, 1);
        PutU8(b, 1); // create current room
        Wire.PutU32(b, mapId);
        PutU8(b, (byte)room.Monsters.Length);
        for (int i = 0; i < room.Monsters.Length; i++)
        {
            Wire.PutU16(b, 0);
            Wire.PutU32(b, (uint)i); // packet index
            Wire.PutU16(b, room.Monsters[i].Actor);
            Wire.PutU32(b, room.Monsters[i].Code);
            PutU8(b, 1); // level
            PutU8(b, 0); // wire type
            PutU8(b, 0);
            PutU8(b, 0); // has special passive
            PutU8(b, 255); // special passive index: none
            Wire.PutU32(b, 0); // spawn team
            PutU8(b, 0); // blocks room
        }
        PutZ(b, 3);
        PutU8(b, 255);
        return b.ToArray();
    }

    public static byte[] PartyInfo(uint partyId, IReadOnlyList<(string Account, uint CharId)> members)
    {
        var b = new List<byte>();
        Wire.PutU32(b, partyId);
        Wire.PutU32(b, (uint)members.Count);
        foreach (var (a, c) in members) { Wire.PutStr(b, a); Wire.PutU32(b, c); }
        return b.ToArray();
    }

    public static byte[] PartyRealtime(uint partyId, IReadOnlyList<(uint CharId, int X, int Y)> members)
    {
        var b = new List<byte>();
        Wire.PutU32(b, partyId);
        Wire.PutU32(b, (uint)members.Count);
        foreach (var (c, x, y) in members) { Wire.PutU32(b, c); Wire.PutI32(b, x); Wire.PutI32(b, y); }
        return b.ToArray();
    }
}
