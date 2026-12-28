using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class CharStore
{
    public (CharRow Row,int Slot) TransportEpic(CharRow row,ushort stone,ushort gear)
    {
        if(row.Level<100 || gear is <9 or >64 || stone is not (>=3 and <=8 or >=65 and <=120))return default;
        var inv=GetInventory(row);
        var root=JsonNode.Parse(row.StateJson).AsObject();
        if(EpicLocked(root,gear) || inv.Count(i=>i.Slot==gear)!=1 || inv.Any(i=>i.Slot==stone && i.Count>ushort.MaxValue))return default;
        var item=inv.Single(i=>i.Slot==gear);
        var source=inv.FirstOrDefault(i=>i.Slot==stone);
        if(!AttendanceStoneCN.Accepts(source.ItemId,item.ItemId) || RegisteredForBuff(row,gear) ||
           (source.ItemId==10325866 && GetChangeAbility(row).ContainsKey(gear)) ||
           GetCraftState(row).GetValueOrDefault(gear)?.PrivilegeLease>0)
            return default;
        // Type 15 exclusions, in addition to the existing Lv100 Epic checks.
        if(source.ItemId==AttendanceStoneCN.Refined && item.ItemId is
            100343208 or 100343209 or 100343191 or 100343192 or 100352117 or 100352118 or 100352142 or 100322076 or 100352658)return default;
        if(item.Count!=1 || !IsKnownEquipment(item.ItemId) ||
            GetCraftState(row).TryGetValue(gear,out var craft) && (craft.Item!=item.ItemId || craft.Fusion!=null || craft.Inherited || craft.NoEpicExchange) ||
            !EpicSpend(root,inv,stone,(uint)source.ItemId,1))return default;
        var snapshot=AccountCargoSnapshot(row.AccountId);
        int capacity=snapshot["Capacity"]?.GetValue<int>()??0;
        if(capacity is <=0 or >ushort.MaxValue)return default;
        var staging=AccountCargoVirtual(row with {StateJson=WithInventory(root.ToJsonString(),inv)},snapshot);
        return FinishCargoMove(row,snapshot,staging,true,gear,ushort.MaxValue,1,item.ItemId,capacity);
    }
}

public sealed partial class GameServer
{
    private bool CanOpenStone(GameSession s)=>CurrentPlayer(s) && s.Phase=="Town" &&
        !IsDuelChannel(s) && s.Selected.Level>=100 && s.Town==38 && s.Area==1;

    private byte[] EpicList(string account)
    {
        var entries=_store.EpicPieces(account);
        var packet=new List<byte>{0};
        Wire.PutU32(packet,(uint)entries.Count);
        foreach(var (id,count) in entries.OrderBy(p=>p.Key))
        {
            Wire.PutU32(packet,id);
            Wire.PutU32(packet,(uint)count);
        }
        return packet.ToArray();
    }

    private async Task SyncEpicPiecesAsync(string account)
    {
        var packet=EpicList(account);
        foreach(var p in _online.Values.Where(p=>p.Account==account && CurrentPlayer(p) && p.Stream!=null))
            await SendToSessionAsync(p,0,1140,packet,"epic-pieces");
    }

    private async Task SendEpicStateAsync(Stream stream,GameSession s)
    {
        if(s.Selected==null || s.Account!=s.Selected.AccountId)return;
        await SendAsync(stream,s,0,1140,EpicList(s.Account),"epic-login");
        if(s.Selected.Level>=55 && EpicProductionCN.Read(s.Selected,DateTimeOffset.UtcNow) is {} m)
            await SendAsync(stream,s,0,1346,EpicProductionCN.Snapshot(s.Selected,m),"epic-production");
    }

    private static bool EpicReplay(GameSession s,ushort op,ushort? sequence)
    {
        var seen=s.EpicRequests;
        while(seen.TryPeek(out var first) && s.EpicFrame-first.Frame>ushort.MaxValue)seen.Dequeue();
        return sequence.HasValue && seen.Any(x=>x.Character==s.Selected.Id && x.Op==op && x.Sequence==sequence.Value);
    }

    private static void RememberEpic(GameSession s,ushort op,ushort? sequence)
    {
        if(!sequence.HasValue)return;
        if(s.EpicRequests.Count>=128)s.EpicRequests.Dequeue();
        s.EpicRequests.Enqueue((s.Selected.Id,op,sequence.Value,s.EpicFrame));
    }

    private async Task HandleEpicAsync(Stream stream,GameSession s,ushort op,byte[] body)
    {
        var before=s.Selected;
        var seq=s.EpicSequence;
        s.EpicSequence=null;
        if(!CurrentPlayer(s) || s.Phase!="Town" || IsDuelChannel(s) || EpicReplay(s,op,seq))
        {
            await SendAsync(stream,s,1,op,Packets.Fail(20),"epic-invalid");
            return;
        }
        CharRow saved=null;
        byte[] ack=[1];
        if(op==549 && CanOpenStone(s) && body.Length==9 && body[4]==0 && BitConverter.ToUInt32(body,5)==0)
        {
            ushort stone=BitConverter.ToUInt16(body),gear=BitConverter.ToUInt16(body,2);
            var result=_store.TransportEpic(before,stone,gear);
            saved=result.Row;
            if(saved!=null)
            {
                long left=CharStore.GetInventory(saved).FirstOrDefault(i=>i.Slot==stone).Count;
                ack=[1,..body[..4],..BitConverter.GetBytes((ushort)left),..BitConverter.GetBytes((ushort)result.Slot),0];
            }
        }
        else if(op==780 && body.Length==4)
            saved=_store.MakeCatalogEpic(before,BitConverter.ToUInt32(body));
        else if(op is 1409 or 1411 or 1412 &&
            _store.EpicMachine(before,op,body,DateTimeOffset.UtcNow,Random.Shared) is {} change)
        {
            saved=change.Row;
            ack=change.Ack;
        }
        if(saved==null)
        {
            await SendAsync(stream,s,1,op,Packets.Fail(20),"epic-rejected");
            return;
        }
        RememberEpic(s,op,seq);
        ApplyTicketRow(s,saved);
        if(op==549)
        {
            // The acknowledgement references both original slots.
            await SendAsync(stream,s,1,op,ack,"epic-transport");
            await SendItemMain13Async(stream,s);
            foreach(var p in _online.Values.Where(p=>p.Account==s.Account && CurrentPlayer(p) && p.Phase=="Town"))
                await SendToSessionAsync(p,0,13,AccountCargo13(p),"epic-cargo");
            return;
        }
        await SendCraftChangesAsync(stream,s,before);
        if(op==780)await SyncEpicPiecesAsync(s.Account);
        await SendAsync(stream,s,1,op,ack,"epic-result");
        if(op==1411)
        {
            if(BitConverter.ToInt32(ack,1)==EpicProductionCN.MaxPoints)await SendEpicStateAsync(stream,s);
            if(s.AcceptedQuests.Any(q=>q is 10024 or 10026))
                await SendAsync(stream,s,0,561,Packets.ActiveQuestList(QuestCatalog.EffectiveAccepted(saved,s.AcceptedQuests),saved),"epic-quest");
        }
    }
}
