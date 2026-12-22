using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class CharStore
{
    internal CharRow? PayVideoCall(CharRow row, int fee) =>
        fee > 0 && GetGold(row) >= fee ? CommitCharacterState(row, WithGold(row.StateJson,GetGold(row)-fee)) : null;

    internal CharRow? DiscardAvatarRows(CharRow row,
        IReadOnlyList<(uint Reason,int Slot,long TemplateId,long Count)> requests)
    {
        if (requests.Count is <1 or >100 || requests.Select(x=>x.Slot).Distinct().Count()!=requests.Count) return null;
        var root=JsonNode.Parse(row.StateJson)!.AsObject();
        if (root["avatar_inventory"] is not JsonArray bag) return null;
        var items=GetAvatarInventory(row);
        if (bag.Count!=items.Count || items.Select(x=>x.Slot).Distinct().Count()!=items.Count) return null;
        var remove=new List<JsonNode>();
        foreach(var r in requests)
        {
            var a=items.FirstOrDefault(x=>x.Slot==r.Slot);
            if (r.Slot is <0 or >65535 || r.Count!=1 || a.Count!=1 || a.ItemId!=r.TemplateId ||
                !UniqueAvatars.Parts.ContainsKey(a.ItemId)) return null;
            if (root["avatar_looks"] is JsonObject looks &&
                looks.Any(pair=>pair.Value is JsonArray {Count:5} v &&
                    v[2]!.GetValue<long>()==a.ItemId && v[3]!.GetValue<int>()==a.Period &&
                    v[4]!.GetValue<long>()==a.PurchasedAt)) return null;
            var raw=bag.FirstOrDefault(x=>x is JsonArray {Count:6} y && y[0]!.GetValue<int>()==r.Slot);
            if (raw==null) return null;
            remove.Add(raw);
        }
        foreach(var item in remove) bag.Remove(item);
        if(root["avatar_dyes"] is JsonObject dyes)
            foreach(var request in requests)dyes.Remove(request.Slot.ToString());
        return CommitCharacterState(row,root.ToJsonString());
    }
}

public sealed partial class GameServer
{
    private async Task HandleImageCommunicationAsync(Stream stream,GameSession s,byte[] body)
    {
        // etc/imagecommunication.etc. The client retains the selected NPC.
        const int fee=10000;
        ushort quest=0;
        if (body.Length==0 && CurrentPlayer(s) && s.Phase=="Town" && s.Town==14)
            foreach (ushort id in new ushort[]{3734,3741})
                if (NpcQuests.Eligible(s.Selected!,id)) {quest=id;break;}
        if (quest==0) {
            await SendAsync(stream,s,1,467,Packets.Fail(7),"video-unavailable467");
            return;
        }
        var row=s.Selected!;
        long now=Environment.TickCount64;
        bool repeat=s.VideoCall.Character==row.Id && s.VideoCall.Quest==quest && now<s.VideoCall.Until;
        if (!repeat)
        {
            var paid=_store.PayVideoCall(row,fee);
            if (paid==null) {
                await SendAsync(stream,s,1,467,Packets.Fail(19),"video-unpaid467");
                return;
            }
            ApplyTicketRow(s,paid);
            s.VideoCall=(paid.Id,quest,now+20000);
        }
        uint balance=(uint)CharStore.GetGold(s.Selected!);
        var ack=new List<byte>{1};
        Wire.PutU32(ack,repeat?0u:(uint)fee);
        Wire.PutU32(ack,balance);
        await SendAsync(stream,s,1,467,ack.ToArray(),"video-connect467");
        _log.Write($"DIAG video-connect id={row.Id} quest={quest} repeat={repeat}");
    }
}
