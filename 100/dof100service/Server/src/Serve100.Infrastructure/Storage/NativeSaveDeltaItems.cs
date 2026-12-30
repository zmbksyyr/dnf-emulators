using Serve100.Game;

namespace Serve100.Infrastructure.Storage;

public static partial class NativeSaveExport
{
    // Compile the equipment projection before any player can hold the writer
    // turn. This prepares method bodies only, without executing a save.
    internal static void PrepareInventoryWrites()
    {
        System.Runtime.CompilerServices.RuntimeHelpers.RunClassConstructor(typeof(InventoryWrites).TypeHandle);
    }
    private static class InventoryWrites
    {
        static InventoryWrites()
        {
            System.Runtime.CompilerServices.RuntimeHelpers.PrepareDelegate(
                (Func<Database,Database,string,bool,string?,List<Change>>)ReadChanges);
            System.Runtime.CompilerServices.RuntimeHelpers.PrepareDelegate(
                (Action<Database,Account,long,Dictionary<long,long>,List<Change>>)ApplyItems);
            System.Runtime.CompilerServices.RuntimeHelpers.PrepareDelegate(
                (Action<Database,Account,long,Dictionary<long,long>,IEnumerable<Item>,List<string>,bool>)WriteItemRows);
            System.Runtime.CompilerServices.RuntimeHelpers.PrepareDelegate(
                (Func<Microsoft.Data.Sqlite.SqliteDataReader,Item>)ReadItem);
        }
    }
    private sealed record Change(Item? Before,Item? After,bool EquipmentUpgrade);
    private static readonly string[] ItemRelated=["native_item_growth","native_item_origin","native_item_protection","native_talisman_instance"];
    internal const string ExtraGrowth="""
        (sockets IS NOT NULL OR custom_ability_grades<>0 OR magic_seal IS NOT NULL OR clear_avatar<>0
        OR equipment_sockets IS NOT NULL OR guild_medal_gems IS NOT NULL OR avatar_color<>0
        OR change_ability<>0 OR pending_change_ability<>0 OR amalgamation<>0 OR random_title_enchant<>0
        OR chronicle_enchant IS NOT NULL OR reinforcement_failures<>0)
        """;

    private static List<Change> ReadChanges(Database local,Database native,string key,bool seed,string? upgradedEquipment)
    {
        var old=seed?new Dictionary<string,Item>():native.Read(
            $"SELECT {ItemColumns} FROM temp.s9a1_before_items WHERE acct=@p0",
            r=>(Uid:r.GetString(11),Value:ReadItem(r)),key).ToDictionary(r=>r.Uid,r=>r.Value);
        string selection=seed?"":" AND a.instance_id IN (SELECT uid FROM temp.s9a1_before_items)";
        var query=string.Join(" UNION ALL ",AssetTables.Select(table=>
            $"SELECT {ItemProjection(table,"a")} FROM {table} a WHERE a.account=@p0{selection}"));
        var current=local.Read(query,r=>(Uid:r.GetString(11),Value:ReadItem(r)),key).ToDictionary(r=>r.Uid,r=>r.Value);
        var result=new List<Change>();
        foreach(string uid in old.Keys.Union(current.Keys))
        {
            var before=old.GetValueOrDefault(uid);
            var after=current.GetValueOrDefault(uid);
            // Fate collection is owned entirely by the local extension, not an ordinary inventory.
            if(before?.List==44)before=null;
            if(after?.List==44)after=null;
            if(before!=after)result.Add(new(before,after,uid==upgradedEquipment));
        }
        return result;
    }

    private static bool Material(Item row)=>row.Owner==null&&row.List==0&&row.Slot is >=363 and <=374;
    private static bool Ordinary(Item row)=>row.Owner!=null&&row.List is 0 or 2 or 3 or 7 or 38;
    private static bool SameSlot(Item a,Item b)=>a.Owner==b.Owner&&a.List==b.List&&a.Slot==b.Slot;
    private static string MaterialTable(Item item)=>item.Slot<=368?"native_crystal_warehouse":"native_soul_warehouse";
    private static int Scope(Item item)=>item.List switch {12=>1,45=>2,_=>0};

