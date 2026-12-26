#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using DNF115CN.Persistence;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

public sealed record PvfGuildNpcLevelDef(
    int CurrentLevel,
    int CurrentGrade,
    int RequiredGrade,
    int RequiredLevel,
    int FundsCost,
    int CrystalCost,
    int DurationSeconds);

public sealed record PvfGuildNpcDef(
    int NpcId,
    string Key,
    bool IsContract,
    int MaxLevel,
    IReadOnlyDictionary<int, PvfGuildNpcLevelDef> Levels);

public sealed record PvfGuildBenefitDef(
    int BenefitId,
    int NpcId,
    int RequiredNpcLevel,
    bool IsCommon,
    string BenefitType,
    string CostType,
    int CostAmount,
    string SecondCostType,
    int SecondCostAmount,
    int DurationMinutes,
    int Param1,
    int Param2,
    int Param3);

public sealed record PvfGuildContentDef(
    int ContentId,
    int Kind,
    int Value,
    int Days,
    int CurrencyType,
    int ItemId,
    int Flag,
    int Cost);

public sealed record PvfGuildCargoUpgradeTier(
    int CurrentSlots,
    int GoldCost,
    int MileageCost,
    int ClearCubeCost,
    int AddSlots);

/// <summary>
/// Parses real CN115 PVF guild definitions from etc/guild.etc and etc/guildreform.etc:
/// founding gold, guild level/exp table (5 grades x 10 levels), all 8 guild hall NPCs (400001060..400001067),
/// NPC upgrade/contract costs, all NPC benefits (1001..8008), 16 trainer buffs (5001..5016),
/// contribution &amp; weekly reward thresholds, cargo upgrade tiers &amp; rarity restrictions,
/// and guild contents shop items ([guild contents list]).
/// </summary>
public sealed class PvfGuildCatalog
{
    public const int DefaultFoundingGold = 300000;
    public const int DefaultGuildMailFee = 50000;
    public const uint GuildCoinItemId = 490011648u;
    public const uint PureWillCrystalItemId = 490013121u;
    public const uint ClearCubeFragmentItemId = 3261u;
    public const int DefaultMaxCrystal = 5000;
    public const int DefaultWeeklyContribAim = 1100;
    public const uint DefaultWeeklyContribRewardItemId = 10153528u;
    public const uint DefaultWeeklyContribRewardCount = 1u;
    public const int DefaultContribProperDungeonClear = 10;
    public const int DefaultContribDonate = 1000;
    public const int DefaultMileagePerDungeonClear = 10;
    public const int DefaultCargoSizeLimit = 56;
    public const int DefaultWeeklyResetDayOfWeek = 4; // Thursday
    public const int DefaultDailyAttendanceNpcBonusHours = 1;
    public const int DefaultPublicFundsPercentage = 10;
    public const int DefaultNpcContractLimitDays = 90;

    public static readonly int[] AllNpcIds =
    {
        400001060, 400001061, 400001062, 400001063,
        400001064, 400001065, 400001066, 400001067
    };

    public int FoundingGold { get; }
    public int GuildMailFee { get; }
    public Cn110GuildCombatBonus StatBuff { get; }
    public long StatBuffDailyFunds { get; }
    public int MaxCrystal { get; }
    public int WeeklyContribAim { get; }
    public uint WeeklyContribRewardItemId { get; }
    public uint WeeklyContribRewardCount { get; }
    public int ContribProperDungeonClear { get; }
    public int ContribDonate { get; }
    public int MileagePerDungeonClear { get; }
    public int CargoSizeLimit { get; }
    public int WeeklyResetDayOfWeek { get; }
    public int DailyAttendanceNpcBonusHours { get; }
    public int PublicFundsPercentage { get; }
    public int NpcContractLimitDays { get; }
    public IReadOnlyList<bool> CargoUnavailableEquipmentRarities { get; }
    public IReadOnlyList<PvfGuildCargoUpgradeTier> CargoUpgradeTiers { get; }
    public IReadOnlyDictionary<string, string> HallSettings { get; }
    public IReadOnlyDictionary<int, Cn110GuildCombatBonus> CoachBuffs { get; }
    public IReadOnlyList<Cn110GuildCombatBonus> TrainerSlotBuffs { get; }
    public IReadOnlyDictionary<int, PvfGuildNpcDef> Npcs { get; }
    public IReadOnlyDictionary<(int Level, int Days), int> ContractCosts { get; }
    public IReadOnlyDictionary<int, PvfGuildBenefitDef> Benefits { get; }
    public IReadOnlyDictionary<int, PvfGuildContentDef> Contents { get; }
    public IReadOnlyDictionary<(int Grade, int Level), long> GuildLevelExp { get; }
    public bool LoadedFromPvf { get; }

    private PvfGuildCatalog(
        int foundingGold,
        int guildMailFee,
        Cn110GuildCombatBonus statBuff,
        long statBuffDailyFunds,
        int maxCrystal,
        int weeklyContribAim,
        uint weeklyContribRewardItemId,
        uint weeklyContribRewardCount,
        int contribProperDungeonClear,
        int contribDonate,
        int mileagePerDungeonClear,
        int cargoSizeLimit,
        int weeklyResetDayOfWeek,
        int dailyAttendanceNpcBonusHours,
        int publicFundsPercentage,
        int npcContractLimitDays,
        IReadOnlyList<bool> cargoUnavailableEquipmentRarities,
        IReadOnlyList<PvfGuildCargoUpgradeTier> cargoUpgradeTiers,
        IReadOnlyDictionary<string, string> hallSettings,
        IReadOnlyDictionary<int, Cn110GuildCombatBonus> coachBuffs,
        IReadOnlyList<Cn110GuildCombatBonus> trainerSlotBuffs,
        IReadOnlyDictionary<int, PvfGuildNpcDef> npcs,
        IReadOnlyDictionary<(int Level, int Days), int> contractCosts,
        IReadOnlyDictionary<int, PvfGuildBenefitDef> benefits,
        IReadOnlyDictionary<int, PvfGuildContentDef> contents,
        IReadOnlyDictionary<(int Grade, int Level), long> guildLevelExp,
        bool loadedFromPvf)
    {
        FoundingGold = foundingGold;
        GuildMailFee = guildMailFee;
        StatBuff = statBuff;
        StatBuffDailyFunds = statBuffDailyFunds;
        MaxCrystal = maxCrystal;
        WeeklyContribAim = weeklyContribAim;
        WeeklyContribRewardItemId = weeklyContribRewardItemId;
        WeeklyContribRewardCount = weeklyContribRewardCount;
        ContribProperDungeonClear = contribProperDungeonClear;
        ContribDonate = contribDonate;
        MileagePerDungeonClear = mileagePerDungeonClear;
        CargoSizeLimit = cargoSizeLimit;
        WeeklyResetDayOfWeek = weeklyResetDayOfWeek;
        DailyAttendanceNpcBonusHours = dailyAttendanceNpcBonusHours;
        PublicFundsPercentage = publicFundsPercentage;
        NpcContractLimitDays = npcContractLimitDays;
        CargoUnavailableEquipmentRarities = cargoUnavailableEquipmentRarities;
        CargoUpgradeTiers = cargoUpgradeTiers;
        HallSettings = hallSettings;
        CoachBuffs = coachBuffs;
        TrainerSlotBuffs = trainerSlotBuffs;
        Npcs = npcs;
        ContractCosts = contractCosts;
        Benefits = benefits;
        Contents = contents;
        GuildLevelExp = guildLevelExp;
        LoadedFromPvf = loadedFromPvf;
    }

