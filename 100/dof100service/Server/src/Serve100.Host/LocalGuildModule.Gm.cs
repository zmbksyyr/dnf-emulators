using Microsoft.Extensions.Logging;
using System.Text.Json;
using Serve100.Game;

namespace Serve100.Host;

/// <summary>网页 GM 的公会管理：直接读写运行中的公会状态，保存后推给在线成员。</summary>
public sealed partial class LocalGuildService
{
    internal const uint GmMaxExperience=LocalGuildExperienceRules.Maximum,GmMaxCrystal=LocalGuildHallRules.MaxCrystal;
    internal sealed record GmHallEdit(uint GuildId,uint Experience,uint PublicFunds,uint GuildCrystal,uint GuildPoints,
        uint ExpectedExperience,uint ExpectedPublicFunds,uint ExpectedGuildCrystal,uint ExpectedGuildPoints,
        uint? AttendanceFunds=null,uint? ExpectedAttendanceFunds=null);

    internal async Task<object> GmHallAsync(uint? guildId,ushort? character,CancellationToken token)
    {
        await _gate.WaitAsync(token);
        try
        {
            await AdvanceGuildsAsync(token);
            var selected=guildId is {} id?GmFind(id):character is {} actor?_registry.Of(actor):null;
            return new {selected=selected is null?null:GmDetails(selected),gameplayApplied=true,
                guilds=_registry.Guilds.OrderBy(g=>g.Id).Select(g=>new {guildId=g.Id,name=g.Name,masterName=g.Master?.Name??"",
                    grade=g.GuildClass,level=g.Level,experience=g.Experience,publicFunds=g.PublicFunds,guildCrystal=g.GuildCrystal,
                    guildPoints=g.GuildPoints,memberCount=g.Members.Count}).ToArray()};
        }
        finally{_gate.Release();}
    }

    internal Task<object> GmEditHallAsync(GmHallEdit edit,CancellationToken token)=>GmChangeAsync(edit.GuildId,guild=>
    {
        // 玩家可能同时在升级设施、购买福利或通关，旧页面不能覆盖刚变过的数值。
        if(guild.Experience!=edit.ExpectedExperience||guild.PublicFunds!=edit.ExpectedPublicFunds||guild.GuildCrystal!=edit.ExpectedGuildCrystal
            ||guild.GuildPoints!=edit.ExpectedGuildPoints
            ||edit.AttendanceFunds.HasValue&&guild.AttendanceFunds!=edit.ExpectedAttendanceFunds)
            throw new InvalidDataException("gm_guild_hall_changed");
        if(edit.AttendanceFunds is {} amount)
        {
            if(amount>LocalGuildHallRules.FundsLimit(5))throw new InvalidDataException("签到资金超过守护石的最高资金上限。");
            guild.AttendanceFunds=amount;
        }
        guild.Experience=edit.Experience;guild.PublicFunds=edit.PublicFunds;
        guild.GuildCrystal=edit.GuildCrystal;guild.GuildPoints=edit.GuildPoints;
        return 0;
    },token);

    /// <summary>加速升级和生产：npcId 为 0 对全部设施，seconds 为 0 立即完成。</summary>
    internal Task<object> GmHurryAsync(uint guildId,uint npcId,uint seconds,CancellationToken token)=>GmChangeAsync(guildId,guild=>
    {
        int count=guild.Hurry(npcId,seconds,Now);
        _registry.AdvanceFacilities(Now);
        return count;
    },token);

