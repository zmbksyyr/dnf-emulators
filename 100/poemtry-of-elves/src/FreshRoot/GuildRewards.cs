using System;
using System.Collections.Generic;
using System.Linq;

namespace FreshRoot;

public sealed record GuildAttendanceResult(CharRow Row, Guild Guild, bool Granted);
public sealed record GuildRewardResult(CharRow Row, Guild Guild, bool Granted, uint AddedFunds, uint AddedCoin);
public sealed record GuildDonationResult(CharRow Row, Guild Guild, uint AddedFunds, ulong AddedExperience, uint AddedCoin);
public sealed record GuildCraftResult(CharRow Row, Guild Guild, uint BenefitId, ushort Yield, long EndsAt);

public static class GuildRewardRules
{
    public const uint GuardianStoneNpcId = 400001060u;
    public const uint MaxGuildCrystal = 5000u;
    public const int CrystalCraftMinutes = 1440;

    public static readonly uint[] PublicFundsCaps = { 0u, 1_000_000u, 1_200_000u, 1_500_000u, 2_000_000u, 3_000_000u };
    public static readonly uint[] GuildCoinCaps = { 0u, 10_000u, 12_000u, 15_000u, 20_000u, 30_000u };
    public static readonly uint[] WeeklyContributionCaps = { 0u, 2_000_000u, 3_000_000u, 5_000_000u, 7_000_000u, 10_000_000u };

    private static byte LevelOf(Guild g) => g.GuardianLevel is >= 1 and <= 5 ? g.GuardianLevel : (byte)1;
    public static uint PublicFundsCap(byte guardianLevel) => PublicFundsCaps[Math.Clamp((int)guardianLevel, 1, 5)];
    public static uint GuildCoinCap(byte guardianLevel) => GuildCoinCaps[Math.Clamp((int)guardianLevel, 1, 5)];
    public static uint WeeklyContributionCap(byte guardianLevel) => WeeklyContributionCaps[Math.Clamp((int)guardianLevel, 1, 5)];

    public static string DayKey(DateTimeOffset now) => now.ToOffset(TimeSpan.FromHours(8)).ToString("yyyyMMdd");

    public static string ThursdayResetKey(DateTimeOffset now)
    {
        var cst = now.ToOffset(TimeSpan.FromHours(8));
        int delta = ((int)cst.DayOfWeek - (int)DayOfWeek.Thursday + 7) % 7;
        return cst.Date.AddDays(-delta).ToString("yyyyMMdd");
    }

    public static uint AddCapped(uint current, uint raw, uint cap)
        => current >= cap ? current : current + Math.Min(raw, cap - current);

    public static uint AddSaturated(uint current, uint delta)
        => current > uint.MaxValue - delta ? uint.MaxValue : current + delta;

    public static bool TryGetCrystalCraft(uint benefitId, out byte requiredLevel, out uint fundsCost, out ushort yield)
    {
        (byte Level, uint Funds, ushort Yield) spec = benefitId switch
        {
            1004 => (1, 10_000, 1),
            1009 => (2, 30_000, 3),
            1014 => (3, 50_000, 5),
            1019 => (4, 100_000, 7),
            1024 => (5, 200_000, 10),
            _ => ((byte)0, 0u, (ushort)0),
        };
        requiredLevel = spec.Level;
        fundsCost = spec.Funds;
        yield = spec.Yield;
        return spec.Level > 0;
    }

    public static ushort CrystalYield(uint benefitId)
        => TryGetCrystalCraft(benefitId, out _, out _, out ushort yield) ? yield : (ushort)0;

