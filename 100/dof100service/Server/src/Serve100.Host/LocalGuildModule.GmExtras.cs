using Serve100.Game;

namespace Serve100.Host;

public sealed partial class LocalGuildService
{
    // 契约天数留空保留原到期时间；指定天数从现在起算，不叠加，也不扣公会资金。
    internal Task<object> GmSetFacilityAsync(uint guildId,uint npcId,uint level,uint? contractDays,
        uint expectedLevel,uint expectedContractEndUnix,CancellationToken token)=>GmChangeAsync(guildId,guild=>
    {
        if(!LocalGuildHallRules.IsFacility(npcId)||level<1||level>LocalGuildHallRules.MaxLevel(npcId))
            throw new InvalidDataException("设施编号或等级不正确。");
        var facility=guild.Facility(npcId);
        if(facility.Level!=expectedLevel||facility.ContractEndsAt!=expectedContractEndUnix)
            throw new InvalidDataException("gm_guild_hall_changed");
        if(facility.Level!=level&&facility.UpgradeEndsAt!=0)
            throw new InvalidDataException("请先完成该设施正在进行的升级。");
        if(contractDays is {} days)
        {
            if(!LocalGuildHallRules.IsContractNpc(npcId)||days>LocalGuildHallRules.MaxContractDays)
                throw new InvalidDataException("只有契约设施能设置契约，天数为 0 至 90。");
            facility.ContractEndsAt=days==0?0:checked((uint)(Now+days*86400L));
        }
        if(npcId==LocalGuildHallRules.GuardianStoneNpcId&&facility.Level!=level)
            foreach(var member in guild.Members)member.PromotionPending=level>facility.Level;
        facility.Level=(byte)level;
        return 0;
    },token);

    internal Task<object> GmSetContributionAsync(uint guildId,ushort characterId,uint contribution,uint weeklyContribution,
        uint monthlyContribution,uint expectedContribution,uint expectedWeeklyContribution,uint expectedMonthlyContribution,
        CancellationToken token)=>GmChangeAsync(guildId,guild=>
    {
        var member=guild.Member(characterId)??throw new InvalidDataException("角色不在该公会中。");
        var now=_clock.GetUtcNow();
        long week=LocalCashPurchaseLimits.WeekStart(now),month=LocalCashPurchaseLimits.MonthStart(now);
        if(member.Contribution!=expectedContribution||
            (member.ContributionWeek==week?member.WeeklyContribution:0)!=expectedWeeklyContribution||
            (member.ContributionMonth==month?member.MonthlyContribution:0)!=expectedMonthlyContribution)
            throw new InvalidDataException("gm_guild_hall_changed");
        if(weeklyContribution>contribution||monthlyContribution>contribution)
            throw new InvalidDataException("本周、本月贡献度均不能超过累计贡献度。");
        member.Contribution=contribution;
        member.ContributionWeek=week;member.WeeklyContribution=weeklyContribution;
        member.ContributionMonth=month;member.MonthlyContribution=monthlyContribution;
        return 0;
    },token);

    internal Task<object> GmSetTrainerAsync(uint guildId,ushort characterId,int[] states,int[] expectedStates,
        CancellationToken token)=>GmChangeAsync(guildId,guild=>
    {
        var member=guild.Member(characterId)??throw new InvalidDataException("角色不在该公会中。");
        if(states.Length!=LocalGuildHallRules.TrainerBuffSlots||states.Any(x=>x is not (0 or 2 or 3)))
            throw new InvalidDataException("训练教官需要 16 个状态，分别为未买、已购或启用。");
        if(!member.TrainerBuffStates.Select(x=>(int)x).SequenceEqual(expectedStates))
            throw new InvalidDataException("gm_guild_hall_changed");
        if(states.Count(x=>x==3)>12)throw new InvalidDataException("最多同时启用 12 个训练教官 Buff。");
        byte level=guild.ActiveTrainerLevel(Now);
        for(int i=0;i<states.Length;i++)
        {
            // 降级或契约到期后，保留未改的已购记录；重新解锁和启用必须符合当前条件。
            if(states[i]==expectedStates[i]||states[i]==0)continue;
            if(LocalGuildHallRules.BenefitSpecs[5001u+(uint)i].RequiredNpcLevel>level)
                throw new InvalidDataException("请先签约训练教官并提升至对应等级。");
        }
        member.TrainerBuffStates=Array.ConvertAll(states,x=>(byte)x);
        return 0;
    },token);

    private static object[] GmSmallGroups(LocalGuild guild)=>guild.SmallGroups.Select(group=>new
    {
        id=group.Id,name=group.Name,text=group.Text,isPrivate=group.Private,leaderId=group.Leader,
        leaderName=guild.Member(group.Leader)!.Name,members=group.Members.Select(id=>guild.Member(id)!.Name).ToArray()
    }).ToArray();
}
