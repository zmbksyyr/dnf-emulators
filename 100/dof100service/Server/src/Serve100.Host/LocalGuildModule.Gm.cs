using Microsoft.Extensions.Logging;
using System.Text.Json;
using Serve100.Game;

namespace Serve100.Host;

/// <summary>网页 GM 的公会管理：直接读写运行中的公会状态，保存后推给在线成员。</summary>
public sealed partial class LocalGuildService
{
    internal const uint GmMaxExperience=371740446,GmMaxCrystal=5000;
    internal sealed record GmHallEdit(uint GuildId,uint Experience,uint PublicFunds,uint GuildCrystal,uint GuildPoints,
        uint ExpectedExperience,uint ExpectedPublicFunds,uint ExpectedGuildCrystal);

    internal async Task<object> GmHallAsync(uint? guildId,ushort? character,CancellationToken token)
    {
        await _gate.WaitAsync(token);
        try
        {
            if(_registry.AdvanceFacilities(Now))Commit();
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
        // 玩家可能同时在升级设施或购买福利，旧页面不能覆盖刚扣过的资源。
        if(guild.Experience!=edit.ExpectedExperience||guild.PublicFunds!=edit.ExpectedPublicFunds||guild.GuildCrystal!=edit.ExpectedGuildCrystal)
            throw new InvalidDataException("gm_guild_hall_changed");
        guild.Experience=edit.Experience;guild.PublicFunds=edit.PublicFunds;
        guild.GuildCrystal=edit.GuildCrystal;guild.GuildPoints=edit.GuildPoints;
        return 0;
    },token);

    internal Task<object> GmFinishUpgradesAsync(uint guildId,CancellationToken token)=>GmChangeAsync(guildId,guild=>
    {
        int completed=0;
        foreach(var facility in guild.Facilities.Where(f=>f.UpgradeEndsAt>0))
        {
            facility.Level=(byte)Math.Min(LocalGuildHallRules.MaxLevel(facility.NpcId),facility.Level+1);
            facility.UpgradeEndsAt=0;completed++;
        }
        return completed;
    },token);

    private async Task<object> GmChangeAsync(uint guildId,Func<LocalGuild,int> change,CancellationToken token)
    {
        var online=await OnlineMapAsync(token);
        object hall;int completed;
        var updates=new List<(ushort Actor,GuildStatePackets State)>();
        await _gate.WaitAsync(token);
        try
        {
            if(_registry.AdvanceFacilities(Now))Commit();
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
    private static object GmDetails(LocalGuild g)=>new
    {
        guildId=g.Id,name=g.Name,grade=g.GuildClass,level=g.Level,experience=g.Experience,maximumExperience=GmMaxExperience,
        todayExperience=g.TodayExperience,publicFunds=g.PublicFunds,guildCrystal=g.GuildCrystal,maximumCrystal=GmMaxCrystal,
        guildPoints=g.GuildPoints,storageCapacity=g.CargoCapacity,memberCount=g.Members.Count,
        runningUpgrades=g.Facilities.Count(f=>f.UpgradeEndsAt>0),
        npcs=g.Facilities.Select(f=>new {npcId=f.NpcId,level=f.Level,maxLevel=LocalGuildHallRules.MaxLevel(f.NpcId),
            isContract=LocalGuildHallRules.IsContractNpc(f.NpcId),upgradeEndUnix=f.UpgradeEndsAt,contractEndUnix=f.ContractEndsAt,
            upgrading=f.UpgradeEndsAt>0}).ToArray(),
        // 网页的职位从 0（会长）起。
        members=g.Members.OrderBy(m=>m.Grade).ThenBy(m=>m.Id).Select(m=>new {characterId=m.Id,accountId=m.Account,name=m.Name,level=m.Level,
            job=m.Job,rank=m.Grade-1,contribution=0,weeklyContribution=0,monthlyContribution=0,isRepresentative=false}).ToArray()
    };
}
