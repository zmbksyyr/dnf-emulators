using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace DNF115CN.Protocol.Game;

/// <summary>
/// Wire codec for CN115 Elite Squad / AI Companion APC activation:
///   C1811 (REQUEST_APC_TAG_INFO, group=2)
///   N1754 (APC_CHARAC_SELECT_INFO, 522B plain, comp=1)
///   N1382 (TAG_TOURNAMENT_CHARACTER_INFO, full r12b=1 companion snapshots)
///   N1879 (APC_TAG_INFO_DONE, 16B, u16@0 = mode 2)
/// Layouts verified directly against 115-10.15 client parsers (0x61564e0, 0x7061810,
/// 0x2f964f0, 0x38eb7e0, 0x4fe21b0, 0x38eea50, 0x6157070) and gf115_elite_companion.dll.
/// </summary>
public static class EliteCompanionWireCn115
{
    public const ushort Mode = 2;
    public const ushort SelectCommand = 1719;
    public const ushort TagRequestCommand = 1811;
    public const ushort SelectionNotification = 1754;
    public const ushort TagInfoNotification = 1382;
    public const ushort TagDoneNotification = 1879;

    public const int MaxCompanions = 3;
    public const int SelectionBodyBytes = 522;

    /// <summary>
    /// Sentinel slots recognized by gf115_elite_companion.dll (0x2477d / 0x14410)
    /// to activate the Lua 5.4.9 tactics VM on mode=2 companions inside dungeons.
    /// </summary>
    public const int ScriptedSlotBase = 0xE1; // 225, 226, 227

    public sealed record AvatarItem(byte Slot, uint ItemId, byte[] Data, byte[] Tail);

    public sealed record OddItem(byte Slot, uint ItemId, byte[] Data);

    public sealed record SkillEntry(byte Slot, ushort Id, byte Level);

    public sealed record EnhancementEntry(ushort Id, uint Option);

    public sealed record EvolutionEntry(ushort Id, uint Option, byte Flag);

    public sealed record CompanionSnapshot(
        byte SlotIndex,
        byte[] NameBytes,
        ushort Uid,
        byte Level,
        byte Job,
        byte Growth,
        byte Awakening,
        byte[]? CombatStats,
        AvatarItem[] Avatars,
        byte[][] WornEquipment,
        byte SkillPageIndex,
        SkillEntry[] Skills,
        EnhancementEntry[] Enhancements,
        EvolutionEntry[] Evolutions,
        OddItem[]? OddItems = null,
        byte[]? NameTag = null);

    public sealed record TagInfoPacket(ushort OwnerUid, CompanionSnapshot[] Companions);

    public static bool TryParseTagRequest(ReadOnlySpan<byte> body, out int group)
    {
        group = 0;
        if (body.Length != 8 || BinaryPrimitives.ReadInt32LittleEndian(body.Slice(4)) != 0)
        {
            return false;
        }
        group = BinaryPrimitives.ReadInt32LittleEndian(body);
        return group is Mode or BoostUpApcCn115.Group;
    }

    public static byte[] BuildTagRequestAccepted() => new byte[8] { 1, 0, 0, 0, 0, 0, 0, 0 };