    internal static void SettleGuildTimers(Guild g, DateTimeOffset now)
    {
        long unix = now.ToUnixTimeSeconds();
        if (g.GuardianUpgradeEndsAt > 0 && g.GuardianUpgradeEndsAt <= unix)
        {
            if (g.GuardianLevel < 5) g.GuardianLevel++;
            g.GuardianUpgradeEndsAt = 0;
        }
        if (g.CrystalCraftEndsAt > 0 && g.CrystalCraftEndsAt <= unix)
        {
            ushort yield = CrystalYield(g.CrystalCraftBenefitId);
            if (yield > 0)
                g.GuildCrystal = (uint)Math.Min((ulong)MaxGuildCrystal, (ulong)g.GuildCrystal + yield);
            g.CrystalCraftBenefitId = 0;
            g.CrystalCraftEndsAt = 0;
        }
        string week = ThursdayResetKey(now);
        if (!string.Equals(g.WeeklyResetKey, week, StringComparison.Ordinal))
        {
            g.WeeklyResetKey = week;
            g.WeeklyContribution = 0;
            foreach (int id in g.Members.Keys.ToArray())
            {
                var member = g.Members[id];
                if (member.WeeklyContribution != 0)
                    g.Members[id] = member with { WeeklyContribution = 0 };
            }
        }
    }

    internal static Guild.Member ApplyAttendanceReward(Guild g, Guild.Member member, DateTimeOffset now)
    {
        long unix = now.ToUnixTimeSeconds();
        byte level = LevelOf(g);
        g.Experience = unchecked(g.Experience + 1000ul);
        g.PublicFunds = AddCapped(g.PublicFunds, 100u, PublicFundsCap(level));
        member = member with { GuildCoin = AddCapped(member.GuildCoin, 50u, GuildCoinCap(level)) };
        if (g.GuardianUpgradeEndsAt > unix)
        {
            g.GuardianUpgradeEndsAt = Math.Max(unix, g.GuardianUpgradeEndsAt - 3600L);
            if (g.GuardianUpgradeEndsAt <= unix)
            {
                if (g.GuardianLevel < 5) g.GuardianLevel++;
                g.GuardianUpgradeEndsAt = 0;
            }
        }
        return member;
    }
}

public sealed partial class CharStore
{
    public GuildAttendanceResult? AwardGuildAttendance(CharRow actor)
    {
        var now = DateTimeOffset.UtcNow;
        var (row, result) = GuildMutate(actor, (book, own) =>
        {
            if (own == null) return (actor, (GuildAttendanceResult?)null);
            bool granted = false;
            if (own.Members.TryGetValue(actor.Id, out var member))
            {
                string day = GuildRewardRules.DayKey(now);
                if (member.Attendance != day)
                {
                    member = GuildRewardRules.ApplyAttendanceReward(own, member, now) with { Attendance = day };
                    own.Members[actor.Id] = member;
                    granted = true;
                }
            }
            return (actor, new GuildAttendanceResult(actor, own, granted));
        });
        return result == null ? null : result with { Row = row };
    }

    public GuildRewardResult? AwardGuildDungeonClear(CharRow actor, uint dungeonId, long clearStamp)
    {
        if (clearStamp <= 0) return null;
        if (!_startedOnPostgres)
        {
            lock (_gate)
                if (!_file.GuildRegistry.Guilds.Any(g => g.Members.ContainsKey(actor.Id))) return null;
        }
        var now = DateTimeOffset.UtcNow;
        var (row, result) = GuildMutate(actor, (book, own) =>
        {
            if (own == null) return (actor, (GuildRewardResult?)null);
            if (own.LastClearReward.TryGetValue(actor.Id, out long last) && clearStamp <= last)
                return (actor, new GuildRewardResult(actor, own, false, 0, 0));
            own.LastClearReward[actor.Id] = clearStamp;

            const ulong expGain = 5000ul;
            const uint rawFundsGain = 500u;
            const uint pointsGain = 10u;
            const uint rawCoinGain = 30u;
            byte level = own.GuardianLevel is >= 1 and <= 5 ? own.GuardianLevel : (byte)1;

            own.Experience = unchecked(own.Experience + expGain);
            uint weeklyCap = GuildRewardRules.WeeklyContributionCap(level);
            if(own.ScoreClears<int.MaxValue)own.ScoreClears++;
            own.WeeklyContribution = GuildRewardRules.AddCapped(own.WeeklyContribution, (uint)expGain, weeklyCap);

            uint beforeFunds = own.PublicFunds;
            own.PublicFunds = GuildRewardRules.AddCapped(own.PublicFunds, rawFundsGain, GuildRewardRules.PublicFundsCap(level));
            uint addedFunds = own.PublicFunds - beforeFunds;
            own.GuildPoints += pointsGain;

            uint addedCoin = 0;
            if (own.Members.TryGetValue(actor.Id, out var member))
            {
                uint beforeCoin = member.GuildCoin;
                uint coin = GuildRewardRules.AddCapped(member.GuildCoin, rawCoinGain, GuildRewardRules.GuildCoinCap(level));
                addedCoin = coin - beforeCoin;
                member = member with
                {
                    GuildCoin = coin,
                    WeeklyContribution = GuildRewardRules.AddSaturated(member.WeeklyContribution, (uint)expGain),
                };
                own.Members[actor.Id] = member;
            }
            return (actor, new GuildRewardResult(actor, own, true, addedFunds, addedCoin));
        });
        return result == null ? null : result with { Row = row };
    }

