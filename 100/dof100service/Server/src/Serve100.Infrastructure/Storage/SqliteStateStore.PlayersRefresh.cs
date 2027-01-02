using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;
using Serve100.Game;
using Db = Serve100.Infrastructure.Storage.NativeSaveExport.Database;

namespace Serve100.Infrastructure.Storage;

public sealed partial class SqliteStateStore
{
    // These small, durable change markers travel inside players.sqlite3. A native
    // writer needs no S9A1 functions. Our own writes consume the markers in their
    // original transaction, leaving only foreign changes to reconcile at startup.
    private static void WatchCharacterDocs(Db sql)=>
        Watch(sql,"native_character_doc","{row}.character_id",filter:"{row}.domain IN ('skill_style','skill_point_bonus','prologue','subjob')");
    private static void Watch(Db sql,string table,string id,string list="-1",string slot="-1",string? fields=null,string? filter=null)
    {
        foreach(string op in new[]{"INSERT","UPDATE","DELETE"})
        {
            string update=op=="UPDATE"&&fields!=null?"UPDATE OF "+fields:op;
            string Mark(string row)
            {
                string Expr(string value)=>value.Replace("{row}",row,StringComparison.Ordinal);
                string where=filter==null?"1":Expr(filter);
                return $"INSERT INTO s9a1_pending SELECT '{table}',{Expr(id)},{Expr(list)},{Expr(slot)} WHERE {where} ON CONFLICT DO NOTHING;";
            }
            sql.Execute($"""
                CREATE TRIGGER s9a1_track_{table}_{op} AFTER {update} ON {table}
                BEGIN
                    {(op=="INSERT"?"":Mark("OLD"))}
                    {(op=="DELETE"?"":Mark("NEW"))}
                END
                """);
        }
    }
    private static void InstallChangeLog(Db sql)
    {
        Watch(sql,"character","{row}.id",fields:"name,slot,job,creation_id,account_id");
        foreach(string table in new[]{"native_progress","native_position","native_previous_town","native_advancement",
            "native_inventory","native_storage","native_skills","native_quests","native_dungeon_fatigue"})
            Watch(sql,table,"{row}.character_id");
        WatchCharacterDocs(sql);
        foreach(string table in new[]{"native_cash_wallet","native_cash_points","native_account_vault"})
            Watch(sql,table,"{row}.account_id");
        foreach(string table in new[]{"native_item","native_item_growth"})
            Watch(sql,table,"{row}.character_id","{row}.list","{row}.slot");
        Watch(sql,"native_account_common_item","{row}.account_id","45","{row}.slot");
        Watch(sql,"native_account_vault_item","{row}.account_id","12","{row}.slot");
        Watch(sql,"native_item_daily","{row}.holder","{row}.list","{row}.slot");
        foreach(string table in new[]{"native_crystal_warehouse","native_soul_warehouse"})
            Watch(sql,table,"{row}.account_id","0","{row}.slot");
    }

    // 早期存档的触发器没有监视 subjob：重建监视，并把已有副职业排进本次对账。
    private static void UpgradeChangeLog(Db sql)
    {
        if(sql.Value("SELECT sql FROM sqlite_schema WHERE type='trigger' AND name='s9a1_track_native_character_doc_INSERT'") is not string saved
            ||saved.Contains("'subjob'",StringComparison.Ordinal))return;
        foreach(string op in new[]{"INSERT","UPDATE","DELETE"})sql.Execute($"DROP TRIGGER IF EXISTS s9a1_track_native_character_doc_{op}");
        WatchCharacterDocs(sql);
        sql.Execute("""
            INSERT INTO s9a1_pending SELECT 'native_character_doc',character_id,-1,-1 FROM native_character_doc
            WHERE domain='subjob' AND json_valid(payload) AND coalesce(json_extract(payload,'$.Job'),0)+coalesce(json_extract(payload,'$.AbandonState'),0)>0
            ON CONFLICT DO NOTHING
            """);
    }