    public string? HallSetting(string key) => HallSettings.GetValueOrDefault(key);

    public Cn110GuildCombatBonus CoachBuff(int level)
    {
        int clamped = Math.Clamp(level, 1, 4);
        return CoachBuffs.TryGetValue(clamped, out Cn110GuildCombatBonus value)
            ? value
            : Cn110GuildR28.DefaultCoachBuff(clamped);
    }

    public Cn110GuildCombatBonus TrainerSlotBuff(int slotIndex)
    {
        if (slotIndex < 0 || slotIndex >= TrainerSlotBuffs.Count)
        {
            return Cn110GuildCombatBonus.Zero;
        }
        return TrainerSlotBuffs[slotIndex];
    }

    public int ResolveGuildLevel(int stoneLevel, long exp)
    {
        int grade = Math.Clamp(stoneLevel - 1, 0, 4);
        long safeExp = Math.Max(0, exp);
        int level = 1;
        for (int lv = 1; lv <= 10; lv++)
        {
            if (GuildLevelExp.TryGetValue((grade, lv), out long threshold))
            {
                if (safeExp < threshold)
                {
                    return lv;
                }
                level = lv;
            }
        }
        return Math.Clamp(level, 1, 10);
    }

    public long GradeFullExp(int stoneLevel)
    {
        int grade = Math.Clamp(stoneLevel - 1, 0, 4);
        return GuildLevelExp.TryGetValue((grade, 10), out long maxInGrade) ? maxInGrade : 1_759_709L;
    }

    public long MaxGuildExp =>
        GuildLevelExp.TryGetValue((4, 10), out long top) ? top : 371_740_446L;

    public int MaxFundsForGrade(int gradeIndex) => MaxFundsForStoneLevel(gradeIndex + 1);

    public int MaxFundsForStoneLevel(int stoneLevel)
    {
        int lv = Math.Clamp(stoneLevel, 1, 5);
        int best = 0;
        foreach (PvfGuildBenefitDef b in Benefits.Values)
        {
            if (b.NpcId == 400001060 && b.RequiredNpcLevel <= lv &&
                string.Equals(b.BenefitType, "public guild funds", StringComparison.OrdinalIgnoreCase) &&
                b.Param1 > best)
            {
                best = b.Param1;
            }
        }
        if (best > 0) return best;
        return lv switch
        {
            1 => 1_000_000,
            2 => 1_200_000,
            3 => 1_500_000,
            4 => 2_000_000,
            _ => 3_000_000
        };
    }

    public int MaxPrivateCoinsForStoneLevel(int stoneLevel)
    {
        int lv = Math.Clamp(stoneLevel, 1, 5);
        int best = 0;
        foreach (PvfGuildBenefitDef b in Benefits.Values)
        {
            if (b.NpcId == 400001060 && b.RequiredNpcLevel <= lv &&
                string.Equals(b.BenefitType, "private guild coins", StringComparison.OrdinalIgnoreCase) &&
                b.Param1 > best)
            {
                best = b.Param1;
            }
        }
        if (best > 0) return best;
        return lv switch
        {
            1 => 10_000,
            2 => 12_000,
            3 => 15_000,
            4 => 20_000,
            _ => 30_000
        };
    }

    public int MaxWeeklyContribForStoneLevel(int stoneLevel)
    {
        int lv = Math.Clamp(stoneLevel, 1, 5);
        int best = 0;
        foreach (PvfGuildBenefitDef b in Benefits.Values)
        {
            if (b.NpcId == 400001060 && b.RequiredNpcLevel <= lv &&
                string.Equals(b.BenefitType, "weekly guild contrib", StringComparison.OrdinalIgnoreCase) &&
                b.Param1 > best)
            {
                best = b.Param1;
            }
        }
        if (best > 0) return best;
        return lv switch
        {
            1 => 2_000_000,
            2 => 3_000_000,
            3 => 5_000_000,
            4 => 7_000_000,
            _ => 10_000_000
        };
    }

    public int SpiritDungeonExpBonusPercent(int spiritLevel)
    {
        int lv = Math.Clamp(spiritLevel, 1, 5);
        int best = 0;
        foreach (PvfGuildBenefitDef b in Benefits.Values)
        {
            if (b.NpcId == 400001061 && b.RequiredNpcLevel <= lv &&
                string.Equals(b.BenefitType, "dungeon exp increase", StringComparison.OrdinalIgnoreCase) &&
                b.Param1 > best)
            {
                best = b.Param1;
            }
        }
        return best > 0 ? best : 10;
    }

    public PvfGuildCargoUpgradeTier? FindCargoUpgradeTier(int currentSlots)
    {
        foreach (PvfGuildCargoUpgradeTier tier in CargoUpgradeTiers)
        {
            if (tier.CurrentSlots == currentSlots)
            {
                return tier;
            }
        }
        return null;
    }

    public bool IsEquipmentRarityBlockedInCargo(int rarity)
    {
        if (rarity < 0 || rarity >= CargoUnavailableEquipmentRarities.Count)
        {
            return false;
        }
        return CargoUnavailableEquipmentRarities[rarity];
    }

    public int ResolveContractCost(int npcLevel, int days)
    {
        int lv = Math.Clamp(npcLevel, 1, 4);
        if (ContractCosts.TryGetValue((lv, days), out int exact) && exact > 0)
        {
            return exact;
        }
        if (ContractCosts.TryGetValue((lv, 1), out int perDay) && perDay > 0)
        {
            return checked(perDay * Math.Max(1, days));
        }
        int fallbackDay = lv switch { 1 => 3000, 2 => 6000, 3 => 10000, _ => 15000 };
        return checked(fallbackDay * Math.Max(1, days));
    }

    public static string? NpcIdToLegacyKey(int npcId) => npcId switch
    {
        400001060 => "stone",
        400001064 => "coach",
        400001065 => "alch",
        400001066 => "mage",
        400001067 => "engineer",
        _ => null
    };