    public GuildCraftResult StartGuildCrystalCraft(CharRow actor, uint npcId, uint benefitId)
    {
        if (!GuildRewardRules.TryGetCrystalCraft(benefitId, out byte requiredLevel, out uint fundsCost, out ushort yield))
            throw new GuildOpException("未找到对应的公会大厅制作配方。");
        if (npcId != 0 && npcId != GuildRewardRules.GuardianStoneNpcId)
            throw new GuildOpException("制作配方与目标大厅 NPC 不匹配。");
        var now = DateTimeOffset.UtcNow;
        long unix = now.ToUnixTimeSeconds();
        var (row, result) = GuildMutate(actor, (book, own) =>
        {
            var g = RequireGuild(own);
            if (g.GradeOf(actor.Id) is not (1 or 2))
                throw new GuildOpException("仅公会会长或副会长可以启动公会公共制作。");
            if (g.GuardianLevel < requiredLevel)
                throw new GuildOpException("对应大厅 NPC 等级不足，无法开始制作。");
            if (g.CrystalCraftEndsAt > unix)
                throw new GuildOpException("该大厅 NPC 当前已有进行中的制作任务。");
            if (g.PublicFunds < fundsCost)
                throw new GuildOpException($"公会资金不足：现有 {g.PublicFunds}，制作需要 {fundsCost}。");
            g.PublicFunds -= fundsCost;
            g.CrystalCraftBenefitId = benefitId;
            g.CrystalCraftEndsAt = checked(unix + GuildRewardRules.CrystalCraftMinutes * 60L);
            return (actor, new GuildCraftResult(actor, g, benefitId, yield, g.CrystalCraftEndsAt));
        });
        return result with { Row = row };
    }

    public GuildCraftResult CancelGuildCrystalCraft(CharRow actor, uint benefitId)
    {
        if (!GuildRewardRules.TryGetCrystalCraft(benefitId, out _, out _, out ushort yield))
            throw new GuildOpException("未找到对应的制作项目。");
        var now = DateTimeOffset.UtcNow;
        long unix = now.ToUnixTimeSeconds();
        var (row, result) = GuildMutate(actor, (book, own) =>
        {
            var g = RequireGuild(own);
            if (g.GradeOf(actor.Id) is not (1 or 2))
                throw new GuildOpException("仅公会会长或副会长可以取消公会公共制作。");
            if (g.CrystalCraftBenefitId != benefitId || g.CrystalCraftEndsAt <= unix)
                throw new GuildOpException("当前没有正在进行的该项制作任务。");
            g.CrystalCraftBenefitId = 0;
            g.CrystalCraftEndsAt = 0;
            return (actor, new GuildCraftResult(actor, g, benefitId, yield, 0));
        });
        return result with { Row = row };
    }
}