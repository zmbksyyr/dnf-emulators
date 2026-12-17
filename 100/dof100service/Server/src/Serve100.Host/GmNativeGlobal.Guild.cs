using System.Collections.Specialized;
using System.Text.Json;

namespace Serve100.Host;

internal static partial class GmNativeGlobal
{
    private const long MaxGuildExp=371740446,MaxCrystal=5000;
    private const int Guardian=400001060;
    // Minimum cumulative experience by guardian grade, levels 1 through 10.
    private static readonly int[][] GuildLevelStarts=
    [
        [0,150000,305250,465934,632241,804370,982523,1166911,1357753,1555274],
        [0,2394478,3051465,3731446,4435226,5163638,5917545,6697839,7505443,8341313],
        [0,11892654,14672886,17550427,20528681,23611175,26801556,30103600,33521215,37058447],
        [0,49139864,57854958,66875081,76210908,85873489,95874260,106225059,116938135,128026169],
        [0,159298583,179787752,200994042,222942552,245659260,269171053,293505758,318692178,344760123]
    ];

    private sealed record Hall(long Id,string Name,long Points,int Capacity,long Exp,long Today,long Funds,long Crystal,
        int Grade,string Master,int Members)
    {
        public int Level=>GuildLevelStarts[Grade].Count(v=>v<=Exp);
    }

