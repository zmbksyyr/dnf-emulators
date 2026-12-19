using System.Collections.Immutable;
using Microsoft.Data.Sqlite;
using Serve100.Game;

namespace Serve100.Infrastructure.Storage;

public sealed partial class SqliteStateStore
{
    // Server-authored protection follows the local item UID, not its current
    // slot: ordinary moves and sorting rewrite the row's list/slot while
    // retaining the same instance lock. Legacy imported native rows keep their
    // non-GUID instance strings, so reading them uses the former slot/core
    // identity fallback.
    private static void ReadNativeProtection(SqliteConnection db,SqliteTransaction tx,ushort character,
        ImmutableArray<LocalWeaponAsset>.Builder weapons,ImmutableArray<LocalItemAsset>.Builder items)
    {
        var sql=new NativeSaveExport.Database(db,tx);
        var locks=sql.Read("""
            SELECT p.list,p.slot,p.template,p.instance,i.data,i.durability,p.state,p.sort_lock
            FROM s9a1_roster r JOIN native_item_protection p ON p.character_id=r.native_id
            LEFT JOIN native_item i ON i.character_id=p.character_id AND i.list=p.list AND i.slot=p.slot AND i.template=p.template
            WHERE r.local_id=@p0 AND (p.state<>0 OR p.sort_lock<>0)
            """,r=>(List:r.GetInt32(0),Slot:r.GetInt32(1),Template:r.GetInt64(2),Instance:r.GetString(3),
                Data:r.IsDBNull(4)?(long?)null:r.GetInt64(4),Durability:r.IsDBNull(5)?(int?)null:r.GetInt32(5),
                Protect:r.GetInt32(6)!=0,Sort:r.GetInt32(7)!=0),character);
        var byInstance=locks
            .GroupBy(p=>p.Instance,StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group=>group.Key,group=>group.First(),StringComparer.OrdinalIgnoreCase);
        var legacy=locks.Where(p=>p.Data is not null&&p.Durability is not null)
            .GroupBy(p=>(p.List,p.Slot,p.Template,p.Data!.Value,p.Durability!.Value))
            .ToDictionary(group=>group.Key,group=>group.First());
        if(locks.Count==0)return;
        LocalItemAttributes? Overlay(LocalItemAsset row)
        {
            var data=row.Template.Kind==LocalItemKind.Stackable?row.Count:row.Attributes.QualitySeed;
            if(!byInstance.TryGetValue(row.InstanceId.ToString("N"),out var p)
                &&!legacy.TryGetValue((row.Location,row.Slot,(long)row.Template.TemplateId,data,row.Attributes.Durability),out p))return null;
            if(p.Template!=row.Template.TemplateId)return null;
            var a=row.Attributes;
            return a with {Locked=a.Locked||p.Protect,NativeLockOverlay=!a.Locked&&p.Protect,NativeSortLocked=p.Sort};
        }
        for(int i=0;i<weapons.Count;i++)
            if(Overlay(LocalItemRules.FromWeapon(weapons[i])) is {} weapon)
                weapons[i]=weapons[i] with {Attributes=weapon};
        for(int i=0;i<items.Count;i++)
            if(Overlay(items[i]) is {} item)items[i]=items[i] with {Attributes=item};
    }

    // native_item_protection is keyed by slot in the native schema, so every
    // committed position change (sort, swap, wear or unequip) moves the owning
    // UID's row to its new list/slot in the same transaction. Inactive zero rows
    // are removed, and rows that no longer have a local item are left untouched.
    private static void RelocateNativeProtection(SqliteConnection db,SqliteTransaction tx,LocalAssetsSnapshot after)
    {
        if(db is not NativeStorageSql.PlayersConnection)return;
        var positions=LocalItemRules.All(after).ToDictionary(row=>row.InstanceId.ToString("N"),
            row=>(Location:row.Location,Slot:row.Slot),StringComparer.OrdinalIgnoreCase);
        var sql=new NativeSaveExport.Database(db,tx);
        if(sql.Value("SELECT native_id FROM s9a1_roster WHERE local_id=@p0",after.CharacterId) is not long native)return;
        var rows=sql.Read("""
            SELECT list,slot,template,instance,state,unlock_at,sort_lock
            FROM native_item_protection WHERE character_id=@p0
            """,r=>(List:(byte)r.GetInt32(0),Slot:(ushort)r.GetInt32(1),Template:(uint)r.GetInt64(2),Instance:r.GetString(3),
                State:r.GetInt32(4),UnlockAt:r.GetInt64(5),SortLock:r.GetInt32(6)),native);
        var remove=new List<(byte List,ushort Slot,string Instance)>();
        var insert=new List<(byte List,ushort Slot,uint Template,string Instance,int State,long UnlockAt,int SortLock)>();
        foreach(var row in rows)
        {
            if(!positions.TryGetValue(row.Instance,out var position))continue;
            bool inactive=row.State==0&&row.SortLock==0;
            bool moved=row.List!=position.Location||row.Slot!=position.Slot;
            if(!inactive&&!moved)continue;
            remove.Add((row.List,row.Slot,row.Instance));
            if(!inactive)insert.Add((position.Location,position.Slot,row.Template,row.Instance,row.State,row.UnlockAt,row.SortLock));
        }
        foreach(var row in remove)
            sql.Execute("DELETE FROM native_item_protection WHERE character_id=@p0 AND list=@p1 AND slot=@p2 AND instance=@p3",
                native,row.List,row.Slot,row.Instance);
        foreach(var row in insert.DistinctBy(row=>row.Instance,StringComparer.OrdinalIgnoreCase))
            sql.Execute("""
                INSERT INTO native_item_protection(character_id,list,slot,template,instance,state,unlock_at,sort_lock)
                VALUES(@p0,@p1,@p2,@p3,@p4,@p5,@p6,@p7)
                """,native,row.List,row.Slot,(long)row.Template,row.Instance,row.State,row.UnlockAt,row.SortLock);
    }

