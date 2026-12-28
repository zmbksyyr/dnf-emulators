using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class CharStore
{
    internal static bool IsPetGrant(long item) =>
        GiftCatalog.IsCreatureConsumable(item) || GiftCatalog.IsCreatureArtifact(item) || GiftCatalog.IsCreature(item);

    internal static bool TryPlacePet(List<PetItem> pets,long item,long count,out int slot)
    {
        slot=-1;
        if(item is <=0 or >uint.MaxValue || count is <=0 or >int.MaxValue || !IsPetGrant(item))return false;
        if(GiftCatalog.IsCreatureConsumable(item))
        {
            int at=pets.FindIndex(p=>p.Item==item && PetInventory.IsFoodSlot(p.Slot));
            if(at>=0)
            {
                var old=pets[at];
                if(old.Serial+count>int.MaxValue)return false;
                slot=old.Slot;
                pets[at]=old with {Serial=(uint)(old.Serial+count)};
                return true;
            }
            if(pets.Count>=274)return false;
            slot=FirstFreeSlot(pets.Select(p=>p.Slot).ToHashSet(),216,271);
            if(slot<0)return false;
            pets.Add(new(slot,(uint)item,(uint)count));
            return true;
        }
        bool artifact=GiftCatalog.IsCreatureArtifact(item);
        int first=artifact?160:0, last=artifact?215:159;
        var used=pets.Select(p=>p.Slot).ToHashSet();
        if(count>274-pets.Count || count>last-first+1-used.Count(x=>x>=first && x<=last))return false;
        uint serial=pets.Where(p=>PetInventory.IsCreatureSlot(p.Slot)).Select(p=>p.Serial).DefaultIfEmpty(0u).Max();
        if(!artifact && serial+count>uint.MaxValue)return false;
        for(int i=0;i<count;i++)
        {
            slot=FirstFreeSlot(used,first,last);
            used.Add(slot);
            pets.Add(new(slot,(uint)item,artifact?1u:++serial));
        }
        return true;
    }

    // Legacy generic grants can occupy the wrong tab. Preserve any row with
    // extra fields, a slot lock or attached equipment state.
    internal CharRow MoveLegacyPets(CharRow row)
    {
        var inventory=GetInventory(row);
        var candidates=inventory.Where(i=>i.Slot is >=3 and <=344 && IsPetGrant(i.ItemId)).ToList();
        if(candidates.Count==0)return row;
        var root=JsonNode.Parse(row.StateJson)!.AsObject();
        if(root["inventory"] is not JsonArray entries)return row;
        var pets=PetInventory.Read(row);
        int moved=0;
        foreach(var (slot,item,count) in candidates)
        {
            if(inventory.Count(x=>x.Slot==slot)!=1 || EpicLocked(root,slot) ||
               GetCraftState(row).ContainsKey(slot) || GetChangeAbility(row).ContainsKey(slot) ||
               GetUnsealed(row).ContainsKey(slot) || GetDurability(row).ContainsKey(slot) ||
               RegisteredForBuff(row,slot))continue;
            var raw=entries.OfType<JsonArray>().FirstOrDefault(a=>a.Count==3 &&
                a[0]?.ToString()==slot.ToString() && a[1]?.ToString()==item.ToString() &&
                a[2]?.ToString()==count.ToString());
            if(raw==null || !TryPlacePet(pets,item,count,out _))continue;
            entries.Remove(raw);
            moved++;
        }
        if(moved==0)return row;
        var next=PetInventory.Write(root.ToJsonString(),PetInventory.NormalizeSeeds(pets));
        return CommitCharacterState(row,next)??row;
    }

    internal NpcBuyResult? BuyRoomCube(CharRow row,uint item,uint quantity)
    {
        int unit=item switch {3037=>1000, >=3033 and <=3036=>2000, _=>0};
        if(unit==0 || quantity is 0 or >1000)return null;
        int cost=unit*(int)quantity;
        if(GetGold(row)<cost)return null;
        int slot=FixedCubeSlot(item);
        var bag=GetInventory(row);
        if(bag.Any(i=>i.ItemId==item && i.Slot!=slot) || bag.Count(i=>i.Slot==slot)>1 ||
            EpicLocked(JsonNode.Parse(row.StateJson)!.AsObject(),slot))return null;
        int at=bag.FindIndex(i=>i.Slot==slot);
        long total=quantity;
        if(at<0)bag.Add((slot,item,total));
        else
        {
            if(bag[at].ItemId!=item || bag[at].Count<0 || bag[at].Count>int.MaxValue-quantity)return null;
            total+=bag[at].Count;
            bag[at]=(slot,item,total);
        }
        var state=WriteReceivedItems(row,WithGold(row.StateJson,GetGold(row)-cost),bag);
        if(state==null)return null;
        var saved=CommitCharacterState(row,state);
        return saved==null?null:new NpcBuyResult(saved,slot,item,(uint)total);
    }

    internal static int GuardDuration(long item) => item switch
    {
        490006925 or 490008441 or 490701705 => 10,
        10005909 or 10087825 or 490000113 or 490002486 or 490003267 or 490005699 or 490007912 => 30,
        490007908 or 490007910 => 60,
        _=>0
    };

    internal static bool RestProtected(CharRow row,DateTimeOffset now) =>
        row.StateJson.Contains("pc_rest_guard_until") &&
        JsonNode.Parse(row.StateJson)?["pc_rest_guard_until"]?.GetValue<long>()>now.ToUnixTimeMilliseconds();

    internal CharRow? UseRestGuard(CharRow row,int slot,long item,DateTimeOffset now)
    {
        int minutes=GuardDuration(item);
        if(minutes==0 || row.Level<1 || RestProtected(row,now) ||
           !(slot is >=3 and <=8 || slot>=65 && slot<=88+GetExpansionExtraSlots(row)))return null;
        var root=JsonNode.Parse(row.StateJson)!.AsObject();
        var bag=GetInventory(row);
        if(!EpicSpend(root,bag,slot,item,1))return null;
        root.Remove("town_rest_seconds");
        root["pc_rest_guard_until"]=now.AddMinutes(minutes).ToUnixTimeMilliseconds();
        return CommitCharacterState(row,WithInventory(root.ToJsonString(),bag));
    }

    internal uint[] FinishedVolumes(CharRow row) => ListCharacters(row.AccountId)
        .SelectMany(x=>GetCompletedQuests(x)).Where(BookIds.Contains).Distinct().Order().ToArray();
}

