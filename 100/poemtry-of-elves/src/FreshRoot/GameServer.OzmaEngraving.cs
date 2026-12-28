using System;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class CharStore
{
    private const string StageKey="ozma_option_stages";
    internal static byte[]? OzmaStages(CharRow row)
    {
        var data=JsonNode.Parse(row.StateJson)?[StageKey];
        var stages=new byte[3];
        if(data==null)return stages;
        if(data is not JsonArray a || a.Count!=3)return null;
        for(int i=0;i<3;i++){
            if(a[i] is not JsonValue value || !value.TryGetValue<int>(out int n) || n is <0 or >3)return null;
            stages[i]=(byte)n;
        }
        return stages;
    }

    internal CharRow? UpgradeOzmaStage(CharRow row,int slot,long item)
    {
        if(item is <490021205 or >490021207 || OzmaStages(row) is not {} stages)return null;
        int idx=(int)(item-490021205);
        var root=JsonNode.Parse(row.StateJson)!.AsObject();
        var bag=GetInventory(row);
        if(stages[idx]>=3 || EpicLocked(root,slot) || !EpicSpend(root,bag,slot,item,1))return null;
        stages[idx]++;
        root[StageKey]=new JsonArray((int)stages[0],(int)stages[1],(int)stages[2]);
        return CommitCharacterState(row,WithInventory(root.ToJsonString(),bag));
    }
}

public sealed partial class GameServer
{
    private static bool OzmaMark(long item)=>item is >=490021205 and <=490021207;
    private async Task UseOzmaStageAsync(Stream stream,GameSession s,ushort op,ushort slot,uint instance,uint supplied)
    {
        var before=s.Selected;
        CharRow? updated=null;
        long item=0;
        await _tradeGate.WaitAsync();
        try{
            if(before!=null && GearChangeAllowed(s,before) && !EpicReplay(s,op,s.EpicSequence)){
                item=CharStore.GetInventory(before).FirstOrDefault(x=>x.Slot==slot).ItemId;
                if(OzmaMark(item) && (op==507 || supplied==item))
                    updated=_store.UpgradeOzmaStage(before,slot,item);
                if(updated!=null){ApplyTicketRow(s,updated);RememberEpic(s,op,s.EpicSequence);}
            }
        }finally{_tradeGate.Release();}
        if(updated==null){
            if(op==507)await SendTicket507FailAsync(stream,s,slot,292);
            else await SendAsync(stream,s,1,op,Packets.Fail(20),"ozma-mark-failed");
            return;
        }
        await SendAsync(stream,s,0,2070,CharStore.OzmaStages(updated)!,"ozma-stages");
        byte[] ack=op==507 ? [1,..BitConverter.GetBytes(slot),0,..BitConverter.GetBytes(292u)]
            : [1,..BitConverter.GetBytes(slot),0,..BitConverter.GetBytes(instance),..BitConverter.GetBytes((uint)item)];
        await SendAsync(stream,s,1,op,ack,"ozma-mark");
        await SendCraftChangesAsync(stream,s,before!);
    }
}
