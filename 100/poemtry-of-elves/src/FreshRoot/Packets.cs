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
//   AcceptQuestAck (class 1 op31): S100 8B. ActiveQuestList (noti 561,
//   ACCEPTED_QUEST): U32 count + per quest [U16 id][U32 value]; S100 4B
//   (0 quests) at select, 10B (1 quest: 3145, value 1) after accept.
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
            // Equipment summary: the character's own stored gear (per-job
            // starter 6 for a fresh/migrated character), not a hardcoded 3.
            // The count byte is the row count, so a 6-piece set reports 6.
            // Rows are (actorSlot, itemId) in actorSlot order (decompile
            // CharacterPackets.Roster: all slots except 26, by ActorSlot).
            var equip = CharStore.GetEquipment(c)
                .Select(e => ((byte)CharStore.ActorSlotForEquipSlot(e.EquipSlot), e.ItemId))
                .OrderBy(e => e.Item1)
                .ToArray();
            PutU8(b, (byte)equip.Length);
            foreach (var (slot, id) in equip)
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

    public static readonly (ushort Slot, uint Skill, ushort Level)[] DefaultSkills =
        { (0, 5, 1), (1, 46, 1), (2, 169, 1), (6, 190, 1), (102, 174, 1), (103, 179, 7), (104, 511, 1) };

    // S100 SKILLINFO, 73B protobuf (log request=79 and 100, identical):
    //   U32 69, then protobuf: field1 varint 19, field2 len-delimited 65B:
    //   sub field1 varint SP, sub field2 varint TP, then repeated sub field3
    //   skill entries: field1 varint slot, field2 varint skillId,
    //   field3 varint level. Evidence for field1=SP: S100 log dungeon
    //   op19 (Lv.1) has field1=0, town op19 (Lv.2, req=122) has
    //   field1=30 -- exactly the op37 SP values (0 at Lv.1, 30 at Lv.2).
    //   Field2 is TP (0 below Lv.50; the PVF tp table starts at Lv.50).
    //   The message is rebuilt (not offset-patched) so the SP varint stays
    //   correct when SP >= 128 (2-byte varint); total length then exceeds
    //   73B, which the U32 length prefix covers.
    private static void PutVarint(List<byte> b, uint v)
    {
        do { byte x = (byte)(v & 0x7F); v >>= 7; if (v != 0) x |= 0x80; b.Add(x); } while (v != 0);
    }

    // Skill list for op19, built from the character's stored skills
    // (CharStore.GetSkills): (slot, skillId, level), ordered by slot.
    // The static DefaultSkills is only the fresh-character initial set
    // (used by the probe and by CharStore migration); live characters
    // send their own stored list so learned levels show up.
    public static byte[] SkillInfo(int sp, IReadOnlyList<(int Slot, int Skill, int Level)> skills) => BuildSkillInfo(sp, skills, 1);

    // Town variant of SkillInfo (noti 19). S100's TOWN op19 differs from
    // its DUNGEON op19 in skill 174's level byte (town: Lv.2, dungeon:
    // Lv.1); the SP field1 tracks the character's level (Lv.1=0, Lv.2=30).
    // The old code hardcoded field1=0x1E (30), which is only right for a
    // Lv.2 character; it is now computed from the level like op37's SP.
    public static byte[] SkillInfoTown(int sp, IReadOnlyList<(int Slot, int Skill, int Level)> skills) => BuildSkillInfo(sp, skills, 2);

    private static byte[] BuildSkillInfo(int sp, IReadOnlyList<(int Slot, int Skill, int Level)> skills, int skill174Level)
    {
        var inner = new List<byte>();
        inner.Add(0x08); PutVarint(inner, (uint)Math.Max(0, sp)); // field1 SP
        inner.Add(0x10); PutVarint(inner, 0); // field2 TP (0 below Lv.50)
        foreach (var (slot, skill, level) in skills)
        {
            int lv = (skill == 174) ? skill174Level : level;
            var entry = new List<byte>();
            entry.Add(0x08); PutVarint(entry, (uint)slot);  // field1 slot
            entry.Add(0x10); PutVarint(entry, (uint)skill); // field2 skillId
            entry.Add(0x18); PutVarint(entry, (uint)lv); // field3 level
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

    // BUY_SKILL (cmd 29) acknowledgment, class-1 (decompile
    // SkillTrainingPackets.Success, asserted as server packet 29 class 1
    // by SkillProtocolHandler.TrainSkills): U8 1, U8 tree, U16 available
    // SP, U16 TP, U8 changed count, then per changed skill U8 slot,
    // U16 skillId, U8 new level, U8 0, then U8 mode. The client updates
    // the learned skill from this ACK and refreshes the panel from the
    // op19 that follows it.
    public static byte[] BuySkillAck(int tree, int sp, int tp, IReadOnlyList<(int Slot, int Skill, int Level)> changed, int mode)
    {
        var b = new List<byte>();
        b.Add(1);
        b.Add((byte)tree);
        Wire.PutU16(b, (ushort)Math.Max(0, sp));
        Wire.PutU16(b, (ushort)Math.Max(0, tp));
        b.Add((byte)changed.Count);
        foreach (var (slot, skill, level) in changed)
        {
            b.Add((byte)slot);
            Wire.PutU16(b, (ushort)skill);
            b.Add((byte)level);
            b.Add(0);
        }
        b.Add((byte)mode);
        return b.ToArray();
    }

    // BUY_SKILL failure, class-1 (decompile SkillTrainingPackets.Failure,
    // sent by GameRequestProcessor on a SkillTrainingException, code 217
    // for a generic training error): U8 0, U16 code.
    public static byte[] BuySkillFail(ushort code)
    {
        var b = new List<byte>();
        b.Add(0);
        Wire.PutU16(b, code);
        return b.ToArray();
    }

    // S100 EXP (noti 37), 91B (log: after each C2S op39 kill, requests 62-64):
    //   U8 level, U64 totalExp, U32 0, U16 sp, U16 sp, U16 tp, U16 tp,
    //   Z(13), U32 growthContractExp 0, Z(21), U32 honorLevel 0,
    //   U64 honorExp 0, Z(20). SP evidence (both S100 logs): Lv.1 sp=0,
    //   Lv.2 sp=30 in BOTH U16 fields (fresh req=119, old req=112, at
    //   totalExp=1000). SP = TotalSkillPointsThroughLevel(level) from the
    //   PVF sptable (CharStore.TotalSpForLevel). The old code hardcoded
    //   sp=0, so the client never saw SP rise on level-up (user
    //   2026-11-26: Lv.4, SP still 0). TP stays 0 below Lv.50.
    // NOTE: noti 37 is EXP, not FINISH_LOADING (that is noti 30 in S2C).
    public static byte[] ExpBody(byte level, ulong totalExp, ushort sp)
    {
        var b = new List<byte>();
        PutU8(b, level);
        PutU64(b, totalExp);
        Wire.PutU32(b, 0);
        Wire.PutU16(b, sp); // sp
        Wire.PutU16(b, sp); // sp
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
    public static byte[] AcceptQuestAck(uint questId)
    {
        var b = new List<byte> { 1 };
        Wire.PutU16(b, (ushort)questId);
        b.Add(1);
        PutZ(b, 4);
        return b.ToArray();
    }

    // GiveupQuestAck (class 1 op32): [01][U16 questId] (3B). EVIDENCE
    // (Serve100 decompile, QuestProjection.PrepareQuestState +
    // PrepareQuestAbandonment): the giveup acknowledgement is
    // PacketWriter.U16(questId), and PrepareQuestState prepends the 01
    // class byte. The client sent op32 GIVEUP_QUEST for 9758 twice
    // (live 2026-11-26 11:35:45/11:35:48, body `20 00 1E 26` = [U16 32]
    // [U16 9758]) and got no reply -- FreshRoot had no case 32 -- then
    // crashed at the WorldTree popup lookup. Replying lets the user
    // abandon the stuck 9758 cleanly.
    public static byte[] GiveupQuestAck(uint questId)
    {
        var b = new List<byte> { 1 };
        Wire.PutU16(b, (ushort)questId);
        return b.ToArray();
    }

    // S2C op561, ACCEPTED_QUEST: the ACTIVE (accepted) quest list.
    // EVIDENCE: decompile QuestPackets.Active (U32 count + per quest
    // [U16 id][U32 value], sorted by id) + NotiPacketType.ACCEPTED_QUEST
    // = 561 (enum member at file line 566 = value 561) +
    // CombatProjection.AssertServerPacket(561) +
    // GameSession.SendOperationHopeQuestList Send(561, ...) + S100 log:
    // 4B `00 00 00 00` (0 quests) at select (req 26, fresh char),
    // 10B `01 00 00 00 49 0C 01 00 00 00` (1 quest: 3145, value 1)
    // after accept (req 130). Value is the quest progress; freshly
    // accepted quests start at 1 (QuestService accept default 1u;
    // S100 proves 3145=1). NOTE: the old QuestNoti561 builder made the
    // same bytes for ONE quest, but FreshRoot sent op561 as 0 quests at
    // select and exit-dungeon even though the session had accepted
    // quests -- so the client read "none accepted", showed 3145 as
    // "click to accept", and hid Mirkwood (quest-connected to 3145).
    // Send the session's real accepted list everywhere op561 goes.
    public static byte[] ActiveQuestList(IReadOnlyList<uint> questIds)
    {
        var ids = questIds.OrderBy(q => q).ToArray();
        var b = new List<byte>();
        Wire.PutU32(b, (uint)ids.Length);
        foreach (var q in ids)
        {
            Wire.PutU16(b, (ushort)q);
            Wire.PutU32(b, 1); // freshly accepted progress (S100: 3145=1)
        }
        return b.ToArray();
    }

    // WorldTree state (noti 2163, 238B). EVIDENCE (Serve100 decompile,
    // protocol-behavior reference only): WorldTreePackets.State builds
    // 18 mission slots x 13B (U32 count + 8 zero bytes + U8 claimed) +
    // U32 points at offset 234 = 238B total; WorldTreeProtocolHandler
    // .Publish sends it, and the S100 regression test asserts the town
    // sends native N2163 after publishing the event catalog.
    // WorldTreeService.Decode: a fresh account (no settings kind
    // -104182) gets all-zero counts, unclaimed, 0 points, so the
    // initial state is 238 zero bytes. FreshRoot NEVER sent 2163 at
    // all; the client opens the 9758 (WorldTree entry quest) popup
    // with no WorldTree state initialized, and its lookup faults
    // (NATIVE_EXCEPTION 0xC0000005 reading 0x100000008). Send the
    // initial all-zero state in the town burst so the client has the
    // WorldTree state before any 9758 popup can open. Mission
    // progress / claims / points persistence is NOT in scope here --
    // this is the initial state only.
    public static byte[] WorldTreeState()
    {
        // 18 slots x 13B + 4B points = 238B, all zero for a fresh account.
        return new byte[18 * 13 + 4];
    }

    // Quests a character CAN accept (op21 AVAILABLE list). S100 log:
    // Lv.1 (req 26) and Lv.2 (req 119/121/130) both list [3145, 9758];
    // the live Lv.4 character also lists [3145, 9758]. Accepting a
    // quest does NOT remove it from this list (S100 op21 is byte-
    // identical before and after accept). This is a DIFFERENT list
    // from the accepted quests (op561 Active): op21 = what can be
    // accepted, op561 = what is accepted. Higher levels may unlock
    // more quests -- unknown, no evidence; do not invent.
    public static readonly uint[] AvailableQuestIds = { 3145, 9758 };

    // S2C op21, 16B protobuf (log request=127): the AVAILABLE quest list.
    // EVIDENCE (Serve100 decompile QuestPackets.Available + S100 log
    // select case + FreshRoot case 475 which patches [7]/[9] to the
    // level): field1=21, field2=CHARACTER LEVEL, field3=CHARACTER LEVEL,
    // then field4 = one varint per available quest id. The old code put
    // questIds.Count in fields 2/3 -- wrong: the S100 select op21 has
    // fields=1 with TWO ids (level 1, count 2), so the fields are the
    // level, not the count. It only coincided when count == level.
    public static byte[] QuestList(int level, IReadOnlyList<uint> questIds)
    {
        var inner = new List<byte>();
        inner.Add(0x08); PutVarint(inner, 21); // field1 = 21
        inner.Add(0x10); PutVarint(inner, (uint)level); // field2 = level
        inner.Add(0x18); PutVarint(inner, (uint)level); // field3 = level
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

    // ---- Starter equipment: equipped display lives in op2 only ----
    //
    // The 6 starter items are sent as EQUIPPED gear in op2-549
    // (Mode1WithEquipment) + op2-637 (shoulder fill) and as a summary in
    // the Roster. They are NOT appended to the op13 inventory packets:
    // the S100 log's ItemMain13 (count 3) and DungeonOp13_Main (count 2)
    // carry no equipment rows, and appending them put a second set of
    // the same 6 items into the backpack (user 2026-11-26: "装备你多给
    // 我发一套" -- one set worn, one set in the bag). The op13 mains are
    // sent as the plain S100 templates from GameServer.
    //
    // Gold row: row0 (offset 5) is the gold wallet (slot 0, itemId 0);
    // its count sits at template offset 5+6=11. The template is frozen
    // at the S100 character's 51 gold (town) / 0 (dungeon), so write the
    // character's real stored gold there -- otherwise town always shows
    // 51 no matter how much the character picked up (user 2026-11-26:
    // picked-up gold "没生效"). EVIDENCE: S100 log op13 main rows
    // decoded 2026-11-26 (row0 slot 0 / itemId 0 / count 51 = 17*3
    // tutorial pickups).

    // Main inventory (op13 type 0), built from the character's stored
    // gold + stored backpack -- replaces the frozen S100 templates.
    // EVIDENCE: decompile ScenePackets.Inventory (type 0): [U8 type 0]
    // [U16 extraSlots 0][U16 count] then one 153B row per item: gold
    // (slot 0, itemId 0, count=gold), revival coin (slot 1, itemId 1,
    // count=coin -- FreshRoot has no coin wallet, so 0), then the
    // stored inventory rows in slot order. Row layout verified against
    // the S100 log's ItemMain13 (464B: count 3, gold row count 51 at
    // offset 11, HP-potion row slot 3/item 8474/count 1) and
    // DungeonOp13_Main (311B: count 2, gold + coin only). No equipment
    // rows here -- equipped gear rides on op2 only (see the comment
    // above: appending it duplicated the set in the bag).
    public static byte[] ItemMain13(uint gold, List<(int Slot, long ItemId, long Count)> inventory)
    {
        var rows = new List<(int Slot, long ItemId, long Count)>
        {
            (0, 0, gold),
            (1, 1, 0),
        };
        rows.AddRange(inventory.OrderBy(i => i.Slot));
        var b = new List<byte> { 0 };
        Wire.PutU16(b, 0); // extraSlots
        Wire.PutU16(b, (ushort)rows.Count);
        foreach (var (slot, item, count) in rows)
        {
            var row = new byte[153];
            BitConverter.GetBytes((ushort)Math.Clamp(slot, 0, 65535)).CopyTo(row, 0);
            BitConverter.GetBytes((uint)Math.Clamp(item, 0L, 4294967295L)).CopyTo(row, 2);
            BitConverter.GetBytes((uint)Math.Clamp(count, 0L, 4294967295L)).CopyTo(row, 6);
            b.AddRange(row); // [10..152] stay zero (plain stackable)
        }
        return b.ToArray(); // 5 + 153 * (2 + inventory.Count)
    }

    // Town main inventory: ItemMain13 plus the S100 town template's
    // HP-potion display row (slot 3, item 8474, count 1) when the
    // character does not already hold that item. EVIDENCE: the S100
    // log's town main (req 121) is 464B count 3 with that row, while
    // its dungeon-entry main (req 45, same session/character) is 311B
    // count 2 -- and no op916/op14 granted the potion in between (the
    // only inventory deltas in req 45..121 are three op14 gold
    // updates, 17/34/51). So the potion row is a town-display row in
    // the S100 template, not a stored item FreshRoot can grant; the
    // dungeon main shows the true stored inventory. Once the character
    // owns real 8474s (e.g. bought in the shop) the stored row is
    // shown instead and the display row is dropped, so the potion is
    // never listed twice.
    public static byte[] ItemMain13Town(uint gold, List<(int Slot, long ItemId, long Count)> inventory)
    {
        if (inventory.Any(i => i.ItemId == 8474))
            return ItemMain13(gold, inventory);
        var withDisplay = inventory.ToList();
        withDisplay.Add((3, 8474, 1));
        return ItemMain13(gold, withDisplay);
    }

    // ---- op2-549 (Mode1) with the full starter set ----
    //
    // Mode1 (decompile CharacterPackets.Mode1 -> EquipmentRows, full)
    // writes U8 count then one 115B row per equipped item, in slot
    // order: U8 actorSlot + U32 itemId + U32 quality + U8 upgrade +
    // U16 durability + the attribute block. The S100 log's 549B
    // templates (town and dungeon, identical layout) have count 3 at
    // [133] and rows at [134]/[249]/[364] (weapon 12, jacket 14,
    // pants 16), then 70B of trailing fields. Rebuilding with all 6
    // starter rows (actorSlots 12,13,14,15,16,18) makes the in-game
    // user-info carry the shoulder, belt and shoes too. Weapon/jacket/
    // pants keep their own template row (durability 45/33/27); the new
    // armor rows clone the jacket row (same 残破的牛皮 set, same quality
    // seed, durability 33) with only slot+id changed.
    public static byte[] Mode1WithEquipment(IReadOnlyList<(int EquipSlot, uint ItemId)> equipment, byte[] template)
    {
        var weaponRow = template.AsSpan(134, 115).ToArray();
        var jacketRow = template.AsSpan(249, 115).ToArray();
        var pantsRow = template.AsSpan(364, 115).ToArray();
        var trailing = template.AsSpan(479).ToArray();
        var b = new List<byte>();
        b.AddRange(template.AsSpan(0, 133).ToArray()); // prefix [0..132]
        b.Add((byte)equipment.Count); // count at [133]
        foreach (var (equipSlot, itemId) in equipment.OrderBy(e => e.EquipSlot))
        {
            var actorSlot = CharStore.ActorSlotForEquipSlot(equipSlot);
            // Weapon/jacket/pants keep their own template row (so the
            // durability stays the template's 45/33/27); the new armor
            // rows (shoulder/belt/shoes) clone the jacket row.
            var row = (equipSlot == 11 ? weaponRow : equipSlot == 15 ? pantsRow : jacketRow).ToArray();
            row[0] = (byte)actorSlot;
            var idBytes = BitConverter.GetBytes(itemId);
            Array.Copy(idBytes, 0, row, 1, 4);
            b.AddRange(row);
        }
        b.AddRange(trailing);
        return b.ToArray();
    }
    public static byte[] ItemUpdate14A() => S100LogBytes.ItemUpdate14A.ToArray();
    public static byte[] ItemUpdate14B() => S100LogBytes.ItemUpdate14B.ToArray();

    // ---- Gold pickup (C2S op43 GET_ITEM) + cera (noti 53) ----
    //
    // PickupGoldResult39: S2C noti 39, 55B, gold form.
    // EVIDENCE: decompile DungeonPackets.PickupResult (Serve100.Network.
    // Builders/DungeonPackets.cs:102) + S100 log (fresh 2026-11-25 req=109,
    // old 2026-11-21 req=97/110/114): [U32 objectKey][U16 picker]
    // then 8 party shares; recipient slot: [U8 1][U32 amount][U8 1]
    // [U32 0][U32 0], others: [U8 0][U32 0]. All four logged gold
    // pickups carry amount=17 (0x11).
    public static byte[] PickupGoldResult39(uint objectKey, ushort picker, uint amount)
    {
        var b = new List<byte>();
        Wire.PutU32(b, objectKey);
        Wire.PutU16(b, picker);
        for (int i = 0; i < 8; i++)
        {
            if (i == 0)
            {
                b.Add(1); Wire.PutU32(b, amount); b.Add(1); Wire.PutU32(b, 0); Wire.PutU32(b, 0);
            }
            else { b.Add(0); Wire.PutU32(b, 0); }
        }
        return b.ToArray(); // 6 + 14 + 7*5 = 55
    }

    // GoldWallet14: S2C noti 14 (UPDATE_ITEM_LIST), 156B, gold-wallet delta.
    // EVIDENCE: decompile SettlementPackets.ItemUpdate (listType 0) +
    // InventoryGainPackets.Changes (gold change emits Item(0, 0L, gold))
    // + S100 log (fresh req=109, old req=97/110/114): [U8 listType 0]
    // [U16 count 1] + 153B row [U16 slot 0][U32 itemId 0][U32 totalGold]
    // + 144 zero bytes. Log [9..12] = running total (17/34/51).
    public static byte[] GoldWallet14(uint totalGold)
    {
        var b = new byte[156];
        b[1] = 1; // count = 1 (U16LE at [1..2])
        BitConverter.GetBytes(totalGold).CopyTo(b, 9);
        return b;
    }

    // CeraWallet53: S2C noti 53 (CERA), 13B.
    // EVIDENCE: decompile CharacterPackets.AccountWallet (Serve100.Network.
    // Builders/CharacterPackets.cs:27): [U8 1][U32 cera][U32 0][U32 0];
    // NotiPacketType.CERA = 53 (AssertServerPacket(53, ...) in
    // Regression.cs:19382); S100 live log fresh 2026-11-25 line 4533
    // (req=28, op63 reply): `01 00000000 00000000 00000000` (cera=0).
    public static byte[] CeraWallet53(long cera)
    {
        var b = new List<byte> { 1 };
        Wire.PutU32(b, (uint)Math.Clamp(cera, 0L, 2147483647L));
        Wire.PutU32(b, 0);
        Wire.PutU32(b, 0);
        return b.ToArray(); // 13
    }

    // CashShopPurchased: S2C class-1 op64 (BUY_CERASHOP_ITEM) success, 24B.
    // EVIDENCE: decompile CashShopPackets.Purchased (Serve100.Network.
    // Builders/CashShopPackets.cs): [U8 1][U8 0][U32 0xFFFFFFFF][U32
    // commodity][U32 total][U32 completed][U32 0][U16 0]; total is the
    // requested item count (1..32), completed the granted count. The ACK
    // is class 1 (AssertServerPacket(64, ..., 1) in CommerceProtocol-
    // Handler). Live proof the client waits for it: server log
    // 2026-11-26 22:09:20, C2S op64 body=19 account=456789, and the
    // server (no case 64) answered nothing — the shop UI froze.
    public static byte[] CashShopPurchased(uint commodity, int total, int completed)
    {
        var b = new List<byte> { 1, 0 };
        Wire.PutU32(b, 0xFFFFFFFF);
        Wire.PutU32(b, commodity);
        Wire.PutU32(b, (uint)total);
        Wire.PutU32(b, (uint)completed);
        Wire.PutU32(b, 0);
        Wire.PutU16(b, 0);
        return b.ToArray(); // 24
    }

    // CashShopRejected: S2C class-1 op64 (BUY_CERASHOP_ITEM) failure, 24B.
    // EVIDENCE: decompile CashShopPackets.Rejected (same file):
    // [U8 0][U16 error][U8 0][U32 0xFFFFFFFF][U32 commodity][U32 total]
    // [U32 completed][U32 0]. Valid errors (ArgumentOutOfRange
    // otherwise): 4 inventory-full, 10 insufficient-gold, 11
    // insufficient-cera, 20/21 other/limit. FreshRoot rejects with 20
    // when the commodity is unknown or has no valid cera price, and
    // with 11 when the character's cera is short; the client shows the
    // failure and returns to the shop instead of hanging.
    public static byte[] CashShopRejected(ushort error, uint commodity, int total = 0, int completed = 0)
    {
        var b = new List<byte> { 0 };
        Wire.PutU16(b, error);
        b.Add(0);
        Wire.PutU32(b, 0xFFFFFFFF);
        Wire.PutU32(b, commodity);
        Wire.PutU32(b, (uint)total);
        Wire.PutU32(b, (uint)completed);
        Wire.PutU32(b, 0);
        return b.ToArray(); // 24
    }

    // Inventory item gain/update, 156B (op916 new-item / op14 update).
    // One body shape serves both opcodes; only the opcode differs.
    // EVIDENCE: decompile SettlementPackets.ItemUpdate (listType 0):
    // [U8 listType 0][U16 count 1] + 153B row [U16 slot][U32 itemId]
    // [U32 count] + 143 zero bytes; InventoryGainPackets.Item picks
    // op916 when the slot is new (or its itemId changed) and the item
    // is a real stackable (itemId > 2, count > 0), else op14. Layout
    // corroborated by S100 log bytes in this repo: GoldWallet14's 156B
    // gold delta (log [9..12] = running gold total 17/34/51, fresh
    // req=109, old req=97/110/114), ItemMain13's 153B rows (slot/item/
    // count offsets decoded 2026-11-26), and ItemUpdate14B (156B,
    // listType 3, count 1, slot 33, itemId 0xFFFFFFFF, count 0).
    // Plain stackable items have an all-zero 143B tail (no expiration,
    // no sort-lock, no equipment fields).
    private static byte[] InventoryRow156(int slot, long itemId, long count)
    {
        var b = new byte[156];
        b[0] = 0; // listType 0 = main backpack
        b[1] = 1; // count = 1 (U16LE at [1..2])
        BitConverter.GetBytes((ushort)Math.Clamp(slot, 0, 65535)).CopyTo(b, 3);
        BitConverter.GetBytes((uint)Math.Clamp(itemId, 0L, 4294967295L)).CopyTo(b, 5);
        BitConverter.GetBytes((uint)Math.Clamp(count, 0L, 4294967295L)).CopyTo(b, 9);
        return b; // [13..155] stay zero
    }

    // NewItem916: S2C noti 916 (NEW_ITEM_LIST), 156B -- a bought item
    // landing in a fresh backpack slot.
    public static byte[] NewItem916(int slot, long itemId, long count) =>
        InventoryRow156(slot, itemId, count);

    // UpdateItem14: S2C noti 14 (UPDATE_ITEM_LIST), 156B -- a bought
    // item stacking onto a slot the character already holds.
    public static byte[] UpdateItem14(int slot, long itemId, long count) =>
        InventoryRow156(slot, itemId, count);

    // S100 USER_AREA (noti 23), 13B. CORRECT layout from S100 decompile
    // ScenePackets.Area (NOT the log-guessed layout below -- the two
    // coincide ONLY when area=0, which is why Elvenguard worked and the
    // Seria room never did):
    //   U16 charId, U32 town, U8 area, U16 x, U16 y, U8 dir, U8 area_state.
    // Log proof (fresh S100, Id=8, town 38, area 0, x 1677, y 222):
    //   `08 00 | 26 00 00 00 | 00 | 8D 06 | DE 00 | 05 | 00`
    //   = U16(8) U32(38) U8(0) U16(1677) U16(222) U8(5) U8(0).
    // The OLD layout (U8 Id, U8 0, U8 town, U32 area) puts area=1 as
    // [3..6]=01 00 00 00, so the client reading U8 area at [6] sees 0
    // and town U32 at [2..5] reads 294 -- it loads Elvenguard every time.
    // DIAG op23-layout marks the new builder.
    public static byte[] UserArea(uint charId, uint town, uint area, int x, int y, byte dir = 5)
    {
        var b = new List<byte>();
        Wire.PutU16(b, (ushort)charId);
        Wire.PutU32(b, town);
        PutU8(b, (byte)area);
        Wire.PutU16(b, (ushort)x);
        Wire.PutU16(b, (ushort)y);
        PutU8(b, dir);
        PutU8(b, 0);
        return b.ToArray();
    }

    // S100 AREA_USERS (noti 24), 16B. CORRECT layout from S100 decompile
    // CharacterPackets.Town (NOT the log-guessed layout):
    //   U32 town, U8 area, U16 count, U16 charId, U16 x, U16 y,
    //   U8 dir, U8 area_state, U8 1.
    // [4] is the AREA (U8) -- the old builder hardcoded it to 0, so
    // every op24 said area=0 even when op23 said area=1. The client
    // reads area from op24 too, so it kept loading Elvenguard.
    // (Found 2026-11-25 22:5x after the op23 fix alone did not work;
    // user re-tested and still landed in Elvenguard.)
    public static byte[] AreaUsersSelf(uint town, uint area, uint charId, int x, int y, byte dir = 5)
    {
        var b = new List<byte>();
        Wire.PutU32(b, town);
        PutU8(b, (byte)area);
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
    // S100 FATIGUE (noti 36), 10B. Layout from S100 decompile
    // CharacterPackets.Fatigue: U16 used + U16 limit + U16(0) x3.
    // [0..1] = used fatigue (limit - remaining), [2..3] = limit (156).
    // Replaces the static S100LogBytes.Fatigue10 template (used=0 always).
    public static byte[] Fatigue(int used, int limit)
    {
        var b = new List<byte>();
        Wire.PutU16(b, (ushort)used);
        Wire.PutU16(b, (ushort)limit);
        Wire.PutU16(b, 0);
        Wire.PutU16(b, 0);
        Wire.PutU16(b, 0);
        return b.ToArray();
    }

    public static byte[] DungeonInfo(uint dungeonId)
    {
        var b = new List<byte>();
        Wire.PutU32(b, dungeonId);
        PutU8(b, 0); // difficulty
        Wire.PutU16(b, 0);
        PutU8(b, 0); // maze index
        // Boss room grid coords (op28 [7]=bossX, [8]=bossY). 7115: (3,0);
        // dungeon 3 first maze: boss at (3,0) (MirkWood.dgn [boss-map]).
        PutU8(b, dungeonId == 7115 || dungeonId == 3 ? (byte)3 : (byte)0); // bossX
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

    // Log-verified StartMap rooms: (roomX, roomY, [(actorId, code, level, wireType)...]).
    // 53127 = room (0,0): 402/403/404, code 62969 x3 (log request=45).
    // 53128 = room (1,0): 405/406/407, codes 62965/62965/62970 (request=67).
    // This resolves the 402-vs-405 conflict: both are right, different rooms.
    // 58548-58553 = 幽暗密林 (dungeon 3) first maze (quest 3145), from
    // Dungeon/Act1/MirkWood.dgn [map-specification] + each .map's [monster]
    // (validated: 53127.map [monster] code 62969 x3 = S100 log op29).
    // Monsters are Lv.5 (basisLevel=5); Boss TauBeast (actor 430) wireType=3.
    // NOTE: dungeon/3.dgn is STALE (its monster IDs are not in monster.lst);
    // the real definition is Dungeon/Act1/MirkWood.dgn (dungeon.lst: 3).
    private static readonly Dictionary<uint, (byte X, byte Y, (ushort Actor, uint Code, byte Level, byte WireType)[] Monsters)> StartMapRooms = new()
    {
        [53127] = (0, 0, new (ushort, uint, byte, byte)[] { (402, 62969, 1, 0), (403, 62969, 1, 0), (404, 62969, 1, 0) }),
        [53128] = (1, 0, new (ushort, uint, byte, byte)[] { (405, 62965, 1, 0), (406, 62965, 1, 0), (407, 62970, 1, 0) }),
        [58548] = (0, 1, new (ushort, uint, byte, byte)[] { (402, 1, 5, 0), (403, 1, 5, 0), (404, 1, 5, 0), (405, 1, 5, 0) }),
        [58549] = (1, 1, new (ushort, uint, byte, byte)[] { (406, 1, 5, 0), (407, 2, 5, 0), (408, 1, 5, 0), (409, 4, 5, 0), (410, 3, 5, 0) }),
        [58550] = (1, 0, new (ushort, uint, byte, byte)[] { (411, 4, 5, 0), (412, 3, 5, 0), (413, 10, 5, 0), (414, 4, 5, 0), (415, 3, 5, 0) }),
        [58551] = (2, 1, new (ushort, uint, byte, byte)[] { (416, 2, 5, 0), (417, 1, 5, 0), (418, 11, 5, 0), (419, 11, 5, 0), (420, 1, 5, 0) }),
        [58552] = (2, 0, new (ushort, uint, byte, byte)[] { (421, 11, 5, 0), (422, 1, 5, 0), (423, 5, 5, 0), (424, 11, 5, 0), (425, 1, 5, 0) }),
        [58553] = (3, 0, new (ushort, uint, byte, byte)[] { (426, 1, 5, 0), (427, 3, 5, 0), (428, 5, 5, 0), (429, 4, 5, 0), (430, 12, 5, 3), (431, 11, 5, 0), (432, 11, 5, 0), (433, 2, 5, 0) }),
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
        (byte X, byte Y, (ushort Actor, uint Code, byte Level, byte WireType)[] Monsters) room = StartMapRooms.TryGetValue(mapId, out var r)
            ? r : ((byte)0, (byte)0, System.Array.Empty<(ushort, uint, byte, byte)>());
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
            PutU8(b, room.Monsters[i].Level);
            PutU8(b, room.Monsters[i].WireType);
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

    // Dungeon -> ordered room MapIds ([map-specification] order in the .dgn).
    // 7115 tutorial: 53127, 53128, 53129, 53130 (S100 log-verified).
    // 3 幽暗密林 first maze (quest 3145): 58548-58553 (MirkWood.dgn).
    public static uint[] DungeonRooms(uint dungeonId) => dungeonId switch
    {
        7115 => new uint[] { 53127, 53128, 53129, 53130 },
        3 => new uint[] { 58548, 58549, 58550, 58551, 58552, 58553 },
        _ => System.Array.Empty<uint>(),
    };

    // First room MapId for a dungeon (case 16 entry). Falls back to the
    // dungeon id itself (old identity mapping) for unknown dungeons.
    public static uint DungeonFirstRoom(uint dungeonId)
    {
        var rooms = DungeonRooms(dungeonId);
        return rooms.Length > 0 ? rooms[0] : dungeonId;
    }

    // Room MapId at grid (x,y) within a dungeon, or (0, -1) if none.
    // EVIDENCE (client log 2026-11-25 23:47:25 "Send Move Map Packet :
    // Map Pos (1, 1), Direction (1)" + S100 log req=60/80/99 op45 bodies
    // 01 00 / 02 00 / 03 00 for tutorial rooms (1,0)/(2,0)/(3,0)):
    // C2S op45 carries the TARGET ROOM'S GRID COORDS [0]=X, [1]=Y --
    // the same (X,Y) op29 sends -- NOT a linear room index. Used by
    // case 45 for non-tutorial (maze) dungeons.
    public static (uint MapId, int Index) RoomAt(uint dungeonId, byte x, byte y)
    {
        var rooms = DungeonRooms(dungeonId);
        for (int i = 0; i < rooms.Length; i++)
        {
            if (StartMapRooms.TryGetValue(rooms[i], out var r) && r.X == x && r.Y == y)
                return (rooms[i], i);
        }
        return (0, -1);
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
