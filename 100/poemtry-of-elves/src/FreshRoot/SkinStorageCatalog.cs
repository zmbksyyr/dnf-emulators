#nullable enable annotations
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace FreshRoot;

// 110CN 皮肤仓库（Skin Storage）运行时数据。角色级数据存入 StateJson 的
// "skin_storage" 节点，账号级数据存入 store.json 的 AccountSkinStorage。
public sealed class OwnedSkinEntry
{
    public byte Type { get; set; }
    public uint SkinId { get; set; }
    public long ExpiresAt { get; set; }
}

public sealed class EmoticonShortcutEntry
{
    public uint SkinId { get; set; }
    public string KeywordBase64 { get; set; } = "";
}

public sealed class RecentAddedSkinEntry
{
    public byte Type { get; set; }
    public uint SkinId { get; set; }
}

public sealed class CharacterSkinState
{
    public List<OwnedSkinEntry> Owned { get; set; } = new();
    public uint PartyFrame { get; set; } = SkinStorageRules.DefaultPartyFrame;
    public uint PartyRequestFrame { get; set; } = SkinStorageRules.DefaultRequestFrame;
    public uint CharacterInfoBg { get; set; } = SkinStorageRules.DefaultCharacterInfoBg;
    public uint PartyListFrame { get; set; } = SkinStorageRules.DefaultPartyListFrame;
    public List<uint> SkillCutIns { get; set; } = new() { SkinStorageRules.DefaultSkillCutIn };
    public uint DamageFont { get; set; } = SkinStorageRules.DefaultDamageFont;
    public List<uint> EmoticonSlots { get; set; } = new() { 0, 0, 0, 0 };
    public uint WeaponSkin { get; set; }
    public uint BuffDamageFont { get; set; } = SkinStorageRules.DefaultBuffDamageFont;
    public uint Spray { get; set; } = SkinStorageRules.DefaultSpray;
    public ushort EmotionId { get; set; }
    public List<EmoticonShortcutEntry> EmoticonShortcuts { get; set; } = new();
    public List<RecentAddedSkinEntry> RecentAdded { get; set; } = new();
}

public sealed class AccountSkinState
{
    // Not serialized. A missing snapshot and a failed read are distinct.
    internal string? LoadedFor;
    internal byte[]? Original;
    public List<OwnedSkinEntry> Owned { get; set; } = new();
    public List<EmoticonShortcutEntry> EmoticonShortcuts { get; set; } = new();
}

public sealed class SkinVoucherDef
{
    public byte SkinType { get; init; }
    public uint[] SkinIds { get; init; } = Array.Empty<uint>();
    public bool IsAccount { get; init; }
    public int ExpKind { get; init; }
    public long ExpValue { get; init; }
    public string[] Places { get; init; } = Array.Empty<string>();
    public bool IsEmotionExpression { get; init; }
    public int MinLevel { get; init; } = 1;
    public int StackLimit { get; init; } = 1;
    public ushort UsableJobs { get; init; } = ushort.MaxValue;
}

public sealed class SkinStorageRefusal : Exception
{
    public ushort Error { get; }
    public SkinStorageRefusal(ushort error, string message) : base(message) => Error = error;
}

// 由 Script.pvf 导出的 110CN 皮肤目录（list/skin.lst、skillcutscenejobtable.etc、
// weaponskincontainer.etc、weaponskiniteminfo.dat、emotionexpressiondata.etc 以及
// 所有 [add skin storage] / [use emotion expression] 皮肤券定义）。
public sealed class SkinStorageCatalog
{
    private sealed class RawVoucher
    {
        public int Type { get; set; }
        public uint[] Skins { get; set; } = Array.Empty<uint>();
        public bool Account { get; set; }
        public int ExpKind { get; set; }
        public long ExpValue { get; set; }
        public string[] Places { get; set; } = Array.Empty<string>();
        public bool Emotion { get; set; }
        public int Min { get; set; } = 1;
        public int Stack { get; set; } = 1;
        public ushort Jobs { get; set; } = ushort.MaxValue;
    }

