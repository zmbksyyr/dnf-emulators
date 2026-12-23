using Microsoft.Data.Sqlite;
using Serve100.Game;

namespace Serve100.Infrastructure.Storage;

public sealed partial class SqliteStateStore
{
    private const string GmSlotsSql="""
            SELECT i.list,i.slot,i.template,CASE
              WHEN coalesce(g.pending_change_ability,0)<>0 THEN '装备有待确认的遴选。'
              WHEN g.template<>i.template OR p.template<>i.template OR o.template<>i.template OR
                   d.template<>i.template OR d.data<>i.data OR a.template<>i.template OR a.data<>i.data
                   THEN '物品附加记录与当前物品不一致，请先检查存档。'
              WHEN t.template IS NOT NULL THEN '无法从普通背包删除带护石实例的物品。'
              WHEN $checkLock AND (g.cargo_locked=1 OR p.state<>0 OR p.sort_lock<>0) THEN '物品已锁定或尚未解锁。'
              ELSE '' END,coalesce(g.cargo_locked,0) OR coalesce(p.state,0) OR coalesce(p.sort_lock,0)
            FROM native_item i
            LEFT JOIN native_item_growth g USING(character_id,list,slot)
            LEFT JOIN native_item_protection p USING(character_id,list,slot)
            LEFT JOIN native_item_origin o USING(character_id,list,slot)
            LEFT JOIN native_cash_avatar_period a USING(character_id,list,slot)
            LEFT JOIN native_talisman_instance t USING(character_id,list,slot)
            LEFT JOIN native_item_daily d ON d.scope=0 AND d.holder=i.character_id AND d.list=i.list AND d.slot=i.slot
            WHERE i.character_id=$c
            """;
    public static Dictionary<(int List,int Slot,long Template),string?> NativeGmSlots(SqliteConnection db,
        SqliteTransaction tx,long cid,HashSet<(int List,int Slot,long Template)>? locks=null)
    {
        using var cmd=db.CreateCommand();
        cmd.Transaction=tx;
        cmd.CommandText=GmSlotsSql;
        cmd.Parameters.AddWithValue("$checkLock",locks==null?1:0);
        cmd.Parameters.AddWithValue("$c",cid);
        using var reader=cmd.ExecuteReader();
        var result=new Dictionary<(int,int,long),string?>();
        while(reader.Read())
        {
            var key=(reader.GetInt32(0),reader.GetInt32(1),reader.GetInt64(2));
            result.Add(key,reader.GetString(3) is {Length:>0} problem?problem:null);
            if(reader.GetBoolean(4))locks?.Add(key);
        }
        return result;
    }

    public static string? NativeGmItemIssue(SqliteConnection db,SqliteTransaction tx,long cid,int list,int slot,long template)
        =>NativeGmItemIssue(db,tx,cid,list,slot,template,true);

    private static string? NativeGmItemIssue(SqliteConnection db,SqliteTransaction tx,long cid,int list,int slot,long template,bool checkLock)
    {
        using var cmd=db.CreateCommand();
        cmd.Transaction=tx;
        cmd.CommandText=GmSlotsSql+" AND i.list=$p0 AND i.slot=$p1";
        cmd.Parameters.AddWithValue("$checkLock",checkLock);
        cmd.Parameters.AddWithValue("$c",cid);
        cmd.Parameters.AddWithValue("$p0",list);
        cmd.Parameters.AddWithValue("$p1",slot);
        using var reader=cmd.ExecuteReader();
        if(!reader.Read())return "该槽位物品已不存在，请刷新背包。";
        if(reader.GetInt64(2)!=template)return "物品已变化，请刷新背包。";
        return reader.GetString(3) is {Length:>0} problem?problem:null;
    }

