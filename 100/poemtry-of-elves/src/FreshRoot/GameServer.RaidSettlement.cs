using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class CharStore
{
    // Save the exact roll and the weekly counter in one character-state commit.
    // A full bag or an interrupted card animation leaves a recoverable award.
    private CharRow SaveRaidReservation(CharRow row,JsonObject root,string key,(uint Item,uint Count)[] items,int gold)
    {
        if(key!=null)
        {
            if(items is not { Length: >0 })return null;
            root["raid_pending"] ??= new JsonObject();
            root["raid_pending"][key]=JsonSerializer.SerializeToNode(new {gold,items=items.Select(i=>new[]{i.Item,i.Count})});
        }
        return CommitCharacterState(row,root.ToJsonString());
    }

    internal CharRow ReserveRaidCard(CharRow row,byte kind,string key,(uint Item,uint Count)[] items,int gold,DateTimeOffset now,out bool granted)
    {
        granted=false;
        switch(kind)
        {
            case 8:return RecordOzmaClear(row,now,out granted,key,items,gold);
            case 9: // Prey charges its weekly quota at entry.
                granted=true;
                return SaveRaidReservation(row,JsonNode.Parse(row.StateJson)!.AsObject(),key,items,gold);
            case 10:return RecordSiroccoRaidClear(row,now,out granted,key,items,gold);
            case 12:return RecordCosmoFiendClear(row,now,out granted,key,items,gold);
            default:throw new ArgumentOutOfRangeException(nameof(kind));
        }
    }

    internal CharRow RecoverRaidCards(CharRow row,string only=null)
    {
        if(!row.StateJson.Contains("\"raid_pending\"",StringComparison.Ordinal))return row;
        if(JsonNode.Parse(row.StateJson)?["raid_pending"] is not JsonObject pending)return row;
        foreach(var (key,value) in pending)
        {
            if((only!=null && only!=key) || !key.StartsWith("raid-final:",StringComparison.Ordinal))continue;
            var items=value?["items"]?.Deserialize<uint[][]>();
            if(items is not {Length:>0} || items.Any(x=>x.Length!=2 || x[0]==0 || x[1]==0))continue;
            var saved=GrantDungeonLoot(row,key,items.Select(x=>((long)x[0],(long)x[1])).ToList(),value["gold"].GetValue<int>());
            if(saved!=null)row=saved;
            else _log.Write($"DIAG raid-pending char={row.Id} key={key}");
        }
        return row;
    }
}

public sealed partial class GameServer
{
    private static void ResetRaidCards(GameSession p)
    {
        p.RaidFinalKey=null;
        p.RaidFinalGold=0;
        p.RaidFinalItems=[];
        p.OzmaRewards=p.PreyRewards=p.SiroccoRewards=p.CosmoFiendRewards=[];
    }

    private static object ModernRun(GameSession p)=>p.SpecialRunKind switch
    {
        8=>p.Ozma,9=>p.Prey,10=>p.Sirocco,12=>p.CosmoFiend,_=>null
    };

    private static (uint Item,uint Count)[] RollRaidFinal(GameSession winner,GameSession member)
    {
        switch(winner.SpecialRunKind)
        {
            case 8:return RollOzmaFinal(winner.DungeonId);
            case 9:
                // Sky Nest is a raid objective. Personal phase-one credits stay individual.
                uint id=(uint)member.Selected.Id;
                winner.Prey.ClearedP2BossByChar.Add(id);
                if(!winner.Prey.RewardEligible(id))return [];
                uint stones=Random.Shared.Next(100) switch {<10=>24u,<40=>13u,<70=>12u,_=>11u};
                return [(10308807,150),(10308559,stones)];
            case 10:return (SiroccoRun.IsTeamMap(winner.DungeonId) ? winner.Sirocco.FlipEligible(member.Selected.Id) : winner.Sirocco.Cleared.Count>=2) ? RollSiroccoFinal() : [];
            case 12:
                bool solo=CosmoFiendWarRun.IsGuideMap(winner.DungeonId)||CosmoFiendWarRun.IsSoloMap(winner.DungeonId);
                uint amount=solo ? (Random.Shared.Next(100)<10?12u:(uint)Random.Shared.Next(6,10))
                    : (Random.Shared.Next(100)<10?20u:(uint)Random.Shared.Next(11,14));
                return [(10308807,solo?75u:100u),(10306750,amount)];
            default:return [];
        }
    }