    private sealed class RawFile
    {
        public Dictionary<uint, int[]>? Skins { get; set; }
        public Dictionary<uint, uint>? CutInSkinToGroup { get; set; }
        public List<uint[]>? CutInGroupJobToSkin { get; set; }
        public Dictionary<uint, uint[]>? Recipes { get; set; }
        public uint[]? WeaponCandidates { get; set; }
        public Dictionary<ushort, bool>? Emotions { get; set; }
        public Dictionary<uint, RawVoucher>? Vouchers { get; set; }
    }

    private static readonly Lazy<SkinStorageCatalog> LazyInstance = new(() => new SkinStorageCatalog());
    public static SkinStorageCatalog Current => LazyInstance.Value;

    private readonly Dictionary<uint, (byte Type, byte SubType)> _skins = new();
    private readonly Dictionary<uint, uint> _cutInSkinToGroup = new();
    private readonly Dictionary<(uint GroupId, byte Job), uint> _cutInGroupJobToSkin = new();
    private readonly Dictionary<uint, (uint Result, uint Material, uint Count)> _recipes = new();
    private readonly HashSet<uint> _weaponCandidates = new();
    private readonly Dictionary<ushort, bool> _emotions = new();
    private readonly Dictionary<uint, SkinVoucherDef> _vouchers = new();

    public int SkinCount => _skins.Count;
    public int VoucherCount => _vouchers.Count;
    public int WeaponCandidateCount => _weaponCandidates.Count;
    public int EmotionCount => _emotions.Count;

    private SkinStorageCatalog()
    {
        using var stream = typeof(SkinStorageCatalog).Assembly.GetManifestResourceStream("FreshRoot.skin-catalog.json.gz")
            ?? throw new InvalidOperationException("FreshRoot.skin-catalog.json.gz is missing");
        using var gz = new GZipStream(stream, CompressionMode.Decompress);
        var raw = JsonSerializer.Deserialize<RawFile>(gz, new JsonSerializerOptions { PropertyNameCaseInsensitive = true })
            ?? new RawFile();
        if (raw.Skins != null)
        {
            foreach (var (id, row) in raw.Skins)
            {
                if (id == 0 || row == null || row.Length < 1) continue;
                _skins[id] = ((byte)row[0], row.Length > 1 ? (byte)row[1] : (byte)0);
            }
        }
        if (raw.CutInSkinToGroup != null)
            foreach (var (id, group) in raw.CutInSkinToGroup) _cutInSkinToGroup[id] = group;
        if (raw.CutInGroupJobToSkin != null)
        {
            foreach (var row in raw.CutInGroupJobToSkin)
            {
                if (row == null || row.Length < 3 || row[0] == 0) continue;
                _cutInGroupJobToSkin[(row[0], (byte)row[1])] = row[2];
            }
        }
        if (raw.Recipes != null)
        {
            foreach (var (mode, row) in raw.Recipes)
            {
                if (mode == 0 || row == null || row.Length < 3) continue;
                _recipes[mode] = (row[0], row[1], row[2]);
            }
        }
        if (raw.WeaponCandidates != null)
            foreach (uint id in raw.WeaponCandidates)
                if (id != 0) _weaponCandidates.Add(id);
        if (raw.Emotions != null)
            foreach (var (id, unlock) in raw.Emotions) _emotions[id] = unlock;
        if (raw.Vouchers != null)
        {
            foreach (var (itemId, voucher) in raw.Vouchers)
            {
                if (itemId == 0 || voucher == null || voucher.Type > SkinStorageRules.TypeSpray || voucher.Skins.Length == 0) continue;
                var places = voucher.Places.Length == 0 ? new[] { "village", "seria room" } : voucher.Places;
                _vouchers[itemId] = new SkinVoucherDef
                {
                    SkinType = (byte)voucher.Type,
                    SkinIds = voucher.Skins,
                    IsAccount = voucher.Account,
                    ExpKind = voucher.ExpKind,
                    ExpValue = voucher.ExpValue,
                    Places = places,
                    IsEmotionExpression = voucher.Emotion,
                    MinLevel = Math.Max(1, voucher.Min),
                    StackLimit = Math.Max(1, voucher.Stack),
                    UsableJobs = voucher.Jobs == 0 ? ushort.MaxValue : voucher.Jobs
                };
            }
        }
    }