    public static string NpcIdToKey(int npcId) => npcId switch
    {
        400001060 => "stone",
        400001061 => "spirit",
        400001062 => "reinforce",
        400001063 => "refine",
        400001064 => "coach",
        400001065 => "alch",
        400001066 => "mage",
        400001067 => "engineer",
        _ => $"npc_{npcId}"
    };

    public static int ParseGradeName(string? name) => (name ?? string.Empty).Trim().ToLowerInvariant() switch
    {
        "low class" => 0,
        "mid class" => 1,
        "high class" => 2,
        "guardian" => 3,
        "conqueror" => 4,
        _ => 0
    };

    /// <summary>
    /// PVF binary script labels use PvfTokenType.Label (3), with EmptyLabel (5) in legacy synthetic fixtures.
    /// Accepting both 3 and 5 guarantees real Script.pvf parsing never silently falls back.
    /// </summary>
    private static bool IsLabel(PvfToken token) => token.Kind is (byte)PvfTokenType.Label or (byte)PvfTokenType.EmptyLabel;

    public static PvfGuildCatalog Load(PvfContentSource? source)
    {
        int foundingGold = DefaultFoundingGold;
        int guildMailFee = DefaultGuildMailFee;
        int maxCrystal = DefaultMaxCrystal;
        int weeklyContribAim = DefaultWeeklyContribAim;
        uint weeklyRewardItemId = DefaultWeeklyContribRewardItemId;
        uint weeklyRewardCount = DefaultWeeklyContribRewardCount;
        int contribDungeon = DefaultContribProperDungeonClear;
        int contribDonate = DefaultContribDonate;
        int mileageDungeon = DefaultMileagePerDungeonClear;
        int cargoSizeLimit = DefaultCargoSizeLimit;
        int weeklyResetDow = DefaultWeeklyResetDayOfWeek;
        int dailyNpcBonusHours = DefaultDailyAttendanceNpcBonusHours;
        int publicFundsPct = DefaultPublicFundsPercentage;
        int contractLimitDays = DefaultNpcContractLimitDays;
        var cargoUnavailableRarities = new List<bool>();
        var cargoUpgradeTiers = new List<PvfGuildCargoUpgradeTier>();
        var hallSettings = new Dictionary<string, string>(StringComparer.Ordinal);
        var coachBuffs = new Dictionary<int, Cn110GuildCombatBonus>();
        var trainerSlots = new Cn110GuildCombatBonus[16];
        var npcs = new Dictionary<int, PvfGuildNpcDef>();
        var contractCosts = new Dictionary<(int Level, int Days), int>();
        var benefits = new Dictionary<int, PvfGuildBenefitDef>();
        var contents = new Dictionary<int, PvfGuildContentDef>();
        var guildLevelExp = new Dictionary<(int Grade, int Level), long>();
        long dailyFunds = 3000;
        bool parsedGuildEtc = false;
        bool parsedReformEtc = false;

        if (source != null)
        {
            parsedGuildEtc = TryReadGuildEtc(
                source,
                ref foundingGold,
                ref guildMailFee,
                ref weeklyContribAim,
                ref weeklyRewardItemId,
                ref weeklyRewardCount,
                ref contribDungeon,
                ref contribDonate,
                ref mileageDungeon,
                ref cargoSizeLimit,
                cargoUnavailableRarities,
                cargoUpgradeTiers,
                contents);
            parsedReformEtc = TryReadGuildReformEtc(
                source,
                hallSettings,
                coachBuffs,
                trainerSlots,
                npcs,
                contractCosts,
                benefits,
                guildLevelExp,
                ref dailyFunds,
                ref maxCrystal,
                ref weeklyResetDow,
                ref dailyNpcBonusHours,
                ref publicFundsPct,
                ref contractLimitDays);
        }

        EnsureFallbackDefaults(
            cargoUnavailableRarities,
            cargoUpgradeTiers,
            hallSettings,
            coachBuffs,
            trainerSlots,
            npcs,
            contractCosts,
            benefits,
            contents,
            guildLevelExp,
            dailyFunds);

        return new PvfGuildCatalog(
            foundingGold,
            guildMailFee,
            new Cn110GuildCombatBonus(60, 60, 60, 60, 0, 0, 0, 0, 0, "公会属性"),
            dailyFunds,
            maxCrystal,
            weeklyContribAim,
            weeklyRewardItemId,
            weeklyRewardCount,
            contribDungeon,
            contribDonate,
            mileageDungeon,
            cargoSizeLimit,
            weeklyResetDow,
            dailyNpcBonusHours,
            publicFundsPct,
            contractLimitDays,
            cargoUnavailableRarities,
            cargoUpgradeTiers,
            hallSettings,
            coachBuffs,
            trainerSlots,
            npcs,
            contractCosts,
            benefits,
            contents,
            guildLevelExp,
            loadedFromPvf: parsedGuildEtc || parsedReformEtc);
    }

