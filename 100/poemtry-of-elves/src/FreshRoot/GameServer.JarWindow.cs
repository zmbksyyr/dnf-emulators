using System;
using System.IO;
using System.Threading.Tasks;
namespace FreshRoot;

public sealed partial class CharStore
{
    internal CharRow OpenJarWindow(CharRow row,ushort slot,int count,out byte[] reply)
    {
        reply=new byte[176];
        if(count is not (1 or 10) || !AllowedBagPosition(row,DanjinJarCatalog.Jar,slot))return null;
        var root=PrepareBagRemoval(row,[(0u,slot,DanjinJarCatalog.Jar,count)],out var bag);
        if(root==null)return null;
        reply[0]=1;
        reply[1]=(byte)(count==1?0:1);
        for(int i=0;i<count;i++)
        {
            var prize=DanjinJarCatalog.Roll(Random.Shared);
            if(!PlaceInBag(row,bag,prize.Item,checked((int)prize.Count),out _))return null;
            int at=6+17*i;
            reply[at]=prize.Grade switch {"ss"=>4,"s"=>3,"a"=>2,_=>1};
            BitConverter.GetBytes(checked((uint)prize.Item)).CopyTo(reply,at+5);
            BitConverter.GetBytes(checked((uint)prize.Count)).CopyTo(reply,at+13);
        }
        var state=WriteReceivedItems(row,root.ToJsonString(),bag);
        return state==null?null:CommitCharacterState(row,state);
    }
}

public sealed partial class GameServer
{
    private async Task JarWindowAsync(Stream stream,GameSession s,byte[] body)
    {
        if(body.Length!=20 || body[13]>1 || BitConverter.ToUInt32(body,16)!=DanjinJarCatalog.Jar ||
            !Activities.Active(2636) || !StandardEquipmentTown(s) || EpicReplay(s,1956,s.EpicSequence) ||
            s.Selected is not {} row || _store.OpenJarWindow(row,BitConverter.ToUInt16(body,14),
                body[13]==0?1:10,out var reply) is not {} saved)
        {
            await SendAsync(stream,s,1,1956,Packets.Fail(20),"jar-denied");
            return;
        }
        RememberEpic(s,1956,s.EpicSequence);
        ApplyTicketRow(s,saved);
        await SendAsync(stream,s,1,1956,reply,"jar1956");
        await SendCraftChangesAsync(stream,s,row);
    }
}