    public bool TryGetSkin(uint skinId, out byte type, out byte subType)
    {
        if (_skins.TryGetValue(skinId, out var row)) { type = row.Type; subType = row.SubType; return true; }
        type = 0; subType = 0; return false;
    }

    public uint ToCutInGroupId(uint skinId)
        => _cutInSkinToGroup.TryGetValue(skinId, out uint group) ? group : skinId;

    public uint ResolveCutInForJob(byte job, uint skinOrGroupId)
    {
        uint groupId = ToCutInGroupId(skinOrGroupId);
        if (_cutInGroupJobToSkin.TryGetValue((groupId, job), out uint mapped)) return mapped;
        return skinOrGroupId;
    }

    public bool TryGetWeaponRecipe(uint makeMode, out uint result, out uint material, out uint count)
    {
        if (_recipes.TryGetValue(makeMode, out var row))
        {
            result = row.Result; material = row.Material; count = row.Count; return true;
        }
        if (makeMode == 1) { result = 490012391; material = 490704427; count = 1; return true; }
        if (makeMode == 2) { result = 10308800; material = 490704411; count = 1; return true; }
        result = 0; material = 0; count = 0; return false;
    }

    public bool IsWeaponCandidate(uint equipmentTemplateId)
        => _weaponCandidates.Count == 0 || _weaponCandidates.Contains(equipmentTemplateId);

    public bool IsKnownEmotion(ushort emotionId, out bool requiresUnlock)
        => _emotions.TryGetValue(emotionId, out requiresUnlock);

    public SkinVoucherDef? GetVoucher(long itemId)
        => itemId > 0 && itemId <= uint.MaxValue && _vouchers.TryGetValue((uint)itemId, out var def) ? def : null;

    public static bool IsVoucherAction(uint action) => action is 200 or 203 or 264;
}

public static class SkinStorageRules
{
    public const byte TypePartyFrame = 0;
    public const byte TypeSkillCutIn = 1;
    public const byte TypeDamageFont = 2;
    public const byte TypeEmoticon = 3;
    public const byte TypeWeaponSkin = 4;
    public const byte TypeEmotionExpression = 5;
    public const byte TypeBuffDamageFont = 6;
    public const byte TypeSpray = 7;

    public const byte PartyFrameSubTypeMain = 0;
    public const byte PartyFrameSubTypeCharInfoBg = 1;
    public const byte PartyFrameSubTypeRequest = 2;
    public const byte PartyFrameSubTypeList = 3;

    public const uint DefaultPartyFrame = 20000;
    public const uint DefaultSkillCutIn = 30000;
    public const uint DefaultDamageFont = 1;
    public const uint DefaultRequestFrame = 50000;
    public const uint DefaultCharacterInfoBg = 60000;
    public const uint DefaultSpray = 70000;
    public const uint DefaultPartyListFrame = 80000;
    public const uint DefaultBuffDamageFont = 99999999;

    public const int MaxRecentAdded = 20;
    public const int MaxEmoticonShortcuts = 100;

    public static bool IsActive(OwnedSkinEntry entry, long nowUnix)
        => entry.ExpiresAt == 0 || entry.ExpiresAt > nowUnix;

    public static long ComputeExpiresAt(int expKind, long value, long nowUnix)
    {
        return expKind switch
        {
            0 => 0,
            1 => value <= 0 ? 0 : checked(nowUnix + value * 86400L),
            2 => value,
            3 => NextMonthlyFatigueResetUnix(nowUnix),
            _ => 0
        };
    }

    public static long NextMonthlyFatigueResetUnix(long nowUnix)
    {
        var cst = DateTimeOffset.FromUnixTimeSeconds(nowUnix).ToOffset(TimeSpan.FromHours(8));
        var resetThisMonth = new DateTimeOffset(cst.Year, cst.Month, 1, 6, 0, 0, TimeSpan.FromHours(8));
        var nextReset = cst < resetThisMonth ? resetThisMonth : resetThisMonth.AddMonths(1);
        return nextReset.ToUnixTimeSeconds();
    }

