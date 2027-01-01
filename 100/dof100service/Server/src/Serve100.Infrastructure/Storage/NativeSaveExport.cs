using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;
using Serve100.Game;

namespace Serve100.Infrastructure.Storage;

// No matching native fields have been established for these values. Only restore them
// for the same character and unchanged progression. The other server ignores this data.
internal sealed record LocalSaveExtras(string CreationId,byte Job,LocalSkillBuild? DuelSkills,
    ImmutableDictionary<uint,long> QuestTicketCooldowns,uint Hp,uint Mp,int LuckPoints,int LuckPlayMinutes,int WatcherGauge=0,
    ImmutableDictionary<ushort,bool>? SkillSwitches=null,ImmutableDictionary<ushort,bool>? OtherSkillSwitches=null);

/// <summary>离线转换。调用方提供两个独立快照，目标必须为可丢弃的成品存档副本。</summary>
public static partial class NativeSaveExport
{
    private sealed record Account(string Key,long Cera,long Mileage,int Capacity,long Money,long EventCera);
    private sealed record Origin(long CharacterId,long AccountId,string CreationId);
    private sealed record Character(long Id,int Slot,string Name,byte Job,byte Level,long Gold,int Capacity,
        int Town,int Area,int X,int Y,int Direction,int? ReturnTown,int? ReturnArea,int? ReturnX,int? ReturnY,
        LocalGameplayProfile Profile,long Created,Origin? Source);
    private sealed record Item(long? Owner,int List,int Slot,uint Template,uint Data,LocalItemAttributes Attributes,
        bool Stackable,bool ExtraDetail,byte OzmaGrade,ulong MedalGems);

    internal sealed class Database(SqliteConnection connection,SqliteTransaction transaction,bool local=false)
    {
        private SqliteCommand Command(string sql,object?[] values)
        {
            var command=connection.CreateCommand();
            command.Transaction=transaction;
            command.CommandText=local?NativeStorageSql.Rewrite(sql):sql;
            for(int i=0;i<values.Length;i++)command.Parameters.AddWithValue($"@p{i}",values[i]??DBNull.Value);
            return command;
        }

        internal SqliteCommand ReaderCommand(string sql)=>Command(sql,[]);

        public List<T> Read<T>(string sql,Func<SqliteDataReader,T> project,params object?[] values)
        {
            using var command=Command(sql,values);
            using var reader=command.ExecuteReader();
            var rows=new List<T>();
            while(reader.Read())rows.Add(project(reader));
            return rows;
        }

        public object? Value(string sql,params object?[] values)
        {
            using var command=Command(sql,values);
            return command.ExecuteScalar();
        }

        public void Execute(string sql,params object?[] values)
        {
            using var command=Command(sql,values);
            command.ExecuteNonQuery();
        }
    }