    private static void ApplyItems(Database db,Account account,long owner,Dictionary<long,long> ids,List<Change> changes)
    {
        if(changes.Count==0)return;
        long Holder(Item item)=>item.Owner is {} id?ids[id]:owner;
        var moves=new List<(long From,int Temp,Item After)>();
        var vaultState=new Dictionary<int,string>();
        var writes=new List<Item>();
        foreach(var (before,after,equipmentUpgrade) in changes)
        {
            if(after is not null&&!Material(after))writes.Add(after);
            if(before is null)continue;
            long holder=Holder(before);
            CheckSlot(db,holder,before,occupied:true);
            bool same=after!=null&&SameSlot(before,after)&&before.Template==after.Template;
            if(same&&before.Attributes.ChangeAbility!=0&&after!.Attributes.ChangeAbility==0)
                db.Execute("""
                    UPDATE native_item_growth SET change_ability=0
                    WHERE character_id=@p0 AND list=@p1 AND slot=@p2 AND template=@p3
                    """,holder,before.List,before.Slot,before.Template);
            if(same&&before.Attributes.RandomTitleEnchant!=0&&after!.Attributes.RandomTitleEnchant==0)
                db.Execute("""
                    UPDATE native_item_growth SET random_title_enchant=0
                    WHERE character_id=@p0 AND list=@p1 AND slot=@p2 AND template=@p3
                    """,holder,before.List,before.Slot,before.Template);
            if(same&&before.Attributes.Amalgamation!=0&&after!.Attributes.Amalgamation==0)
                db.Execute("""
                    UPDATE native_item_growth SET amalgamation=0,custom_ability_grades=0
                    WHERE character_id=@p0 AND list=@p1 AND slot=@p2 AND template=@p3
                    """,holder,before.List,before.Slot,before.Template);
            if(Material(before))
            {
                if(!same)db.Execute($"DELETE FROM {MaterialTable(before)} WHERE account_id=@p0 AND slot=@p1",owner,before.Slot);
                continue;
            }
            if(!same||before.Attributes.ExpiresAt!=after!.Attributes.ExpiresAt)
                db.Execute("DELETE FROM native_item_daily WHERE scope=@p0 AND holder=@p1 AND list=@p2 AND slot=@p3",
                    Scope(before),holder,before.List,before.Slot);
            if(same)continue;
            if(before.List==45)
                db.Execute("DELETE FROM native_account_common_item WHERE account_id=@p0 AND slot=@p1",owner,before.Slot);
            else if(before.List==12)
            {
                var state=db.Value("SELECT instance_state FROM native_account_vault_item WHERE account_id=@p0 AND slot=@p1",
                    owner,before.Slot) as string;
                if(!string.IsNullOrEmpty(state)&&after is not null)
                {
                    if(after.List!=12||before.Template!=after.Template)
                        throw new InvalidDataException("含原版独有实例信息的金库物品不能跨容器转移。");
                    vaultState.Add(after.Slot,state);
                }
                db.Execute("DELETE FROM native_account_vault_item WHERE account_id=@p0 AND slot=@p1",owner,before.Slot);
            }
            else if(Ordinary(before))
            {
                // C25 在当前写事务内已重算供体 UID、目标和保留属性。grade enchant 会清除强化与增幅。
                if(after!=null&&Ordinary(after)&&(before.Template==after.Template||
                    SameSlot(before,after)&&after.Attributes.ChangeAbility!=0||
                    equipmentUpgrade&&before.List==0&&SameSlot(before,after)&&!before.Stackable&&!after.Stackable
                        &&before.Data==after.Data))
                {
                    // Keep all unknown native columns and dependent rows attached to their UID during swaps.
                    int stage=moves.Count;
                    Relocate(db,holder,before.List,before.Slot,holder,255,stage,before.Template);
                    // 光影升级/遴选转甲只换模板，原有融合、孔位、封装等记录继续跟随同一实例。
                    if(before.Template!=after.Template)ChangeItemTemplate(db,holder,255,stage,after.Template);
                    moves.Add((holder,stage,after));
                }
                else RemoveOrdinary(db,holder,before,after!=null);
            }
            else throw new InvalidDataException("成品存档不支持该物品容器。");
        }
        foreach(var (before,after,_) in changes)
        {
            if(after==null)continue;
            if(before==null||!SameSlot(before,after)||before.Template!=after.Template)
                CheckSlot(db,Holder(after),after,occupied:false);
            if(Material(after))
            {
                if(!LocalSharedMaterialRules.TrySlot(after.Template,out var slot)||slot!=after.Slot||after.Data>int.MaxValue)
                    throw new InvalidDataException("共享材料的槽位或数量无法写入成品存档。");
                db.Execute($"""
                    INSERT INTO {MaterialTable(after)}(account_id,slot,amount) VALUES(@p0,@p1,@p2)
                    ON CONFLICT(account_id,slot) DO UPDATE SET amount=excluded.amount
                    """,owner,after.Slot,after.Data);
            }
        }
        foreach(var move in moves)
            Relocate(db,move.From,255,move.Temp,Holder(move.After),move.After.List,move.After.Slot,move.After.Template);
        var warnings=new List<string>();
        WriteItemRows(db,account,owner,ids,writes,warnings,live:true);
        if(warnings.Count!=0)throw new InvalidDataException(warnings[0]);
        foreach(var (slot,state) in vaultState)
            db.Execute("UPDATE native_account_vault_item SET instance_state=@p2 WHERE account_id=@p0 AND slot=@p1",owner,slot,state);
        foreach(var row in writes.Where(Ordinary))
        {
            var a=row.Attributes;
            if(a.Locked||a.Binding!=0||a.Reinforcement!=0||a.AmplificationType!=0||a.AmplificationValue!=0
                ||a.Enchantment!=0||a.EnchantUpgradeCount!=0||a.Forge!=0)continue;
            // Plain items cannot have all-zero native growth records. Keep independent native options.
            db.Execute($"""
                DELETE FROM native_item_growth WHERE character_id=@p0 AND list=@p1 AND slot=@p2 AND NOT {ExtraGrowth};
                UPDATE native_item_growth SET upgrade=0,amplify_type=0,amplify_value=0,enchant=0,enchant_level=0,
                    forge=0,cargo_locked=0,seal_state=0 WHERE character_id=@p0 AND list=@p1 AND slot=@p2;
                """,Holder(row),row.List,row.Slot);
        }
    }

