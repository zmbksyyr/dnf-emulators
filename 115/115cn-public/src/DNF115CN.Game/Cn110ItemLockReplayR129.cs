#nullable enable
using System;
using System.Buffers.Binary;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Sessions;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

public sealed record Cn110ItemLockOrderR129(bool Enabled,byte Space,short Slot,uint Item,long Request)
{
    public static Cn110ItemLockOrderR129? Parse(byte[] title)
    {
        if(!title.AsSpan().StartsWith("#itemlock "u8)) return null;
        if(title.Length>96 || title.Any(b=>b<32 || b>126)) return new(false,255,-1,0,0);
        var p=Encoding.ASCII.GetString(title).Split(' ',StringSplitOptions.RemoveEmptyEntries);
        long N(int i)=>i<p.Length && long.TryParse(p[i],NumberStyles.None,CultureInfo.InvariantCulture,out var n) ? n : -1;
        if(p.Length==6 && p[1] is "on" or "off" && N(2) is >=0 and <=255 && N(3) is >=0 and <=short.MaxValue && N(4) is >0 and <=uint.MaxValue && N(5)>0)
            return new(p[1]=="on",(byte)N(2),(short)N(3),(uint)N(4),N(5));
        return new(false,255,-1,0,0);
    }
}

public sealed partial class Cn110ItemLockReplayR129(Cn115Storage storage)
{
    public (string Text,bool Refresh) Execute(CharacterRecord character,Cn110ItemLockOrderR129 order)
    {
        if(order.Request<=0 || order.Slot<0 || order.Item==0 || order.Space is not (0 or 1 or 2 or 7 or 12 or 47 or 48 or 49))
            return ("用法：#itemlock on或off 空间 格子 物品号 请求号。",false);
        var receipt=storage.SetSortLockReplayR129(character,new(order.Space,order.Slot),order.Item,order.Enabled,order.Request);
        return (Encoding.UTF8.GetString(receipt.Response),true);
    }
    public Task RefreshAsync(GameConnectionState c,CharacterRecord character,byte space,CancellationToken ct) =>
        Cn115Storage.IsStorage(space) ? storage.SendAsync(c,character,ct) : Task.CompletedTask;
}

public sealed partial class Cn115Storage
{
    internal StorageReceipt SetSortLockReplayR129(CharacterRecord character,ItemAddress address,uint expectedItem,bool enabled,long requestId)
    {
        byte[] identity=new byte[9]; identity[0]=(byte)(enabled?1:0); identity[1]=address.Space;
        BinaryPrimitives.WriteInt16LittleEndian(identity.AsSpan(2),address.Slot);
        BinaryPrimitives.WriteUInt32LittleEndian(identity.AsSpan(4),expectedItem); identity[8]=1;
        string key=$"itemlock-r129:{character.Id}:{requestId}";
        return store.Apply(character.AccountId,character.Id,key,identity,null,snapshot=>
        {
            if(enabled && Cn110InventorySortLocks.Worn(address)) throw new InvalidDataException("Worn items cannot use a sort lock");
            var item=snapshot.Items.SingleOrDefault(i=>i.Address==address && i.Item==expectedItem)
                ?? throw new InvalidDataException("Lock target identity changed");
            byte[] updated=Cn110InventorySortLocks.Set(item.State,enabled);
            StorageItemChange[] changes=item.State.AsSpan().SequenceEqual(updated) ? [] : [new(item.Instance,item with { State=updated })];
            string text=enabled ? "物品蓝锁已提交。" : "物品蓝锁解除已提交。";
            return new StoragePlan(changes,[],Encoding.UTF8.GetBytes(text));
        });
    }
}
