using Microsoft.AspNetCore.Http;
using System.Text.Json;
using Serve100.Game;

namespace Serve100.Host;

public sealed partial class GmWebService
{
    private async Task<object> GuildHallAsync(LocalGuildService guilds,HttpContext context,string route,CancellationToken token)
    {
        if(!HttpMethods.IsPost(context.Request.Method))
        {
            var query=context.Request.Query;
            uint? id=uint.TryParse(query["guildId"],out var guild)&&guild>0?guild:null;
            ushort? member=null;
            if(id is null&&(query.ContainsKey("localId")||query.ContainsKey("characterId")))
            {
                using var db=Open();
                using var tx=db.BeginTransaction(deferred:true);
                long local;
                if(query.ContainsKey("localId"))
                {
                    if(!long.TryParse(query["localId"],out local))throw new InvalidDataException("角色编号无效。");
                }
                else
                {
                    // 旧版网页使用原生 CID 请求大厅，新版只传本服角色编号。
                    if(!long.TryParse(query["characterId"],out var cid)
                        ||Scalar(db,tx,"SELECT local_id FROM s9a1_roster WHERE native_id=@p0",cid) is not long mapped)
                        throw new InvalidDataException("该 CID 没有对应的本服角色。");
                    local=mapped;
                }
                if(local is <1 or >ushort.MaxValue)throw new InvalidDataException("角色编号无效。");
                _=Identify(db,tx,local);
                member=(ushort)local;
            }
            return await guilds.GmHallAsync(id,member,token);
        }
        if(await ReadJsonAsync(context,token) is not {ValueKind:JsonValueKind.Object} input)throw new InvalidDataException("请求格式不正确。");
        uint Value(string name,uint max,uint min=0)=>(uint)HotLong(input,name,min,max);
        uint guildId=Value("guildId",uint.MaxValue,1);
        ushort MemberId()=>(ushort)Value("characterId",ushort.MaxValue,1);
        if(route=="guild-hall/facility")
            return await guilds.GmSetFacilityAsync(guildId,Value("npcId",uint.MaxValue),Value("level",5,1),
                input.GetProperty("contractDays").ValueKind==JsonValueKind.Null?null:Value("contractDays",90),
                Value("expectedLevel",5,1),Value("expectedContractEndUnix",uint.MaxValue),token);
        if(route=="guild-hall/contribution")
            return await guilds.GmSetContributionAsync(guildId,MemberId(),Value("contribution",uint.MaxValue),
                Value("weeklyContribution",uint.MaxValue),Value("monthlyContribution",uint.MaxValue),
                Value("expectedContribution",uint.MaxValue),Value("expectedWeeklyContribution",uint.MaxValue),
                Value("expectedMonthlyContribution",uint.MaxValue),token);
        if(route=="guild-hall/trainer")
        {
            int[] Slots(string name)
            {
                var slots=input.GetProperty(name);
                if(slots.GetArrayLength()!=LocalGuildHallRules.TrainerBuffSlots)throw new InvalidDataException("教官数据需要 16 个槽位。");
                return slots.EnumerateArray().Select(slot=>slot.GetInt32()).ToArray();
            }
            return await guilds.GmSetTrainerAsync(guildId,MemberId(),Slots("states"),Slots("expectedStates"),token);
        }
        if(route=="guild-hall/finish-upgrade")return await guilds.GmHurryAsync(Value("guildId",uint.MaxValue,1),
            Value("npcId",uint.MaxValue),Value("seconds",31536000),token);
        if(route=="guild-hall/ranking")
        {
            var current=new uint?[LocalGuildRankingRules.Count];var last=new uint[LocalGuildRankingRules.Count];
            for(int i=0;i<current.Length;i++)
            {
                // 当月点数留空（null）表示按实际数据。
                if(input.GetProperty("current"+i).ValueKind!=JsonValueKind.Null)current[i]=Value("current"+i,LocalGuildRankingRules.Maximum[i]);
                last[i]=Value("last"+i,LocalGuildRankingRules.Maximum[i]);
            }
            var prior=input.GetProperty("expected");
            var items=prior.GetProperty("items").EnumerateArray().ToArray();
            var expected=new LocalGuildRanking
            {
                Month=prior.GetProperty("month").GetInt64(),PreviousRank=prior.GetProperty("previousRank").GetUInt32(),
                Current=items.Select(row=>row.TryGetProperty("current",out var score)&&score.ValueKind!=JsonValueKind.Null?(uint?)score.GetUInt32():null).ToArray(),
                Last=items.Select(row=>row.GetProperty("last").GetUInt32()).ToArray()
            };
            return await guilds.GmEditRankingAsync(guildId,current,last,Value("previousRank",9999),token,expected);
        }
        return await guilds.GmEditHallAsync(new(Value("guildId",uint.MaxValue,1),Value("experience",LocalGuildService.GmMaxExperience),
            Value("publicFunds",uint.MaxValue),Value("guildCrystal",LocalGuildService.GmMaxCrystal),Value("guildPoints",uint.MaxValue),
            Value("expectedExperience",uint.MaxValue),Value("expectedPublicFunds",uint.MaxValue),Value("expectedGuildCrystal",uint.MaxValue),
            Value("expectedGuildPoints",uint.MaxValue),
            input.TryGetProperty("attendanceFunds",out _)?Value("attendanceFunds",LocalGuildHallRules.FundsLimit(5)):null,
            input.TryGetProperty("expectedAttendanceFunds",out _)?Value("expectedAttendanceFunds",LocalGuildHallRules.FundsLimit(5)):null),token);
    }

}