    public static CharacterSkinState NormalizeCharacter(CharacterSkinState? raw, long nowUnix, bool pruneExpired = true)
    {
        raw ??= new CharacterSkinState();
        var owned = new List<OwnedSkinEntry>();
        if (raw.Owned != null)
        {
            foreach (var row in raw.Owned)
            {
                if (row == null || row.SkinId == 0 || row.Type > TypeSpray) continue;
                if (pruneExpired && !IsActive(row, nowUnix)) continue;
                owned.Add(new OwnedSkinEntry { Type = row.Type, SkinId = row.SkinId, ExpiresAt = row.ExpiresAt });
            }
        }
        var cutIns = raw.SkillCutIns == null ? new List<uint>() : raw.SkillCutIns.Where(id => id != 0).Distinct().ToList();
        if (cutIns.Count == 0) cutIns.Add(DefaultSkillCutIn);
        var slots = new List<uint>(4);
        for (int i = 0; i < 4; i++)
            slots.Add(raw.EmoticonSlots != null && i < raw.EmoticonSlots.Count ? raw.EmoticonSlots[i] : 0u);
        var shortcuts = raw.EmoticonShortcuts == null
            ? new List<EmoticonShortcutEntry>()
            : raw.EmoticonShortcuts.Where(s => s != null).Take(MaxEmoticonShortcuts)
                .Select(s => new EmoticonShortcutEntry { SkinId = s.SkinId, KeywordBase64 = s.KeywordBase64 ?? "" }).ToList();
        var recent = raw.RecentAdded == null
            ? new List<RecentAddedSkinEntry>()
            : raw.RecentAdded.Where(r => r != null && r.SkinId != 0 && r.Type <= TypeSpray).Take(MaxRecentAdded)
                .Select(r => new RecentAddedSkinEntry { Type = r.Type, SkinId = r.SkinId }).ToList();
        return new CharacterSkinState
        {
            Owned = owned,
            PartyFrame = raw.PartyFrame == 0 ? DefaultPartyFrame : raw.PartyFrame,
            PartyRequestFrame = raw.PartyRequestFrame == 0 ? DefaultRequestFrame : raw.PartyRequestFrame,
            CharacterInfoBg = raw.CharacterInfoBg == 0 ? DefaultCharacterInfoBg : raw.CharacterInfoBg,
            PartyListFrame = raw.PartyListFrame == 0 ? DefaultPartyListFrame : raw.PartyListFrame,
            SkillCutIns = cutIns,
            DamageFont = raw.DamageFont == 0 ? DefaultDamageFont : raw.DamageFont,
            EmoticonSlots = slots,
            WeaponSkin = raw.WeaponSkin,
            BuffDamageFont = raw.BuffDamageFont == 0 ? DefaultBuffDamageFont : raw.BuffDamageFont,
            Spray = raw.Spray == 0 ? DefaultSpray : raw.Spray,
            EmotionId = raw.EmotionId,
            EmoticonShortcuts = shortcuts,
            RecentAdded = recent
        };
    }

    public static AccountSkinState NormalizeAccount(AccountSkinState? raw, long nowUnix)
    {
        raw ??= new AccountSkinState();
        var owned = new List<OwnedSkinEntry>();
        if (raw.Owned != null)
        {
            foreach (var row in raw.Owned)
            {
                if (row == null || row.SkinId == 0 || row.Type > TypeSpray) continue;
                if (!IsActive(row, nowUnix)) continue;
                owned.Add(new OwnedSkinEntry { Type = row.Type, SkinId = row.SkinId, ExpiresAt = row.ExpiresAt });
            }
        }
        var shortcuts = raw.EmoticonShortcuts == null
            ? new List<EmoticonShortcutEntry>()
            : raw.EmoticonShortcuts.Where(s => s != null).Take(MaxEmoticonShortcuts)
                .Select(s => new EmoticonShortcutEntry { SkinId = s.SkinId, KeywordBase64 = s.KeywordBase64 ?? "" }).ToList();
        return new AccountSkinState { Owned = owned, EmoticonShortcuts = shortcuts };
    }

