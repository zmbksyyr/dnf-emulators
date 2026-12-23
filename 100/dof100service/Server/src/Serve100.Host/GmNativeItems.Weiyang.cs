using Serve100.Game;

namespace Serve100.Host;

internal static partial class GmNativeItems
{
    private static object WeiyangInventory(Store s)
    {
        var rows=s.Rows("""
            SELECT list,slot,template,identity,core,origin,locked,expires,trade_consumed
            FROM native_weiyang_instance WHERE character_id=$c AND list IN (47,48) ORDER BY list,slot
            """,r=>new LocalWeiyangRow(r.GetByte(0),(ushort)r.GetInt32(1),(uint)r.GetInt64(2),r.GetString(3),
                [..(byte[])r[4]],r.GetString(5),r.GetBoolean(6),r.GetInt64(7),r.GetBoolean(8)));
        var items=new List<object>();
        foreach(var row in rows)
        {
            if(!row.Valid)throw new InvalidDataException("未央物品与存档格位不一致。");
            if(row.List==48)
            {
                var t=LocalWeiyangTicket.Find(row.Template);
                items.Add(new {listType=row.List,row.Slot,itemId=row.Template,row.Locked,
                    floor=t?.Floor,party=t?.Party,broken=t?.Broken,bound=t?.Bound,tradable=t?.Tradable,power=t?.RequiredPower});
                continue;
            }
            bool real=LocalWeiyangOdd.Real(row.Template);
            var options=Enumerable.Range(0,LocalWeiyangOdd.Rank(row.Template)).Select(i=>new {
                id=row.Core[128+i],value=real?(int)(sbyte)row.Core[132+i]:row.Core[132+i]
            }).ToArray();
            var bagRow=row.Move(real?(ushort)0:(ushort)100);
            items.Add(new {listType=row.List,row.Slot,itemId=row.Template,row.Locked,options,
                rank=options.Length,sealable=LocalWeiyangOdd.Sealable(row.Template),sealedItem=row.Core[13]!=0,
                power=!real&&LocalWeiyangOdd.Complete(bagRow.Core.ToArray())?(int?)LocalWeiyangOdd.Power(bagRow.Core.ToArray()):null});
        }
        return new {s.CharacterId,s.Revision,items,power=LocalWeiyangOdd.WornPower(rows)};
    }
}
