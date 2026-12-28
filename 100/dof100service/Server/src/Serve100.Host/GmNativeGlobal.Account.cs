using Microsoft.Data.Sqlite;
using Serve100.Game;
using Serve100.Infrastructure.Storage;
using System.Text.Json;

namespace Serve100.Host;

internal static partial class GmNativeGlobal
{
    private static System.Collections.Immutable.ImmutableArray<long> AdventureStarts=>Serve100.Game.LocalAdventureProfile.LevelStarts;

    private static object Adventure(Store db,long uid)
    {
        db.Account(uid);
        var row=db.Read("SELECT name,experience FROM native_adventure_account WHERE account_id=@p0",
            r=>new {name=r.GetString(0),experience=r.GetInt64(1)},uid).SingleOrDefault();
        long exp=row?.experience??0;
        int level=AdventureStarts.Count(n=>n<=exp);
        var doc=db.Doc(uid,"adventure_expedition");
        return new {accountId=uid,name=row?.name??"",level,maximumLevel=AdventureStarts.Length,experience=exp,
            levelExperience=exp-AdventureStarts[level-1],
            nextLevelExperience=level==AdventureStarts.Length?(long?)null:AdventureStarts[level]-AdventureStarts[level-1],
            honor=Field(doc,"Honor",0L),valor=Field(doc,"Valor",0L),levelStarts=AdventureStarts,
            gameplayApplied=true};
    }

    private static long WeekStart(long now)
    {
        var china=DateTimeOffset.FromUnixTimeSeconds(now).ToOffset(China).AddHours(-6);
        var thursday=china.Date.AddDays(-((int)china.DayOfWeek+3)%7);
        return new DateTimeOffset(thursday.AddHours(6),China).ToUnixTimeSeconds();
    }

    private static object Weekly(SqliteConnection connection,SqliteTransaction tx,Store db,long uid,JsonElement? body,bool guidance)
    {
        db.Account(uid);
        var now=DateTimeOffset.FromUnixTimeSeconds(db.Now);
        // 客户端 N2110 和实际领取使用本地角色号。网页始终按原生 CID 展示。
        var state=SqliteStateStore.WeeklyForEdit(connection,tx,uid,now);
        long week=WeekStart(db.Now);
        var choices=db.Read("""
            SELECT c.id,c.creation_id,c.name,c.slot,p.level,r.local_id FROM character c
            JOIN native_progress p ON p.character_id=c.id
            JOIN s9a1_roster r ON r.native_id=c.id AND r.creation_id=c.creation_id
            WHERE c.account_id=@p0 ORDER BY c.slot,c.id
            """,r=>new {character=r.GetInt64(0),creation=r.GetString(1),name=r.GetString(2),slot=r.GetInt32(3),
                level=r.GetInt32(4),local=checked((ushort)r.GetInt64(5))},uid);
        var bindings=state.Claimers.Select(row=>
        {
            var current=choices.SingleOrDefault(c=>c.local==row.Character);
            return new {character=current?.character??-row.Character,creation=current?.creation,name=current?.name??row.Name,
                deleted=current==null,slot=current?.slot,grades=row.Grades};
        }).ToArray();
        if(guidance)
            return bindings.Select(b=>new {b.character,b.name,b.deleted,fame=(int?)null,recommendations=Array.Empty<object>(),
                available=false,message="已读取本周绑定，尚未接入名望和副本推荐算法。"}).ToArray();
        string revision=Revision(new {uid,week,choices,bindings});
        if(body is not {} input)
            return new {accountId=uid,week,bindings,available=choices,revision,canWrite=true,gameplayApplied=true,
                message="领取时自动绑定，手动改绑保留本周已领奖励。"};
        Verify(input,revision);
        if(Optional(input,"characters") is not {ValueKind:JsonValueKind.Array} ids||ids.GetArrayLength()>LocalWeeklyMissionRules.Characters)
            throw new InvalidDataException("每周最多绑定 3 名角色。");
        var requested=ids.EnumerateArray().Select(item=>item.ValueKind==JsonValueKind.Number&&item.TryGetInt64(out long id)&&id>0
            ?id:throw new InvalidDataException("无效角色编号。")).ToArray();
        if(requested.Distinct().Count()!=requested.Length)throw new InvalidDataException("不能重复绑定角色。");
        var next=requested.Select(id=>
        {
            var role=choices.SingleOrDefault(c=>c.character==id&&c.level>=96)
                ??throw new InvalidDataException("只能绑定本账号 96 级及以上的角色。");
            byte grades=state.Claimers.FirstOrDefault(row=>row.Character==role.local)?.Grades??0;
            // 解绑不撤回邮件，再次绑定按本周投递回执还原每一档，避免重复发奖。
            for(int i=0;i<LocalWeeklyMissionRules.Rewards.Length;i++)
                if(db.Value("SELECT 1 FROM s9a1_local_receipt_entries WHERE character_id=@p0 AND receipt_key=@p1",
                    role.local,LocalWeeklyMissionRules.Key(state.Week,i))!=null)grades|=(byte)(1<<i);
            return new LocalWeeklyMissionClaimer(role.local,role.name,grades);
        }).ToArray();
        SqliteStateStore.SetWeeklyBindings(connection,tx,uid,state with {Claimers=[..next]});
        return new {success=true,gameplayApplied=true,message=$"本周已绑定 {next.Length} 名角色，已领取的奖励保持不变。"};
    }
}