    public static byte[] BuildSelection522(ushort mode, ReadOnlySpan<int> slots)
    {
        byte[] body = new byte[SelectionBodyBytes];
        body[0] = 1;
        body[1] = 0;
        BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(2, 2), mode);
        BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(24, 4), -1);
        for (int i = 0; i < MaxCompanions; i++)
        {
            int slot = i < slots.Length ? slots[i] : -1;
            BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(28 + i * 4, 4), slot);
        }
        return body;
    }

    public static byte[] BuildScriptedDungeonSelection522(int companionCount)
    {
        if (companionCount < 0 || companionCount > MaxCompanions)
        {
            throw new ArgumentOutOfRangeException(nameof(companionCount));
        }
        Span<int> slots = stackalloc int[MaxCompanions];
        for (int i = 0; i < MaxCompanions; i++)
        {
            slots[i] = i < companionCount ? ScriptedSlotBase + i : -1;
        }
        return BuildSelection522(Mode, slots);
    }

    public static byte[] BuildTagInfoDone(ushort mode = Mode)
    {
        byte[] body = new byte[16];
        BinaryPrimitives.WriteUInt16LittleEndian(body, mode);
        return body;
    }

    public static byte[] BuildTagInfo(ushort ownerUid, IReadOnlyList<CompanionSnapshot> companions)
    {
        if (ownerUid == 0 || ownerUid == ushort.MaxValue)
        {
            throw new ArgumentOutOfRangeException(nameof(ownerUid));
        }
        ArgumentNullException.ThrowIfNull(companions);
        if (companions.Count > MaxCompanions)
        {
            throw new ArgumentOutOfRangeException(nameof(companions), "At most 3 companions are supported.");
        }

        using var ms = new MemoryStream(1024);
        using var w = new BinaryWriter(ms);

        // Outer header (0x706199e, 0x70619bb, 0x706226a)
        w.Write((byte)1);
        w.Write(ownerUid);
        w.Write((byte)companions.Count);

        for (int i = 0; i < companions.Count; i++)
        {
            CompanionSnapshot c = companions[i];
            if (c.SlotIndex < 1 || c.SlotIndex > MaxCompanions)
            {
                throw new ArgumentOutOfRangeException(nameof(companions), $"Companion SlotIndex must be in 1..{MaxCompanions} (0 is reserved for the owner), got {c.SlotIndex}.");
            }
            if (c.NameBytes == null || c.NameBytes.Length == 0 || c.NameBytes.Length >= 31)
            {
                throw new ArgumentException($"Invalid companion NameBytes length={c.NameBytes?.Length ?? 0} at index {i}.");
            }
            if (c.Uid == 0 || c.Uid == ushort.MaxValue)
            {
                throw new ArgumentOutOfRangeException(nameof(companions), $"Invalid companion uid={c.Uid}.");
            }
            if (c.Avatars.Length > 255)
            {
                throw new ArgumentException("Too many avatar items.");
            }
            if (c.WornEquipment.Length > 255)
            {
                throw new ArgumentException("Too many worn equipment items.");
            }
            if (c.Skills.Length > 255)
            {
                throw new ArgumentException("Too many skill rows.");
            }
            if (c.SkillPageIndex > 1)
            {
                throw new ArgumentOutOfRangeException(nameof(companions), "SkillPageIndex must be 0 or 1.");
            }

            // Row header: slotIndex(u8), nameLen(u32)+nameBytes, uid(u16)
            w.Write(c.SlotIndex);
            w.Write((uint)c.NameBytes.Length);
            w.Write(c.NameBytes);
            w.Write(c.Uid);

            // sub_0x2f964f0(r12b = 1)
            // 1. Level (0x38ec240)
            w.Write(c.Level);
            // 2. Job + packed Growth/Awakening (0x38ec1d0)
            w.Write(c.Job);
            w.Write(AwakeningCn115.PackGrowth(c.Growth, c.Awakening));
            // 3. Guild/Title/Extra triplet: u8 + u8 + u32 (0x38f3170)
            w.Write((byte)0);
            w.Write((byte)0);
            w.Write(0u);
            // 4. Flag byte (0x38edda0)
            w.Write((byte)0);
            // 5. Combat stats block (0x38eabc0 -> 0x1c6270): u32 len + bytes (0 or 87)
            if (c.CombatStats is { Length: > 0 } combat)
            {
                if (combat.Length > 91)
                {
                    throw new ArgumentException($"CombatStats length {combat.Length} exceeds client struct buffer (91B).");
                }
                w.Write((uint)combat.Length);
                w.Write(combat);
            }
            else
            {
                w.Write(0u);
            }
            // 6. Status & auxiliary fields (0x38ebac0, 0x2f9663d, 0x2f9667b/693, 0x2f966b6/6cf, 0x2f966e1)
            w.Write((byte)0); // 0x38ebac0
            w.Write((byte)0); // 0x2f9663d
            w.Write(0u);      // 0x2f9667b / 0x2f96693
            w.Write(0u);      // 0x2f966b6 / 0x2f966cf
            w.Write((byte)0); // 0x2f966e1

            // 7. Avatars (0x38eb7e0): u8 count + per item (u8 slot, u32 itemId, sub_4f56350(0x32) u32+data, 26B tail)
            w.Write((byte)c.Avatars.Length);
            foreach (AvatarItem av in c.Avatars)
            {
                if (av.Data == null || av.Data.Length > 4)
                {
                    throw new ArgumentException($"Avatar data blob must be 0..4 bytes (slot={av.Slot}, got={av.Data?.Length ?? -1}).");
                }
                if (av.Tail == null || av.Tail.Length != 26)
                {
                    throw new ArgumentException($"Avatar tail must be 26 bytes (slot={av.Slot}).");
                }
                if (av.Slot == 9 && BinaryPrimitives.ReadUInt32LittleEndian(av.Tail.AsSpan(13, 4)) != 0)
                {
                    throw new ArgumentException("Avatar slot 9 clone link requires clearing Tail[13..16] to avoid extra sub_4f56310 blob read.");
                }
                w.Write(av.Slot);
                w.Write(av.ItemId);
                w.Write((uint)av.Data.Length);
                w.Write(av.Data);
                w.Write(av.Tail);
            }

            // 8. Post-avatar scalars & empty skin override list
            w.Write(0u);      // 0x38eac60
            w.Write((byte)0); // 0x38ebf00
            w.Write((byte)0); // 0x38eb720
            w.Write((byte)0); // 0x38eb3a0
            w.Write((byte)0); // 0x2f9672c
            w.Write((byte)0); // 0x38ebb10 (count=0)

            // 9. Worn equipment (0x4fe21b0): u8 count + TownEquipmentCn115 items + 14B post-loop trailer
            w.Write((byte)c.WornEquipment.Length);
            foreach (byte[] equip in c.WornEquipment)
            {
                w.Write(equip);
            }
            // 9b. sub_4fe21b0 post-loop trailer (0x144fe3984 u32, 0x144fe39b5 u8 count, 0x144fe3a2f 8B, 0x144fe3ebf u8 oddCount + N*21B)
            w.Write(0u);
            w.Write((byte)0);
            w.Write(0UL);
            OddItem[] odds = c.OddItems ?? Array.Empty<OddItem>();
            if (odds.Length > 9)
            {
                throw new ArgumentException($"Too many OddItems ({odds.Length}, max 9).");
            }
            var seenOddSlots = new HashSet<byte>();
            w.Write((byte)odds.Length);
            foreach (OddItem odd in odds)
            {
                if (odd.Slot < 200 || odd.Slot > 208 || !seenOddSlots.Add(odd.Slot))
                {
                    throw new ArgumentException($"Invalid or duplicate OddItem slot={odd.Slot}.");
                }
                if (odd.ItemId == 0 || odd.ItemId == uint.MaxValue)
                {
                    throw new ArgumentException($"Invalid OddItem itemId={odd.ItemId} at slot={odd.Slot}.");
                }
                if (odd.Data == null || odd.Data.Length != 16)
                {
                    throw new ArgumentException($"OddItem data must be 16 bytes at slot={odd.Slot}.");
                }
                w.Write(odd.Slot);
                w.Write(odd.ItemId);
                w.Write(odd.Data);
            }

            // 10. Pre-skill u16 (0x2f96839 / 0x2f96848)
            w.Write((ushort)0);

            // 11. Skills + VP (0x38eea50)
            w.Write((byte)c.Skills.Length);
            w.Write(c.SkillPageIndex);
            foreach (SkillEntry sk in c.Skills)
            {
                w.Write(sk.Slot);
                w.Write(sk.Id);
                w.Write(sk.Level);
            }
            for (int e = 0; e < 3; e++)
            {
                EnhancementEntry enh = e < c.Enhancements.Length ? c.Enhancements[e] : new EnhancementEntry(0, 3);
                w.Write(enh.Id);
                w.Write(enh.Option);
            }
            for (int v = 0; v < 5; v++)
            {
                EvolutionEntry evo = v < c.Evolutions.Length ? c.Evolutions[v] : new EvolutionEntry(0, 3, 0);
                w.Write(evo.Id);
                w.Write(evo.Option);
                w.Write(evo.Flag);
            }
            w.Write(0u); // 0x38eee38

            // 12. Post-skill empty buff list (0x38ede70) + 5 x u32 (0x2f96957..9b8) + 8B NameTag (0x38ec5a0) + 8B (0x2f969cf) + u8 (0x38ef040)
            w.Write(0u);
            for (int k = 0; k < 5; k++)
            {
                w.Write(0u);
            }
            if (c.NameTag is { Length: > 0 } nameTag)
            {
                if (nameTag.Length != 8)
                {
                    throw new ArgumentException($"NameTag must be exactly 8 bytes (got {nameTag.Length}).");
                }
                w.Write(nameTag);
            }
            else
            {
                w.Write(0UL);
            }
            w.Write(0UL);
            w.Write((byte)0);

            // 13. Row tail: 4 x u32 (0x7062ea9..0x7062ecd)
            w.Write(0u);
            w.Write(0u);
            w.Write(0u);
            w.Write(0u);
        }

        return ms.ToArray();
    }

    public static TagInfoPacket ParseTagInfo(ReadOnlySpan<byte> plain, Func<uint, TownEquipmentCn115.Shape>? classify = null)
    {
        int cursor = 0;
        byte outerCount = ReadU8(plain, ref cursor);
        if (outerCount != 1)
        {
            throw new InvalidDataException($"Expected N1382 outerCount=1, got {outerCount}.");
        }
        ushort ownerUid = ReadU16(plain, ref cursor);
        byte count = ReadU8(plain, ref cursor);
        if (count > MaxCompanions)
        {
            throw new InvalidDataException($"Unexpected companion count {count}.");
        }

        var companions = new CompanionSnapshot[count];
        for (int i = 0; i < count; i++)
        {
            byte slotIndex = ReadU8(plain, ref cursor);
            uint nameLen = ReadU32(plain, ref cursor);
            if (nameLen == 0 || nameLen >= 31)
            {
                throw new InvalidDataException($"Invalid companion name length {nameLen}.");
            }
            byte[] nameBytes = ReadBytes(plain, ref cursor, (int)nameLen);
            ushort uid = ReadU16(plain, ref cursor);

            byte level = ReadU8(plain, ref cursor);
            byte job = ReadU8(plain, ref cursor);
            byte packed = ReadU8(plain, ref cursor);
            byte growth = (byte)(packed & 0x0F);
            byte awakening = (byte)((packed >> 4) & 0x07);

            _ = ReadU8(plain, ref cursor);
            _ = ReadU8(plain, ref cursor);
            _ = ReadU32(plain, ref cursor);
            _ = ReadU8(plain, ref cursor);

            uint combatLen = ReadU32(plain, ref cursor);
            byte[]? combat = combatLen > 0 ? ReadBytes(plain, ref cursor, (int)combatLen) : null;

            _ = ReadU8(plain, ref cursor);
            _ = ReadU8(plain, ref cursor);
            _ = ReadU32(plain, ref cursor);
            _ = ReadU32(plain, ref cursor);
            _ = ReadU8(plain, ref cursor);

            byte avatarCount = ReadU8(plain, ref cursor);
            var avatars = new AvatarItem[avatarCount];
            for (int a = 0; a < avatarCount; a++)
            {
                byte avSlot = ReadU8(plain, ref cursor);
                uint avId = ReadU32(plain, ref cursor);
                uint avDataLen = ReadU32(plain, ref cursor);
                if (avDataLen > 4)
                {
                    throw new InvalidDataException($"Excessive avatar data length {avDataLen} at slot {avSlot}.");
                }
                byte[] avData = ReadBytes(plain, ref cursor, (int)avDataLen);
                byte[] avTail = ReadBytes(plain, ref cursor, 26);
                avatars[a] = new AvatarItem(avSlot, avId, avData, avTail);
            }

            _ = ReadU32(plain, ref cursor);
            _ = ReadU8(plain, ref cursor);
            _ = ReadU8(plain, ref cursor);
            _ = ReadU8(plain, ref cursor);
            _ = ReadU8(plain, ref cursor);
            byte extraSkinCount = ReadU8(plain, ref cursor);
            if (extraSkinCount != 0)
            {
                throw new InvalidDataException($"Unexpected extra skin count {extraSkinCount}.");
            }

            byte wornCount = ReadU8(plain, ref cursor);
            byte[][] worn;
            if (wornCount == 0)
            {
                worn = Array.Empty<byte[]>();
            }
            else
            {
                TownEquipmentCn115.Collection parsedWorn = TownEquipmentCn115.Parse(
                    plain.Slice(cursor).ToArray(),
                    wornCount,
                    classify ?? (_ => TownEquipmentCn115.Shape.Ordinary));
                cursor += parsedWorn.Consumed;
                worn = parsedWorn.Items.Select(item => TownEquipmentCn115.Build(new[] { item })).ToArray();
            }

            // sub_4fe21b0 post-loop trailer (14B when both list counts are 0; oddCount * 21B for WeiYang Odds)
            _ = ReadU32(plain, ref cursor);
            byte equipTrailIds = ReadU8(plain, ref cursor);
            for (int k = 0; k < equipTrailIds; k++)
            {
                _ = ReadU32(plain, ref cursor);
            }
            _ = ReadBytes(plain, ref cursor, 8);
            byte equipTrailExtra = ReadU8(plain, ref cursor);
            OddItem[]? oddItems = equipTrailExtra > 0 ? new OddItem[equipTrailExtra] : null;
            for (int k = 0; k < equipTrailExtra; k++)
            {
                byte oddSlot = ReadU8(plain, ref cursor);
                uint oddItemId = ReadU32(plain, ref cursor);
                byte[] oddData = ReadBytes(plain, ref cursor, 16);
                oddItems![k] = new OddItem(oddSlot, oddItemId, oddData);
            }

            _ = ReadU16(plain, ref cursor);

            byte skillCount = ReadU8(plain, ref cursor);
            byte pageIndex = ReadU8(plain, ref cursor);
            var skills = new SkillEntry[skillCount];
            for (int s = 0; s < skillCount; s++)
            {
                byte skSlot = ReadU8(plain, ref cursor);
                ushort skId = ReadU16(plain, ref cursor);
                byte skLv = ReadU8(plain, ref cursor);
                skills[s] = new SkillEntry(skSlot, skId, skLv);
            }

            var enhancements = new EnhancementEntry[3];
            for (int e = 0; e < 3; e++)
            {
                enhancements[e] = new EnhancementEntry(ReadU16(plain, ref cursor), ReadU32(plain, ref cursor));
            }
            var evolutions = new EvolutionEntry[5];
            for (int v = 0; v < 5; v++)
            {
                evolutions[v] = new EvolutionEntry(ReadU16(plain, ref cursor), ReadU32(plain, ref cursor), ReadU8(plain, ref cursor));
            }
            _ = ReadU32(plain, ref cursor);

            uint buffCount = ReadU32(plain, ref cursor);
            for (uint b = 0; b < buffCount; b++)
            {
                _ = ReadU32(plain, ref cursor);
            }
            for (int k = 0; k < 5; k++)
            {
                _ = ReadU32(plain, ref cursor);
            }
            byte[] rawNameTag = ReadBytes(plain, ref cursor, 8);
            byte[]? nameTag = rawNameTag.Any(b => b != 0) ? rawNameTag : null;
            _ = ReadBytes(plain, ref cursor, 8);
            _ = ReadU8(plain, ref cursor);

            for (int t = 0; t < 4; t++)
            {
                _ = ReadU32(plain, ref cursor);
            }

            companions[i] = new CompanionSnapshot(
                slotIndex, nameBytes, uid, level, job, growth, awakening,
                combat, avatars, worn, pageIndex, skills, enhancements, evolutions,
                oddItems, nameTag);
        }

        if (cursor != plain.Length)
        {
            throw new InvalidDataException($"Trailing bytes in N1382: consumed={cursor} total={plain.Length}.");
        }

        return new TagInfoPacket(ownerUid, companions);
    }

    private static byte ReadU8(ReadOnlySpan<byte> buf, ref int cursor)
    {
        if (cursor + 1 > buf.Length) throw new InvalidDataException("Truncated N1382 u8.");
        return buf[cursor++];
    }

    private static ushort ReadU16(ReadOnlySpan<byte> buf, ref int cursor)
    {
        if (cursor + 2 > buf.Length) throw new InvalidDataException("Truncated N1382 u16.");
        ushort v = BinaryPrimitives.ReadUInt16LittleEndian(buf.Slice(cursor, 2));
        cursor += 2;
        return v;
    }

    private static uint ReadU32(ReadOnlySpan<byte> buf, ref int cursor)
    {
        if (cursor + 4 > buf.Length) throw new InvalidDataException("Truncated N1382 u32.");
        uint v = BinaryPrimitives.ReadUInt32LittleEndian(buf.Slice(cursor, 4));
        cursor += 4;
        return v;
    }

    private static byte[] ReadBytes(ReadOnlySpan<byte> buf, ref int cursor, int count)
    {
        if (count < 0 || cursor + count > buf.Length) throw new InvalidDataException($"Truncated N1382 blob ({count}B).");
        byte[] result = buf.Slice(cursor, count).ToArray();
        cursor += count;
        return result;
    }
}