    private static long BetterExpiry(long existing, long incoming)
    {
        if (existing == 0 || incoming == 0) return 0;
        return Math.Max(existing, incoming);
    }

    public static bool TryMergeOwned(
        List<OwnedSkinEntry>? existing,
        byte skinType,
        IEnumerable<uint> skinIds,
        long newExpiresAt,
        long nowUnix,
        out List<OwnedSkinEntry> merged,
        out List<uint> granted)
    {
        var map = new Dictionary<(byte Type, uint Id), long>();
        if (existing != null)
        {
            foreach (var row in existing)
            {
                if (!IsActive(row, nowUnix)) continue;
                var key = (row.Type, row.SkinId);
                map[key] = map.TryGetValue(key, out long cur) ? BetterExpiry(cur, row.ExpiresAt) : row.ExpiresAt;
            }
        }
        var grantedList = new List<uint>();
        bool anyChange = false;
        foreach (uint skinId in skinIds.Distinct())
        {
            if (skinId == 0) continue;
            var key = (skinType, skinId);
            if (!map.TryGetValue(key, out long currentExpiry))
            {
                map[key] = newExpiresAt;
                grantedList.Add(skinId);
                anyChange = true;
            }
            else if (currentExpiry != 0 && (newExpiresAt == 0 || newExpiresAt > currentExpiry))
            {
                map[key] = newExpiresAt;
                grantedList.Add(skinId);
                anyChange = true;
            }
        }
        if (!anyChange)
        {
            merged = existing != null ? existing.Select(CloneOwned).ToList() : new List<OwnedSkinEntry>();
            granted = new List<uint>();
            return false;
        }
        merged = map.OrderBy(kv => kv.Key.Type).ThenBy(kv => kv.Key.Id)
            .Select(kv => new OwnedSkinEntry { Type = kv.Key.Type, SkinId = kv.Key.Id, ExpiresAt = kv.Value })
            .ToList();
        granted = grantedList;
        return true;
    }

    public static OwnedSkinEntry CloneOwned(OwnedSkinEntry e)
        => new() { Type = e.Type, SkinId = e.SkinId, ExpiresAt = e.ExpiresAt };

    public static List<RecentAddedSkinEntry> AppendRecentAdded(List<RecentAddedSkinEntry>? existing, byte type, IEnumerable<uint> skinIds)
    {
        var list = existing != null ? existing.Select(r => new RecentAddedSkinEntry { Type = r.Type, SkinId = r.SkinId }).ToList() : new List<RecentAddedSkinEntry>();
        foreach (uint id in skinIds)
        {
            list.RemoveAll(e => e.Type == type && e.SkinId == id);
            list.Insert(0, new RecentAddedSkinEntry { Type = type, SkinId = id });
        }
        if (list.Count > MaxRecentAdded) list.RemoveRange(MaxRecentAdded, list.Count - MaxRecentAdded);
        return list;
    }

    public static bool IsBuiltInDefault(byte skinType, uint skinId) => skinType switch
    {
        TypePartyFrame => skinId is DefaultPartyFrame or DefaultRequestFrame or DefaultCharacterInfoBg or DefaultPartyListFrame,
        TypeSkillCutIn => skinId == DefaultSkillCutIn,
        TypeDamageFont => skinId == DefaultDamageFont,
        TypeBuffDamageFont => skinId is DefaultDamageFont or DefaultBuffDamageFont,
        TypeSpray => skinId == DefaultSpray,
        TypeWeaponSkin => skinId == 0,
        TypeEmoticon => skinId == 0,
        _ => false
    };

    private static bool ContainsActive(List<OwnedSkinEntry>? owned, byte type, uint id, long nowUnix)
    {
        if (owned == null) return false;
        foreach (var row in owned)
            if (row.Type == type && row.SkinId == id && IsActive(row, nowUnix)) return true;
        return false;
    }