    // Native-only sockets, seals and option rows are not in Raw119. Copy them before the
    // ordinary projection upserts the core, under the same transaction and slot checks.
    private static void CopyNativeGmDetails(SqliteConnection db,SqliteTransaction tx,LocalGmItemCommand op,
        LocalAssetsSnapshot before,LocalAssetsSnapshot next)
    {
        var sql=new NativeSaveExport.Database(db,tx);
        var cid=sql.Value("SELECT native_id FROM s9a1_roster WHERE local_id=@p0",op.Character);
        var uid=sql.Value("SELECT native_id FROM s9a1_accounts WHERE local_key=@p0",op.Account);
        var ordinary=LocalItemRules.All(before).ToDictionary(x=>x.InstanceId);
        // Pending instances preserve selection order within each template.
        var added=LocalItemRules.All(next).Where(x=>x.InstanceId==Guid.Empty).GroupBy(x=>x.Template.TemplateId)
            .ToDictionary(g=>g.Key,g=>new Queue<LocalItemAsset>(g));
        foreach(var target in op.Items)
        {
            if(!ordinary.TryGetValue(target.InstanceId,out var source))continue;
            var copy=added[target.Template].Dequeue();
            if(source.Location==12)
            {
                if(sql.Value("SELECT instance_state FROM native_account_vault_item WHERE account_id=@p0 AND slot=@p1",uid,source.Slot)
                    is not "")throw new InvalidDataException("金库物品带有独有实例数据，不能直接复制。");
                continue;
            }
            if(source.Location==45||LocalSharedMaterialRules.IsShared(source))continue;
            if(copy.Location==12)
            {
                if(sql.Value($"""
                    SELECT 1 FROM native_item_growth WHERE character_id=@p0 AND list=@p1 AND slot=@p2 AND {NativeSaveExport.ExtraGrowth}
                    UNION ALL SELECT 1 FROM native_item_origin WHERE character_id=@p0 AND list=@p1 AND slot=@p2
                    """,cid,source.Location,source.Slot)!=null)
                    throw new InvalidDataException("该物品含无法转存至账号金库的专有属性，请复制到背包或个人仓库。");
                continue;
            }
            const string columns="template,upgrade,amplify_type,amplify_value,enchant,enchant_level,forge,sockets,cargo_locked,seal_state,"
                +"custom_ability_grades,magic_seal,clear_avatar,equipment_sockets,guild_medal_gems,avatar_color,change_ability,"
                +"pending_change_ability,amalgamation,random_title_enchant,chronicle_enchant,reinforcement_failures";
            sql.Execute($"""
                INSERT INTO native_item_growth(character_id,list,slot,{columns})
                SELECT character_id,@p3,@p4,{columns} FROM native_item_growth
                WHERE character_id=@p0 AND list=@p1 AND slot=@p2 AND {NativeSaveExport.ExtraGrowth}
                """,cid,source.Location,source.Slot,copy.Location,copy.Slot);
            sql.Execute("""
                INSERT INTO native_item_origin(character_id,list,slot,template,instance,source_box,no_disjoint,no_cargo,origin_kind,exchange_count)
                SELECT character_id,@p3,@p4,template,@p5,source_box,no_disjoint,no_cargo,origin_kind,exchange_count
                FROM native_item_origin WHERE character_id=@p0 AND list=@p1 AND slot=@p2
                """,cid,source.Location,source.Slot,copy.Location,copy.Slot,Guid.NewGuid().ToString("N"));
        }
    }

    // Only explicit GM unlock clears native protection, after SavePrevious in the same transaction.
    // cargo_locked is projected from the ordinary/vault item's attributes by the normal asset write.
    private static void UnlockNativeGmItems(SqliteConnection db,SqliteTransaction tx,LocalGmItemCommand op)
    {
        var sql=new NativeSaveExport.Database(db,tx);
        var cid=sql.Value("SELECT native_id FROM s9a1_roster WHERE local_id=@p0",op.Character)
            ??throw new LocalEntryLeaseException();
        bool changed=false;
        foreach(var item in op.Items)
        {
            if(item.List is 12 or 45||item.List==0&&item.Slot is >=363 and <=374)continue;
            sql.Execute("""
                DELETE FROM native_item_protection
                WHERE character_id=@p0 AND list=@p1 AND slot=@p2 AND template=@p3 AND (state<>0 OR sort_lock<>0)
                """,cid,item.List,item.Slot,item.Template);
            changed|=sql.Value("SELECT changes()") is 1L;
        }
        if(!changed)return;
        sql.Execute("""
            UPDATE native_inventory SET revision=revision+1,updated_utc=@p1
            WHERE character_id=@p0 AND revision<9223372036854775807
            """,cid,DateTimeOffset.UtcNow.ToString("O"));
        if(sql.Value("SELECT changes()") is not 1L)throw new LocalEntryLeaseException();
    }

