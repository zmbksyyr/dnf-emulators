using System.Buffers.Binary;
using Dnf100.Multiplayer.Raids;

namespace Dnf100.Multiplayer;

internal sealed partial class TownMirror
{
    private async Task<bool> RaidPotionShopCommand(MirrorPeer peer,byte[] body)
    {
        if(raidStartHandoff is not {} service||service.Raid.Channel is not (67 or 76)||peer.Town!=service.Camp.Town||
           peer.Area!=2||peer.RaidCamp is not {} anchor||body.Length!=24)return false;
        var (shop,npc)=service.Raid.Channel==67?(100000332,100000557):(400000183,100000768);
        if(U32(body,8)!=shop||U32(body,12)!=npc)return false;
        if(RaidOf(peer) is not {} lobby||anchor.Battle!=(lobby.Admission?.Receipt.Battle.Id??lobby.Battle)||
           !RaidEligible(peer)||peer.InRaidDungeon||service.WaitingRoom?.HasNpc(npc)!=true||
           body.AsSpan(16).IndexOfAnyExcept((byte)0)>=0||U32(body,0) is 0 or 1 or >int.MaxValue||
           U32(body,4) is 0 or >ushort.MaxValue)
            await RaidFailure(peer,21);
        else await SpendRaidSupply(lobby,peer,(int)U32(body,0),(int)U32(body,4),null,null);
        return true;
    }

    private async Task<bool> RaidLifeCommand(RaidLobby lobby,LateRaidRoom room,MirrorPeer peer,ushort opcode,byte[] body)
    {
        if(opcode==40&&body.Length==16&&body.AsSpan(4).IndexOfAnyExcept((byte)0)<0)
        {
            if(room.Dead.Add(peer.Id))
                foreach(var member in room.Members)await Send(member,[(32,LifeState(peer.Actor,false))]);
            return true;
        }
        if(opcode==41&&body.Length==8&&body.AsSpan(2).IndexOfAnyExcept((byte)0)<0&&
           room.Members.SingleOrDefault(member=>member.Actor==U16(body,0)) is {} target&&
           room.Dead.Contains(target.Id)&&room.CoinsUsed+room.Reviving.Count<(room.Layout.CoinLimit??4)&&room.Reviving.Add(target.Id))
        {
            try{await SpendRaidSupply(lobby,peer,1,1,room,target);}
            catch{room.Reviving.Remove(target.Id);throw;}
        }
        else await RaidFailure(peer,opcode);
        return true;
    }

    private static byte[] LifeState(ushort actor,bool alive)=>[(byte)actor,(byte)(actor>>8),alive?(byte)1:(byte)0,0];

    private async Task SpendRaidSupply(RaidLobby lobby,MirrorPeer peer,int item,int count,LateRaidRoom? room,MirrorPeer? target)
    {
        ushort opcode=(ushort)(room is null?21:41);
        if(raidStartHandoff is not {RaidRewardSettlement:{} store} service||peer.RaidCamp is not {} anchor||!peer.TradeInventory.Ready)
        {
            if(target is not null)room!.Reviving.Remove(target.Id);
            await RaidFailure(peer,opcode);return;
        }
        var owner=service.Owners.SelectedOwner(peer);
        int expansion=peer.TradeInventory.Expansion;
        OzmaSupplyReceipt? receipt=null;
        NativeAssetHandoff handoff=null!;
        bool Present()=>Current(peer)&&RaidOf(peer)==lobby&&peer.RaidCamp==anchor&&
            (room is null?!peer.InRaidDungeon:lobby.LateRooms.Values.Contains(room)&&room.Members.Contains(peer)&&
             room.Members.Contains(target!)&&room.Dead.Contains(target!.Id)&&Current(target));
        handoff=new(peer,async token=>{
            await gate.WaitAsync(token);
            try
            {
                if(Present())receipt=await store.BuyRaidSupply(service.Raid.Channel,new(peer.Id,owner),expansion,item,count,token);
            }
            finally{gate.Release();}
        },Install,diagnostic,holdPublication:true,raidCamp:service.Camp,expectedCampBattle:anchor.Battle,inRaidCombat:room is not null);
        peer.AssetHandoff=handoff;handoff.Start();
        _=Publish();

        async Task Install(byte[] binding,byte[] bag)
        {
            var snapshot=new NativeTradeInventorySnapshot();snapshot.Observe(13,bag);
            if(!snapshot.Ready)throw new InvalidDataException("Ozma supply reload omitted native inventory");
            var rows=snapshot.Rows.ToDictionary();
            if(receipt is {} sale&&(!rows.TryGetValue(sale.Wallet,out var currency)||U32(currency,6)!=sale.Balance||
               sale.ProductSlot>=0&&(!rows.TryGetValue((ushort)sale.ProductSlot,out var product)||
                U32(product,2)!=sale.Template||U32(product,6)!=sale.Stack)))
                throw new InvalidDataException("Ozma supply did not match the reloaded native balances");
            await gate.WaitAsync();
            try
            {
                if(!Current(peer)||peer.AssetHandoff!=handoff)throw new InvalidDataException("Ozma supply owner changed");
                peer.Binding=binding;peer.TradeInventory.Observe(13,bag);
                peer.InspectEquipment=new(peer.Actor,binding,peer.CreatureLevels);peer.InspectEquipment.ObserveBag(13,bag);
                peer.GoldRow=NativeGoldSnapshot.Read(13,bag,null);
            }
            finally{gate.Release();}
        }

        async Task Publish()
        {
            try
            {
                await handoff.Completion;await gate.WaitAsync();
                try
                {
                    if(receipt is null||!Present())await RaidFailure(peer,opcode);
                    else if(room is not null&&target is not null)
                    {
                        room.CoinsUsed++;room.Dead.Remove(target.Id);
                        await peer.Reply!(41,[1,(byte)target.Actor,(byte)(target.Actor>>8),0]);
                        foreach(var member in room.Members)await Send(member,[(32,LifeState(target.Actor,true))]);
                        await PublishLateRaidPositions(lobby);
                    }
                    else
                    {
                        var rows=peer.TradeInventory.Rows.ToDictionary();
                        var ack=new byte[171];ack[0]=1;
                        foreach(var (slot,offset) in new[]{(0,1),(2,5),(1,13)})
                            if(rows.TryGetValue((ushort)slot,out var currency))currency.AsSpan(6,4).CopyTo(ack.AsSpan(offset));
                        rows[(ushort)receipt!.ProductSlot].CopyTo(ack,17);
                        await peer.Reply!(21,ack);
                    }
                    if(receipt is not null)await Send(peer,[(13,handoff.ReloadedInventory!)]);
                    diagnostic(new{kind="ozma-supply",peer.Actor,opcode,item,count,committed=receipt is not null});
                    handoff.ReleasePublication();peer.AssetHandoff=null;
                }
                finally{if(target is not null)room!.Reviving.Remove(target.Id);gate.Release();}
            }
            catch(Exception error)
            {
                await gate.WaitAsync();
                try{if(target is not null)room!.Reviving.Remove(target.Id);}
                finally{gate.Release();}
                handoff.Abort("Ozma supply reload failed");
                diagnostic(new{kind="ozma-supply-failed",peer.Actor,opcode,handoff.Stage,error=error.Message});
            }
        }
    }
}