    public static bool OwnsSkin(CharacterSkinState character, AccountSkinState account, byte skinType, uint skinId, long nowUnix, byte job)
    {
        if (IsBuiltInDefault(skinType, skinId)) return true;
        byte lookupType = skinType == TypeBuffDamageFont ? TypeDamageFont : skinType;
        if (ContainsActive(character.Owned, lookupType, skinId, nowUnix)
            || ContainsActive(account.Owned, lookupType, skinId, nowUnix))
            return true;
        if (lookupType == TypeSkillCutIn)
        {
            var catalog = SkinStorageCatalog.Current;
            uint groupId = catalog.ToCutInGroupId(skinId);
            if (groupId != skinId
                && (ContainsActive(character.Owned, TypeSkillCutIn, groupId, nowUnix)
                    || ContainsActive(account.Owned, TypeSkillCutIn, groupId, nowUnix)))
                return true;
            uint jobSpecific = catalog.ResolveCutInForJob(job, skinId);
            if (jobSpecific != 0 && jobSpecific != skinId
                && (ContainsActive(character.Owned, TypeSkillCutIn, jobSpecific, nowUnix)
                    || ContainsActive(account.Owned, TypeSkillCutIn, jobSpecific, nowUnix)))
                return true;
        }
        return false;
    }

    public static bool CanJobUseWeaponSkin(byte job, uint weaponId)
    {
        if (weaponId == 0) return true;
        var catalog = SkinStorageCatalog.Current;
        return catalog.IsWeaponCandidate(weaponId) && CharStore.WeaponMatchesJob(job, weaponId);
    }

    public static byte ResolvePartyFrameSubType(uint skinId)
    {
        var catalog = SkinStorageCatalog.Current;
        if (catalog.TryGetSkin(skinId, out byte type, out byte sub) && type == TypePartyFrame)
            return sub;
        return skinId switch
        {
            DefaultPartyFrame or (>= 20000 and < 30000) or (>= 420000000 and < 430000000) => PartyFrameSubTypeMain,
            DefaultRequestFrame or (>= 50000 and < 60000) or (>= 440000000 and < 450000000) => PartyFrameSubTypeRequest,
            DefaultCharacterInfoBg or (>= 60000 and < 70000) => PartyFrameSubTypeCharInfoBg,
            DefaultPartyListFrame or (>= 80000 and < 90000) => PartyFrameSubTypeList,
            _ => PartyFrameSubTypeMain
        };
    }

    public static bool PermitsJob(ushort mask, byte job)
        => job < 16 && (mask & (1 << job)) != 0;

    public static uint[] Pad10(IEnumerable<uint> skins)
    {
        var list = skins.ToList();
        var result = new uint[10];
        for (int i = 0; i < 10; i++) result[i] = i < list.Count ? list[i] : 0u;
        return result;
    }

    public static CharacterSkinState SanitizeSelections(CharacterSkinState character, AccountSkinState account, byte job, long nowUnix)
    {
        var c = NormalizeCharacter(character, nowUnix);
        uint main = OwnsSkin(c, account, TypePartyFrame, c.PartyFrame, nowUnix, job) ? c.PartyFrame : DefaultPartyFrame;
        uint req = OwnsSkin(c, account, TypePartyFrame, c.PartyRequestFrame, nowUnix, job) ? c.PartyRequestFrame : DefaultRequestFrame;
        uint bg = OwnsSkin(c, account, TypePartyFrame, c.CharacterInfoBg, nowUnix, job) ? c.CharacterInfoBg : DefaultCharacterInfoBg;
        uint list = OwnsSkin(c, account, TypePartyFrame, c.PartyListFrame, nowUnix, job) ? c.PartyListFrame : DefaultPartyListFrame;
        var cutIns = c.SkillCutIns.Where(id => OwnsSkin(c, account, TypeSkillCutIn, id, nowUnix, job)).Distinct().ToList();
        if (cutIns.Count == 0) cutIns.Add(DefaultSkillCutIn);
        uint dmg = OwnsSkin(c, account, TypeDamageFont, c.DamageFont, nowUnix, job) ? c.DamageFont : DefaultDamageFont;
        uint buff = OwnsSkin(c, account, TypeBuffDamageFont, c.BuffDamageFont, nowUnix, job) ? c.BuffDamageFont : DefaultBuffDamageFont;
        uint weapon = c.WeaponSkin != 0 && OwnsSkin(c, account, TypeWeaponSkin, c.WeaponSkin, nowUnix, job)
            && CanJobUseWeaponSkin(job, c.WeaponSkin) ? c.WeaponSkin : 0u;
        uint spray = OwnsSkin(c, account, TypeSpray, c.Spray, nowUnix, job) ? c.Spray : DefaultSpray;
        var emo = new List<uint>(4);
        for (int i = 0; i < 4; i++)
        {
            uint id = i < c.EmoticonSlots.Count ? c.EmoticonSlots[i] : 0u;
            emo.Add(id != 0 && OwnsSkin(c, account, TypeEmoticon, id, nowUnix, job) ? id : 0u);
        }
        return new CharacterSkinState
        {
            Owned = c.Owned,
            PartyFrame = main,
            PartyRequestFrame = req,
            CharacterInfoBg = bg,
            PartyListFrame = list,
            SkillCutIns = cutIns,
            DamageFont = dmg,
            EmoticonSlots = emo,
            WeaponSkin = weapon,
            BuffDamageFont = buff,
            Spray = spray,
            EmotionId = c.EmotionId,
            EmoticonShortcuts = c.EmoticonShortcuts,
            RecentAdded = c.RecentAdded
        };
    }