    private static bool TryReadGuildEtc(
        PvfContentSource source,
        ref int foundingGold,
        ref int guildMailFee,
        ref int weeklyContribAim,
        ref uint weeklyRewardItemId,
        ref uint weeklyRewardCount,
        ref int contribDungeon,
        ref int contribDonate,
        ref int mileageDungeon,
        ref int cargoSizeLimit,
        List<bool> cargoUnavailableRarities,
        List<PvfGuildCargoUpgradeTier> cargoUpgradeTiers,
        Dictionary<int, PvfGuildContentDef> contents)
    {
        IReadOnlyList<PvfToken> tokens;
        try { tokens = source.Read("etc/guild.etc"); }
        catch { return false; }

        bool matchedAny = false;
        for (int i = 0; i < tokens.Count; i++)
        {
            if (!IsLabel(tokens[i])) continue;
            string tag = tokens[i].Text ?? string.Empty;
            if (string.Equals(tag, "[guild create cost]", StringComparison.OrdinalIgnoreCase) &&
                i + 1 < tokens.Count && tokens[i + 1].IsInteger && tokens[i + 1].Bits > 0)
            {
                foundingGold = tokens[i + 1].Bits;
                matchedAny = true;
            }
            else if (string.Equals(tag, "[guild mail]", StringComparison.OrdinalIgnoreCase) &&
                i + 1 < tokens.Count && tokens[i + 1].IsInteger && tokens[i + 1].Bits >= 0)
            {
                guildMailFee = tokens[i + 1].Bits;
                matchedAny = true;
            }
            else if (string.Equals(tag, "[guild storage upgrade info]", StringComparison.OrdinalIgnoreCase))
            {
                int j = i + 1;
                while (j + 4 < tokens.Count && !(IsLabel(tokens[j]) && string.Equals(tokens[j].Text, "[/guild storage upgrade info]", StringComparison.OrdinalIgnoreCase)))
                {
                    if (tokens[j].IsInteger && tokens[j + 1].IsInteger && tokens[j + 2].IsInteger &&
                        tokens[j + 3].IsInteger && tokens[j + 4].IsInteger)
                    {
                        cargoUpgradeTiers.Add(new PvfGuildCargoUpgradeTier(
                            CurrentSlots: tokens[j].Bits,
                            GoldCost: tokens[j + 1].Bits,
                            MileageCost: tokens[j + 2].Bits,
                            ClearCubeCost: tokens[j + 3].Bits,
                            AddSlots: tokens[j + 4].Bits));
                        matchedAny = true;
                        j += 5;
                        continue;
                    }
                    j++;
                }
                i = j;
            }
            else if (string.Equals(tag, "[guild cargo size limit]", StringComparison.OrdinalIgnoreCase) &&
                i + 1 < tokens.Count && tokens[i + 1].IsInteger && tokens[i + 1].Bits > 0)
            {
                cargoSizeLimit = tokens[i + 1].Bits;
                matchedAny = true;
            }
            else if (string.Equals(tag, "[guild cargo unavailable equipment rarity grade]", StringComparison.OrdinalIgnoreCase))
            {
                int j = i + 1;
                while (j < tokens.Count && !(IsLabel(tokens[j]) && string.Equals(tokens[j].Text, "[/guild cargo unavailable equipment rarity grade]", StringComparison.OrdinalIgnoreCase)))
                {
                    if (tokens[j].IsInteger)
                    {
                        cargoUnavailableRarities.Add(tokens[j].Bits != 0);
                        matchedAny = true;
                    }
                    j++;
                }
                i = j;
            }
            else if (string.Equals(tag, "[Guild Mileage for Dungeon Clear]", StringComparison.OrdinalIgnoreCase) &&
                i + 1 < tokens.Count && tokens[i + 1].IsInteger && tokens[i + 1].Bits > 0)
            {
                mileageDungeon = tokens[i + 1].Bits;
                matchedAny = true;
            }
            else if (string.Equals(tag, "[guild donate]", StringComparison.OrdinalIgnoreCase) &&
                i + 1 < tokens.Count && tokens[i + 1].IsInteger && tokens[i + 1].Bits > 0)
            {
                contribDonate = tokens[i + 1].Bits;
                matchedAny = true;
            }
            else if (string.Equals(tag, "[proper dungeon clear]", StringComparison.OrdinalIgnoreCase) &&
                i + 1 < tokens.Count && tokens[i + 1].IsInteger && tokens[i + 1].Bits > 0)
            {
                contribDungeon = tokens[i + 1].Bits;
                matchedAny = true;
            }
            else if (string.Equals(tag, "[aim]", StringComparison.OrdinalIgnoreCase) &&
                i + 1 < tokens.Count && tokens[i + 1].IsInteger && tokens[i + 1].Bits > 0)
            {
                weeklyContribAim = tokens[i + 1].Bits;
                matchedAny = true;
            }
            else if (string.Equals(tag, "[item]", StringComparison.OrdinalIgnoreCase) &&
                i + 2 < tokens.Count && tokens[i + 1].IsInteger && tokens[i + 2].IsInteger &&
                tokens[i + 1].Bits > 0 && tokens[i + 2].Bits > 0)
            {
                weeklyRewardItemId = unchecked((uint)tokens[i + 1].Bits);
                weeklyRewardCount = unchecked((uint)tokens[i + 2].Bits);
                matchedAny = true;
            }
            else if (string.Equals(tag, "[guild contents list]", StringComparison.OrdinalIgnoreCase))
            {
                int j = i + 1;
                while (j + 7 < tokens.Count && !(IsLabel(tokens[j]) && string.Equals(tokens[j].Text, "[/guild contents list]", StringComparison.OrdinalIgnoreCase)))
                {
                    if (tokens[j].IsInteger && tokens[j + 1].IsInteger && tokens[j + 2].IsInteger && tokens[j + 3].IsInteger &&
                        tokens[j + 4].IsInteger && tokens[j + 5].IsInteger && tokens[j + 6].IsInteger && tokens[j + 7].IsInteger)
                    {
                        var def = new PvfGuildContentDef(
                            ContentId: tokens[j].Bits,
                            Kind: tokens[j + 1].Bits,
                            Value: tokens[j + 2].Bits,
                            Days: tokens[j + 3].Bits,
                            CurrencyType: tokens[j + 4].Bits,
                            ItemId: tokens[j + 5].Bits,
                            Flag: tokens[j + 6].Bits,
                            Cost: tokens[j + 7].Bits);
                        contents[def.ContentId] = def;
                        matchedAny = true;
                        j += 8;
                        continue;
                    }
                    j++;
                }
                i = j;
            }
        }
        return matchedAny;
    }