    private sealed class PlayerRefresh(long uid,string key,bool all,Db db)
    {
        public long Uid=>uid;
        public string Account=>key;
        public bool All=>all;
        private readonly HashSet<(string Domain,long Id,int List,int Slot)> _changes=db.Read(
            "SELECT domain,id,list,slot FROM s9a1_pending",r=>(r.GetString(0),r.GetInt64(1),r.GetInt32(2),r.GetInt32(3))).ToHashSet();
        public bool Changed(long id,string table)=>all||_changes.Contains((table,id,-1,-1));
        public bool AssetsChanged=>all||_changes.Any(x=>x.Slot>=0);
        public bool HasSlot(bool shared,long id,int list,int slot)
        {
            if(all)return true;
            string domain=shared?list switch{12=>"native_account_vault_item",45=>"native_account_common_item",
                _=>"native_crystal_warehouse"}:"native_item";
            return _changes.Contains((domain,id,list,slot))||
                   _changes.Contains(("native_item_daily",id,list,slot))||
                   _changes.Contains((shared?"native_soul_warehouse":"native_item_growth",id,list,slot));
        }
        public bool Any(long id)=>all||_changes.Any(x=>x.Id==id);
        public bool HasCharacterChange(long id)=>_changes.Any(x=>x.Id==id&&x.Slot<0&&
            x.Domain is not ("native_cash_wallet" or "native_cash_points" or "native_account_vault"));
        public ushort Id(long cid,string creation)
        {
            var mapped=db.Value("SELECT local_id FROM s9a1_roster WHERE native_id=@p0 AND creation_id=@p1",cid,creation);
            if(mapped is long existing)return checked((ushort)existing);
            var used=db.Read("SELECT local_id FROM s9a1_roster",r=>r.GetInt64(0)).ToHashSet();
            long next=cid is >0 and <=65535&&!used.Contains(cid)?cid:Enumerable.Range(1,65535).First(i=>!used.Contains(i));
            db.Execute("INSERT INTO s9a1_roster(local_id,native_id,creation_id) VALUES(@p0,@p1,@p2)",next,cid,creation);
            return checked((ushort)next);
        }
    }