    public static (CharacterSkinState Next, uint[] AckSkins, bool AppearanceChanged) ApplySelect(
        CharacterSkinState character, AccountSkinState account, int type, uint[] skins, byte job, long nowUnix)
    {
        var current = NormalizeCharacter(character, nowUnix);
        skins ??= Array.Empty<uint>();
        var catalog = SkinStorageCatalog.Current;
        switch (type)
        {
            case TypePartyFrame:
            {
                uint main = DefaultPartyFrame;
                uint req = DefaultRequestFrame;
                uint bg = DefaultCharacterInfoBg;
                uint list = DefaultPartyListFrame;
                var nonZero = skins.Where(id => id != 0).Distinct().ToArray();
                if (nonZero.Length > 4)
                    throw new SkinStorageRefusal(3, "Too many party-frame selections");
                var seen = new HashSet<byte>();
                foreach (uint id in nonZero)
                {
                    if (!OwnsSkin(current, account, TypePartyFrame, id, nowUnix, job))
                        throw new SkinStorageRefusal(21, $"Party frame {id} is not owned");
                    byte subType = ResolvePartyFrameSubType(id);
                    if (!seen.Add(subType))
                        throw new SkinStorageRefusal(3, $"Duplicate party-frame subtype {subType}");
                    switch (subType)
                    {
                        case PartyFrameSubTypeMain: main = id; break;
                        case PartyFrameSubTypeCharInfoBg: bg = id; break;
                        case PartyFrameSubTypeRequest: req = id; break;
                        case PartyFrameSubTypeList: list = id; break;
                    }
                }
                bool changed = main != current.PartyFrame;
                var next = CloneCharacter(current);
                next.PartyFrame = main;
                next.PartyRequestFrame = req;
                next.CharacterInfoBg = bg;
                next.PartyListFrame = list;
                return (next, Pad10(nonZero.Length == 0 ? new[] { DefaultPartyFrame } : nonZero), changed);
            }
            case TypeSkillCutIn:
            {
                var nonZero = skins.Where(id => id != 0).Distinct().ToArray();
                if (nonZero.Length == 0) nonZero = new[] { DefaultSkillCutIn };
                if (nonZero.Length > 10)
                    throw new SkinStorageRefusal(3, "Too many skill cut-ins");
                var canonical = new List<uint>();
                foreach (uint id in nonZero)
                {
                    if (!OwnsSkin(current, account, TypeSkillCutIn, id, nowUnix, job))
                        throw new SkinStorageRefusal(21, $"Skill cut-in {id} is not owned");
                    uint canonicalId = catalog.ToCutInGroupId(id);
                    if (!canonical.Contains(canonicalId)) canonical.Add(canonicalId);
                }
                var next = CloneCharacter(current);
                next.SkillCutIns = canonical;
                return (next, Pad10(canonical), false);
            }
            case TypeDamageFont:
            {
                uint font = skins.Length > 0 && skins[0] != 0 ? skins[0] : DefaultDamageFont;
                if (!OwnsSkin(current, account, TypeDamageFont, font, nowUnix, job))
                    throw new SkinStorageRefusal(21, $"Damage font {font} is not owned");
                var next = CloneCharacter(current);
                next.DamageFont = font;
                return (next, Pad10(new[] { font }), false);
            }
            case TypeEmoticon:
            {
                var slots = new uint[4];
                for (int i = 0; i < 4; i++)
                {
                    uint id = i < skins.Length ? skins[i] : 0u;
                    if (id != 0 && !OwnsSkin(current, account, TypeEmoticon, id, nowUnix, job))
                        throw new SkinStorageRefusal(21, $"Emoticon {id} is not owned");
                    slots[i] = id;
                }
                var next = CloneCharacter(current);
                next.EmoticonSlots = slots.ToList();
                return (next, Pad10(slots), false);
            }
            case TypeWeaponSkin:
            {
                uint weaponId = skins.Length > 0 ? skins[0] : 0u;
                if (weaponId != 0 && !OwnsSkin(current, account, TypeWeaponSkin, weaponId, nowUnix, job))
                    throw new SkinStorageRefusal(21, $"Weapon skin {weaponId} is not owned");
                if (weaponId != 0 && !CanJobUseWeaponSkin(job, weaponId))
                    throw new SkinStorageRefusal(21, $"Weapon skin {weaponId} is not usable by job {job}");
                bool changed = weaponId != current.WeaponSkin;
                var next = CloneCharacter(current);
                next.WeaponSkin = weaponId;
                return (next, Pad10(new[] { weaponId }), changed);
            }
            case TypeEmotionExpression:
                return (current, Pad10(Array.Empty<uint>()), false);
            case TypeBuffDamageFont:
            {
                uint font = skins.Length > 0 && skins[0] != 0 ? skins[0] : DefaultBuffDamageFont;
                if (!OwnsSkin(current, account, TypeBuffDamageFont, font, nowUnix, job))
                    throw new SkinStorageRefusal(21, $"Buff damage font {font} is not owned");
                var next = CloneCharacter(current);
                next.BuffDamageFont = font;
                return (next, Pad10(new[] { font }), false);
            }
            case TypeSpray:
            {
                uint sprayId = skins.Length > 0 && skins[0] != 0 ? skins[0] : DefaultSpray;
                if (!OwnsSkin(current, account, TypeSpray, sprayId, nowUnix, job))
                    throw new SkinStorageRefusal(21, $"Spray {sprayId} is not owned");
                var next = CloneCharacter(current);
                next.Spray = sprayId;
                return (next, Pad10(new[] { sprayId }), false);
            }
            default:
                throw new SkinStorageRefusal(3, $"Unsupported skin type {type}");
        }
    }

    public static CharacterSkinState CloneCharacter(CharacterSkinState c)
    {
        return new CharacterSkinState
        {
            Owned = c.Owned.Select(CloneOwned).ToList(),
            PartyFrame = c.PartyFrame,
            PartyRequestFrame = c.PartyRequestFrame,
            CharacterInfoBg = c.CharacterInfoBg,
            PartyListFrame = c.PartyListFrame,
            SkillCutIns = c.SkillCutIns.ToList(),
            DamageFont = c.DamageFont,
            EmoticonSlots = c.EmoticonSlots.ToList(),
            WeaponSkin = c.WeaponSkin,
            BuffDamageFont = c.BuffDamageFont,
            Spray = c.Spray,
            EmotionId = c.EmotionId,
            EmoticonShortcuts = c.EmoticonShortcuts.Select(s => new EmoticonShortcutEntry { SkinId = s.SkinId, KeywordBase64 = s.KeywordBase64 }).ToList(),
            RecentAdded = c.RecentAdded.Select(r => new RecentAddedSkinEntry { Type = r.Type, SkinId = r.SkinId }).ToList()
        };
    }
}