    private async Task<object> GmChangeAsync(uint guildId,Func<LocalGuild,int> change,CancellationToken token)
    {
        var online=await OnlineMapAsync(token);
        object hall;int completed;
        var updates=new List<(ushort Actor,GuildStatePackets State)>();
        await _gate.WaitAsync(token);
        try
        {
            await AdvanceGuildsAsync(token);
            var guild=GmFind(guildId);
            completed=change(guild);
            Commit();
            hall=GmDetails(guild);
            foreach(var member in guild.Members.Where(m=>online.ContainsKey(m.Id)))
                updates.Add((member.Id,StatePackets(member.Id,guild,online)));
        }
        finally{_gate.Release();}
        // 已经保存；客户端断开不能再让这次修改报失败。
        foreach(var (actor,state) in updates)
            try{await SendStateAsync(ToActor(actor),state,CancellationToken.None);}
            catch(Exception e) when(e is IOException or InvalidOperationException or OperationCanceledException or System.Net.Sockets.SocketException)
            {_log.LogWarning(e,"GmGuildPushFailed {Actor}",actor);}
        return new {success=true,saved=true,completedUpgrades=completed,clearedLeaveCooldown=false,hall,gameplayApplied=true,
            onlineMembers=updates.Count,message=updates.Count>0?"已保存并推送给在线成员。":"已保存，成员上线后生效。"};
    }

    private LocalGuild GmFind(uint id)=>_registry.Find(id)??throw new InvalidDataException("gm_guild_not_found");
    private object GmDetails(LocalGuild g)=>new
    {
        guildId=g.Id,name=g.Name,grade=g.GuildClass,level=g.Level,experience=g.Experience,maximumExperience=GmMaxExperience,
        attendanceFunds=g.AttendanceFunds,fundsLimit=LocalGuildHallRules.FundsLimit(g.GuardianLevel),
        todayExperience=g.TodayExperience,publicFunds=g.PublicFunds,guildCrystal=g.GuildCrystal,maximumCrystal=GmMaxCrystal,
        guildPoints=g.GuildPoints,storageCapacity=g.CargoCapacity,memberCount=g.Members.Count,
        runningUpgrades=g.Tasks().Count(),
        npcs=g.Facilities.Select(f=>new {npcId=f.NpcId,level=f.Level,maxLevel=LocalGuildHallRules.MaxLevel(f.NpcId),
            isContract=LocalGuildHallRules.IsContractNpc(f.NpcId),upgradeEndUnix=f.UpgradeEndsAt,contractEndUnix=f.ContractEndsAt,
            upgrading=f.UpgradeEndsAt>0,
            crafts=g.Tasks().Where(t=>t.Craft&&t.NpcId==f.NpcId).Select(t=>new {owner=t.Owner,endUnix=t.EndsAt}).ToArray()}).ToArray(),
        ranking=GmRanking(g),
        smallGroups=GmSmallGroups(g),
        notice=g.Notice,promotion=g.Promotion,createdAt=g.CreatedAt,applicationCount=g.Applications.Count,
        cargoUsed=g.Cargo.Count,
        hongbaos=g.Hongbaos.OrderByDescending(h=>h.Id).Select(h=>new {id=h.Id,sender=h.Sender,shares=h.Shares,
            remaining=h.Remaining,total=h.Total,expiresAt=h.ExpiresAt}).ToArray(),
        commonBenefits=g.CommonBenefits.Select(e=>new {benefitId=e.BenefitId,expireAt=e.ExpireAt,value=e.CountOrValue}).ToArray(),
        // 网页的职位从 0（会长）起。
        members=g.Members.OrderBy(m=>m.Grade).ThenBy(m=>m.Id).Select(m=>new {characterId=m.Id,accountId=m.Account,name=m.Name,level=m.Level,
            job=m.Job,rank=m.Grade-1,contribution=m.Contribution,
            trainerStates=m.TrainerBuffStates.Select(x=>(int)x).ToArray(),adventureLevel=m.AdventureLevel,
            benefits=m.Benefits.Select(e=>new {benefitId=e.BenefitId,expireAt=e.ExpireAt,value=e.CountOrValue}).ToArray(),
            weeklyContribution=m.ContributionWeek==LocalCashPurchaseLimits.WeekStart(_clock.GetUtcNow())?m.WeeklyContribution:0,
            monthlyContribution=m.ContributionMonth==LocalCashPurchaseLimits.MonthStart(_clock.GetUtcNow())?m.MonthlyContribution:0,isRepresentative=false}).ToArray()
    };
}
