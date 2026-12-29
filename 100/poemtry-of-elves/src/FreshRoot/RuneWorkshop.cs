using System;
using System.IO;
using System.IO.Compression;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
namespace FreshRoot;

public sealed partial class CharStore
{
    // V34 runebook, joined by job, branch, skill and camp (not item order).
    // Each row: family, rarity, job, branch, min level, unique upgrade or 0.
    private static readonly Lazy<Dictionary<uint,int[]>> RunePaths=new(()=>{
        using var file=typeof(CharStore).Assembly.GetManifestResourceStream("FreshRoot.rune-upgrades.json.gz");
        using var zip=new GZipStream(file,CompressionMode.Decompress);
        var rules=JsonSerializer.Deserialize<Dictionary<uint,int[]>>(zip);
        for(int i=0;i<40;i++) {
            int tier=i/10;
            rules.Add(400400800u+(uint)i,[tier<2?1:2,tier is 0 or 3?3:2,i%10<5?5:14,5,tier<2?95:100,tier==0?400400830+i:0]);
        }
        for(int i=0;i<200;i++) {
            int n=i%20, rarity=n<15?n%3:3;
            rules.Add(490986000u+(uint)i,[0,rarity,i<100?5:14,5,rarity==3?100:95,
                rarity==2?490986000+i-n+15+n/3:0]);
        }
        return rules;
    });

    internal CharRow WorkshopRune(CharRow row,ushort op,byte[] body,out TalismanItem result)
    {
        result=null;
        int size=op switch {1652=>2,1766 or 1818=>21,1819=>19,1820=>24,_=>-1};
        if(body.Length!=size)return null;
        int slot=op==1766 ? BitConverter.ToInt32(body,17):BitConverter.ToUInt16(body,op==1652?0:op==1820?14:13);
        var bag=GetTalismanItems(row);
        if(bag.GroupBy(x=>x.Slot).Any(x=>x.Count()!=1) ||
           bag.FirstOrDefault(x=>x.Slot==slot) is not {} src)return null;
        var locks=GetSortLocks(row);
        if(locks.Contains(TalismanSortLockBase+slot))return null;
        if(op==1652)
        {
            if(slot is <320 or >328 || !IsRune(src.Item))return null;
            int at=bag.IndexOf(src);
            if(!TryReturnSocketRunes(row,bag,34+(slot-320)/3,slot,out _))return null;
            result=bag[at];
            return CommitTalismanMove(row,bag,GetWornTalismans(row));
        }
        if(!RunePaths.Value.TryGetValue(src.Item,out var rule) || row.Job!=rule[2] ||
            (row.Job is not (9 or 10) && (GetGrowType(row)&15)!=rule[3]) || row.Level<rule[4] ||
            (rule[0]==0 ? slot is <80 or >=320 : slot is <0 or >=80) ||
            (op!=1766 && BitConverter.ToUInt32(body,op==1820?16:15)!=src.Item))return null;
        if(rule[0]!=0 && (src.Sockets is not {Length:3} || src.Sockets.Any(t=>t is <1 or >5) ||
            src.Sockets.Distinct().Count()!=3))return null;
        var inv=GetInventory(row);
        if(inv.GroupBy(x=>x.Slot).Any(x=>x.Count()!=1))return null;
        bool Pay(long material,int amount,int only=-1)
        {
            var range=CategoryRange(material);
            foreach(var entry in inv.Where(x=>x.ItemId==material && x.Count>0 && (only==-1 || x.Slot==only))
                .OrderBy(x=>x.Slot).ToArray())
            {
                if(locks.Contains(entry.Slot) || entry.Slot<range.Start || entry.Slot>range.End || !GearSlotsOpen(row,entry.Slot))continue;
                int spent=(int)Math.Min(amount,entry.Count);
                inv.Remove(entry);
                if(entry.Count>spent)inv.Add((entry.Slot,material,entry.Count-spent));
                amount-=spent;
                if(amount==0)return true;
            }
            return false;
        }
        if(op is 1819 or 1820)
        {
            if(row.Level<100 || rule[5]==0 || rule[0]!=(op==1819?1:0) ||
                (op==1820 && (body[13]!=0 || BitConverter.ToUInt32(body,20)!=rule[5])) ||
                !Pay(10317419,op==1819?200:100) || !Pay(10312876,50))return null;
            result=src with{Item=(uint)rule[5]};
        }
        else
        {
            int at=op==1766?BitConverter.ToInt32(body,13):BitConverter.ToUInt16(body,19);
            if(at<0 || rule[0]==0 || rule[1] is not (2 or 3) ||
              !(op==1766 ? rule[0]==1 && Pay(490014022,rule[1]-1,at):Pay(10317421,1,at)))return null;
            byte[] colors=[1,2,3,4,5];Random.Shared.Shuffle(colors);
            result=src with{Sockets=colors[..3]};
        }
        bag[bag.IndexOf(src)]=result;
        var root=JsonNode.Parse(WithInventory(row.StateJson,inv)).AsObject();
        root["talisman_inventory"]=JsonSerializer.SerializeToNode(bag);
        return CommitCharacterState(row,root.ToJsonString());
    }
}
public sealed partial class GameServer
{
    private async Task RuneWorkshopAsync(Stream stream,GameSession s,ushort op,byte[] body)
    {
        CharRow saved=null;
        CharStore.TalismanItem result=null;
        await _tradeGate.WaitAsync();
        try
        {
            var row=s.Selected;
            long now=Environment.TickCount64;
            if(row!=null && row.AccountId==s.Account && GearChangeAllowed(s,row) &&
               (op is not (1819 or 1820) || (s.Town,s.Area) is (92,0) or (93,1)) &&
               !EpicReplay(s,op,s.EpicSequence) && (op is not (1766 or 1818) || now>=s.NextRuneChange))
                saved=_store.WorkshopRune(row,op,body,out result);
            if(saved!=null)
            {
                RememberEpic(s,op,s.EpicSequence);
                if(op is 1766 or 1818)s.NextRuneChange=now+1000;
                ApplyTicketRow(s,saved);
            }
        }
        finally { _tradeGate.Release(); }
        if(saved==null)
        {
            await SendAsync(stream,s,1,op,Packets.Fail(20),"rune-edit-invalid"); return;
        }
        await SendAsync(stream,s,0,13,TalismanInventory(saved),"rune-edit46");
        var ack=new List<byte>{1};
        if(op==1652)
        {
            ushort socket=BitConverter.ToUInt16(body,0);
            Wire.PutU16(ack,socket);
            await SendAsync(stream,s,0,14,TalismanWorn14All(saved),"rune-remove14");
        }
        else
        {
            await SendItemMain13Async(stream,s);
            if(op==1766){Wire.PutU32(ack,result.Item);Wire.PutU32(ack,(uint)result.Slot);Wire.PutU32(ack,0);}
            if(op is 1819 or 1820){Wire.PutU16(ack,(ushort)result.Slot);Wire.PutU32(ack,result.Item);}
        }
        if(op==1652)await RefreshRuneSkillsAsync(stream,s);
        await SendAsync(stream,s,1,op,ack.ToArray(),"rune-edit-ok");
    }
}
