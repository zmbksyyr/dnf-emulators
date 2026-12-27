#nullable enable annotations
using System;
using System.Collections.Generic;
using System.Linq;

namespace FreshRoot;

// 110CN 皮肤仓库协议编解码（与客户端 DNF.exe 反编译格式一致）：
// N1545 SKIN_CARGO_INFO（拥有列表）、N1546 SELECT_SKIN_LIST（已选列表）、
// N1547 RECENT_ADDED_SKIN_LIST、ACK1565/ACK1591/ACK2038/ACK2139/ACK254、
// N1523/SEND_EMOTICON、N2251 快捷语、N2434 喷漆区域广播、C507 皮肤券 ACK。
public static class SkinStoragePackets
{
    public const ushort SkinCargoInfoOpcode = 1545;
    public const ushort SelectedSkinListOpcode = 1546;
    public const ushort RecentAddedSkinOpcode = 1547;
    public const ushort SelectSkinOpcode = 1565;
    public const ushort MakeSkinOpcode = 1591;
    public const ushort SendEmoticonOpcode = 1551;
    public const ushort EmoticonNoticeOpcode = 1523;
    public const ushort EmoticonShortcutOpcode = 2038;
    public const ushort EmoticonShortcutNoticeOpcode = 2251;
    public const ushort UseSprayOpcode = 2139;
    public const ushort SprayInAreaNoticeOpcode = 2434;
    public const ushort ChangeEmotionOpcode = 254;

    public const byte ModeAll = 8;

    private static readonly byte[] CargoAllOrder = { 0, 1, 2, 3, 4, 5, 7 };

    private static uint ClampWireExpiry(long unixSeconds)
    {
        if (unixSeconds <= 0) return 0;
        return unixSeconds >= uint.MaxValue ? uint.MaxValue : (uint)unixSeconds;
    }

    // 本服客户端为 100CN 版本：头像框只有主边框(20000)与申请边框(50000)两类，
    // 没有 110CN 新增的角色信息背景(60000)/组队列表边框(80000)。
    public static readonly byte[] SyncTypes = { 0, 1, 2, 3, 4 };

    private static uint[] BuiltInDefaultsForType(byte skinType) => skinType switch
    {
        SkinStorageRules.TypePartyFrame => new[]
        {
            SkinStorageRules.DefaultPartyFrame, SkinStorageRules.DefaultRequestFrame
        },
        SkinStorageRules.TypeSkillCutIn => new[] { SkinStorageRules.DefaultSkillCutIn },
        SkinStorageRules.TypeDamageFont => new[] { SkinStorageRules.DefaultDamageFont },
        _ => Array.Empty<uint>()
    };

    private static void WriteOwnedBlock(List<byte> w, byte skinType, CharacterSkinState character, AccountSkinState account, long nowUnix)
    {
        var charMap = new SortedDictionary<uint, uint>();
        foreach (uint id in BuiltInDefaultsForType(skinType)) charMap[id] = 0;
        if (character.Owned != null)
        {
            foreach (var row in character.Owned)
            {
                if (row == null || row.Type != skinType || !SkinStorageRules.IsActive(row, nowUnix)) continue;
                uint wireExp = ClampWireExpiry(row.ExpiresAt);
                charMap[row.SkinId] = charMap.TryGetValue(row.SkinId, out uint prev) && prev == 0 ? 0u : wireExp;
            }
        }
        var accMap = new SortedDictionary<uint, uint>();
        if (account.Owned != null)
        {
            foreach (var row in account.Owned)
            {
                if (row == null || row.Type != skinType || !SkinStorageRules.IsActive(row, nowUnix)) continue;
                accMap[row.SkinId] = ClampWireExpiry(row.ExpiresAt);
            }
        }
        Wire.PutU16(w, (ushort)Math.Min(charMap.Count, ushort.MaxValue));
        foreach (var kv in charMap)
        {
            Wire.PutU32(w, kv.Key);
            if (skinType != SkinStorageRules.TypeWeaponSkin) Wire.PutU32(w, kv.Value);
        }
        Wire.PutU16(w, (ushort)Math.Min(accMap.Count, ushort.MaxValue));
        foreach (var kv in accMap)
        {
            Wire.PutU32(w, kv.Key);
            Wire.PutU32(w, kv.Value);
        }
    }