    private static void RefreshCharacter(Db to,PlayerRefresh refresh,ushort id,long cid,int slot,string name,byte job,
        byte level,long gold,int capacity,int town,int area,int x,int y,int direction,int? rt,int? ra,int? rx,int? ry,
        string stats,string hash,JsonObject native,int expansion)
    {
        bool Has(string domain)=>refresh.Changed(cid,domain);
        if(!refresh.Any(cid))return;
        var old=to.Read("SELECT job,gameplay_json FROM local_entry_characters WHERE id=@p0 AND account=@p1",
            r=>(Job:r.GetByte(0),Json:r.GetString(1)),id,refresh.Account).Single();
        if(old.Job!=job)throw new InvalidDataException("CID 对应的职业发生变化，不能重用旧角色的扩展数据。");
        var stored=JsonNode.Parse(old.Json)!.AsObject();
        if(stored["Progression"] is not JsonObject progress)
            stored=native;
        else
        {
            void Pull(params string[] fields)
            {
                foreach(string key in fields)
                    if(native[key] is {} node)stored[key]=node.DeepClone();else stored.Remove(key);
            }
            void Progress(params string[] fields)
            {
                foreach(string key in fields)progress[key]=native["Progression"]![key]?.DeepClone();
            }
            if(Has("native_quests"))Pull("Quests");
            if(Has("native_skills")||Has("native_character_doc"))
            {
                // 原生表没有本服 C1904 偏好。外部改页后仍按物理页保留，不能让旧当前页覆盖新当前页。
                int oldPage=stored["SkillStyles"]?["Active"]?.GetValue<int>()??0;
                var activeSwitches=stored["SkillSwitches"];
                var otherSwitches=stored["SkillStyles"]?["Other"]?["SkillSwitches"];
                Pull("Skills","CommandLocks","SkillCommands","SkillStyles");
                if(oldPage!=(stored["SkillStyles"]?["Active"]?.GetValue<int>()??0))
                    (activeSwitches,otherSwitches)=(otherSwitches,activeSwitches);
                if(activeSwitches is null)stored.Remove("SkillSwitches");
                else stored["SkillSwitches"]=activeSwitches.DeepClone();
                if(stored["SkillStyles"]?["Other"] is JsonObject other)
                {
                    if(otherSwitches is null)other.Remove("SkillSwitches");
                    else other["SkillSwitches"]=otherSwitches.DeepClone();
                }
            }
            if(Has("native_character_doc"))Pull("ExpertJob");
            if(Has("native_progress")||Has("native_advancement")||Has("native_skills")||Has("native_character_doc"))
                Progress("Sp","Tp");
            if(Has("native_progress")||Has("native_advancement"))
            {
                Progress("Experience","GrowType","Hp","Mp");
                Pull("ClassReplacementCount");
            }
            if(Has("native_dungeon_fatigue")||Has("native_black_diamond_fatigue"))
            {
                Progress("Fatigue","FatigueDay","FatigueLimit");
                foreach(string field in new[]{"PcRoomFatigueBonus","FatigueUsedAboveLimit"})
                    if(native["Progression"]![field] is {} value)progress[field]=value.DeepClone();else progress.Remove(field);
            }
        }
        to.Execute("""
            UPDATE local_entry_characters SET storage_slot=@p1,name=@p2,name_key=@p3,
              level=@p4,gold=@p5,personal_capacity_100=@p6,town=@p7,area=@p8,x=@p9,y=@p10,direction=@p11,
              return_town=@p12,return_area=@p13,return_x=@p14,return_y=@p15,
              return_direction=CASE WHEN @p12 IS NULL THEN NULL ELSE COALESCE(return_direction,@p11) END,
              gameplay_json=@p16,bag_expansion=MAX(bag_expansion,@p17),revision=revision+1,
              stats_json=CASE WHEN @p18 THEN @p19 ELSE stats_json END,resource_hash=CASE WHEN @p18 THEN @p20 ELSE resource_hash END
            WHERE id=@p0
            """,id,slot,name,LocalEntryRules.NameKey(name),level,gold,capacity,town,area,x,y,direction,
            rt,ra,rx,ry,stored.ToJsonString(),expansion,Has("native_progress")||Has("native_advancement"),stats,hash);
    }

    // Only replace slots touched on the native side. Other UIDs, rich attributes, mail
    // reservations and S9A1-only containers stay unchanged, including on a gold-only edit.
    private static void RefreshAssetSlots(Db local,PlayerRefresh refresh,ushort id,long cid,bool shared,List<LocalItemAsset> bag)
    {
        if(!refresh.AssetsChanged)return;
        foreach(string table in new[]{"local_item_assets","local_weapon_assets","local_shared_material_assets"})
        {
            bool fixedSlot=table=="local_shared_material_assets";
            if(fixedSlot&&!shared)continue;
            string owner=fixedSlot?"NULL,0":"character_id,location";
            string template=table=="local_weapon_assets"?"template_id":"json_extract(template_json,'$.TemplateId')";
            string where=fixedSlot?"":" AND (character_id=@p1 OR (@p2 AND character_id IS NULL))";
            var rows=local.Read($"SELECT instance_id,{owner},slot,{template} FROM {table} WHERE account=@p0{where}",
                r=>(Uid:r.GetString(0),Shared:r.IsDBNull(1),List:r.GetInt32(2),Slot:r.GetInt32(3),Template:r.GetInt64(4)),
                fixedSlot?[refresh.Account]:[refresh.Account,id,shared]);
            foreach(var row in rows)
            {
                if(!refresh.HasSlot(row.Shared,row.Shared?refresh.Uid:cid,row.List,row.Slot))continue;
                int found=bag.FindIndex(asset=>asset.Location==row.List&&asset.Slot==row.Slot&&asset.Template.TemplateId==row.Template);
                if(found>=0)
                {
                    var restored=bag[found] with {InstanceId=Guid.ParseExact(row.Uid,"N")};
                    // 两档强化补正随扩展档武器保存。原生 reinforcement_failures 的编码未确认，保留原值。
                    if(table=="local_weapon_assets"&&restored.Template.Kind==LocalItemKind.Weapon
                        &&local.Value("""
                            SELECT attributes_json FROM local_weapon_assets WHERE instance_id=@p0 AND quality_seed=@p1
                            """,row.Uid,restored.Attributes.QualitySeed) is string json
                        &&SavedItemJson.Attributes(json) is {} old)
                        restored=restored with {Attributes=restored.Attributes with {Reinforce11=old.Reinforce11,Reinforce12=old.Reinforce12}};
                    // 旧服 C823 只写 raw119。原生孔为空时，仅同一勋章实例沿用原孔；原生已有孔时以原生为准。
                    if(LocalMedalInventory.IsMedal(restored.Template)&&restored.Raw119.AsSpan(101,8).IndexOfAnyExcept((byte)0)<0
                        &&local.Value("""
                            SELECT substr(raw119,102,8) FROM local_item_assets WHERE instance_id=@p0
                              AND json_extract(attributes_json,'$.QualitySeed')=@p1
                            """,row.Uid,restored.Attributes.QualitySeed) is byte[] gems)
                        restored=restored with {Raw119=[..restored.Raw119.AsSpan(0,101),..gems,..restored.Raw119.AsSpan(109,10)]};
                    bag[found]=restored;
                }
                local.Execute($"DELETE FROM {table} WHERE instance_id=@p0 AND account=@p1",row.Uid,refresh.Account);
            }
        }
    }