    public static int Write(SqliteConnection source,SqliteConnection target,List<string> warnings)
    {
        if(ReferenceEquals(source,target)||!string.IsNullOrEmpty(source.DataSource)
            &&string.Equals(source.DataSource,target.DataSource,StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("转换必须使用两份独立存档。");
        using var read=source.BeginTransaction(deferred:true);
        using var write=target.BeginTransaction();
        var input=new Database(source,read);
        var output=new Database(target,write);
        if(output.Value("PRAGMA foreign_keys") is not 1L)
            throw new InvalidDataException("成品存档副本须开启外键检查。");
        var accounts=input.Read("""
            SELECT account,cera,mileage,cargo_capacity,cargo_gold,event_cera FROM local_entry_accounts a
            WHERE EXISTS(SELECT 1 FROM local_entry_characters c WHERE c.account=a.account)
            """,r=>new Account(r.GetString(0),r.GetInt64(1),r.GetInt64(2),r.GetInt32(3),r.GetInt64(4),r.GetInt64(5)));
        var owners=output.Read("SELECT id FROM account",r=>r.GetInt64(0));
        if(accounts.Count!=1||owners.Count!=1)
            throw new InvalidDataException("需要恰好一个有角色的本服账号和一个成品账号，不能自动合并或选择多账号。");
        var account=accounts.Single();
        long owner=owners.Single();
        var heroes=input.Read("""
            SELECT id,storage_slot,name,job,level,gold,personal_capacity_100,town,area,x,y,direction,
                   return_town,return_area,return_x,return_y,gameplay_json,created
            FROM local_entry_characters WHERE account=@p0 ORDER BY storage_slot,id
            """,ReadCharacter,account.Key);
        var reservedNames=heroes.Select(c=>c.Name.ToUpperInvariant()).ToHashSet();
        if(heroes.Count>68||reservedNames.Count!=heroes.Count)
            throw new InvalidDataException("角色数量超过 68 或名称在成品服中冲突。");
        string utc=DateTime.UtcNow.ToString("O",CultureInfo.InvariantCulture);
        var ids=new Dictionary<long,long>();
        var notes=new List<string>();
        EnsureSidecar(target,write);
        foreach(var hero in heroes)
        {
            long id=MatchOrAppend(output,account.Key,owner,hero,reservedNames,notes);
            if(ids.ContainsValue(id))throw new InvalidDataException("两个来源角色指向同一目标，已取消转换。");
            ids.Add(hero.Id,id);
            WriteCharacter(output,id,hero,utc,notes);
        }
        WriteAccount(input,output,account,owner,utc,notes);
        WriteConfigurations(input,output,notes);
        WriteItems(input,output,account,owner,ids,notes);
        if(output.Value("PRAGMA foreign_key_check") is not null)
            throw new InvalidDataException("成品存档副本存在失效外键，已取消转换。");
        notes.Add("成品库保留原有账号认证、未匹配角色和未覆盖的物品。按槽位合并不追踪跨服移动或删除，重复互转前请核对库存。");
        notes.Add("决斗技能、任务券冷却、HP/MP 和幸运仅供未改变成长与配点的角色转回本服时恢复，成品服不读取这些附加值。");
        notes.Add("经验变更会触发成品库的冒险团经验和成长胶囊规则。邮件、宠物与时装、成就、公会、契约、活动、交易回执等独有进度不跨服覆盖。");
        read.Commit();
        write.Commit();
        warnings.AddRange(notes);
        return heroes.Count;
    }

    internal static void EnsureSidecar(SqliteConnection db,SqliteTransaction tx)
    {
        var output=new Database(db,tx);
        output.Execute("""
            CREATE TABLE IF NOT EXISTS s9a1_skill_points_v1(
                character_id INTEGER PRIMARY KEY REFERENCES character(id) ON DELETE CASCADE,
                level INTEGER NOT NULL, experience INTEGER NOT NULL, branch INTEGER NOT NULL,
                awakening INTEGER NOT NULL, skills_json TEXT NOT NULL, sp INTEGER NOT NULL, tp INTEGER NOT NULL,
                other_sp INTEGER, other_tp INTEGER, bonus_json TEXT, local_extra_json TEXT)
            """);
        if(output.Value("SELECT 1 FROM pragma_table_info('s9a1_skill_points_v1') WHERE name='bonus_json'") is null)
            output.Execute("ALTER TABLE s9a1_skill_points_v1 ADD COLUMN bonus_json TEXT");
        if(output.Value("SELECT 1 FROM pragma_table_info('s9a1_skill_points_v1') WHERE name='local_extra_json'") is null)
            output.Execute("ALTER TABLE s9a1_skill_points_v1 ADD COLUMN local_extra_json TEXT");
    }

    // One save needs its old and new image; the old one is the new one of the last save. Keep both.
    // The whole text is compared, so the character ID only picks a slot and other stores just miss.
    private const int ProfileMemoCharacterLimit=512*1024;
    private sealed record ProfileMemo(string Json,LocalGameplayProfile Profile,ProfileMemo? Older);
    private static readonly ProfileMemo?[] ProfileMemos=new ProfileMemo?[512];
    private static LocalGameplayProfile ReadProfile(long character,string json)
    {
        if(json=="{}")return LocalGameplayProfile.Empty;
        for(var memo=Volatile.Read(ref ProfileMemos[ProfileSlot(character)]);memo is not null;memo=memo.Older)
            if(memo.Json==json)return memo.Profile;
        var profile=JsonSerializer.Deserialize<LocalGameplayProfile>(json)??throw new InvalidDataException("缺少角色玩法数据。");
        if(json.Length<=ProfileMemoCharacterLimit)
        {
            // A decoded text is usually the old image. Do not let it push out the one just saved.
            ref var slot=ref ProfileMemos[ProfileSlot(character)];
            Volatile.Write(ref slot,Volatile.Read(ref slot) is {} newest?newest with {Older=new(json,profile,null)}:new(json,profile,null));
        }
        return profile;
    }
    private static int ProfileSlot(long character)=>(int)((ulong)character%(ulong)ProfileMemos.Length);
    // The profile must be the exact value that this text was serialized from or decoded into.
    internal static void RememberProfile(long character,string json,LocalGameplayProfile profile)
    {
        if(json.Length>ProfileMemoCharacterLimit)return;
        ref var slot=ref ProfileMemos[ProfileSlot(character)];
        var last=Volatile.Read(ref slot);
        if(last?.Json!=json)Volatile.Write(ref slot,new(json,profile,last is null?null:last with {Older=null}));
    }

    private static Character ReadCharacter(SqliteDataReader r)=>ReadCharacter(r,true);

    private static Character ReadCharacter(SqliteDataReader r,bool loadProfile)
    {
        int? Optional(int i)=>r.IsDBNull(i)?null:r.GetInt32(i);
        string json=loadProfile?r.GetString(16):"{}";
        var profile=ReadProfile(r.GetInt64(0),json);
        Origin? origin=null;
        if(json.Contains("NativeOriginV1",StringComparison.Ordinal))
        {
            using var document=JsonDocument.Parse(json);
            if(document.RootElement.TryGetProperty("NativeOriginV1",out var value))origin=value.Deserialize<Origin>();
        }
        return new(r.GetInt64(0),r.GetInt32(1),r.GetString(2),r.GetByte(3),r.GetByte(4),r.GetInt64(5),r.GetInt32(6),
            r.GetInt32(7),r.GetInt32(8),r.GetInt32(9),r.GetInt32(10),r.GetInt32(11),
            Optional(12),Optional(13),Optional(14),Optional(15),profile,r.GetInt64(17),origin);
    }

    private static long MatchOrAppend(Database db,string account,long owner,Character hero,
        HashSet<string> reservedNames,List<string> warnings)
    {
        // 新建角色用稳定的 32 位建角号，名称冲突改名后再次导出仍能找到同一实体。
        byte[] identity=JsonSerializer.SerializeToUtf8Bytes(new {System="S9A1",account,hero.Id,hero.Created,hero.Job,hero.Source});
        string creationId=Convert.ToHexStringLower(SHA256.HashData(identity).AsSpan(0,16));
        if(hero.Source is {} origin&&origin.AccountId==owner&&!string.IsNullOrEmpty(origin.CreationId)
            &&db.Value("SELECT creation_id FROM character WHERE id=@p0 AND account_id=@p1",origin.CharacterId,owner)
                is string known&&known==origin.CreationId)
            creationId=known;
        var prior=db.Read("SELECT id,name,job FROM character WHERE account_id=@p0 AND creation_id=@p1",
            r=>(Id:r.GetInt64(0),Name:r.GetString(1),Job:r.GetByte(2)),owner,creationId);
        if(prior.Count!=0)
        {
            var match=prior.Single();
            if(match.Job!=hero.Job)throw new InvalidDataException($"角色 {hero.Id} 与来源建角记录的职业不符。");
            if(match.Name!=hero.Name)warnings.Add($"按建角记录匹配角色 {hero.Id} → {match.Id}，保留成品库现名。");
            return match.Id;
        }
        string display=hero.Name;
        var matches=db.Read("""
            SELECT id,account_id,name,job FROM character WHERE name_key=@p0 OR name=@p1 COLLATE NOCASE
            """,r=>(Id:r.GetInt64(0),Account:r.GetInt64(1),Name:r.GetString(2),Job:r.GetByte(3)),
            display.ToUpperInvariant(),display);
        // Neither an equal numeric ID nor the same name/job proves origin across installations.
        var slots=db.Read("SELECT slot FROM character WHERE account_id=@p0",r=>r.GetInt32(0),owner).ToHashSet();
        int slot=hero.Slot is >=0 and <=67&&!slots.Contains(hero.Slot)?hero.Slot:
            Enumerable.Range(0,68).FirstOrDefault(s=>!slots.Contains(s),-1);
        if(slot<0)throw new InvalidDataException("成品服角色槽已满，未覆盖任何已有角色。");
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        var encoding=Encoding.GetEncoding(54936,EncoderFallback.ExceptionFallback,DecoderFallback.ExceptionFallback);
        if(matches.Count>0||encoding.GetByteCount(display)>30)
        {
            for(int n=0;n<=136;n++)
            {
                string suffix="S"+hero.Id.ToString(CultureInfo.InvariantCulture)+(n==0?"":"X"+n.ToString(CultureInfo.InvariantCulture));
                int end=hero.Name.Length;
                while(end>0&&encoding.GetByteCount(hero.Name.AsSpan(0,end))+suffix.Length>30)
                    end-=char.IsLowSurrogate(hero.Name[end-1])?2:1;
                display=hero.Name[..end]+suffix;
                if(!reservedNames.Contains(display.ToUpperInvariant())
                    &&db.Value("SELECT 1 FROM character WHERE name_key=@p0 OR name=@p1 COLLATE NOCASE",
                    display.ToUpperInvariant(),display) is null)break;
            }
        }
        byte[] name=encoding.GetBytes(display);
        if(name.Length is <1 or >30)throw new InvalidDataException($"本服角色 {hero.Id} 的名字超过成品服字节限制。");
        // 成品服建角记录为职业、名字字节数、名字、12 字节选项。转职分支在选项第 9 字节。
        byte[] creation=new byte[5+name.Length+12];
        creation[0]=hero.Job;
        BinaryPrimitives.WriteInt32LittleEndian(creation.AsSpan(1),name.Length);
        name.CopyTo(creation,5);
        creation[^6]=255;
        creation[^4]=(byte)(hero.Profile.Progression.GrowType&15);
        db.Execute("""
            INSERT INTO character(account_id,slot,name,name_key,wire_name,job,creation_id,creation_body)
            VALUES(@p0,@p1,@p2,@p3,@p4,@p5,@p6,@p7)
            """,owner,slot,display,display.ToUpperInvariant(),name,hero.Job,creationId,creation);
        long id=(long)db.Value("SELECT last_insert_rowid()")!;
        if(display!=hero.Name)warnings.Add($"角色 {hero.Id} → {id} 名字冲突或超长，保留成品原角色，新角色名已加 S{hero.Id} 后缀。");
        return id;
    }

    private static void WriteCharacter(Database db,long id,Character hero,string utc,List<string> warnings,
        Character? before=null,bool inventoryChanged=false,bool live=false,bool unchangedProfile=false,bool resetSkillPages=false)
    {
        var profile=hero.Profile;
        var progress=profile.Progression;
        long experience=checked((long)progress.Experience);
        int branch=progress.GrowType&15,awakening=progress.GrowType>>4;
        var previous=before?.Profile;
        bool growth=before==null||hero.Level!=before.Level||progress.Experience!=previous!.Progression.Experience;
        if(growth&&previous!=null&&previous.Progression.Experience==progress.Experience)
            db.Execute("UPDATE native_progress SET level=@p1,updated_utc=@p2 WHERE character_id=@p0",id,hero.Level,utc);
        else if(growth)db.Execute("""
            INSERT INTO native_progress(character_id,level,experience,updated_utc) VALUES(@p0,@p1,@p2,@p3)
            ON CONFLICT(character_id) DO UPDATE SET level=excluded.level,experience=excluded.experience,
                updated_utc=excluded.updated_utc WHERE level<>excluded.level OR experience<>excluded.experience
            """,id,hero.Level,experience,utc);
        if(previous==null||previous.Progression.GrowType!=progress.GrowType||previous.ClassReplacementCount!=profile.ClassReplacementCount)
            db.Execute("""
            INSERT INTO native_advancement(character_id,branch,awakening,change_count) VALUES(@p0,@p1,@p2,@p3)
            ON CONFLICT(character_id) DO UPDATE SET branch=excluded.branch,awakening=excluded.awakening,
                change_count=excluded.change_count
            """,id,branch,awakening,profile.ClassReplacementCount);
        if(before==null||inventoryChanged||before.Gold!=hero.Gold)db.Execute("""
            INSERT INTO native_inventory(character_id,gold,revision,updated_utc) VALUES(@p0,@p1,1,@p2)
            ON CONFLICT(character_id) DO UPDATE SET gold=excluded.gold,revision=revision+1,updated_utc=excluded.updated_utc
            """,id,hero.Gold,utc);
        if(live&&(hero.Area>255||hero.ReturnArea>255||hero.Capacity is <0 or >264))
            throw new InvalidDataException("当前角色的位置或仓库容量无法写入成品存档。");
        if(before==null||(hero.Town,hero.Area,hero.X,hero.Y,hero.Direction)!=(before.Town,before.Area,before.X,before.Y,before.Direction))
        {
            if(hero.Area<=255)
                db.Execute("""
                    INSERT INTO native_position(character_id,town_id,area_id,x,y,direction,updated_utc)
                    VALUES(@p0,@p1,@p2,@p3,@p4,@p5,@p6) ON CONFLICT(character_id) DO UPDATE SET
                        town_id=excluded.town_id,area_id=excluded.area_id,x=excluded.x,y=excluded.y,
                        direction=excluded.direction,updated_utc=excluded.updated_utc
                    """,id,hero.Town,hero.Area,hero.X,hero.Y,hero.Direction,utc);
            else warnings.Add($"角色 {id} 城镇区域号超过 255，未转换当前位置。");
        }
        if(before==null||(hero.ReturnTown,hero.ReturnArea,hero.ReturnX,hero.ReturnY)!=(before.ReturnTown,before.ReturnArea,before.ReturnX,before.ReturnY))
        {
            if(hero.ReturnTown is not null&&hero.ReturnArea is <=255&&hero.ReturnX is not null&&hero.ReturnY is not null)
                db.Execute("""
                    INSERT INTO native_previous_town(character_id,town_id,area_id,x,y) VALUES(@p0,@p1,@p2,@p3,@p4)
                    ON CONFLICT(character_id) DO UPDATE SET town_id=excluded.town_id,area_id=excluded.area_id,
                        x=excluded.x,y=excluded.y
                    """,id,hero.ReturnTown,hero.ReturnArea,hero.ReturnX,hero.ReturnY);
            else if(hero.ReturnArea>255)warnings.Add($"角色 {id} 返回区域号超过 255，未转换返回点。");
            else if(live&&before!=null)db.Execute("DELETE FROM native_previous_town WHERE character_id=@p0",id);
        }
        if((live||hero.Capacity>0)&&hero.Capacity!=before?.Capacity)
        {
            int capacity=8+(hero.Capacity+7)/16*16;
            if(capacity!=hero.Capacity)warnings.Add($"角色 {id} 个人仓库向上对齐到 {capacity} 格。");
            db.Execute("""
                INSERT INTO native_storage(character_id,capacity) VALUES(@p0,@p1)
                ON CONFLICT(character_id) DO UPDATE SET capacity=MAX(capacity,excluded.capacity)
                """,id,capacity);
        }
        if(unchangedProfile)return;
        if(!profile.Initialized&&!live)
        {
            db.Execute("DELETE FROM s9a1_skill_points_v1 WHERE character_id=@p0",id);
            warnings.Add($"角色 {id} 玩法尚未初始化，未写技能、任务和疲劳。");
            return;
        }
        if(progress.FatigueDay>0&&(previous==null||progress.FatigueDay!=previous.Progression.FatigueDay
            ||progress.Fatigue!=previous.Progression.Fatigue||progress.FatigueLimit!=previous.Progression.FatigueLimit
            ||progress.FatigueUsedAboveLimit!=previous.Progression.FatigueUsedAboveLimit))
        {
            // The native reader sums the 156-point base and the additional-use counter.
            // A same-day PC room downgrade must not erase what was already spent.
            int used=progress.FatigueLimit-progress.Fatigue+progress.FatigueUsedAboveLimit;
            if(DateOnly.TryParseExact(progress.FatigueDay.ToString(CultureInfo.InvariantCulture),"yyyyMMdd",
                CultureInfo.InvariantCulture,DateTimeStyles.None,out var day)&&used>=0&&used<=LocalPremiumRules.DiamondFatigueLimit+156)
            {
                string date=day.ToString("yyyy-MM-dd",CultureInfo.InvariantCulture);
                db.Execute("""
                    INSERT INTO native_dungeon_fatigue(character_id,day,used) VALUES(@p0,@p1,@p2)
                    ON CONFLICT(character_id,day) DO UPDATE SET used=excluded.used
                    """,id,date,Math.Min(156,used));
                if(used>156)db.Execute("""
                    INSERT INTO native_black_diamond_fatigue(character_id,day,used) VALUES(@p0,@p1,@p2)
                    ON CONFLICT(character_id,day) DO UPDATE SET used=excluded.used
                    """,id,date,used-156);
                else if(progress.FatigueLimit>156||previous?.Progression.FatigueLimit>156||previous?.Progression.FatigueUsedAboveLimit>0)
                    db.Execute("DELETE FROM native_black_diamond_fatigue WHERE character_id=@p0 AND day=@p1",id,date);
            }
            else warnings.Add($"角色 {id} 疲劳日期或用量超出成品服范围，已保留原值。");
        }
        if(previous==null||!JsonEqual(previous.Quests,profile.Quests))
            WriteQuests(db,id,profile.Quests,warnings,previous?.Quests);
        if(profile.ExpertJob is {} expert&&!JsonEqual(previous?.ExpertJob,expert))WriteExpertJob(db,id,expert,utc);
        bool skillChange=resetSkillPages||previous==null||!JsonEqual(previous.Skills,profile.Skills)
            ||!JsonEqual(previous.SkillStyles,profile.SkillStyles)||!JsonEqual(previous.CommandLocks,profile.CommandLocks)
            ||!JsonEqual(previous.SkillCommands,profile.SkillCommands);
        if(!growth&&!skillChange&&previous!=null&&previous.Progression==progress&&JsonEqual(previous.SkillSwitches,profile.SkillSwitches)
            &&JsonEqual(previous.DuelSkills,profile.DuelSkills)&&JsonEqual(previous.QuestTicketCooldowns,profile.QuestTicketCooldowns))return;
        string? written=skillChange?WriteSkills(db,id,profile,warnings,live,resetSkillPages):null;
        // 原生工具切页后技能快照不再相等，解锁状态仍须能独立于 SP/TP 快照恢复。
        if(profile.SkillStyles!=null&&(skillChange||!JsonEqual(previous?.SkillSwitches,profile.SkillSwitches)))
            db.Execute("""
                INSERT INTO native_character_doc(character_id,domain,payload,updated_utc)
                VALUES(@p0,'skill_style','{"Unlocked":true}',@p1)
                ON CONFLICT(character_id,domain) DO UPDATE SET
                    payload=json_set(payload,'$.Unlocked',json('true')),updated_utc=excluded.updated_utc
                WHERE json_type(payload,'$.Unlocked') IS NOT 'true'
                """,id,utc);
        // 成品服的额外加成不是可用余额。回读须同时核对成长、技能快照和加成原文。
        // A kill normally changes XP alone. Read the three durable inputs together.
        var (creation,skills,bonus)=db.Read("""
            SELECT c.creation_id,s.state_json,d.payload FROM character c
            LEFT JOIN native_skills s ON s.character_id=c.id
            LEFT JOIN native_character_doc d ON d.character_id=c.id AND d.domain='skill_point_bonus'
            WHERE c.id=@p0
            """,row=>(row.GetString(0),written??(row.IsDBNull(1)
                ?throw new InvalidDataException("成品存档缺少技能状态。"):row.GetString(1)),row.GetValue(2)),id).Single();
        var extras=new LocalSaveExtras(creation,hero.Job,profile.DuelSkills,profile.QuestTicketCooldowns,
            progress.Hp,progress.Mp,progress.LuckPoints,progress.LuckPlayMinutes,progress.WatcherGauge,
            profile.SkillSwitches,profile.SkillStyles?.Other.SkillSwitches);
        db.Execute("""
            INSERT INTO s9a1_skill_points_v1(character_id,level,experience,branch,awakening,skills_json,sp,tp,other_sp,other_tp,bonus_json,local_extra_json)
            VALUES(@p0,@p1,@p2,@p3,@p4,@p5,@p6,@p7,@p8,@p9,@p10,@p11)
            ON CONFLICT(character_id) DO UPDATE SET level=excluded.level,experience=excluded.experience,
                branch=excluded.branch,awakening=excluded.awakening,skills_json=excluded.skills_json,
                sp=excluded.sp,tp=excluded.tp,other_sp=excluded.other_sp,other_tp=excluded.other_tp,
                bonus_json=excluded.bonus_json,local_extra_json=excluded.local_extra_json
            """,id,hero.Level,experience,branch,awakening,skills,progress.Sp,progress.Tp,
            profile.SkillStyles?.Other.Sp,profile.SkillStyles?.Other.Tp,bonus,JsonSerializer.Serialize(extras));
    }

    private static bool JsonEqual<T>(T a,T b)=>EqualityComparer<T>.Default.Equals(a,b)
        ||JsonElement.DeepEquals(JsonSerializer.SerializeToElement(a),JsonSerializer.SerializeToElement(b));

    private static JsonObject State(object? json)
        =>json is null?new JsonObject():JsonNode.Parse((string)json)?.AsObject()
            ??throw new InvalidDataException("无法读取成品存档 JSON。");

    // 成品服 subjob 文档；未知字段原样保留。
    internal static LocalExpertJobState? ReadExpertJob(string json)
    {
        var doc=State(json);
        int Number(string name,int maximum)=>doc[name] is JsonValue value&&value.TryGetValue(out int n)?Math.Clamp(n,0,maximum):0;
        int job=Number("Job",255);
        if(job>4)throw new InvalidDataException("存档的副职业编号无效。");
        int abandoned=Number("AbandonState",255);
        if(job==0&&abandoned==0)return null;
        var recipes=(doc["Recipes"] as JsonArray)?.Select(x=>x is JsonValue v&&v.TryGetValue(out uint id)?id:0).Where(x=>x!=0).Distinct().Take(255).ToImmutableArray()??[];
        return new((byte)job,Number("Experience",int.MaxValue),Number("Grade",11),Number("Endurance",ushort.MaxValue),recipes,(byte)abandoned);
    }
    private static void WriteExpertJob(Database db,long id,LocalExpertJobState expert,string utc)
    {
        var doc=State(db.Value("SELECT payload FROM native_character_doc WHERE character_id=@p0 AND domain='subjob'",id));
        doc["Job"]=(int)expert.Job;doc["Experience"]=expert.Experience;doc["Grade"]=expert.Grade;doc["Endurance"]=expert.Endurance;
        doc["Recipes"]=JsonSerializer.SerializeToNode(expert.Recipes);doc["AbandonState"]=(int)expert.Abandoned;
        db.Execute("""
            INSERT INTO native_character_doc(character_id,domain,payload,updated_utc) VALUES(@p0,'subjob',@p1,@p2)
            ON CONFLICT(character_id,domain) DO UPDATE SET payload=excluded.payload,updated_utc=excluded.updated_utc
            """,id,doc.ToJsonString(),utc);
    }

    private static string WriteSkills(Database db,long id,LocalGameplayProfile profile,List<string> warnings,bool live,bool resetSkillPages)
    {
        var state=State(db.Value("SELECT state_json FROM native_skills WHERE character_id=@p0",id));
        var first=state["First"]?.AsObject()??new JsonObject();
        var second=state["Second"]?.AsObject()??new JsonObject();
        var styles=profile.SkillStyles;
        int active=styles?.Active??0;
        if(active>1)throw new InvalidDataException("技能页编号无效。");
        state["Style"]=active;
        var current=active==0?first:second;
        var other=active==0?second:first;
        current["Skills"]=JsonSerializer.SerializeToNode(profile.Skills);
        if(styles is not null)other["Skills"]=JsonSerializer.SerializeToNode(styles.Other.Skills);
        else if(resetSkillPages)other["Skills"]=current["Skills"]!.DeepClone();
        else other["Skills"]??=current["Skills"]!.DeepClone();
        state["First"]??=first;
        state["Second"]??=second;
        if(profile.CommandLocks is {} locks)
        {
            LocalSkillCommandLocks.Validate(locks);
            state["Configuration"]=Convert.ToBase64String(locks.AsSpan());
        }
        else state["Configuration"]??=Convert.ToBase64String(new byte[LocalSkillCommandLocks.Length]);
        if(live)
            state["Commands"]=JsonSerializer.SerializeToNode(profile.SkillCommands?.ToDictionary(c=>c.Key,c=>c.Value.ToArray()));
        else if(profile.SkillCommands is {Count:>0})warnings.Add($"角色 {id} 自定义技能指令格式未确认，沿用成品服设置。");
        if(!state.ContainsKey("Commands"))state["Commands"]=null;
        string json=state.ToJsonString();
        db.Execute("""
            INSERT INTO native_skills(character_id,state_json) VALUES(@p0,@p1)
            ON CONFLICT(character_id) DO UPDATE SET state_json=excluded.state_json
            """,id,json);
        return json;
    }

    private static void WriteQuests(Database db,long id,LocalQuestState quests,List<string> warnings,LocalQuestState? before=null)
    {
        var state=State(db.Value("SELECT state_json FROM native_quests WHERE character_id=@p0",id));
        var active=new JsonArray();
        var completed=quests.Cleared.Where(p=>p.Value!=0).Select(p=>p.Key).ToHashSet();
        // Preserve native-only tasks the local PVF could not import.
        if(before!=null)
        {
            bool Unknown(ushort key)=>!before.Active.ContainsKey(key)&&!before.Cleared.ContainsKey(key)
                &&!quests.Active.ContainsKey(key)&&!quests.Cleared.ContainsKey(key);
            if(state["Active"] is JsonArray original)
                foreach(var row in original)
                    if(row?["Id"] is {} key&&Unknown(key.GetValue<ushort>()))active.Add(row.DeepClone());
            if(state["Completed"] is JsonArray prior)
                foreach(var key in prior)
                    if(key!=null&&Unknown(key.GetValue<ushort>()))completed.Add(key.GetValue<ushort>());
        }
        foreach(var (quest,entry) in quests.Active.OrderBy(pair=>pair.Key))
        {
            var counts=entry.Remaining;
            if(counts.Length is 0 or >3||counts.Length>1&&counts.Any(n=>n>511))
            {
                warnings.Add($"角色 {id} 任务 {quest} 无法按 9 位目标计数转换，未写入进行中列表。");
                continue;
            }
            uint value=0;
            for(int i=0;i<counts.Length;i++)value|=counts[i]<<(9*i);
            active.Add(new JsonObject {["Id"]=quest,["Value"]=value});
        }
        state["Active"]=active;
        state["Completed"]=JsonSerializer.SerializeToNode(completed.Order());
        db.Execute("""
            INSERT INTO native_quests(character_id,state_json) VALUES(@p0,@p1)
            ON CONFLICT(character_id) DO UPDATE SET state_json=excluded.state_json
            """,id,state.ToJsonString());
        if(quests.Active.Count>0)warnings.Add($"角色 {id} 进行中任务仅转换目标计数，材料、NPC 和触发凭据需在游戏内核对。");
    }

    private static void WriteAccount(Database input,Database db,Account account,long owner,string utc,List<string> warnings)
    {
        db.Execute("""
            INSERT INTO native_cash_wallet(account_id,cash) VALUES(@p0,@p1)
            ON CONFLICT(account_id) DO UPDATE SET cash=excluded.cash
            """,owner,account.Cera);
        db.Execute("""
            INSERT INTO native_cash_points(account_id,points,event_points) VALUES(@p0,@p1,@p2)
            ON CONFLICT(account_id) DO UPDATE SET points=excluded.points,event_points=excluded.event_points
            """,owner,account.Mileage,account.EventCera);
        if(account.Capacity>0)
        {
            int capacity=Math.Min(account.Capacity,240);
            if(capacity<account.Capacity)warnings.Add("成品服账号金库最多 240 格，超出部分无法写入。");
            db.Execute("""
                INSERT INTO native_account_vault(account_id,capacity,money,revision,updated_utc) VALUES(@p0,@p1,@p2,1,@p3)
                ON CONFLICT(account_id) DO UPDATE SET capacity=MAX(capacity,excluded.capacity),money=excluded.money,
                    revision=revision+1,updated_utc=excluded.updated_utc
                """,owner,capacity,account.Money,utc);
        }
        else if(account.Money!=0)throw new InvalidDataException("账号金库未开启却存在余额，无法转换。");
        var shared=input.Read("""
            SELECT slot,count,template_json FROM local_shared_material_assets WHERE account=@p0
            """,r=>(Slot:r.GetInt32(0),Count:r.GetInt64(1),Template:r.GetString(2)),account.Key);
        foreach(var row in shared)
        {
            using var template=JsonDocument.Parse(row.Template);
            if(!LocalSharedMaterialRules.TrySlot(template.RootElement.GetProperty("TemplateId").GetUInt32(),out var slot)
                ||slot!=row.Slot||row.Count>int.MaxValue)
                throw new InvalidDataException("共享晶体或灵魂的模板、固定槽、数量与成品库不匹配。");
            db.Execute(slot<=368
                ? "INSERT INTO native_crystal_warehouse(account_id,slot,amount) VALUES(@p0,@p1,@p2) ON CONFLICT(account_id,slot) DO UPDATE SET amount=excluded.amount"
                : "INSERT INTO native_soul_warehouse(account_id,slot,amount) VALUES(@p0,@p1,@p2) ON CONFLICT(account_id,slot) DO UPDATE SET amount=excluded.amount",
                owner,slot,row.Count);
        }
    }

    private static void WriteConfigurations(Database input,Database output,List<string> warnings)
    {
        bool Has(string table)=>input.Value("SELECT 1 FROM sqlite_schema WHERE type='table' AND name=@p0",table)!=null;
        if(Has("native_play_policy"))
        {
            var policies=input.Read("""
                SELECT id,equipment_drop_percent,world_drop_percent,fatigue_multiplier,wisdom_epic_drop_percent,
                    wisdom_mythic_drop_percent,free_entry_materials,ignore_entry_limits FROM native_play_policy
                """,r=>Enumerable.Range(0,8).Select(r.GetValue).ToArray());
            foreach(var policy in policies)
                output.Execute("""
                    INSERT INTO native_play_policy(id,equipment_drop_percent,world_drop_percent,fatigue_multiplier,
                        wisdom_epic_drop_percent,wisdom_mythic_drop_percent,free_entry_materials,ignore_entry_limits)
                    VALUES(@p0,@p1,@p2,@p3,@p4,@p5,@p6,@p7) ON CONFLICT(id) DO UPDATE SET
                        equipment_drop_percent=excluded.equipment_drop_percent,world_drop_percent=excluded.world_drop_percent,
                        fatigue_multiplier=excluded.fatigue_multiplier,wisdom_epic_drop_percent=excluded.wisdom_epic_drop_percent,
                        wisdom_mythic_drop_percent=excluded.wisdom_mythic_drop_percent,
                        free_entry_materials=excluded.free_entry_materials,ignore_entry_limits=excluded.ignore_entry_limits
                    """,policy);
        }
        if(Has("native_event_center_config"))
            foreach(var row in input.Read("SELECT id,document,version FROM native_event_center_config",
                r=>(Id:r.GetInt64(0),Document:r.GetString(1),Version:r.GetInt64(2))))
            {
                if(output.Value("SELECT version FROM native_event_center_config WHERE id=@p0",row.Id) is long version
                    &&version>row.Version)
                {
                    warnings.Add("成品服活动中心配置版本较新，保留原配置。");
                    continue;
                }
                output.Execute("""
                    INSERT INTO native_event_center_config(id,document,version) VALUES(@p0,@p1,@p2)
                    ON CONFLICT(id) DO UPDATE SET document=excluded.document,version=excluded.version
                    """,row.Id,row.Document,row.Version);
            }
        if(Has("native_skin_dynamic_template"))
            foreach(long template in input.Read("SELECT template FROM native_skin_dynamic_template",r=>r.GetInt64(0)))
                output.Execute("INSERT INTO native_skin_dynamic_template(template) VALUES(@p0) ON CONFLICT(template) DO NOTHING",template);
    }

    private static Item ReadItem(SqliteDataReader r)
    {
        var attributes=SavedItemJson.Attributes(r.GetString(3));
        uint template,data;
        bool stackable=false;
        ulong medalGems=0;
        if(!r.IsDBNull(4))
        {
            using var json=JsonDocument.Parse(r.GetString(4));
            template=json.RootElement.GetProperty("TemplateId").GetUInt32();
            stackable=json.RootElement.GetProperty("Kind").GetInt32()==(int)LocalItemKind.Stackable;
            // 使用值类型参与增量比较。C823 只改勋章四孔，不改变模板、数量、强化或品质。
            if(json.RootElement.GetProperty("Kind").GetInt32()==(int)LocalItemKind.Equipment
                &&json.RootElement.GetProperty("WornSlot").GetInt32()==32)
                medalGems=BinaryPrimitives.ReadUInt64LittleEndian(((byte[])r[9]).AsSpan(101,8));
            if(attributes is null)throw new InvalidDataException("物品缺少属性。");
            data=stackable?checked((uint)r.GetInt64(5)):attributes.QualitySeed;
        }
        else
        {
            template=checked((uint)r.GetInt64(6));
            data=checked((uint)r.GetInt64(7));
            ushort durability=checked((ushort)r.GetInt32(8));
            byte[] raw=(byte[])r[9];
            attributes??=new(data,durability,raw[10],raw[0x57],raw[19],
                BinaryPrimitives.ReadUInt16LittleEndian(raw.AsSpan(20)),Binding:raw[13]);
            if(attributes.QualitySeed!=data||attributes.Durability!=durability)
                throw new InvalidDataException("武器属性与品质或耐久列冲突。");
        }
        byte grade=LocalAmalgamation.Group(template)==4?((byte[])r[9])[114]:(byte)0;
        return new(r.IsDBNull(0)?null:r.GetInt64(0),r.GetInt32(1),r.GetInt32(2),template,data,attributes,stackable,r.GetInt32(10)!=0,grade,medalGems);
    }

    private static void WriteItems(Database input,Database db,Account account,long owner,
        Dictionary<long,long> ids,List<string> warnings)
    {
        var items=input.Read("""
            SELECT character_id,location,slot,attributes_json,template_json,count,NULL,NULL,NULL,raw119,length(detail)
                FROM local_item_assets WHERE account=@p0
            UNION ALL
            SELECT character_id,location,slot,attributes_json,NULL,NULL,template_id,quality_seed,durability,raw119,length(detail)
                FROM local_weapon_assets WHERE account=@p0
            """,ReadItem,account.Key);
        WriteItemRows(db,account,owner,ids,items,warnings);
    }

    private static void WriteItemRows(Database db,Account account,long owner,Dictionary<long,long> ids,
        IEnumerable<Item> items,List<string> warnings,bool live=false)
    {
        var seen=new HashSet<(long?,int,int)>();
        foreach(var item in items)
        {
            var a=item.Attributes;
            string label=$"物品 {item.Template}（本服角色 {item.Owner?.ToString()??"共享"}，容器 {item.List}，槽 {item.Slot}）";
            if(!seen.Add((item.Owner,item.List,item.Slot)))throw new InvalidDataException($"{label} 存在多份实例。");
            if(item.List is not (0 or 2 or 3 or 7 or 12 or 38 or 45)||item.Slot>32767
                ||item.List==12&&item.Slot>=Math.Min(240,account.Capacity))
            {warnings.Add($"{label} 无匹配位置，未写入。");continue;}
            if(!live&&(item.ExtraDetail||a.ExpiresAt is not null && (item.List is not (0 or 2 or 12 or 45) || !item.Stackable || a.ExpiresAt is <=0 or >253402300799)
                ||a.MagicSeal is not null||a.Mythology is not null
                ||a.EpicExchangeInstance||a.DisjointRestricted||a.BanTransportStone||a.InitialAmplification))
            {warnings.Add($"{label} 含特殊属性、期限或独立实例信息，未降级为普通物品。");continue;}
            bool vault=item.List==12;
            long actor=item.List is 12 or 45?owner:ids[item.Owner??throw new InvalidDataException("普通物品缺少所属角色。")];
            int scope=item.List switch {12=>1,45=>2,_=>0};
            var deadline=db.Value("""
                SELECT expires_at FROM native_item_daily WHERE scope=@p0 AND holder=@p1 AND list=@p2 AND slot=@p3
                """,scope,actor,item.List,item.Slot);
            if(deadline is long previousExpiry && previousExpiry!=a.ExpiresAt)
            {warnings.Add($"{label} 目标有不同的到期时间，保留原物品。");continue;}
            void SaveExpiry()
            {
                if(a.ExpiresAt is not {} expires)return;
                db.Execute("""
                    INSERT INTO native_item_daily(scope,holder,account_id,list,slot,template,data,expires_at)
                    VALUES(@p0,@p1,@p2,@p3,@p4,@p5,@p6,@p7)
                    ON CONFLICT(scope,holder,list,slot) DO UPDATE SET data=excluded.data,template=excluded.template
                    """,scope,actor,owner,item.List,item.Slot,item.Template,item.Data,expires);
            }
            if(item.List==45)
            {
                if(!item.Stackable||item.Slot>=50||item.Data>1_000_000)
                {warnings.Add($"{label} 超出账号共用物品范围，未写入。");continue;}
                if(db.Value("SELECT template FROM native_account_common_item WHERE account_id=@p0 AND slot=@p1",
                    owner,item.Slot) is long old&&old!=item.Template)
                {warnings.Add($"{label} 成品槽位有其他模板，保留原物品。");continue;}
                db.Execute("""
                    INSERT INTO native_account_common_item(account_id,slot,template,amount) VALUES(@p0,@p1,@p2,@p3)
                    ON CONFLICT(account_id,slot) DO UPDATE SET amount=excluded.amount
                    """,owner,item.Slot,item.Template,item.Data);
                SaveExpiry();
                continue;
            }
            object?[] lookup=vault ? [actor,item.Slot] : [actor,item.Slot,item.List];
            var previous=db.Read(vault
                ? "SELECT template,data FROM native_account_vault_item WHERE account_id=@p0 AND slot=@p1"
                : "SELECT template,data FROM native_item WHERE character_id=@p0 AND slot=@p1 AND list=@p2",
                r=>(Template:r.GetInt64(0),Data:r.GetInt64(1)),lookup);
            if(previous.Count>0&&(previous[0].Template!=item.Template||!live&&!item.Stackable&&previous[0].Data!=item.Data))
            {warnings.Add($"{label} 成品槽位已被其他物品占用，保留原物品。");continue;}
            if(vault)
            {
                db.Execute("""
                    INSERT INTO native_account_vault_item(account_id,slot,template,data,durability,upgrade,amplify_type,
                        amplify_value,enchant,enchant_level,forge,cargo_locked,seal_state)
                    VALUES(@p0,@p1,@p2,@p3,@p4,@p5,@p6,@p7,@p8,@p9,@p10,@p11,@p12)
                    ON CONFLICT(account_id,slot) DO UPDATE SET data=excluded.data,durability=excluded.durability,
                        upgrade=excluded.upgrade,amplify_type=excluded.amplify_type,amplify_value=excluded.amplify_value,
                        enchant=excluded.enchant,enchant_level=excluded.enchant_level,forge=excluded.forge,
                        cargo_locked=excluded.cargo_locked,seal_state=excluded.seal_state
                    """,actor,item.Slot,item.Template,item.Data,a.Durability,a.Reinforcement,a.AmplificationType,
                    a.AmplificationValue,a.Enchantment,a.EnchantUpgradeCount,a.Forge,a.Locked,a.Binding);
                SaveExpiry();
                continue;
            }
            db.Execute("""
                INSERT INTO native_item(character_id,list,slot,template,data,durability) VALUES(@p0,@p1,@p2,@p3,@p4,@p5)
                ON CONFLICT(character_id,list,slot) DO UPDATE SET data=excluded.data,durability=excluded.durability
                """,actor,item.List,item.Slot,item.Template,item.Data,a.Durability);
            SaveExpiry();
            // A pristine item has no growth row. An all-zero entry fails the native reader.
            if(item.MedalGems!=0)
            {
                var gems=new byte[8];
                BinaryPrimitives.WriteUInt64LittleEndian(gems,item.MedalGems);
                db.Execute("""
                    INSERT INTO native_item_growth(character_id,list,slot,template,upgrade,amplify_type,amplify_value,
                        enchant,enchant_level,guild_medal_gems) VALUES(@p0,@p1,@p2,@p3,0,0,0,0,0,@p4)
                    ON CONFLICT(character_id,list,slot) DO UPDATE SET guild_medal_gems=excluded.guild_medal_gems
                    """,actor,item.List,item.Slot,item.Template,gems);
            }
            if(a.Amalgamation!=0||a.ChangeAbility!=0||a.PendingChangeAbility!=0||item.OzmaGrade!=0)
                db.Execute("""
                    INSERT INTO native_item_growth(character_id,list,slot,template,upgrade,amplify_type,amplify_value,
                        enchant,enchant_level,change_ability,pending_change_ability,amalgamation,custom_ability_grades)
                    VALUES(@p0,@p1,@p2,@p3,0,0,0,0,0,@p4,@p5,@p6,@p7)
                    ON CONFLICT(character_id,list,slot) DO UPDATE SET change_ability=excluded.change_ability,
                        pending_change_ability=excluded.pending_change_ability,amalgamation=excluded.amalgamation,
                        custom_ability_grades=CASE WHEN excluded.amalgamation<>0 OR excluded.custom_ability_grades<>0
                            THEN excluded.custom_ability_grades ELSE native_item_growth.custom_ability_grades END
                    """,actor,item.List,item.Slot,item.Template,a.ChangeAbility,a.PendingChangeAbility,a.Amalgamation,
                    a.Amalgamation!=0?checked((long)a.FusionGrades):item.OzmaGrade);
            if(a.RandomTitleEnchant!=0)
                db.Execute("""
                    INSERT INTO native_item_growth(character_id,list,slot,template,upgrade,amplify_type,amplify_value,
                        enchant,enchant_level,random_title_enchant)
                    VALUES(@p0,@p1,@p2,@p3,0,0,0,0,0,@p4)
                    ON CONFLICT(character_id,list,slot) DO UPDATE SET random_title_enchant=excluded.random_title_enchant
                    """,actor,item.List,item.Slot,item.Template,a.RandomTitleEnchant);
            if(a.Locked||a.Binding!=0||a.Reinforcement!=0||a.AmplificationType!=0||a.AmplificationValue!=0
                ||a.Enchantment!=0||a.EnchantUpgradeCount!=0||a.Forge!=0)
                db.Execute("""
                    INSERT INTO native_item_growth(character_id,list,slot,template,upgrade,amplify_type,amplify_value,
                        enchant,enchant_level,forge,cargo_locked,seal_state)
                    VALUES(@p0,@p1,@p2,@p3,@p4,@p5,@p6,@p7,@p8,@p9,@p10,@p11)
                    ON CONFLICT(character_id,list,slot) DO UPDATE SET upgrade=excluded.upgrade,
                        amplify_type=excluded.amplify_type,amplify_value=excluded.amplify_value,
                        enchant=excluded.enchant,enchant_level=excluded.enchant_level,forge=excluded.forge,
                        cargo_locked=excluded.cargo_locked,seal_state=excluded.seal_state
                    """,actor,item.List,item.Slot,item.Template,a.Reinforcement,a.AmplificationType,a.AmplificationValue,
                    a.Enchantment,a.EnchantUpgradeCount,a.Forge,a.Locked,a.Binding);
        }
    }
}