    private static object Guild(Store db,NameValueCollection query,JsonElement? body,bool finish)
    {
        long? id=body is {} request?Number(request,"guildId"):QueryId(query,"guildId");
        if(body==null&&id==null&&QueryId(query,"characterId") is {} selectedCharacter)
            id=db.Value("SELECT guild_id FROM native_guild_member WHERE character_id=@p0",selectedCharacter) as long?
                ??throw new InvalidDataException("gm_guild_character_not_in_guild");
        const string select="""
            SELECT g.guild_id,g.name,g.guild_points,g.storage_capacity,coalesce(h.experience,0),coalesce(h.today_experience,0),
                coalesce(h.public_funds,0),coalesce(h.guild_crystal,0),coalesce(n.level,1)-1,
                coalesce((SELECT c.name FROM native_guild_member m JOIN character c ON c.id=m.character_id
                    WHERE m.guild_id=g.guild_id AND m.rank=1 ORDER BY c.id LIMIT 1),''),
                (SELECT count(*) FROM native_guild_member m WHERE m.guild_id=g.guild_id)
            FROM native_guild g LEFT JOIN native_guild_hall h USING(guild_id)
                LEFT JOIN native_guild_npc n ON g.guild_id=n.guild_id AND n.npc_id=400001060
            """;
        static Hall Row(Microsoft.Data.Sqlite.SqliteDataReader r)
        {
            int grade=r.GetInt32(8);
            if(grade is <0 or >4)throw new InvalidDataException("公会守护石等级不受支持。");
            return new(r.GetInt64(0),r.GetString(1),r.GetInt64(2),r.GetInt32(3),r.GetInt64(4),r.GetInt64(5),
                r.GetInt64(6),r.GetInt64(7),grade,r.GetString(9),r.GetInt32(10));
        }
        Hall One()=>db.Read(select+" WHERE g.guild_id=@p0",Row,id).SingleOrDefault()
            ??throw new InvalidDataException("gm_guild_not_found");
        object Details(Hall h)
        {
            var facilities=db.Read("""
                SELECT npc_id,level,upgrade_end_unix,contract_end_unix FROM native_guild_npc WHERE guild_id=@p0
                """,r=>new {npcId=r.GetInt32(0),level=r.GetInt32(1),upgrade=r.GetInt64(2),contract=r.GetInt64(3)},h.Id)
                .ToDictionary(n=>n.npcId);
            var npcs=Enumerable.Range(Guardian,8).Select(npcId=>
            {
                var row=facilities.GetValueOrDefault(npcId);
                bool isContract=npcId>=Guardian+4;
                return new {npcId,level=row?.level??1,maxLevel=isContract?4:5,isContract,
                    upgradeEndUnix=row?.upgrade??0,contractEndUnix=row?.contract??0,upgrading=row?.upgrade>0};
            }).ToArray();
            var members=db.Read("""
                SELECT c.id,c.account_id,c.slot,c.name,p.level,c.job,m.rank,m.contribution,m.weekly_contribution,
                    m.monthly_contribution,m.is_representative
                FROM native_guild_member m JOIN character c ON c.id=m.character_id JOIN native_progress p ON p.character_id=c.id
                WHERE m.guild_id=@p0 ORDER BY m.rank,c.id
                """,r=>new {characterId=r.GetInt64(0),accountId=r.GetInt64(1),slot=r.GetInt32(2),name=r.GetString(3),level=r.GetInt32(4),
                    job=r.GetInt32(5),rank=r.GetInt32(6),contribution=r.GetInt64(7),weeklyContribution=r.GetInt64(8),
                    monthlyContribution=r.GetInt64(9),isRepresentative=r.GetBoolean(10)},h.Id);
            return new {guildId=h.Id,name=h.Name,grade=h.Grade,level=h.Level,experience=h.Exp,maximumExperience=MaxGuildExp,
                todayExperience=h.Today,publicFunds=h.Funds,guildCrystal=h.Crystal,maximumCrystal=MaxCrystal,guildPoints=h.Points,
                storageCapacity=h.Capacity,memberCount=h.Members,runningUpgrades=npcs.Count(n=>n.upgrading),npcs,members};
        }
        if(body is not {} input)
        {
            var guilds=db.Read(select+" ORDER BY g.guild_id",Row).Select(h=>new {guildId=h.Id,name=h.Name,masterName=h.Master,
                grade=h.Grade,level=h.Level,experience=h.Exp,publicFunds=h.Funds,guildCrystal=h.Crystal,guildPoints=h.Points,
                memberCount=h.Members}).ToArray();
            return new {selected=id==null?null:Details(One()),guilds,gameplayApplied=false,message=Preview};
        }
        var current=One();
        int completed=0;
        bool cleared=false;
        if(finish)
        {
            if(db.Value("""
                SELECT 1 FROM native_guild_npc WHERE guild_id=@p0 AND upgrade_end_unix>0 AND
                    (npc_id NOT BETWEEN 400001060 AND 400001067 OR level>=CASE WHEN npc_id<400001064 THEN 5 ELSE 4 END)
                LIMIT 1
                """,id)!=null)throw new InvalidDataException("公会设施编号或升级等级超出支持范围。");
            completed=db.Write("""
                UPDATE native_guild_npc SET level=level+1,upgrade_end_unix=0 WHERE guild_id=@p0 AND upgrade_end_unix>0
                """,id);
        }
        else
        {
            if(current.Exp!=Number(input,"expectedExperience",0)||current.Funds!=Number(input,"expectedPublicFunds",0)
                ||current.Crystal!=Number(input,"expectedGuildCrystal",0)
                ||Optional(input,"expectedGuildPoints")!=null&&current.Points!=Number(input,"expectedGuildPoints",0))
                throw new InvalidDataException("gm_guild_hall_changed");
            long exp=Number(input,"experience",0,MaxGuildExp),funds=Number(input,"publicFunds",0,uint.MaxValue),
                crystal=Number(input,"guildCrystal",0,MaxCrystal),points=Number(input,"guildPoints",0,int.MaxValue);
            if(Flag(input,"clearLeaveCooldown"))
            {
                long cid=Number(input,"characterId");
                if(db.Value("SELECT 1 FROM character WHERE id=@p0",cid)==null)throw new InvalidDataException("未找到退会冷却对应的角色。");
                cleared=db.Write("DELETE FROM native_guild_leave WHERE character_id=@p0",cid)>0;
            }
            db.Write("""
                INSERT INTO native_guild_hall(guild_id,experience,public_funds,guild_crystal) VALUES(@p0,@p1,@p2,@p3)
                ON CONFLICT(guild_id) DO UPDATE SET experience=excluded.experience,public_funds=excluded.public_funds,
                    guild_crystal=excluded.guild_crystal
                """,id,exp,funds,crystal);
            db.Write("UPDATE native_guild SET guild_points=@p1 WHERE guild_id=@p0",id,points);
            var saved=One();
            if(saved.Exp!=exp||saved.Funds!=funds||saved.Crystal!=crystal||saved.Points!=points)
                throw new InvalidDataException("公会大厅数据回读不符。");
        }
        return new {saved=true,completedUpgrades=completed,clearedLeaveCooldown=cleared,hall=Details(One()),
            gameplayApplied=false,message=finish&&completed==0?"没有正在升级的公会设施。":Stored};
    }
}
