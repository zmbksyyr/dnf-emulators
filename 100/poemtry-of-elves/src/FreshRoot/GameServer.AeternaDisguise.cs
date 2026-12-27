#nullable enable
using System;
using System.Linq;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class GameServer
{
    // The two unexpanded 637-byte templates share the five bytes immediately after
    // the expert job. The actor name, avatar and pet projections can move these bytes.
    private static bool IsExpeditionScene(GameSession s)=>s.Phase=="Town"?s.Town==AeternaStory.Town:s.Expedition!=null;
    private static void WriteExpeditionDisguise(byte[] template,GameSession s)
    {
        if(!IsExpeditionScene(s) || template.Length!=637 || s.ExpeditionView is not {} view || view.Character!=s.Selected?.Id) return;
        var current=view.CurrentDisguise;
        int monster=current!=null && current.Active(Environment.TickCount64) ? current.Monster : 0;
        template[582]=(byte)(monster==0 ? 0 : 2);
        BitConverter.GetBytes(monster).CopyTo(template,583);
    }

    private async Task SelectExpeditionDisguiseAsync(Stream stream,GameSession s,byte[] body)
    {
        if(body.Length!=9 || body[0]!=2 || !CurrentPlayer(s) || !ExpeditionChannel(s) ||
            s.Selected is not {} row || s.ExpeditionView is not {} view || view.Character!=row.Id ||
            view.PendingDisguise is not {} waiting) return;
        int monster=BitConverter.ToInt32(body,1),item=BitConverter.ToInt32(body,5);
        if(waiting.Pick(item,monster,Environment.TickCount64) is not {} current) return;
        view.PendingDisguise=null;
        if(!ExpeditionTown(s) && s.Expedition?.CanUseSupply(s)!=true)return;
        if(view.PendingOwner!=row || view.PendingAdmission!=s.DungeonEnteredAt)return;
        if(_store.PaySupply(row,view.PendingSlot,item) is not {} saved)return;
        s.PotionReadyAt[-item]=Environment.TickCount64+10000;
        ApplyTicketRow(s,saved);
        view.CurrentDisguise=current;
        await SendCraftChangesAsync(stream,s,row);
        await PublishExpeditionDisguiseAsync(stream,s);
    }

    private async Task ClearExpeditionDisguiseAsync(Stream stream,GameSession s,AeternaCN.Disguise? expired=null)
    {
        if(s.ExpeditionView is not {} view || view.Character!=s.Selected?.Id) return;
        if(expired!=null && !ReferenceEquals(view.CurrentDisguise,expired)) return;
        if(expired==null) view.PendingDisguise=null;
        if(view.CurrentDisguise==null) return;
        view.CurrentDisguise=null;
        await PublishExpeditionDisguiseAsync(stream,s);
    }

    private async Task PublishExpeditionDisguiseAsync(Stream stream,GameSession s)
    {
        if(!CurrentPlayer(s) || s.Selected is not {} row || s.Phase is not ("Town" or "Dungeon")) return;
        bool dungeon=s.Phase=="Dungeon";
        byte[] Scene(bool peer) => dungeon ? DungeonUserInfo637For(s,peer) : UserInfo637For(s,2,peer);
        await SendAsync(stream,s,0,2,Scene(false),"ilrustrea-disguise2");
        foreach(var viewer in _online.Values)
        {
            if(!CurrentPlayer(s) || s.Selected?.Id!=row.Id || (dungeon ? s.Phase!="Dungeon" : s.Phase!="Town")) return;
            if(viewer!=s && CurrentPlayer(viewer) && (SharesTown(s,viewer) || dungeon && viewer.Phase=="Dungeon" && viewer.MapId==s.MapId && s.Expedition?.Group.Contains(viewer)==true))
                await SendToSessionAsync(viewer,0,2,Scene(true),"ilrustrea-disguise-peer2");
        }
    }
}

public sealed partial class CharStore
{
    internal CharRow? PaySupply(CharRow row,int slot,long item)
    {
        if(!ExpeditionCurrent(row) || !AllowedBagPosition(row,item,slot))return null;
        var root=PrepareBagRemoval(row,[(0u,slot,item,1L)],out var bag);
        if(root==null || WriteReceivedItems(row,root.ToJsonString(),bag) is not {} state)return null;
        return CommitCharacterState(row,state);
    }
}

public sealed partial class GameServer
{
    private async Task ExpeditionSupplyAsync(Stream stream,GameSession s,ushort slot,long item,byte[] body)
    {
        Task Reject()=>SendAsync(stream,s,1,44,Packets.Fail(20),"supply-denied");
        if(!CurrentPlayer(s) || !ExpeditionChannel(s) || s.Selected is not {} row || body.Length!=15 ||
            body[2]!=0 || BitConverter.ToUInt32(body,7)!=item || EpicReplay(s,44,s.EpicSequence))
        {await Reject();return;}
        bool costume=AeternaCN.DisguisePotion(item);
        int key=item is 490019768 or 490019772?0:item is >=490019763 and <=490019766 or 490019769?10:-(int)item;
        long now=Environment.TickCount64;
        if(s.PotionReadyAt.GetValueOrDefault(key)>now || (!costume || !ExpeditionTown(s)) &&
            s.Expedition?.CanUseSupply(s)!=true){await Reject();return;}
        RememberEpic(s,44,s.EpicSequence);
        if(costume)
        {
            var view=s.ExpeditionView??=new(row.Id);
            if(view.Character!=row.Id || view.PendingDisguise?.Waiting(now)==true || !CharStore.GearSlotsOpen(row,slot))
            {await Reject();return;}
            view.PendingSlot=slot;view.PendingOwner=row;view.PendingAdmission=s.DungeonEnteredAt;
            view.PendingDisguise=new((int)item,0,now);
            await SendAsync(stream,s,1,44,[1,..body[..11]],"disguise-preview");
            await SendAsync(stream,s,0,14,Packets.UpdateItem14(slot,item,CharStore.GetInventory(row).First(i=>i.Slot==slot).Count),"disguise-keep");
            return;
        }
        if(_store.PaySupply(row,slot,item) is not {} saved){await Reject();return;}
        s.PotionReadyAt[key]=now+(key>=0?10000:1000);
        await ConfirmExpeditionItemAsync(stream,s,row,saved,slot,BitConverter.ToUInt32(body,3),item);
    }
}