    private async Task RefreshPlayersAsync(SqliteConnection db,SqliteTransaction tx,bool first,CancellationToken token,
        bool edited=false,string? live=null)
    {
        var sql=new Db(db,tx);
        var accounts=sql.Read("SELECT id,name FROM account ORDER BY id",r=>(Uid:r.GetInt64(0),Name:r.GetString(1)));
        var pending=sql.Value("SELECT 1 FROM s9a1_pending LIMIT 1")!=null;
        // Never link an existing foreign login to a locally registered user by text alone.
        // The only implicit binding is the original standalone account of a single-user save.
        foreach(var (uid,name) in accounts)
        {
            if(sql.Value("SELECT local_key FROM s9a1_accounts WHERE native_id=@p0",uid)!=null)continue;
            bool primary=first&&(accounts.Count==1||name=="local");
            string key=primary?"local":"n_"+Guid.NewGuid().ToString("N")[..14];
            sql.Execute("INSERT INTO s9a1_accounts(local_key,native_id,native_name,foreign_only) VALUES(@p0,@p1,@p2,@p3)",
                key,uid,name,primary?0:1);
        }
        // 已把旧单机 UID 绑定给注册账号的存档，重启时不再分配一个空的 local。
        if(sql.Value("SELECT native_id FROM s9a1_accounts WHERE local_key='local'")==null
            &&(sql.Value("SELECT 1 FROM sqlite_schema WHERE type='table' AND name='s9a1_legacy_binding'")==null
                ||sql.Value("SELECT 1 FROM s9a1_legacy_binding WHERE id=1")==null))
            AddPlayersAccount(sql,"local");
        var local=new Db(db,tx,local:true);
        if(pending)RemoveDeletedPlayers(sql,local);
        var mapped=sql.Read("""
            SELECT m.local_key,m.native_id,a.account IS NULL FROM s9a1_accounts m
            LEFT JOIN s9a1_local_entry_accounts a ON a.account=m.local_key ORDER BY m.native_id
            """,r=>(Key:r.GetString(0),Id:r.GetInt64(1),Missing:r.GetBoolean(2)));
        foreach(var (key,uid,missing) in mapped)
        {
            token.ThrowIfCancellationRequested();
            using var scope=LocalAccountContext.Use(key);
            // GM 编辑只重读被改到的账号：其他账号的在线会话不受影响。
            if(edited&&!missing&&!EditedAccount(sql,uid))continue;
            if(missing)local.Execute("INSERT INTO local_entry_accounts(account,phase) VALUES(@p0,5)",key);
            // Imported roles predate this store's first login. Give their offline GM
            // fence a real initial epoch without granting ownership of a game session.
            local.Execute("""
                UPDATE local_entry_accounts SET epoch=1 WHERE account=@p0 AND epoch=0 AND owner IS NULL
                AND phase=5 AND selected_id IS NULL AND EXISTS(SELECT 1 FROM character WHERE account_id=@p1)
                """,key,uid);
            if(first||pending||missing)
            {
                var refresh=new PlayerRefresh(uid,key,first||missing,sql);
                var warnings=new List<string>();
                await ReadNativeRowsAsync(db,tx,db,tx,_playersRoot!,warnings,token,refresh);
                if(edited&&key==live)
                    local.Execute("UPDATE local_entry_accounts SET asset_revision=asset_revision+1 WHERE account=@p0",key);
                else if(edited&&local.Value("SELECT owner FROM local_entry_accounts WHERE account=@p0",key) is string)
                    throw new InvalidDataException("改动还涉及另一个在线账号，请先选择那个账号的角色再改。");
                else if(pending&&!first)
                    local.Execute("""
                        UPDATE local_entry_accounts SET epoch=epoch+1,owner=NULL,phase=5,selected_id=NULL,
                          asset_revision=asset_revision+1 WHERE account=@p0
                        """,key);
                await CheckPlayerRowsAsync(db,tx,token);
            }
        }
        if(sql.Value("""
            SELECT 1 FROM character c LEFT JOIN s9a1_roster m ON m.native_id=c.id
            LEFT JOIN s9a1_local_entry_characters l ON l.id=m.local_id
            LEFT JOIN s9a1_accounts a ON a.local_key=l.account
            WHERE l.id IS NULL OR c.creation_id<>m.creation_id OR c.account_id IS NOT a.native_id LIMIT 1
            """)!=null)throw new InvalidDataException("UID/CID 归属校验失败。");
        if(sql.Value("PRAGMA foreign_key_check")!=null)throw new InvalidDataException("扩展存档外键校验失败。");
        if(pending)sql.Execute("DELETE FROM s9a1_pending");
    }