    public static byte[] OwnedSingle(byte skinType, CharacterSkinState character, AccountSkinState account, long nowUnix)
    {
        var w = new List<byte> { skinType };
        WriteOwnedBlock(w, skinType, character, account, nowUnix);
        return w.ToArray();
    }

    public static byte[] OwnedAll(CharacterSkinState character, AccountSkinState account, long nowUnix)
    {
        var w = new List<byte> { ModeAll };
        foreach (byte type in CargoAllOrder)
            WriteOwnedBlock(w, type, character, account, nowUnix);
        return w.ToArray();
    }

    // 100CN 客户端只支持按类型发送的 N1546（不支持 mode=8）：
    // type0 = 主边框 + 申请边框两个 U32；type1 = U16 数量 + U32[]；type2/4 = U32；type3 = 4×U32。
    public static byte[] SelectedSingle(byte type, CharacterSkinState c)
    {
        var w = new List<byte> { type };
        switch (type)
        {
            case SkinStorageRules.TypePartyFrame:
                Wire.PutU32(w, c.PartyFrame == 0 ? SkinStorageRules.DefaultPartyFrame : c.PartyFrame);
                Wire.PutU32(w, c.PartyRequestFrame == 0 ? SkinStorageRules.DefaultRequestFrame : c.PartyRequestFrame);
                break;
            case SkinStorageRules.TypeSkillCutIn:
            {
                var cutIns = c.SkillCutIns == null || c.SkillCutIns.Count == 0
                    ? new List<uint> { SkinStorageRules.DefaultSkillCutIn }
                    : c.SkillCutIns;
                int cutCount = Math.Min(cutIns.Count, 10);
                Wire.PutU16(w, (ushort)cutCount);
                for (int i = 0; i < cutCount; i++) Wire.PutU32(w, cutIns[i]);
                break;
            }
            case SkinStorageRules.TypeDamageFont:
                Wire.PutU32(w, c.DamageFont == 0 ? SkinStorageRules.DefaultDamageFont : c.DamageFont);
                break;
            case SkinStorageRules.TypeEmoticon:
                for (int i = 0; i < 4; i++)
                    Wire.PutU32(w, c.EmoticonSlots != null && i < c.EmoticonSlots.Count ? c.EmoticonSlots[i] : 0u);
                break;
            case SkinStorageRules.TypeWeaponSkin:
                Wire.PutU32(w, c.WeaponSkin);
                break;
        }
        return w.ToArray();
    }

    public static byte[] SelectedAll(CharacterSkinState c)
    {
        var w = new List<byte> { ModeAll };
        // type 0: 4 * U32 (主边框/申请框/角色信息背景/列表边框)
        Wire.PutU32(w, c.PartyFrame == 0 ? SkinStorageRules.DefaultPartyFrame : c.PartyFrame);
        Wire.PutU32(w, c.PartyRequestFrame == 0 ? SkinStorageRules.DefaultRequestFrame : c.PartyRequestFrame);
        Wire.PutU32(w, c.CharacterInfoBg == 0 ? SkinStorageRules.DefaultCharacterInfoBg : c.CharacterInfoBg);
        Wire.PutU32(w, c.PartyListFrame == 0 ? SkinStorageRules.DefaultPartyListFrame : c.PartyListFrame);
        // type 1: U16 数量 + U32 * 数量（最多10）
        var cutIns = c.SkillCutIns == null || c.SkillCutIns.Count == 0
            ? new List<uint> { SkinStorageRules.DefaultSkillCutIn }
            : c.SkillCutIns;
        int cutCount = Math.Min(cutIns.Count, 10);
        Wire.PutU16(w, (ushort)cutCount);
        for (int i = 0; i < cutCount; i++) Wire.PutU32(w, cutIns[i]);
        // type 2: 伤害字体
        Wire.PutU32(w, c.DamageFont == 0 ? SkinStorageRules.DefaultDamageFont : c.DamageFont);
        // type 3: 4 * U32 表情槽
        for (int i = 0; i < 4; i++)
            Wire.PutU32(w, c.EmoticonSlots != null && i < c.EmoticonSlots.Count ? c.EmoticonSlots[i] : 0u);
        // type 4: 武器皮肤
        Wire.PutU32(w, c.WeaponSkin);
        // type 6: Buff 伤害字体
        Wire.PutU32(w, c.BuffDamageFont == 0 ? SkinStorageRules.DefaultBuffDamageFont : c.BuffDamageFont);
        // type 7: 喷漆
        Wire.PutU32(w, c.Spray == 0 ? SkinStorageRules.DefaultSpray : c.Spray);
        return w.ToArray();
    }