public sealed partial class GameServer
{
    private async Task PublishVolumesAsync(Stream stream,GameSession s)
    {
        if(s.Selected==null || s.Account!=s.Selected.AccountId)return;
        uint[] ids=_store.FinishedVolumes(s.Selected);
        byte[] list=new byte[4+48*ids.Length];
        BitConverter.TryWriteBytes(list.AsSpan(),ids.Length);
        for(int n=0;n<ids.Length;n++)
        {
            list[4+48*n]=1;
            BitConverter.TryWriteBytes(list.AsSpan(8+48*n),ids[n]);
        }
        await SendAsync(stream,s,0,703,list,"story-books703");
    }

    private async Task UseGuardAsync(Stream stream,GameSession s,ushort slot,uint instance,long item,long code)
    {
        var saved=CurrentPlayer(s) && !IsDuelChannel(s) && s.Phase is "Town" or "Dungeon" &&
            !s.PlayerDead && (code==0 || code==item) && !EpicReplay(s,44,s.EpicSequence)
            ? _store.UseRestGuard(s.Selected,slot,item,DateTimeOffset.UtcNow):null;
        if(saved==null){await SendAsync(stream,s,1,44,Packets.Fail(20),"guard-denied44");return;}
        RememberEpic(s,44,s.EpicSequence);
        ApplyTicketRow(s,saved);
        var ack=new List<byte>{1};
        Wire.PutU16(ack,slot);ack.Add(0);Wire.PutU32(ack,instance);Wire.PutU32(ack,(uint)item);
        await SendAsync(stream,s,1,44,ack.ToArray(),"guard44");
        var left=CharStore.GetInventory(saved).FirstOrDefault(x=>x.Slot==slot);
        await SendAsync(stream,s,0,14,Packets.UpdateItem14(slot,left.Count>0?item:uint.MaxValue,left.Count),"guard14");
        await SendAsync(stream,s,0,4,[100],"guard-stamina4");
    }

    internal bool PendingGuideResult(GameSession s)
    {
        if(!s.SettlementStarted || s.SettlementPublished || s.Phase!="Dungeon" || s.PlayerDead ||
            s.DungeonEnteredAt==default || s.SpecialRunKind!=0 || s.MiangRun!=null ||
            !s.KilledByMap.TryGetValue(s.MapId,out var killed))return false;
        if(s.DungeonId==100000151 && s.MapId==s.WisdomBossMap && Packets.IsWisdomBossMap(s.MapId))
        {
            int count=Packets.RoomMonsterCount(s.MapId);
            return count>0 && Packets.ClearedEnemyCount(s.MapId,killed)>=count;
        }
        if(s.DungeonId is not (100002511 or 100002512) || s.Season is not {} run ||
            run.Dungeon.Id!=s.DungeonId || run.Dungeon.Boss!=s.MapId)return false;
        var mobs=RoomMonstersFor(s);
        return mobs.Length>0 && mobs.All(m=>killed.Contains(m.Item1));
    }
}
