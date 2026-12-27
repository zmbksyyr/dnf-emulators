using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
namespace FreshRoot;

public sealed partial class CharStore
{
    public static readonly IReadOnlyDictionary<uint,int> PetCapsules=new Dictionary<uint,int>
    {
        [63144]=10002395,
        [63143]=10002395,
        [63027]=10002396,
        [63028]=10002396,
        [63029]=10002396,
        [63030]=10002396,
        [63019]=10002397,
        [63018]=10002397,
        [63020]=10002397,
        [63021]=10002397,
        [63009]=10002398,
        [63014]=10002398,
        [63010]=10002399,
        [63015]=10002399,
        [63012]=10002400,
        [63017]=10002400,
        [63034]=10002401,
        [63033]=10002401,
        [63032]=10002401,
        [63031]=10002401,
        [63023]=10002402,
        [63022]=10002402,
        [63008]=10002403,
        [63013]=10002403,
        [63088]=10002404,
        [63087]=10002404,
        [63025]=10002405,
        [63024]=10002405,
        [63090]=10002406,
        [63089]=10002406,
        [63000]=10002407,
        [63006]=10002407,
        [63001]=10002407,
        [63002]=10002407,
        [63011]=10002408,
        [63016]=10002408,
        [63199]=10002409,
        [63210]=10002409,
        [63198]=10002410,
        [63209]=10002410,
        [63075]=10002411,
        [63076]=10002411,
        [63077]=10002412,
        [63078]=10002412,
        [63079]=10002413,
        [63080]=10002413,
        [63081]=10002414,
        [63082]=10002414,
        [2681356]=10002415,
        [2681357]=10002415,
        [2681358]=10002416,
        [2681359]=10002416,
        [2747023]=10002417,
        [2747024]=10002417,
        [63145]=10002418,
        [63146]=10002418,
        [63048]=10002419,
        [63047]=10002419,
        [63040]=10002420,
        [63039]=10002420,
        [63071]=10002421,
        [63072]=10002421,
        [63073]=10002422,
        [63074]=10002422
    };
    public CharRow SealPet(CharRow row,int src,int target)
    {
        if(target is <0 or >159)return null;
        var pets=PetInventory.Read(row);
        var pet=pets.FirstOrDefault(p=>p.Slot==target);
        if(pet==null || !PetCapsules.TryGetValue(pet.Item,out int output))return null;
        var inv=GetInventory(row);
        if(!inv.Any(i=>i.Slot==src && i.ItemId==2683241 && i.Count>0))return null;
        ConsumeFromSlot(inv,src,2683241,1);
        var range=CategoryRange(output);
        int dst=FirstFreeSlot(inv.Select(x=>x.Slot).ToHashSet(),range.Start,Math.Min(range.End,range.Start+31+GetExpansionExtraSlots(row)));
        if(dst<0)return null;
        pets.Remove(pet);
        inv.Add((dst,output,1));
        return CommitCharacterState(row,PetInventory.Write(WithInventory(row.StateJson,inv),pets));
    }
    internal bool EligibleWedding(CharRow row,uint commodity)
    {
        if(row==null || row.Level<30)return false;
        if(commodity is 102401 or 102463)return true;
        // The preparation quests alone do not prove marriage.
        if(!CashShopCatalog.WeddingJobs.TryGetValue(commodity,out var job)||row.Job!=job)return false;
        int partner=JsonNode.Parse(row.StateJson)?["spouse_id"]?.GetValue<int>()??0;
        if(partner<=0 || partner==row.Id)return false;
        var other=FindCharacter(partner);
        return other!=null && JsonNode.Parse(other.StateJson)?["spouse_id"]?.GetValue<int>()==row.Id;
    }
    public CharRow UseRaidExtra(CharRow row,int slot,long item)
    {
        string field=item switch{490710942=>"sirocco_raid",490710943=>"prey",490710944=>"cosmofiend",_=>null};
        if(field==null)return null;
        var inv=GetInventory(row);
        if(!inv.Any(x=>x.ItemId==item&&x.Slot==slot&&x.Count>0))return null;
        var root=JsonNode.Parse(NormalizeDungeonCountsState(row.StateJson,DateTimeOffset.UtcNow,out _)).AsObject();
        int used=ReadCount(root,field+"_weekly");
        if(used<1)return null;
        root[field+"_weekly"]=used-1;
        root[field+"_daily"]=Math.Max(0,ReadCount(root,field+"_daily")-1);
        ConsumeFromSlot(inv,slot,item,1);
        return CommitCharacterState(row,WithInventory(root.ToJsonString(),inv));
    }
    public CharRow MaximizeMileageAbility(CharRow row,int key,uint item,int top)
    {
        var inv=GetInventory(row);
        var opt=GetChangeAbility(row).GetValueOrDefault(key);
        var blessing=inv.FirstOrDefault(x=>x.ItemId==490710935);
        int current=(int)(opt?.Packed??0)&255;
        if(opt==null||opt.Item!=item||current<1||current>top||current%4==0||blessing.Count!=1||
           inv.Count(i=>i.ItemId==490710935)!=1)return null;
        ConsumeFromSlot(inv,blessing.Slot,490710935,1);
        return CommitCharacterState(row,WithChangeAbility(WithInventory(row.StateJson,inv),key,item,
            (opt.Packed&0xffffff00u)|(uint)((current+3)/4*4)));
    }
}
public sealed partial class GameServer
{
    private async Task SealCreatureAsync(Stream stream,GameSession s,byte[] body)
    {
        var before=s.Selected;
        var saved=CurrentPlayer(s)&&s.Phase=="Town"&&body.Length==4 ?
            _store.SealPet(before,BitConverter.ToUInt16(body,0),BitConverter.ToUInt16(body,2)):null;
        if(saved==null)
        {
            _log.Write($"DIAG seal988 rejected length={body.Length}");
            await SendAsync(stream,s,1,988,Packets.Fail(20),"seal-fail988");return;
        }
        ApplyTicketRow(s,saved);
        await SendAsync(stream,s,1,988,new byte[]{1}.Concat(body).ToArray(),"seal-ok988");
        await SendCraftChangesAsync(stream,s,before);
        await SendPetsAsync(stream,s);
    }
}