    private static void CheckSlot(Database db,long holder,Item row,bool occupied)
    {
        string query=Material(row)?$"SELECT {row.Template},amount FROM {MaterialTable(row)} WHERE account_id=@p0 AND slot=@p1"
            :row.List switch
            {
                12=>"SELECT template,data FROM native_account_vault_item WHERE account_id=@p0 AND slot=@p1",
                45=>"SELECT template,amount FROM native_account_common_item WHERE account_id=@p0 AND slot=@p1",
                _ when Ordinary(row)=>"SELECT template,data FROM native_item WHERE character_id=@p0 AND slot=@p1 AND list=@p2",
                _=>throw new InvalidDataException("成品存档不支持该物品位置。")
            };
        object?[] values=Ordinary(row) ? [holder,row.Slot,row.List] : [holder,row.Slot];
        var existing=db.Read(query,r=>(Template:r.GetInt64(0),Data:r.GetInt64(1)),values);
        if(occupied?(existing.Count!=1||existing[0].Template!=row.Template||existing[0].Data!=row.Data):existing.Count!=0)
            throw new InvalidDataException("成品存档物品和本服记录不一致，拒绝覆盖或重复发放。");
    }

    private static void Relocate(Database db,long holder,int fromList,int fromSlot,long target,int toList,int toSlot,uint template)
    {
        foreach(string table in ItemRelated.Prepend("native_item"))
            db.Execute($"""
                UPDATE {table} SET character_id=@p3,list=@p4,slot=@p5
                WHERE character_id=@p0 AND list=@p1 AND slot=@p2 AND template=@p6
                """,holder,fromList,fromSlot,target,toList,toSlot,template);
    }

    internal static void RelocateItem(Database db,long owner,int fromList,int fromSlot,int toList,int toSlot,uint template)
        =>Relocate(db,owner,fromList,fromSlot,owner,toList,toSlot,template);
    internal static void RemoveItem(Database db,long owner,int list,int slot)
    {
        foreach(string table in ItemRelated.Append("native_item"))
            db.Execute($"DELETE FROM {table} WHERE character_id=@p0 AND list=@p1 AND slot=@p2",owner,list,slot);
    }
    internal static void ChangeItemTemplate(Database db,long owner,int list,int slot,uint template)
    {
        foreach(string table in ItemRelated.Append("native_item"))
            db.Execute($"UPDATE {table} SET template=@p3 WHERE character_id=@p0 AND list=@p1 AND slot=@p2",owner,list,slot,template);
    }

    private static void RemoveOrdinary(Database db,long holder,Item row,bool transferring)
    {
        foreach(string table in ItemRelated)
        {
            string selector=$"FROM {table} WHERE character_id=@p0 AND list=@p1 AND slot=@p2 AND template=@p3";
            string extras=table=="native_item_growth"?" AND "+ExtraGrowth:"";
            if(transferring&&db.Value("SELECT 1 "+selector+extras,holder,row.List,row.Slot,row.Template)!=null)
                throw new InvalidDataException("原版物品含无法跨容器保留的独有附加信息。");
            db.Execute("DELETE "+selector,holder,row.List,row.Slot,row.Template);
        }
        db.Execute("DELETE FROM native_item WHERE character_id=@p0 AND list=@p1 AND slot=@p2",holder,row.List,row.Slot);
    }
}
