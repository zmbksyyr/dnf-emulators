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
}
