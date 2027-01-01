using System.Collections.Immutable;
using System.Globalization;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Infrastructure.Storage;

public sealed partial class SqliteStateStore
{
    // Only called with a new, unpublished database. Never acquire a lease on the source.
    internal async Task<int> ImportNativeAsync(SqliteConnection source,SqliteConnection target,string root,
        List<string> warnings,CancellationToken token)
    {
        using var read=source.BeginTransaction(deferred:true);
        using var write=target.BeginTransaction();
        int count=await ReadNativeRowsAsync(source,read,target,write,root,warnings,token,null);
        write.CommitWrite();
        return count;
    }

    private static async Task<int> ReadNativeRowsAsync(SqliteConnection source,SqliteTransaction read,
        SqliteConnection target,SqliteTransaction write,string root,List<string> warnings,CancellationToken token,
        PlayerRefresh? refresh)
    {
        var from=new NativeSaveExport.Database(source,read);
        var to=new NativeSaveExport.Database(target,write,local:refresh!=null);
        if(refresh==null&&(from.Value("SELECT count(*) FROM account") is not 1L
            ||to.Value("SELECT count(*) FROM local_entry_characters") is not 0L))
            throw new InvalidDataException("需要单账号成品存档及全新的本服库。");
        long owner=refresh?.Uid??(long)from.Value("SELECT id FROM account")!;
        string account=refresh?.Account??"local";
        var roster=from.Read("SELECT id,slot,name,job,creation_id FROM character WHERE account_id=@p0 ORDER BY slot",
            r=>(Id:r.GetInt64(0),Slot:r.GetInt32(1),Name:r.GetString(2),Job:checked((byte)r.GetInt32(3)),Creation:r.GetString(4)),owner);
        if(roster.Count>68||roster.Count==0&&refresh==null)throw new InvalidDataException("存档角色数不在 1–68 范围。");
        if(refresh is {All:false}&&!refresh.Any(owner)&&!roster.Any(r=>refresh.Any(r.Id)))return roster.Count;
        long Wallet(string sql)=>(long?)from.Value(sql,owner)??0;
        long capacity=Wallet("SELECT capacity FROM native_account_vault WHERE account_id=@p0");
        long vaultGold=Wallet("SELECT money FROM native_account_vault WHERE account_id=@p0");
        long cash=Wallet("SELECT cash FROM native_cash_wallet WHERE account_id=@p0");
        long points=Wallet("SELECT points FROM native_cash_points WHERE account_id=@p0");
        long eventPoints=Wallet("SELECT event_points FROM native_cash_points WHERE account_id=@p0");
        bool diamond=Wallet("SELECT until_utc FROM native_black_diamond WHERE account_id=@p0")>DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        to.Execute("""
            UPDATE local_entry_accounts SET cera=@p0,event_cera=@p6,mileage=@p1,cargo_capacity=@p2,cargo_gold=@p3,
                character_slot_expansion=MAX(character_slot_expansion,@p4) WHERE account=@p5
            """,cash,points,capacity,vaultGold,Math.Max(0,roster.Select(r=>r.Slot+1).DefaultIfEmpty().Max()-LocalCharacterSlots.BaseCapacity),account,eventPoints);
        if(roster.Count==0)return 0;
        if(refresh is {All:false}&&!refresh.AssetsChanged&&!roster.Any(r=>refresh.HasCharacterChange(r.Id)))return roster.Count;

        string data=Path.Combine(root,"Data","Pvf");
        using var pvf=new PvfResourceProvider(Path.Combine(data,"Script.pvf"),Path.Combine(data,"Client100Profile.json"));
        var jobs=roster.Select(row=>row.Job).Distinct().ToArray();
        var growth=new LocalProgressionCatalog(pvf);growth.Prepare(jobs);
        var skillCatalog=new LocalSkillCatalog(pvf);skillCatalog.Prepare(jobs);
        var tutorials=new LocalTutorialCatalog(pvf);tutorials.Prepare();
        var characters=new LocalGameplayCharacterTemplates(new LocalCharacterTemplates(pvf),skillCatalog,growth,tutorials:tutorials);
        var items=new LocalPvfItemTemplates(pvf);
        var quests=new LocalQuestCatalog(pvf);
        var states=from.Read("SELECT character_id,state_json FROM native_quests q JOIN character c ON c.id=q.character_id WHERE c.account_id=@p0",
            r=>(Id:r.GetInt64(0),State:JsonSerializer.Deserialize<QuestSave>(r.GetString(1))!),owner).ToDictionary(x=>x.Id,x=>x.State);
        var active=states.Values.SelectMany(s=>s.Active).Select(q=>q.Id).Distinct().ToArray();
        if(active.Length>0)quests.Prepare(active);
        token.ThrowIfCancellationRequested();
        if(refresh==null)foreach(var (table,cols) in new[]{
            ("native_play_policy","id,equipment_drop_percent,world_drop_percent,fatigue_multiplier,wisdom_epic_drop_percent,wisdom_mythic_drop_percent,free_entry_materials,ignore_entry_limits"),
            ("native_event_center_config","id,document,version"),("native_skin_dynamic_template","template")})
        {
            string bindings=string.Join(",",cols.Split(',').Select((_,i)=>"@p"+i));
            foreach(var values in from.Read($"SELECT {cols} FROM {table}",r=>{var row=new object[r.FieldCount];r.GetValues(row);return row;}))
                to.Execute($"INSERT INTO {table}({cols}) VALUES({bindings})",values);
        }
        var shared=AccountItems(from,owner,items,refresh).ToList();
        bool hasSidecar=from.Value("SELECT 1 FROM pragma_table_info('s9a1_skill_points_v1') WHERE name='bonus_json'") is 1L;
        bool hasExtras=hasSidecar&&from.Value("SELECT 1 FROM pragma_table_info('s9a1_skill_points_v1') WHERE name='local_extra_json'") is 1L;
        var usedIds=roster.Where(r=>r.Id is >0 and <=65535).Select(r=>r.Id).ToHashSet();
        int saved=0;
        foreach(var row in roster)
        {
            token.ThrowIfCancellationRequested();
            if(!LocalEntryRules.ValidName(row.Name)||row.Job>15||row.Slot is <0 or >67)
                throw new InvalidDataException($"角色槽 {row.Slot} 的名字、职业或位置不受支持。");
            long sourceId=row.Id;
            ushort id=refresh?.Id(sourceId,row.Creation)??(sourceId is >0 and <=65535?(ushort)sourceId:(ushort)Enumerable.Range(1,65535).First(i=>usedIds.Add(i)));
            if(id!=sourceId)warnings.Add($"槽 {row.Slot} 的原角色 ID 超出范围，已在新库分配 {id}。");
            var template=characters.Get(row.Job)??throw new InvalidDataException("本地 PVF 缺少该职业。");
            var info=from.Read("""
                SELECT p.level,p.experience,i.gold,s.capacity,x.town_id,x.area_id,x.x,x.y,x.direction,
                    coalesce(a.branch,1),coalesce(a.awakening,0),coalesce(a.change_count,0),
                    coalesce(f.used,0)+coalesce(b.used,0),coalesce(replace(f.day,'-',''),'0'),k.state_json
                FROM native_progress p JOIN native_inventory i USING(character_id)
                JOIN native_storage s USING(character_id) JOIN native_position x USING(character_id)
                JOIN native_skills k USING(character_id)
                LEFT JOIN native_advancement a USING(character_id)
                LEFT JOIN native_dungeon_fatigue f ON f.character_id=p.character_id AND f.day=(
                    SELECT max(day) FROM native_dungeon_fatigue WHERE character_id=p.character_id)
                LEFT JOIN native_black_diamond_fatigue b ON b.character_id=p.character_id AND b.day=f.day
                WHERE p.character_id=@p0
                """,r=>new {Level=checked((byte)r.GetInt32(0)),Exp=r.GetInt64(1),Gold=r.GetInt64(2),Capacity=r.GetInt32(3),
                    Town=r.GetInt32(4),Area=r.GetInt32(5),X=r.GetInt32(6),Y=r.GetInt32(7),Direction=r.GetInt32(8),
                    Branch=r.GetInt32(9),Awakening=r.GetInt32(10),Changes=r.GetInt32(11),Used=r.GetInt32(12),
                    Day=long.Parse(r.GetString(13),CultureInfo.InvariantCulture),Skills=r.GetString(14)},sourceId).SingleOrDefault()
                ??throw new InvalidDataException($"角色槽 {row.Slot} 缺少必要的存档记录。");
            if(info.Level is <1 or >100||info.Exp<0||info.Branch is <0 or >5||info.Awakening is <0 or >3||info.Changes is <0 or >127)
                throw new InvalidDataException($"角色槽 {row.Slot} 的成长数据超出范围。");
            byte grow=(byte)(info.Branch|(info.Awakening<<4));
            var stats=info.Level==1?template.Stats:growth.Growth(row.Job,info.Level,grow,template.Stats);
            var profile=template.Gameplay;
            string? Doc(string domain)=>from.Value("SELECT payload FROM native_character_doc WHERE character_id=@p0 AND domain=@p1",sourceId,domain) as string;
            uint created=0;
            if(Doc("prologue") is {} opening && profile.Tutorial is {} tutorial)
            {
                using var doc=JsonDocument.Parse(opening);
                if(doc.RootElement.TryGetProperty("CreatedUtc",out var date)&&date.TryGetDateTimeOffset(out var when))
                    created=checked((uint)when.ToUnixTimeSeconds());
                bool complete=doc.RootElement.TryGetProperty("CompletedUtc",out var end)&&end.ValueKind==JsonValueKind.String;
                profile=profile with {Tutorial=tutorial with {Completed=complete}};
            }
            else profile=profile with {Tutorial=null};
            bool unlocked=false;
            if(Doc("skill_style") is {} style)
            {
                using var doc=JsonDocument.Parse(style);
                unlocked=doc.RootElement.TryGetProperty("Unlocked",out var flag)&&flag.ValueKind==JsonValueKind.True;
            }
            if(Doc("subjob") is {} subjob)profile=profile with {ExpertJob=NativeSaveExport.ReadExpertJob(subjob)};
            var state=states.GetValueOrDefault(sourceId)??throw new InvalidDataException("角色缺少任务记录。");
            ushort roomBonus=checked((ushort)LocalPcRoomRules.FatigueBonus);
            ushort fatigueLimit=checked((ushort)((diamond?LocalPremiumRules.DiamondFatigueLimit:profile.Progression.FatigueLimit)+roomBonus));
            var progress=profile.Progression with {Experience=(ulong)info.Exp,GrowType=grow,
                Hp=checked((uint)stats.Get("hp_max")),Mp=checked((uint)stats.Get("mp_max")),
                FatigueLimit=fatigueLimit,Fatigue=checked((ushort)Math.Max(0,fatigueLimit-info.Used)),FatigueDay=info.Day,
                PcRoomFatigueBonus=roomBonus,FatigueUsedAboveLimit=checked((ushort)Math.Max(0,info.Used-fatigueLimit))};
            profile=profile with {Progression=progress,Quests=RestoreQuests(quests,state,id,warnings),ClassReplacementCount=(byte)info.Changes};
            var pointsRow=hasSidecar?from.Read("""
                SELECT sp,tp,other_sp,other_tp FROM s9a1_skill_points_v1 s
                WHERE character_id=@p0 AND level=@p1 AND experience=@p2 AND branch=@p3 AND awakening=@p4 AND skills_json=@p5
                    AND bonus_json IS (SELECT payload FROM native_character_doc WHERE character_id=s.character_id AND domain='skill_point_bonus')
                """,r=>new SkillPoints(r.GetInt32(0),r.GetInt32(1),r.IsDBNull(2)?null:r.GetInt32(2),r.IsDBNull(3)?null:r.GetInt32(3)),
                sourceId,info.Level,info.Exp,info.Branch,info.Awakening,info.Skills).SingleOrDefault():null;
            ImmutableDictionary<ushort,bool>? otherSwitches=null;
            if(hasExtras&&from.Value("SELECT local_extra_json FROM s9a1_skill_points_v1 WHERE character_id=@p0",sourceId) is string extraJson)
            {
                var extra=JsonSerializer.Deserialize<LocalSaveExtras>(extraJson)
                    ??throw new InvalidDataException("无法读取角色回转附加记录。");
                if(extra.Job!=row.Job||extra.CreationId!=row.Creation)pointsRow=null;
                if(pointsRow is null)
                    warnings.Add($"角色 {id} 的身份、成长或技能已变化，忽略本服附加记录。");
                else
                {
                    if(extra.QuestTicketCooldowns is null||extra.QuestTicketCooldowns.Any(kv=>kv.Key==0||kv.Value<0))
                        throw new InvalidDataException($"角色 {id} 的任务券冷却记录无效。");
                    if(extra.Hp>progress.Hp||extra.Mp>progress.Mp)
                        warnings.Add($"角色 {id} 回转时 HP 或 MP 超过当前资源上限，已按上限恢复。");
                    otherSwitches=extra.OtherSkillSwitches;
                    profile=profile with {DuelSkills=extra.DuelSkills,QuestTicketCooldowns=extra.QuestTicketCooldowns,SkillSwitches=extra.SkillSwitches,
                        Progression=progress with {Hp=Math.Min(extra.Hp,progress.Hp),Mp=Math.Min(extra.Mp,progress.Mp),
                            LuckPoints=extra.LuckPoints,LuckPlayMinutes=extra.LuckPlayMinutes,WatcherGauge=extra.WatcherGauge}};
                }
            }
            profile=RestoreSkills(profile,info.Skills,unlocked,pointsRow,growth,skillCatalog,row.Job,info.Level,id,warnings,Doc("skill_point_bonus"),otherSwitches);
            var serialized=JsonSerializer.SerializeToNode(profile)!.AsObject();
            serialized["NativeOriginV1"]=JsonSerializer.SerializeToNode(new {CharacterId=sourceId,AccountId=owner,CreationId=row.Creation});
            var bag=CharacterItems(from,sourceId,items,refresh).ToList();
            if(saved==0)bag.AddRange(shared);
            int expansion=bag.Where(a=>a.Location==0&&!LocalSharedMaterialRules.IsShared(a))
                .Select(a=>Math.Max(0,((a.Slot-a.Template.FirstBagSlot-32+8)/8)*8)).DefaultIfEmpty().Max();
            if(expansion>24)throw new InvalidDataException($"角色 {id} 背包位置不能由原样槽位表示。");
            var previous=from.Read("SELECT town_id,area_id,x,y FROM native_previous_town WHERE character_id=@p0",
                r=>new {Town=r.GetInt32(0),Area=r.GetInt32(1),X=r.GetInt32(2),Y=r.GetInt32(3)},sourceId).SingleOrDefault();
            bool existing=refresh!=null&&to.Value("SELECT 1 FROM local_entry_characters WHERE id=@p0",id)!=null;
            if(existing)
            {
                RefreshCharacter(to,refresh!,id,sourceId,row.Slot,row.Name,row.Job,info.Level,info.Gold,info.Capacity,
                    info.Town,info.Area,info.X,info.Y,info.Direction,previous?.Town,previous?.Area,previous?.X,previous?.Y,
                    JsonSerializer.Serialize(stats),template.SourceHash,serialized,expansion);
            }
            else to.Execute("""
                INSERT INTO local_entry_characters(id,account,storage_slot,name,name_key,job,level,created,revision,stats_json,resource_hash,
                    town,area,x,y,direction,state,wire_tail,gold,coin,personal_capacity_100,gameplay_json,bag_expansion,
                    return_town,return_area,return_x,return_y,return_direction)
                VALUES(@p0,@p25,@p1,@p2,@p3,@p4,@p5,@p6,0,@p7,@p8,@p9,@p10,@p11,@p12,@p13,@p14,100,
                       @p15,@p16,@p17,@p18,@p19,@p20,@p21,@p22,@p23,@p24)
                """,id,row.Slot,row.Name,LocalEntryRules.NameKey(row.Name),row.Job,info.Level,created,JsonSerializer.Serialize(stats),
                template.SourceHash,info.Town,info.Area,info.X,info.Y,info.Direction,profile.Tutorial is {Completed:false}?0:3,
                info.Gold,LocalEntryRules.InitialRevivalCoins,info.Capacity,serialized.ToJsonString(),expansion,
                previous?.Town,previous?.Area,previous?.X,previous?.Y,previous==null?null:info.Direction,account);
            var empty=new LocalAssetsSnapshot(Guid.Empty,0,id,0,[])
                {PersonalCargoCapacity=checked((ushort)info.Capacity),AccountCargoCapacity=checked((ushort)capacity),BagExpansion=(ushort)expansion};
            foreach(var asset in bag)
            {
                try { LocalItemRules.Validate(asset,empty); }
                catch(InvalidDataException ex){throw new InvalidDataException($"角色 {id} 的物品 {asset.Template.TemplateId}，容器 {asset.Location}，槽 {asset.Slot} 不符合本服规则。",ex);}
            }
            if(refresh is {All:false})RefreshAssetSlots(to,refresh,id,sourceId,saved==0,bag);
            if(bag.Count>0)await SaveAssetRows(target,write,empty,LocalItemRules.WithItems(empty,bag),token);
            saved++;
        }
        warnings.Add("本次仅转换单账号的角色、位置、成长、技能、任务、普通物品与钱包等已接入数据。物品 UID 重新分配，复活币取本服初始值，背包按占用推算最小扩展。");
        warnings.Add("未移植的独有业务（含冒险团、战令、邮件、交易记录、活动进度、特殊装扮及宠物等）以原库为准。独立玩法配置只保存，不在游戏内生效。");
        token.ThrowIfCancellationRequested();
        return saved;
    }

    internal async Task VerifyNativeImportAsync(SqliteConnection db,int saved,CancellationToken token)
    {
        using var read=db.BeginTransaction(deferred:true);
        var roster=await ReadLocalSnapshot(db,read,token);
        if(roster.Characters.Length!=saved||roster.OwnerGuid!=Guid.Empty||roster.Selected!=null)
            throw new InvalidDataException("转换后角色数量或账号状态不符。");
        foreach(var character in roster.Characters)
        {
            var selected=roster with {Selected=character,Phase=LocalEntryPhase.TownReady};
            LocalAssetsRules.Validate(await ReadAssets(db,read,selected,token),selected);
        }
    }
}