    private static bool EditedAccount(Db sql,long uid)=>sql.Value("""
        SELECT 1 FROM s9a1_pending WHERE CASE
          WHEN domain IN ('native_cash_wallet','native_cash_points','native_account_vault','native_account_common_item',
            'native_account_vault_item','native_crystal_warehouse','native_soul_warehouse') THEN id=@p0
          WHEN domain='native_item_daily' AND id=@p0 THEN 1
          ELSE id IN (SELECT id FROM character WHERE account_id=@p0) END LIMIT 1
        """,uid)!=null;

    private static void RemoveDeletedPlayers(Db sql,Db local)
    {
        var gone=sql.Read("""
            SELECT r.local_id FROM s9a1_roster r LEFT JOIN character c ON c.id=r.native_id
            WHERE c.id IS NULL OR c.creation_id<>r.creation_id
            """,r=>r.GetInt64(0));
        foreach(long id in gone)
        {
            foreach(string table in new[]{"local_receipt_heads","local_weapon_assets","local_item_assets"})
                local.Execute($"DELETE FROM {table} WHERE character_id=@p0",id);
            local.Execute("DELETE FROM local_character_social WHERE owner_id=@p0 OR target_id=@p0",id);
            local.Execute("DELETE FROM local_entry_characters WHERE id=@p0",id);
            sql.Execute("DELETE FROM s9a1_roster WHERE local_id=@p0",id);
        }
    }

    private async Task CheckPlayerRowsAsync(SqliteConnection db,SqliteTransaction tx,CancellationToken token)
    {
        var roster=await ReadLocalSnapshot(db,tx,token);
        foreach(var character in roster.Characters)
        {
            var selected=roster with {Selected=character,Phase=LocalEntryPhase.TownReady};
            LocalAssetsRules.Validate(await ReadAssets(db,tx,selected,token),selected);
        }
    }
}