    public static byte[] RecentAdded(List<RecentAddedSkinEntry>? entries)
    {
        int count = Math.Min(entries?.Count ?? 0, byte.MaxValue);
        var w = new List<byte> { (byte)count };
        for (int i = 0; i < count; i++)
        {
            w.Add(entries![i].Type);
            Wire.PutU32(w, entries[i].SkinId);
        }
        return w.ToArray();
    }

    public static byte[] ShortcutNotice(bool isAccount, List<EmoticonShortcutEntry>? entries)
    {
        int count = Math.Min(entries?.Count ?? 0, SkinStorageRules.MaxEmoticonShortcuts);
        var w = new List<byte> { isAccount ? (byte)1 : (byte)0, (byte)count };
        for (int i = 0; i < count; i++)
        {
            var e = entries![i];
            Wire.PutU32(w, e.SkinId);
            byte[] kw;
            try { kw = Convert.FromBase64String(e.KeywordBase64 ?? ""); }
            catch { kw = Array.Empty<byte>(); }
            var padded = new byte[21];
            Array.Copy(kw, padded, Math.Min(kw.Length, 21));
            w.AddRange(padded);
        }
        return w.ToArray();
    }

    public static byte[] SelectSkinAccepted(int type, uint[] skins)
    {
        var w = new List<byte> { 1 };
        Wire.PutI32(w, type);
        for (int i = 0; i < 10; i++)
            Wire.PutU32(w, skins != null && i < skins.Length ? skins[i] : 0u);
        return w.ToArray();
    }

    public static byte[] SelectSkinRejected(ushort errorCode)
    {
        var w = new List<byte> { 0 };
        Wire.PutU16(w, errorCode);
        return w.ToArray();
    }

    public static byte[] MakeSkinAccepted() => new byte[] { 1 };

    public static byte[] MakeSkinRejected(ushort errorCode)
    {
        var w = new List<byte> { 0 };
        Wire.PutU16(w, errorCode);
        return w.ToArray();
    }

    public static byte[] EmoticonNotice(ushort characterId, uint skinId)
    {
        var w = new List<byte>();
        Wire.PutU16(w, characterId);
        Wire.PutU32(w, skinId);
        return w.ToArray();
    }

    public static byte[] EmoticonShortcutAccepted() => new byte[] { 1 };

    public static byte[] EmoticonShortcutRejected(ushort errorCode)
    {
        var w = new List<byte> { 0 };
        Wire.PutU16(w, errorCode);
        return w.ToArray();
    }

    public static byte[] UseSprayAccepted() => new byte[] { 1 };

    public static byte[] UseSprayRejected(ushort errorCode)
    {
        var w = new List<byte> { 0 };
        Wire.PutU16(w, errorCode);
        return w.ToArray();
    }

    public static byte[] SprayInAreaNotice(int mode, ushort characterId, uint skinId, int townId, int areaId, int posX, int posY, byte facing, uint spraySeqId)
    {
        var w = new List<byte>();
        Wire.PutI32(w, mode);
        Wire.PutI32(w, 1);
        Wire.PutU16(w, characterId);
        Wire.PutU32(w, skinId);
        Wire.PutI32(w, townId);
        Wire.PutI32(w, areaId);
        Wire.PutI32(w, posX);
        Wire.PutI32(w, posY);
        w.Add(facing);
        Wire.PutU32(w, spraySeqId);
        return w.ToArray();
    }

    public static byte[] ChangeEmotionAccepted(ushort emotionId)
    {
        var w = new List<byte> { 1 };
        Wire.PutU16(w, emotionId);
        return w.ToArray();
    }

    public static byte[] ChangeEmotionRejected(ushort errorCode)
    {
        var w = new List<byte> { 0 };
        Wire.PutU16(w, errorCode);
        return w.ToArray();
    }

    public static byte[] VoucherAccepted(ushort slot, byte list, uint action)
    {
        var w = new List<byte> { 1 };
        Wire.PutU16(w, slot);
        w.Add(list);
        Wire.PutU32(w, action);
        return w.ToArray();
    }

    public static byte[] VoucherRejected(ushort slot, byte list, uint action)
    {
        var w = new List<byte> { 0 };
        Wire.PutU16(w, 0);
        Wire.PutU16(w, slot);
        w.Add(list);
        Wire.PutU32(w, action);
        return w.ToArray();
    }
}