    // Caller already owns the asset prepared transaction and has revalidated the
    // target against the freshly read local and native snapshots. Only the two
    // observed set transitions are written; existing unlock countdown or another
    // item's protection row is never overwritten.
    private static void SaveItemProtection(SqliteConnection db,SqliteTransaction tx,LocalAccountSnapshot current,
        LocalAssetsSnapshot actual,LocalItemProtectionTarget target)
    {
        if(db is not NativeStorageSql.PlayersConnection)
            throw new NotSupportedException("Native item protection requires players.sqlite3");
        var row=LocalItemRules.All(actual).SingleOrDefault(item=>item.InstanceId==target.InstanceId);
        if(row is null||row.Location!=target.List||row.Slot!=target.Slot||row.Template.TemplateId!=target.TemplateId)
            throw new InvalidDataException("Item protection target changed before its native write");
        var sql=new NativeSaveExport.Database(db,tx);
        long character=(long?)sql.Value("SELECT native_id FROM s9a1_roster WHERE local_id=@p0",current.Selected!.Id)
            ??throw new LocalEntryLeaseException();
        var native=sql.Read("""
            SELECT template,data,durability FROM native_item
            WHERE character_id=@p0 AND list=@p1 AND slot=@p2
            """,r=>(Template:r.GetInt64(0),Data:r.GetInt64(1),Durability:r.GetInt32(2)),character,target.List,target.Slot);
        long data=row.Template.Kind==LocalItemKind.Stackable?row.Count:row.Attributes.QualitySeed;
        if(native.Count!=1||native[0].Template!=target.TemplateId||native[0].Data!=data
            ||native[0].Durability!=row.Attributes.Durability)
            throw new InvalidDataException("Native item does not match the authorized protection target");
        string instance=target.InstanceId.ToString("N");
        var existing=sql.Read("""
            SELECT template,instance,state,unlock_at,sort_lock FROM native_item_protection
            WHERE character_id=@p0 AND list=@p1 AND slot=@p2
            """,r=>(Template:r.GetInt64(0),Instance:r.GetString(1),State:r.GetInt32(2),
                UnlockAt:r.GetInt64(3),SortLock:r.GetInt32(4)),character,target.List,target.Slot);
        if(existing.Count==0)
        {
            if(target.Unlock)throw new InvalidDataException("Native equipment lock row is missing");
            int state=target.Kind==LocalItemProtectionKind.EquipmentLock?1:0;
            int sort=target.Kind==LocalItemProtectionKind.PositionLock?1:0;
            sql.Execute("""
                INSERT INTO native_item_protection(character_id,list,slot,template,instance,state,unlock_at,sort_lock)
                VALUES(@p0,@p1,@p2,@p3,@p4,@p5,0,@p6)
                """,character,target.List,target.Slot,(long)target.TemplateId,instance,state,sort);
            return;
        }
        var protection=existing.Single();
        if(protection.Template!=target.TemplateId||protection.Instance!=instance)
            throw new InvalidDataException("Existing native protection row belongs to a different item");
        if(target.Unlock)
        {
            if(protection.State==0)throw new InvalidDataException("Native equipment lock state is already clear");
            sql.Execute("""
                UPDATE native_item_protection SET state=0,unlock_at=0
                WHERE character_id=@p0 AND list=@p1 AND slot=@p2 AND instance=@p3 AND state<>0
                """,character,target.List,target.Slot,instance);
            return;
        }
        if(protection.UnlockAt!=0||protection.State is not (0 or 1))
            throw new InvalidDataException("Pending native unlock state is not supported by B17");
        if(target.Kind==LocalItemProtectionKind.EquipmentLock)
        {
            if(protection.State!=0)throw new InvalidDataException("Native equipment lock state is not clear");
            sql.Execute("""
                UPDATE native_item_protection SET state=1
                WHERE character_id=@p0 AND list=@p1 AND slot=@p2 AND state=0 AND unlock_at=0
                """,character,target.List,target.Slot);
        }
        else
        {
            if(protection.SortLock!=0)throw new InvalidDataException("Native sort lock state is not clear");
            sql.Execute("""
                UPDATE native_item_protection SET sort_lock=1
                WHERE character_id=@p0 AND list=@p1 AND slot=@p2 AND sort_lock=0 AND unlock_at=0
                """,character,target.List,target.Slot);
        }
    }
}