    // Only the first successful MarkCleared for the final boss calls this method.
    // Native card slots are squad-local. Other squads get their roll directly.
    private async Task SettleOtherRaidSquadsAsync(GameSession winner)
    {
        var run=ModernRun(winner);
        if(run is not (OzmaRun {Finished:true} or PreyRun {Finished:true} or
            SiroccoRun {Finished:true} or CosmoFiendWarRun {Finished:true}))return;
        var members=_online.Values.Where(p=>ReferenceEquals(ModernRun(p),run) &&
            p.GamePort==winner.GamePort && p.PartyId!=0 && p.SpecialRunPartyId==p.PartyId &&
            p.Selected!=null && p.Selected.AccountId==p.Account && CurrentPlayer(p)).ToArray();
        var now=DateTimeOffset.UtcNow;
        string key="raid-final:"+Guid.NewGuid().ToString("N");
        var grantedMembers=new List<GameSession>();
        uint final=winner.DungeonId;
        var draw=run is SiroccoRun si && SiroccoRun.IsTeamMap(winner.DungeonId)
            ? new SiroccoDraw(key,now,si.PhaseStartedAt) : null;
        foreach(var p in members)
        {
            if(draw!=null)draw.Add(p);
            var items=RollRaidFinal(winner,p);
            if(items.Length==0)continue;
            int gold=draw!=null || p.PartyId==winner.PartyId ? (int)SettlementCardRound.RollGold(p.Selected.Level) : 0;
            var row=_store.ReserveRaidCard(p.Selected,p.SpecialRunKind,key,items,gold,now,out bool granted);
            if(row==null)
            {
                var fresh=_store.FindCharacter(p.Selected.Id);
                if(fresh!=null && fresh.AccountId==p.Account)
                    row=_store.ReserveRaidCard(fresh,p.SpecialRunKind,key,items,gold,now,out granted);
            }
            if(row==null || !granted)
            {
                _log.Write($"DIAG raid-reserve rejected char={p.Selected.Id} failed={row==null}");
                continue;
            }
            ApplyTicketRow(p,row);
            grantedMembers.Add(p);
            if(draw!=null)draw.Items[p.Selected.Id]=items;
            else if(p.PartyId==winner.PartyId)
            {
                p.RaidFinalKey=key;
                p.RaidFinalGold=(uint)gold;
                p.RaidFinalItems=items;
            }
            // Delivery of an event notification must never interrupt the raid draw.
            try { await SeasonRaidAsync(p); }
            catch(Exception e) { _log.Write($"season raid notification char={p.Selected?.Id} failed: {e.Message}"); }
        }
        StartRaidSale(run,final,grantedMembers,now);
        foreach(var p in grantedMembers)
        {
            try{await WeeklyProgressAsync(p.Stream,p,WeeklyEvent.Raid,key);}
            catch(Exception e){_log.Write("weekly-raid "+e.GetType().Name);}
        }
        foreach(var p in members.Where(p=>p.PartyId!=winner.PartyId))
        {
            try
            {
                if(p.Phase is "Dungeon" or "DungeonSelect")
                {
                    if(p.SettlementStarted && !p.SettlementPublished)
                        await SpecialDispatchAsync(p,"raid-finish",46,[]);
                    await SpecialDispatchAsync(p,"raid-finish",42,[]);
                }
                if(draw!=null){
                    await SendRaidClockAsync(p,now);
                    await SendDungeonCountsAsync(p.Stream,p);
                    continue;
                }
                var before=CharStore.GetInventory(p.Selected);
                var row=_store.RecoverRaidCards(p.Selected,key);
                ApplyTicketRow(p,row);
                foreach(var item in CharStore.GetInventory(row).Except(before))
                    await SendAsync(p.Stream,p,0,14,Packets.UpdateItem14(item.Slot,item.ItemId,item.Count,
                        CharStore.GetUnsealed(row),CharStore.GetDurability(row)),"raid-shared-reward14");
                if(run is OzmaRun oz)await SendAsync(p.Stream,p,0,588,oz.ResultPacket((long)(now-oz.PhaseStartedAt).TotalSeconds),"raid-final588");

                if(run is CosmoFiendWarRun cf)await SendAsync(p.Stream,p,0,588,cf.ResultPacket(true),"raid-final588");
                await SendRaidClockAsync(p,now);
                await SendDungeonCountsAsync(p.Stream,p);
            }
            catch(Exception e) when(e is IOException or ObjectDisposedException or System.Net.Sockets.SocketException)
            {
                _log.Write($"DIAG raid-finish disconnected char={p.Selected.Id}");
            }
            finally
            {
                p.SpecialRunKind=0;p.SpecialRunPartyId=0;p.SpecialRunMembers=0;
                p.Ozma=null;p.Prey=null;p.Sirocco=null;p.CosmoFiend=null;
                p.DungeonId=0;p.MapId=0;p.AutoCardDue=default;p.PlayerDead=false;
                p.SettlementStarted=p.SettlementPublished=false;p.CardRound=null;
                ResetRaidCards(p);
            }
        }
        if(draw!=null){
            await RefreshRaidClocksAsync(winner,now);
            await draw.Broadcast(this,588,draw.Result,"result");
        }else if(run is SiroccoRun solo){
            foreach(var p in members)await SendToSessionAsync(p,0,588,solo.ResultPacket(true),"sirocco-solo588");
        }
    }
}