    private static bool TryReadGuildReformEtc(
        PvfContentSource source,
        Dictionary<string, string> hallSettings,
        Dictionary<int, Cn110GuildCombatBonus> coachBuffs,
        Cn110GuildCombatBonus[] trainerSlots,
        Dictionary<int, PvfGuildNpcDef> npcs,
        Dictionary<(int Level, int Days), int> contractCosts,
        Dictionary<int, PvfGuildBenefitDef> benefits,
        Dictionary<(int Grade, int Level), long> guildLevelExp,
        ref long dailyFunds,
        ref int maxCrystal,
        ref int weeklyResetDow,
        ref int dailyNpcBonusHours,
        ref int publicFundsPct,
        ref int contractLimitDays)
    {
        IReadOnlyList<PvfToken> tokens;
        try { tokens = source.Read("etc/guildreform.etc"); }
        catch { return false; }

        bool matchedAny = false;
        for (int i = 0; i < tokens.Count; i++)
        {
            if (!IsLabel(tokens[i])) continue;
            string tag = tokens[i].Text ?? string.Empty;

            if (string.Equals(tag, "[guild level exp]", StringComparison.OrdinalIgnoreCase))
            {
                int j = i + 1;
                while (j + 2 < tokens.Count && !(IsLabel(tokens[j]) && string.Equals(tokens[j].Text, "[/guild level exp]", StringComparison.OrdinalIgnoreCase)))
                {
                    if (!tokens[j].IsInteger && tokens[j + 1].IsInteger && tokens[j + 2].IsInteger)
                    {
                        int grade = ParseGradeName(tokens[j].Text);
                        int lv = tokens[j + 1].Bits;
                        long expReq = (uint)tokens[j + 2].Bits;
                        if (lv is >= 1 and <= 10)
                        {
                            guildLevelExp[(grade, lv)] = expReq;
                            matchedAny = true;
                        }
                        j += 3;
                        continue;
                    }
                    j++;
                }
                i = j;
            }
            else if (string.Equals(tag, "[guild crystal max]", StringComparison.OrdinalIgnoreCase) &&
                i + 1 < tokens.Count && tokens[i + 1].IsInteger && tokens[i + 1].Bits > 0)
            {
                maxCrystal = tokens[i + 1].Bits;
                matchedAny = true;
            }
            else if (string.Equals(tag, "[reset weekly day of week]", StringComparison.OrdinalIgnoreCase) &&
                i + 1 < tokens.Count && tokens[i + 1].IsInteger && tokens[i + 1].Bits is >= 0 and <= 6)
            {
                weeklyResetDow = tokens[i + 1].Bits;
                matchedAny = true;
            }
            else if (string.Equals(tag, "[daily attendance npc levelup time bonus]", StringComparison.OrdinalIgnoreCase) &&
                i + 1 < tokens.Count && tokens[i + 1].IsInteger && tokens[i + 1].Bits >= 0)
            {
                dailyNpcBonusHours = tokens[i + 1].Bits;
                matchedAny = true;
            }
            else if (string.Equals(tag, "[guild public funds percentage]", StringComparison.OrdinalIgnoreCase) &&
                i + 1 < tokens.Count && tokens[i + 1].IsInteger && tokens[i + 1].Bits > 0)
            {
                publicFundsPct = tokens[i + 1].Bits;
                matchedAny = true;
            }
            else if (string.Equals(tag, "[npc contract limit days]", StringComparison.OrdinalIgnoreCase) &&
                i + 1 < tokens.Count && tokens[i + 1].IsInteger && tokens[i + 1].Bits > 0)
            {
                contractLimitDays = tokens[i + 1].Bits;
                matchedAny = true;
            }
            else if (string.Equals(tag, "[npc index]", StringComparison.OrdinalIgnoreCase) &&
                i + 1 < tokens.Count && tokens[i + 1].IsInteger)
            {
                int npcId = tokens[i + 1].Bits;
                string npcKey = NpcIdToKey(npcId);
                string? legacyName = NpcIdToLegacyKey(npcId)?.ToUpperInvariant();
                bool isContract = npcId >= 400001064;
                var levels = new Dictionary<int, PvfGuildNpcLevelDef>();
                int maxLv = isContract ? 4 : 5;

                int j = i + 2;
                while (j < tokens.Count && !(IsLabel(tokens[j]) && string.Equals(tokens[j].Text, "[/npc index]", StringComparison.OrdinalIgnoreCase)))
                {
                    if (IsLabel(tokens[j]) && string.Equals(tokens[j].Text, "[contract type]", StringComparison.OrdinalIgnoreCase) && j + 1 < tokens.Count)
                    {
                        isContract = string.Equals(tokens[j + 1].Text, "contract", StringComparison.OrdinalIgnoreCase);
                        j += 2;
                        continue;
                    }
                    if (IsLabel(tokens[j]) && string.Equals(tokens[j].Text, "[level info]", StringComparison.OrdinalIgnoreCase))
                    {
                        j++;
                        while (j < tokens.Count && !(IsLabel(tokens[j]) && string.Equals(tokens[j].Text, "[/level info]", StringComparison.OrdinalIgnoreCase)))
                        {
                            if (tokens[j].IsInteger && j + 8 < tokens.Count &&
                                string.Equals(tokens[j + 4].Text, "public funds", StringComparison.OrdinalIgnoreCase) &&
                                tokens[j + 5].IsInteger &&
                                string.Equals(tokens[j + 6].Text, "guild crystal", StringComparison.OrdinalIgnoreCase) &&
                                tokens[j + 7].IsInteger && tokens[j + 8].IsInteger)
                            {
                                int curLv = tokens[j].Bits;
                                int curGrade = ParseGradeName(tokens[j + 1].Text);
                                int reqGrade = ParseGradeName(tokens[j + 2].Text);
                                int reqLv = tokens[j + 3].IsInteger ? tokens[j + 3].Bits : 1;
                                int funds = tokens[j + 5].Bits;
                                int crystal = tokens[j + 7].Bits;
                                int days = tokens[j + 8].Bits;
                                int durationSeconds = days > 0 ? checked(days * 86400) : 0;
                                levels[curLv] = new PvfGuildNpcLevelDef(curLv, curGrade, reqGrade, reqLv, funds, crystal, durationSeconds);
                                if (curLv > maxLv) maxLv = curLv;
                                if (legacyName != null && days > 0 && curLv >= 1)
                                {
                                    hallSettings[$"DNF115CN_HALL_{legacyName}_UP_{curLv + 1}"] =
                                        string.Create(CultureInfo.InvariantCulture, $"0,{funds},{crystal},{durationSeconds}");
                                }
                                matchedAny = true;
                                j += 9;
                                continue;
                            }
                            j++;
                        }
                    }
                    j++;
                }
                if (npcId is >= 400001060 and <= 400001067)
                {
                    npcs[npcId] = new PvfGuildNpcDef(npcId, npcKey, isContract, maxLv, levels);
                    matchedAny = true;
                }
                i = j;
            }
            else if (string.Equals(tag, "[npc contract info]", StringComparison.OrdinalIgnoreCase))
            {
                int j = i + 1;
                while (j + 2 < tokens.Count && !(IsLabel(tokens[j]) && string.Equals(tokens[j].Text, "[/npc contract info]", StringComparison.OrdinalIgnoreCase)))
                {
                    if (tokens[j].IsInteger && tokens[j + 1].IsInteger && tokens[j + 2].IsInteger)
                    {
                        int lv = tokens[j].Bits;
                        int days = tokens[j + 1].Bits;
                        int cost = tokens[j + 2].Bits;
                        if (lv >= 1 && days >= 1 && cost > 0)
                        {
                            contractCosts[(lv, days)] = cost;
                            if (lv == 1 && days == 1)
                            {
                                dailyFunds = cost;
                            }
                            matchedAny = true;
                        }
                        j += 3;
                        continue;
                    }
                    j++;
                }
                i = j;
            }
            else if (string.Equals(tag, "[npc benefit info]", StringComparison.OrdinalIgnoreCase))
            {
                int j = i + 1;
                while (j + 10 < tokens.Count && !(IsLabel(tokens[j]) && string.Equals(tokens[j].Text, "[/npc benefit info]", StringComparison.OrdinalIgnoreCase)))
                {
                    // Format: <benefitId> <npcId> <reqNpcLv> <scope:common|individual> <benefitType> <costType> <costAmt> <cost2Type> <cost2Amt> <durationMin> <paramCount> <p1> [p2] [p3]
                    if (tokens[j].IsInteger && tokens[j + 1].IsInteger && tokens[j + 2].IsInteger &&
                        !tokens[j + 3].IsInteger && !tokens[j + 4].IsInteger &&
                        !tokens[j + 5].IsInteger && tokens[j + 6].IsInteger &&
                        !tokens[j + 7].IsInteger && tokens[j + 8].IsInteger &&
                        tokens[j + 9].IsInteger && tokens[j + 10].IsInteger)
                    {
                        int paramCount = Math.Clamp(tokens[j + 10].Bits, 0, 3);
                        if (j + 10 + paramCount < tokens.Count)
                        {
                            int p1 = paramCount >= 1 && tokens[j + 11].IsInteger ? tokens[j + 11].Bits : 0;
                            int p2 = paramCount >= 2 && tokens[j + 12].IsInteger ? tokens[j + 12].Bits : 0;
                            int p3 = paramCount >= 3 && tokens[j + 13].IsInteger ? tokens[j + 13].Bits : 0;
                            var def = new PvfGuildBenefitDef(
                                BenefitId: tokens[j].Bits,
                                NpcId: tokens[j + 1].Bits,
                                RequiredNpcLevel: tokens[j + 2].Bits,
                                IsCommon: string.Equals(tokens[j + 3].Text, "common", StringComparison.OrdinalIgnoreCase),
                                BenefitType: tokens[j + 4].Text ?? string.Empty,
                                CostType: tokens[j + 5].Text ?? "none",
                                CostAmount: tokens[j + 6].Bits,
                                SecondCostType: tokens[j + 7].Text ?? "none",
                                SecondCostAmount: tokens[j + 8].Bits,
                                DurationMinutes: tokens[j + 9].Bits,
                                Param1: p1,
                                Param2: p2,
                                Param3: p3);
                            benefits[def.BenefitId] = def;
                            matchedAny = true;
                            j += 11 + paramCount;
                            continue;
                        }
                    }
                    j++;
                }
                i = j;
            }
            else if (string.Equals(tag, "[training buff info]", StringComparison.OrdinalIgnoreCase))
            {
                var atk = new int[4];
                var crit = new int[4];
                var spd = new int[4];
                var stat = new int[4];
                int blockIdx = -1;
                int j = i + 1;
                while (j < tokens.Count && !(IsLabel(tokens[j]) && string.Equals(tokens[j].Text, "[/training buff info]", StringComparison.OrdinalIgnoreCase)))
                {
                    if (IsLabel(tokens[j]) && string.Equals(tokens[j].Text, "[index]", StringComparison.OrdinalIgnoreCase))
                    {
                        blockIdx++;
                    }
                    else if (IsLabel(tokens[j]) && string.Equals(tokens[j].Text, "[name]", StringComparison.OrdinalIgnoreCase) &&
                        j + 3 < tokens.Count &&
                        IsLabel(tokens[j + 2]) && string.Equals(tokens[j + 2].Text, "[param]", StringComparison.OrdinalIgnoreCase) &&
                        tokens[j + 3].IsInteger)
                    {
                        string effectName = tokens[j + 1].Text ?? "";
                        int val = tokens[j + 3].Bits;
                        int lvIdx = blockIdx % 4;
                        if (blockIdx is >= 0 and < 16 && lvIdx is >= 0 and < 4)
                        {
                            if (effectName == "physical_attack_bonus") atk[lvIdx] = val;
                            else if (effectName == "physical_critical") crit[lvIdx] = val;
                            else if (effectName == "attack_speed") spd[lvIdx] = val;
                            else if (effectName == "physical_attack") stat[lvIdx] = val;
                            matchedAny = true;
                        }
                    }
                    j++;
                }
                for (int lv = 1; lv <= 4; lv++)
                {
                    int idx = lv - 1;
                    if (atk[idx] > 0) trainerSlots[idx] = new Cn110GuildCombatBonus(0, 0, 0, 0, 0, 0, 0, atk[idx], 0, $"教官三攻Lv{lv}");
                    if (crit[idx] > 0) trainerSlots[4 + idx] = new Cn110GuildCombatBonus(0, 0, 0, 0, 0, 0, 0, 0, crit[idx], $"教官暴击Lv{lv}");
                    if (spd[idx] > 0) trainerSlots[8 + idx] = new Cn110GuildCombatBonus(0, 0, 0, 0, spd[idx], spd[idx], spd[idx], 0, 0, $"教官三速Lv{lv}");
                    if (stat[idx] > 0) trainerSlots[12 + idx] = new Cn110GuildCombatBonus(stat[idx], stat[idx], stat[idx], stat[idx], 0, 0, 0, 0, 0, $"教官四维Lv{lv}");
                    if (stat[idx] > 0 || spd[idx] > 0 || atk[idx] > 0)
                    {
                        coachBuffs[lv] = new Cn110GuildCombatBonus(
                            stat[idx], stat[idx], stat[idx], stat[idx],
                            spd[idx], spd[idx], spd[idx],
                            atk[idx], crit[idx],
                            $"教官Lv{lv}");
                    }
                }
                i = j;
            }
        }

        foreach (string npc in new[] { "COACH", "ALCH", "MAGE", "ENGINEER" })
        {
            hallSettings[$"DNF115CN_HALL_{npc}_DAY"] =
                string.Create(CultureInfo.InvariantCulture, $"0,{dailyFunds},0");
        }
        return matchedAny;
    }

