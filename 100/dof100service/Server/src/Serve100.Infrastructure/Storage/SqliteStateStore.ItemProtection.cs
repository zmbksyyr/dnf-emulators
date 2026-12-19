using System.Collections.Immutable;
using Microsoft.Data.Sqlite;
using Serve100.Game;

namespace Serve100.Infrastructure.Storage;

public sealed partial class SqliteStateStore
{
    // Native instance strings are not local GUIDs. Match the actual native
    // row, owner and template, then verify the local data and durability too.
    // The native writer alone controls unlock_at and state transitions.
    private static void ReadNativeProtection(SqliteConnection db,SqliteTransaction tx,ushort character,
        ImmutableArray<LocalWeaponAsset>.Builder weapons,ImmutableArray<LocalItemAsset>.Builder items)
    {
        var sql=new NativeSaveExport.Database(db,tx);
        var locks=sql.Read("""
            SELECT p.list,p.slot,p.template,i.data,i.durability,p.state,p.sort_lock
            FROM s9a1_roster r JOIN native_item_protection p ON p.character_id=r.native_id
            JOIN native_item i USING(character_id,list,slot,template)
            WHERE r.local_id=@p0 AND p.list IN (0,2,3,7,38)
              AND (p.state<>0 OR p.sort_lock<>0)
            """,r=>(List:r.GetInt32(0),Slot:r.GetInt32(1),Template:r.GetInt64(2),Data:r.GetInt64(3),
                Durability:r.GetInt32(4),Protect:r.GetInt32(5)!=0,Sort:r.GetInt32(6)!=0),character)
            .ToDictionary(p=>(p.List,p.Slot));
        if(locks.Count==0)return;
        LocalItemAttributes? Overlay(LocalItemAsset row)
        {
            if(!locks.TryGetValue((row.Location,row.Slot),out var p)||p.Template!=row.Template.TemplateId
                ||p.Data!=(row.Template.Kind==LocalItemKind.Stackable?row.Count:row.Attributes.QualitySeed)
                ||p.Durability!=row.Attributes.Durability)return null;
            var a=row.Attributes;
            return a with {Locked=a.Locked||p.Protect,NativeLockOverlay=!a.Locked&&p.Protect,NativeSortLocked=p.Sort};
        }
        for(int i=0;i<weapons.Count;i++)
            if(Overlay(LocalItemRules.FromWeapon(weapons[i])) is {} weapon)
                weapons[i]=weapons[i] with {Attributes=weapon};
        for(int i=0;i<items.Count;i++)
            if(Overlay(items[i]) is {} item)items[i]=items[i] with {Attributes=item};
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
