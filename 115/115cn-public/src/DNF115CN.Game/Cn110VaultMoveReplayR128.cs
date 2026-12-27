#nullable enable
using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Sessions;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

public sealed record Cn110VaultMoveOrderR128(byte FromSpace,short FromSlot,uint FromItem,byte ToSpace,short ToSlot,uint ToItem,uint Count,long Request)
{
    public static Cn110VaultMoveOrderR128? Parse(byte[] title)
    {
        if(!title.AsSpan().StartsWith("#vault move "u8)) return null;
        if(title.Length>128 || title.Any(b=>b<32 || b>126)) return new(255,-1,0,255,-1,0,0,0);
        var p=Encoding.ASCII.GetString(title).Split(' ',StringSplitOptions.RemoveEmptyEntries);
        long N(int i)=>i<p.Length && long.TryParse(p[i],NumberStyles.None,CultureInfo.InvariantCulture,out var n) ? n : -1;
        if(p.Length==10 && N(2) is >=0 and <=255 && N(3) is >=0 and <=short.MaxValue && N(4) is >=0 and <=uint.MaxValue &&
           N(5) is >=0 and <=255 && N(6) is >=0 and <=short.MaxValue && N(7) is >=0 and <=uint.MaxValue &&
           N(8) is >=0 and <=uint.MaxValue && N(9)>0)
            return new((byte)N(2),(short)N(3),(uint)N(4),(byte)N(5),(short)N(6),(uint)N(7),(uint)N(8),N(9));
        return new(255,-1,0,255,-1,0,0,0);
    }
}

public sealed partial class Cn110VaultMoveReplayR128(Cn115Storage storage)
{
    public (string Text,bool Refresh) Execute(CharacterRecord character,Cn110VaultMoveOrderR128 order)
    {
        if(order.Request<=0 || order.FromSlot<0 || order.ToSlot<0 ||
           (!Cn115Storage.IsStorage(order.FromSpace) && !Cn115Storage.IsStorage(order.ToSpace)) ||
           order.FromSpace==order.ToSpace && order.FromSlot==order.ToSlot ||
           order.FromSpace is not (0 or 2 or 12 or 49) || order.ToSpace is not (0 or 2 or 12 or 49))
            return ("用法：#vault move 源空间 源格 源物品 目标空间 目标格 目标物品 数量 请求号。数量0表示整格移动/交换。",false);
        var request=new ItemMoveCn115.Request(order.FromSpace,order.FromSlot,order.FromItem,order.Count,
            order.ToSpace,order.ToSlot,order.ToItem,0);
        byte[] response=Encoding.UTF8.GetBytes("账号仓库移动已提交。");
        StorageReceipt receipt=storage.MoveReplayR128(character,request,order.Request,response);
        return (Encoding.UTF8.GetString(receipt.Response),true);
    }

    public Task RefreshAsync(GameConnectionState connection,CharacterRecord character,CancellationToken ct) =>
        storage.SendAsync(connection,character,ct);
}

public sealed partial class Cn115Storage
{
    internal StorageReceipt MoveReplayR128(CharacterRecord character,ItemMoveCn115.Request request,long requestId,byte[] response)
    {
        string key=$"vault-r128:{character.Id}:{requestId}";
        byte[] identity=ItemMoveCn115.BuildRequest(request);
        return store.Apply(character.AccountId,character.Id,key,identity,null,snapshot =>
        {
            ItemAddress from=new(request.Bag,request.Slot),to=new(request.OtherBag,request.OtherSlot);
            InventoryItemRecord? source=snapshot.Items.SingleOrDefault(i=>i.Address==from);
            InventoryItemRecord? target=snapshot.Items.SingleOrDefault(i=>i.Address==to);
            if(source is { } s && Cn110InventorySortLocks.Locked(s.State) || target is { } t && Cn110InventorySortLocks.Locked(t.State))
                throw new InvalidDataException("Unlock the source and destination before a replayable vault transfer");
            return MovePlan(character,snapshot,request,response);
        });
    }
}