    private static void GuardNativeGmItems(SqliteConnection db,SqliteTransaction tx,LocalGmItemCommand op,LocalCharacter character,
        LocalAssetsSnapshot before,LocalAssetsSnapshot next)
    {
        bool unlock=op.Action==LocalGmItemAction.Manage&&op.Edit?.Action=="unlock";
        bool update=op.Action==LocalGmItemAction.Manage&&op.Edit?.Action=="update";
        if(op.Edit?.Action=="unlock"&&(!unlock||op.SavePrevious==null||db is not NativeStorageSql.PlayersConnection))
            throw new InvalidDataException("仅支持在可备份的原生存档中执行 GM 解锁。");
        if(db is not NativeStorageSql.PlayersConnection)
        {
            if(op.Options!=null)throw new InvalidDataException("装备遴选仅支持原生存档。");
            return;
        }
        using var cmd=db.CreateCommand();
        cmd.Transaction=tx;
        cmd.CommandText="""
            SELECT n.id FROM s9a1_roster r JOIN character n ON n.id=r.native_id AND n.creation_id=r.creation_id
            JOIN s9a1_accounts m ON m.native_id=n.account_id WHERE r.local_id=$id AND m.local_key=$account
            """;
        cmd.Parameters.AddWithValue("$id",op.Character);
        cmd.Parameters.AddWithValue("$account",op.Account);
        if(cmd.ExecuteScalar() is not long cid)throw new LocalEntryLeaseException();
        var sql=new NativeSaveExport.Database(db,tx);
        var previous=unlock||update?LocalItemRules.All(before).ToDictionary(x=>x.InstanceId):null;
        var planned=unlock||update?LocalItemRules.All(next).ToDictionary(x=>x.InstanceId):null;
        foreach(var item in op.Items)
        {
            bool checkProtection=false;
            if((unlock||update)&&previous!.TryGetValue(item.InstanceId,out var source))
            {
                var a=source.Attributes;
                checkProtection=a.PinnedForSort;
                if(!planned!.TryGetValue(item.InstanceId,out var dest)||dest.Location!=source.Location||dest.Slot!=source.Slot
                    ||unlock&&(!a.PinnedForSort||dest.Attributes.PinnedForSort||dest.Attributes.NativeLockOverlay)
                    ||update&&(a.Locked!=dest.Attributes.Locked||a.NativeSortLocked!=dest.Attributes.NativeSortLocked
                        ||a.NativeLockOverlay!=dest.Attributes.NativeLockOverlay))
                    throw new InvalidDataException("物品锁定状态已变化，请刷新后重试。");
            }
            else if(unlock)throw new InvalidDataException("仅支持普通物品的原生锁定记录。");
            // Vault/fixed-account rows have a different holder, checked by NativeSaveExport.CheckSlot.
            // Special assets are persisted as complete instances in the character profile.
            if(item.List is 12 or 45||item.List==0&&item.Slot is >=363 and <=374
                ||character.Gameplay.SpecialAssets.Items.Any(x=>x.InstanceId==item.InstanceId))continue;
            if(NativeGmItemIssue(db,tx,cid,item.List,item.Slot,item.Template,!checkProtection) is {} issue)
                throw new InvalidDataException(issue);
            if(!checkProtection)continue;
            var row=previous![item.InstanceId];
            var locks=sql.Read("""
                SELECT i.data,i.durability,p.instance,coalesce(p.state,0),coalesce(p.sort_lock,0),coalesce(g.cargo_locked,0)
                FROM native_item i LEFT JOIN native_item_protection p USING(character_id,list,slot)
                LEFT JOIN native_item_growth g USING(character_id,list,slot)
                WHERE i.character_id=@p0 AND i.list=@p1 AND i.slot=@p2 AND i.template=@p3
                """,r=>(Data:r.GetInt64(0),Durability:r.GetInt32(1),Instance:r.IsDBNull(2)?null:r.GetString(2),
                    Protected:r.GetInt32(3)!=0,Sorted:r.GetInt32(4)!=0,Cargo:r.GetInt32(5)!=0),cid,item.List,item.Slot,item.Template);
            if(locks.Count!=1)throw new LocalEntryLeaseException();
            var state=locks[0];
            if(state.Data!=(row.Template.Kind==LocalItemKind.Stackable?row.Count:row.Attributes.QualitySeed)
                ||state.Durability!=row.Attributes.Durability
                ||Guid.TryParseExact(state.Instance,"N",out var uid)&&uid!=item.InstanceId
                ||row.Attributes.Locked!=(state.Protected||state.Cargo)||row.Attributes.NativeSortLocked!=state.Sorted
                ||row.Attributes.NativeLockOverlay!=(state.Protected&&!state.Cargo))
                throw new InvalidDataException("原生保护记录与物品实例不一致，请刷新后重试。");
        }
        if(op.Options is not {} opt)return;
        // These native-only fields have no equivalent in Raw119. Keep them attached to
        // the fenced instance, in the same transaction as the receipt and revision.
        var target=op.Items.Single();
        cmd.Parameters.Clear();
        cmd.Parameters.AddWithValue("$c",cid);
        cmd.Parameters.AddWithValue("$l",target.List);
        cmd.Parameters.AddWithValue("$s",target.Slot);
        cmd.Parameters.AddWithValue("$t",target.Template);
        cmd.CommandText="""
            SELECT amalgamation,custom_ability_grades FROM native_item_growth
            WHERE character_id=$c AND list=$l AND slot=$s
            """;
        using(var row=cmd.ExecuteReader())
            if(row.Read()&&(row.GetInt64(1) is <0 or >65535||row.GetInt64(0)!=0
                &&!opt.KnownMaterials.Contains(checked((uint)row.GetInt64(0)))))
                throw new InvalidDataException("现有残香或词条无法无损修改。");
        cmd.CommandText="""
            INSERT INTO native_item_growth(character_id,list,slot,template,upgrade,amplify_type,amplify_value,
                enchant,enchant_level,change_ability,amalgamation,custom_ability_grades)
            VALUES($c,$l,$s,$t,0,0,0,0,0,$o,$m,$g)
            ON CONFLICT(character_id,list,slot) DO UPDATE SET
                change_ability=excluded.change_ability,amalgamation=excluded.amalgamation,
                custom_ability_grades=excluded.custom_ability_grades
            WHERE template=excluded.template AND cargo_locked=0 AND pending_change_ability=0
            """;
        cmd.Parameters.AddWithValue("$o",opt.Option);
        cmd.Parameters.AddWithValue("$m",opt.Material);
        cmd.Parameters.AddWithValue("$g",opt.Grades);
        if(cmd.ExecuteNonQuery()!=1)throw new LocalEntryLeaseException();
        if(opt is {Option:0,Material:0,Grades:0})
        {
            cmd.CommandText=$"""
                DELETE FROM native_item_growth WHERE character_id=$c AND list=$l AND slot=$s AND template=$t
                AND upgrade=0 AND amplify_type=0 AND amplify_value=0 AND enchant=0 AND enchant_level=0
                AND forge=0 AND cargo_locked=0 AND seal_state=0 AND NOT {NativeSaveExport.ExtraGrowth}
                """;
            cmd.ExecuteNonQuery();
        }
        cmd.CommandText="""
            UPDATE native_inventory SET revision=revision+1,updated_utc=$now
            WHERE character_id=$c AND revision<9223372036854775807
            """;
        cmd.Parameters.AddWithValue("$now",DateTimeOffset.UtcNow.ToString("O"));
        if(cmd.ExecuteNonQuery()!=1)throw new LocalEntryLeaseException();
    }
}