    private static void EnsureFallbackDefaults(
        List<bool> cargoUnavailableRarities,
        List<PvfGuildCargoUpgradeTier> cargoUpgradeTiers,
        Dictionary<string, string> hallSettings,
        Dictionary<int, Cn110GuildCombatBonus> coachBuffs,
        Cn110GuildCombatBonus[] trainerSlots,
        Dictionary<int, PvfGuildNpcDef> npcs,
        Dictionary<(int Level, int Days), int> contractCosts,
        Dictionary<int, PvfGuildBenefitDef> benefits,
        Dictionary<int, PvfGuildContentDef> contents,
        Dictionary<(int Grade, int Level), long> guildLevelExp,
        long dailyFunds)
    {
        if (cargoUnavailableRarities.Count == 0)
        {
            // Real etc/guild.etc [guild cargo unavailable equipment rarity grade]: 1,1,1,0,0,1,0,1,1
            cargoUnavailableRarities.AddRange(new[] { true, true, true, false, false, true, false, true, true });
        }
        if (cargoUpgradeTiers.Count == 0)
        {
            cargoUpgradeTiers.Add(new(8, 1_000_000, 2000, 1800, 8));
            cargoUpgradeTiers.Add(new(16, 1_500_000, 3000, 2700, 16));
            cargoUpgradeTiers.Add(new(32, 2_300_000, 4000, 4000, 16));
        }

        hallSettings.TryAdd("DNF115CN_HALL_STONE_UP_2", "0,100000,1,432000");
        hallSettings.TryAdd("DNF115CN_HALL_STONE_UP_3", "0,200000,15,604800");
        hallSettings.TryAdd("DNF115CN_HALL_STONE_UP_4", "0,300000,30,864000");
        hallSettings.TryAdd("DNF115CN_HALL_STONE_UP_5", "0,500000,50,1296000");

        foreach (string npc in new[] { "COACH", "ALCH", "MAGE", "ENGINEER" })
        {
            hallSettings.TryAdd($"DNF115CN_HALL_{npc}_UP_2", "0,200000,15,604800");
            hallSettings.TryAdd($"DNF115CN_HALL_{npc}_UP_3", "0,300000,30,864000");
            hallSettings.TryAdd($"DNF115CN_HALL_{npc}_UP_4", "0,500000,50,1296000");
            hallSettings.TryAdd($"DNF115CN_HALL_{npc}_DAY", string.Create(CultureInfo.InvariantCulture, $"0,{dailyFunds},0"));
        }

        for (int lv = 1; lv <= 4; lv++)
        {
            coachBuffs.TryAdd(lv, Cn110GuildR28.DefaultCoachBuff(lv));
            Cn110GuildCombatBonus full = coachBuffs[lv];
            int idx = lv - 1;
            if (!trainerSlots[idx].IsActive) trainerSlots[idx] = new Cn110GuildCombatBonus(0, 0, 0, 0, 0, 0, 0, full.BonusAttack, 0, $"教官三攻Lv{lv}");
            if (!trainerSlots[4 + idx].IsActive) trainerSlots[4 + idx] = new Cn110GuildCombatBonus(0, 0, 0, 0, 0, 0, 0, 0, full.CriticalPercent, $"教官暴击Lv{lv}");
            if (!trainerSlots[8 + idx].IsActive) trainerSlots[8 + idx] = new Cn110GuildCombatBonus(0, 0, 0, 0, full.AttackSpeedPercent, full.CastSpeedPercent, full.MoveSpeedPercent, 0, 0, $"教官三速Lv{lv}");
            if (!trainerSlots[12 + idx].IsActive) trainerSlots[12 + idx] = new Cn110GuildCombatBonus(full.Strength, full.Vitality, full.Intelligence, full.Spirit, 0, 0, 0, 0, 0, $"教官四维Lv{lv}");
        }

        if (guildLevelExp.Count == 0)
        {
            long[,] table =
            {
                { 150000, 305250, 465934, 632241, 804370, 982523, 1166911, 1357753, 1555274, 1759709 },
                { 2394478, 3051465, 3731446, 4435226, 5163638, 5917545, 6697839, 7505443, 8341313, 9206439 },
                { 11892654, 14672886, 17550427, 20528681, 23611175, 26801556, 30103600, 33521215, 37058447, 40719483 },
                { 49139864, 57854958, 66875081, 76210908, 85873489, 95874260, 106225059, 116938135, 128026169, 139502284 },
                { 159298583, 179787752, 200994042, 222942552, 245659260, 269171053, 293505758, 318692178, 344760123, 371740446 }
            };
            for (int g = 0; g < 5; g++)
            {
                for (int lv = 1; lv <= 10; lv++)
                {
                    guildLevelExp[(g, lv)] = table[g, lv - 1];
                }
            }
        }

        if (contractCosts.Count == 0)
        {
            int[] dayPrice = { 3000, 6000, 10000, 15000 };
            for (int lv = 1; lv <= 4; lv++)
            {
                contractCosts[(lv, 1)] = dayPrice[lv - 1];
                contractCosts[(lv, 7)] = dayPrice[lv - 1] * 7;
                contractCosts[(lv, 15)] = dayPrice[lv - 1] * 15;
            }
        }

        foreach (int npcId in AllNpcIds)
        {
            if (npcs.ContainsKey(npcId)) continue;
            bool isContract = npcId >= 400001064;
            int maxLv = isContract ? 4 : 5;
            var levels = new Dictionary<int, PvfGuildNpcLevelDef>();
            if (!isContract)
            {
                int reqLv = npcId switch { 400001060 => 10, 400001061 => 1, 400001062 => 4, _ => 6 };
                levels[1] = new PvfGuildNpcLevelDef(1, 0, npcId == 400001060 ? 0 : 1, reqLv, 100000, 1, 5 * 86400);
                levels[2] = new PvfGuildNpcLevelDef(2, 1, npcId == 400001060 ? 1 : 2, reqLv, 200000, 15, 7 * 86400);
                levels[3] = new PvfGuildNpcLevelDef(3, 2, npcId == 400001060 ? 2 : 3, reqLv, 300000, 30, 10 * 86400);
                levels[4] = new PvfGuildNpcLevelDef(4, 3, npcId == 400001060 ? 3 : 4, npcId == 400001063 ? 5 : reqLv, 500000, 50, 15 * 86400);
                levels[5] = new PvfGuildNpcLevelDef(5, 4, 4, 0, 0, 0, 0);
            }
            else
            {
                int reqLv = npcId switch { 400001064 => 2, 400001065 => 1, 400001066 => 10, _ => 8 };
                levels[1] = new PvfGuildNpcLevelDef(1, 1, 2, reqLv, 200000, 15, 7 * 86400);
                levels[2] = new PvfGuildNpcLevelDef(2, 2, 3, reqLv, 300000, 30, 10 * 86400);
                levels[3] = new PvfGuildNpcLevelDef(3, 3, 4, npcId == 400001066 ? 9 : npcId == 400001067 ? 7 : reqLv, 500000, 50, 15 * 86400);
                levels[4] = new PvfGuildNpcLevelDef(4, 4, 4, 0, 0, 0, 0);
            }
            npcs[npcId] = new PvfGuildNpcDef(npcId, NpcIdToKey(npcId), isContract, maxLv, levels);
        }

        if (benefits.Count == 0)
        {
            int[] maxFunds = { 1_000_000, 1_200_000, 1_500_000, 2_000_000, 3_000_000 };
            int[] maxCoins = { 10_000, 12_000, 15_000, 20_000, 30_000 };
            int[] maxContrib = { 2_000_000, 3_000_000, 5_000_000, 7_000_000, 10_000_000 };
            int[] crystalFunds = { 10000, 30000, 50000, 100000, 200000 };
            int[] crystalQty = { 1, 3, 5, 7, 10 };
            for (int lv = 1; lv <= 5; lv++)
            {
                int baseId = 1001 + (lv - 1) * 5;
                benefits[baseId] = new(baseId, 400001060, lv, true, "public guild funds", "none", 0, "none", 0, 0, maxFunds[lv - 1], 0, 0);
                benefits[baseId + 1] = new(baseId + 1, 400001060, lv, false, "private guild coins", "none", 0, "none", 0, 0, maxCoins[lv - 1], 0, 0);
                benefits[baseId + 2] = new(baseId + 2, 400001060, lv, true, "guild various buff", "none", 0, "none", 0, 0, 1275 + lv, 120, 0);
                benefits[baseId + 3] = new(baseId + 3, 400001060, lv, true, "pure will crystal craft", "public funds", crystalFunds[lv - 1], "none", 0, 1440, (int)PureWillCrystalItemId, crystalQty[lv - 1], 0);
                benefits[baseId + 4] = new(baseId + 4, 400001060, lv, true, "weekly guild contrib", "none", 0, "none", 0, 0, maxContrib[lv - 1], 0, 0);
                benefits[2000 + lv * 2] = new(2000 + lv * 2, 400001061, lv, false, "dungeon exp increase", "none", 0, "none", 0, 0, 10, 0, 0);
            }
            int[] coinCosts = { 200, 400, 600, 1000 };
            int[] goldCosts = { 300000, 500000, 800000, 1500000 };
            int[] atkVals = { 25, 30, 35, 50 };
            int[] critVals = { 1, 2, 3, 5 };
            int[] spdVals = { 1, 2, 3, 4 };
            int[] statVals = { 40, 50, 60, 80 };
            for (int lv = 1; lv <= 4; lv++)
            {
                int i = lv - 1;
                benefits[5001 + i] = new(5001 + i, 400001064, lv, false, "guild trainer attack raid buff", "member coins", coinCosts[i], "gold", goldCosts[i], 0, 1281, lv, atkVals[i]);
                benefits[5005 + i] = new(5005 + i, 400001064, lv, false, "guild trainer critical raid buff", "member coins", coinCosts[i], "gold", goldCosts[i], 0, 1281, lv, critVals[i]);
                benefits[5009 + i] = new(5009 + i, 400001064, lv, false, "guild trainer speed raid buff", "member coins", coinCosts[i], "gold", goldCosts[i], 0, 1281, lv, spdVals[i]);
                benefits[5013 + i] = new(5013 + i, 400001064, lv, false, "guild trainer attribute raid buff", "member coins", coinCosts[i], "gold", goldCosts[i], 0, 1281, lv, statVals[i]);
            }
            int[] commonFunds5 = { 30000, 60000, 100000, 150000, 200000 };
            int[] indCoins5 = { 200, 400, 600, 800, 1000 };
            for (int lv = 1; lv <= 5; lv++)
            {
                benefits[3001 + (lv - 1) * 2] = new(3001 + (lv - 1) * 2, 400001062, lv, true, "equip upgrade buff", "public funds", commonFunds5[lv - 1], "none", 0, 180, lv, 11, 0);
                benefits[3002 + (lv - 1) * 2] = new(3002 + (lv - 1) * 2, 400001062, lv, false, "equip upgrade buff", "member coins", indCoins5[lv - 1], "none", 0, 30, lv, 11, 0);
                benefits[4001 + (lv - 1) * 2] = new(4001 + (lv - 1) * 2, 400001063, lv, true, "equip upgrade separate buff", "public funds", commonFunds5[lv - 1], "none", 0, 180, lv, 6, 0);
                benefits[4002 + (lv - 1) * 2] = new(4002 + (lv - 1) * 2, 400001063, lv, false, "equip upgrade separate buff", "member coins", indCoins5[lv - 1], "none", 0, 30, lv, 6, 0);
            }
            int[] commonFunds4 = { 60000, 100000, 150000, 200000 };
            int[] indCoins4 = { 400, 600, 800, 1000 };
            for (int lv = 1; lv <= 4; lv++)
            {
                benefits[6001 + (lv - 1) * 2] = new(6001 + (lv - 1) * 2, 400001066, lv, true, "emblem compound buff", "public funds", commonFunds4[lv - 1], "none", 0, 180, lv, 5, 0);
                benefits[6002 + (lv - 1) * 2] = new(6002 + (lv - 1) * 2, 400001066, lv, false, "emblem compound buff", "member coins", indCoins4[lv - 1], "none", 0, 30, lv, 5, 0);
                benefits[8001 + (lv - 1) * 2] = new(8001 + (lv - 1) * 2, 400001067, lv, true, "equip amplify upgrade buff", "public funds", commonFunds4[lv - 1], "none", 0, 180, lv + 1, 8, 0);
                benefits[8002 + (lv - 1) * 2] = new(8002 + (lv - 1) * 2, 400001067, lv, false, "equip amplify upgrade buff", "member coins", indCoins4[lv - 1], "none", 0, 30, lv + 1, 8, 0);
            }
            benefits[7001] = new(7001, 400001065, 1, false, "crafting item", "member coins", 200, "gold", 100000, 1440, 490013242, 30, 0);
            benefits[7002] = new(7002, 400001065, 1, false, "crafting item", "member coins", 200, "gold", 100000, 1440, 490013243, 30, 0);
            benefits[7003] = new(7003, 400001065, 2, false, "crafting item", "member coins", 300, "gold", 150000, 1440, 490013244, 30, 0);
            benefits[7004] = new(7004, 400001065, 3, false, "crafting item", "member coins", 400, "gold", 300000, 1440, 490013245, 30, 0);
            benefits[7005] = new(7005, 400001065, 4, false, "crafting item", "member coins", 500, "gold", 500000, 1440, 490013246, 30, 0);
        }

        if (contents.Count == 0)
        {
            contents[1] = new(1, 5, 169, -1, 0, 10150602, 0, 36000);
            contents[2] = new(2, 3, 167, 1, 0, 10149667, 1, 200);
            contents[3] = new(3, 1, 10, 1, 0, 10149666, 1, 200);
            contents[5] = new(5, 3, 167, 7, 0, 10149667, 0, 1400);
            contents[6] = new(6, 1, 10, 7, 0, 10149666, 0, 1400);
            contents[8] = new(8, 3, 167, 30, 0, 10149667, 0, 6000);
            contents[9] = new(9, 1, 10, 30, 0, 10149666, 0, 6000);
            contents[11] = new(11, 4, 16, -1, 0, 10149668, 0, 10000);
            contents[12] = new(12, 4, 8, -1, 0, 10150915, 0, 5000);
            contents[13] = new(13, 7, 10, -1, 1, 10153534, 0, 300);
            contents[14] = new(14, 7, 100, -1, 1, 10153535, 0, 2850);
            contents[15] = new(15, 7, 1000, -1, 1, 10153536, 0, 27000);
            contents[16] = new(16, 6, 500, -1, 0, 10153531, 0, 100000);
            contents[17] = new(17, 6, 700, -1, 0, 10153532, 0, 200000);
            contents[18] = new(18, 6, 1000, -1, 0, 10153533, 0, 500000);
            contents[25] = new(25, 10, 10310216, -1, 2, 10310216, 0, 3000);
            contents[26] = new(26, 10, 10310211, -1, 2, 10310211, 0, 3500);
            contents[27] = new(27, 10, 10310212, -1, 2, 10310212, 0, 3500);
            contents[28] = new(28, 10, 10310213, -1, 2, 10310213, 0, 4200);
            contents[29] = new(29, 10, 10310214, -1, 2, 10310214, 0, 4200);
            contents[30] = new(30, 10, 10310215, -1, 2, 10310215, 0, 4200);
        }
    }
}
