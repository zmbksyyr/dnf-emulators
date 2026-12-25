using Microsoft.AspNetCore.Http;
using System.Text.Json;
using Serve100.Game;
using Microsoft.Data.Sqlite;

namespace Serve100.Host;

public sealed partial class GmWebService
{
    private async Task<object> GuildHallAsync(LocalGuildService guilds,HttpContext context,string route,CancellationToken token)
    {
        if(!HttpMethods.IsPost(context.Request.Method))
        {
            var query=context.Request.Query;
            uint? id=uint.TryParse(query["guildId"],out var guild)&&guild>0?guild:null;
            return await guilds.GmHallAsync(id,id is null&&long.TryParse(query["characterId"],out var cid)?GuildCharacter(cid):null,token);
        }
        if(await ReadJsonAsync(context,token) is not {ValueKind:JsonValueKind.Object} input)throw new InvalidDataException("请求格式不正确。");
        uint Value(string name,uint max,uint min=0)=>(uint)HotLong(input,name,min,max);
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
            return await guilds.GmEditRankingAsync(Value("guildId",uint.MaxValue,1),current,last,Value("previousRank",9999),token);
        }
        return await guilds.GmEditHallAsync(new(Value("guildId",uint.MaxValue,1),Value("experience",LocalGuildService.GmMaxExperience),
            Value("publicFunds",uint.MaxValue),Value("guildCrystal",LocalGuildService.GmMaxCrystal),Value("guildPoints",uint.MaxValue),
            Value("expectedExperience",uint.MaxValue),Value("expectedPublicFunds",uint.MaxValue),Value("expectedGuildCrystal",uint.MaxValue),
            Value("expectedGuildPoints",uint.MaxValue)),token);
    }

    // 网页用原生存档的角色编号，公会名单用本服角色编号。
    private ushort? GuildCharacter(long native)
    {
        using var db=Open();using var cmd=db.CreateCommand();
        cmd.CommandText="SELECT local_id FROM s9a1_roster WHERE native_id=@id";
        cmd.Parameters.AddWithValue("@id",native);
        return cmd.ExecuteScalar() is long id&&id is >0 and <=ushort.MaxValue?(ushort)id:null;
    }
}
