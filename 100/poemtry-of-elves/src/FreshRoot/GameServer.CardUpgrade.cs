using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class CharStore
{
    private static (int rarity,int maximum)? ReadUpgradeCard(long id)
    {
        if(id<=0 || id>uint.MaxValue || !PvfResources.TryReadByListId("list/stackable.lst",(uint)id,out _,out var text)
            || PvfParse.Token(text,"stackable type")!="[material expert job]" || PvfParse.Int(text,"sub type",-1)!=1
            || !PvfParse.Tokens(PvfParse.Section(text,"item category")).Contains("monster card"))return null;
        var indices=Regex.Matches(PvfParse.Section(text,"enchant table"),@"\[enchant index\]\s*(\d+)");
        if(indices.Count is <1 or >256)return null;
        for(int i=0;i<indices.Count;i++)if(!int.TryParse(indices[i].Groups[1].Value,out int rank)||rank!=i)return null;
        return (PvfParse.Int(text,"rarity",-1),indices.Count-1);
    }

    internal CharRow? UpgradeMonsterCard(CharRow before,byte[] request,out byte[] reply)
    {
        reply=Packets.Fail(20);
        if(request.Length<7 || request[0]!=0 || request[3] is <1 or >4 || request.Length!=4+3*request[3])return null;
        int main=BitConverter.ToUInt16(request,1);
        var counts=new Dictionary<int,int>{{main,0}};
        for(int offset=4;offset<request.Length;offset+=3){
            if(request[offset]!=0)return null;
            int slot=BitConverter.ToUInt16(request,offset+1);
            counts[slot]=counts.GetValueOrDefault(slot)+1;
        }
        var root=JsonNode.Parse(before.StateJson)!.AsObject();
        var bag=GetInventory(before);
        var meta=GetCraftState(before);
        int rarity=-1;
        long target=0;
        byte stage=0;
        foreach(var (slot,amount) in counts){
            if(slot is <233 or >288 || EpicLocked(root,slot) || bag.Count(i=>i.Slot==slot)!=1)return null;
            var record=bag.Single(i=>i.Slot==slot);
            if(record.Count<amount+(slot==main?1:0) || ReadUpgradeCard(record.ItemId) is not {} card)return null;
            var saved=meta.GetValueOrDefault(slot);
            if(saved!=null && (saved.Item!=record.ItemId || (saved.EnchantStage>0 && record.Count!=1) || saved.EnchantCard!=0 || saved.EnchantStage>card.maximum))return null;
            if(slot==main){
                target=record.ItemId;
                stage=saved?.EnchantStage??0;
                if(stage>=card.maximum)return null;
                rarity=card.rarity;
            }else if(card.rarity!=rarity)return null;
        }
        if(!PvfResources.TryRead("etc/monstercardcontents.etc",out var table))return null;
        var odds=Regex.Matches(PvfParse.Section(table,"upgrade infos"),@"\[upgrade info\]\s*([^\[]+)")
            .Select(m=>PvfParse.Ints(m.Groups[1].Value)).Where(v=>v.Length==6 && v[0]==rarity).ToArray();
        if(odds.Length!=1 || odds[0][request[3]] is <1 or >100)return null;
        foreach(var (slot,amount) in counts.Where(x=>x.Value>0)){
            var item=bag.Single(i=>i.Slot==slot);
            if(!EpicSpend(root,bag,slot,item.ItemId,amount))return null;
            if(item.Count==amount)meta.Remove(slot);
        }
        int dest=main;
        if(bag.Single(i=>i.Slot==main).Count>1){
            dest=Enumerable.Range(233,Math.Min(56,24+GetExpansionExtraSlots(before)))
                .FirstOrDefault(k=>!bag.Any(x=>x.Slot==k)&&!EpicLocked(root,k)&&!meta.ContainsKey(k));
            if(dest==0)return null;
        }
        bool success=System.Security.Cryptography.RandomNumberGenerator.GetInt32(100)<odds[0][request[3]];
        byte next=(byte)(stage+(success?1:0));
        if(success){
            if(dest!=main){
                if(!EpicSpend(root,bag,main,target,1))return null;
                bag.Add((dest,target,1));
            }
            meta[dest]=new CraftState(target,EnchantStage:next);
        }
        var state=WithCraftState(WithInventory(root.ToJsonString(),bag),meta);
        var result=CommitCharacterState(before,state);
        if(result!=null)reply=[1,(byte)(success?1:0),..BitConverter.GetBytes((uint)target),next,stage];
        return result;
    }
}

public sealed partial class GameServer
{
    private async Task UpgradeMonsterCardAsync(Stream stream,GameSession s,ushort op,byte[] body)
    {
        var before=s.Selected;
        byte[] reply=Packets.Fail(20);
        CharRow? updated=null;
        await _tradeGate.WaitAsync();
        try{
            if(before!=null && GearChangeAllowed(s,before) && !EpicReplay(s,op,s.EpicSequence))
                updated=_store.UpgradeMonsterCard(before,body,out reply);
            if(updated!=null){ApplyTicketRow(s,updated);RememberEpic(s,op,s.EpicSequence);}
        }finally{_tradeGate.Release();}
        await SendAsync(stream,s,1,op,reply,"upgrade-card");
        if(updated!=null)await SendCraftChangesAsync(stream,s,before!);
    }
}
