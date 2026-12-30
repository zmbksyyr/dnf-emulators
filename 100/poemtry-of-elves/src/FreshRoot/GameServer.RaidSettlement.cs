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
        if(key?.StartsWith("raid-final:",StringComparison.Ordinal)==true)root.Remove(RaidDebitKey);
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
        if(row==null || key==null || !key.StartsWith("raid-final:",StringComparison.Ordinal) ||
            items is not {Length:>0} || items.Any(x=>x.Item==0 || x.Count==0) || gold<0)return null;
        var state=JsonNode.Parse(row.StateJson)!;
        if(state["raid_pending"] is JsonObject pending && pending.ContainsKey(key) ||
           state["dungeon_reward_receipts"] is JsonObject receipts && receipts.ContainsKey(key))return row;
        if(ReadRaidDebit(row) is {} debit && (debit.Kind!=kind || debit.Process!=RaidProcess))return null;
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

    // Phase-one clear rewards are persisted as pending loot too, but they must
    // not touch the weekly clear counters owned by ReserveRaidCard.
    internal CharRow ReserveRaidStage(CharRow row,string key,(uint Item,uint Count)[] items,int gold)
    {
        if(items is not { Length: >0 })return null;
        return SaveRaidReservation(row,JsonNode.Parse(row.StateJson)!.AsObject(),key,items,gold);
    }

    internal CharRow RecoverRaidCards(CharRow row,string only=null)
    {
        if(!row.StateJson.Contains("\"raid_pending\"",StringComparison.Ordinal))return row;
        if(JsonNode.Parse(row.StateJson)?["raid_pending"] is not JsonObject pending)return row;
        foreach(var (key,value) in pending)
        {
            bool wanted=only!=null ? key==only :
                key.StartsWith("raid-final:",StringComparison.Ordinal)||key.StartsWith("raid-p1:",StringComparison.Ordinal);
            if(!wanted)continue;
            if(value is not JsonObject entry || entry["gold"] is not JsonValue amount ||
                !amount.TryGetValue<int>(out var gold) || gold<0)continue;
            uint[][] items;
            try { items=entry["items"]?.Deserialize<uint[][]>(); }
            catch(JsonException){ continue; }
            if(items is not {Length:>0} || items.Any(x=>x is not {Length:2} || x[0]==0 || x[1]==0))continue;
            var saved=GrantDungeonLoot(row,key,items.Select(x=>((long)x[0],(long)x[1])).ToList(),gold);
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
        p.OzmaPersonal=null;
        p.RaidFinalKey=null;
        p.RaidFinalGold=0;
        p.RaidFinalItems=[];
        p.OzmaRewards=p.PreyRewards=p.SiroccoRewards=p.CosmoFiendRewards=[];
        p.ExileRewards=p.ExileTalismanRewards=p.BlackCrowRewards=p.OculusRewards=[];
    }

    private static object ModernRun(GameSession p)=>p.SpecialRunKind switch
    {
        8=>p.Ozma,9=>p.Prey,10=>p.Sirocco,12=>p.CosmoFiend,_=>null
    };

    private static RaidRewardMode SiroccoRewardMode(GameSession winner)
    {
        var run=winner.Sirocco!;
        if(run.TrialMode)
            return run.SquadMode || winner.DungeonId is >=100000447 and <=100000476
                ? RaidRewardMode.Squad : RaidRewardMode.Guide;
        return run.FirstGate==SiroccoRun.HardGate || winner.DungeonId is (>=100000343 and <=100000372) or SiroccoRun.SkyCastle
            ? RaidRewardMode.Hard : RaidRewardMode.Normal;
    }

    private static RaidRewardMode OzmaRewardMode(uint dungeon)=>
        OzmaRun.IsGuideDungeon(dungeon) ? RaidRewardMode.Guide
        : OzmaRun.IsSquadDungeon(dungeon) ? RaidRewardMode.Squad
        : RaidRewardMode.Normal;

    private static RaidRewardMode CosmoRewardMode(uint dungeon)=>
        CosmoFiendWarRun.IsGuideMap(dungeon)||CosmoFiendWarRun.IsSoloMap(dungeon)
            ? RaidRewardMode.Guide : RaidRewardMode.Normal;

    private static RaidStageRewards RollRaidStage(GameSession winner,GameSession member,int stage,bool final)
    {
        switch(winner.SpecialRunKind)
        {
            case 8:
            {
                var mode=OzmaRewardMode(winner.DungeonId);
                return RaidRewardCatalog.RollChannels("ozma",mode,stage);
            }
            case 9:
            {
                // Both phases contribute to the personal minimum.
                uint id=(uint)member.Selected.Id;
                if(!winner.Prey.RewardEligible(id))return new(Array.Empty<(uint,uint)>(),Array.Empty<(uint,uint)>());
                var mode=winner.Prey.GuideMode?RaidRewardMode.Guide:RaidRewardMode.Normal;
                return RaidRewardCatalog.RollChannels("prey",mode,2);
            }
            case 10:
            {
                var run=winner.Sirocco;
                bool eligible=!final ||
                    (SiroccoRun.IsTeamMap(winner.DungeonId)
                        ? run.FlipEligible(member.Selected.Id)
                        : run.Cleared.Count>=2);
                if(!eligible)return new(Array.Empty<(uint,uint)>(),Array.Empty<(uint,uint)>());
                var mode=SiroccoRewardMode(winner);
                return RaidRewardCatalog.RollChannels("sirocco",mode,stage);
            }
            case 12:
            {
                var mode=CosmoRewardMode(winner.DungeonId);
                return RaidRewardCatalog.RollChannels("fiendwar",mode,1);
            }
            default:return new(Array.Empty<(uint,uint)>(),Array.Empty<(uint,uint)>());
        }
    }

    private static DateTimeOffset RaidStageStart(GameSession winner)=>ModernRun(winner) switch
    {
        SiroccoRun si=>si.PhaseStartedAt,
        OzmaRun oz=>oz.PhaseStartedAt,
        PreyRun pr=>pr.StartedAt,
        CosmoFiendWarRun cf=>cf.StartedAt,
        _=>DateTimeOffset.UtcNow
    };

    private static RaidRewardMode ActiveRewardMode(GameSession winner)=>winner.SpecialRunKind switch
    {
        8=>OzmaRewardMode(winner.DungeonId),
        9=>winner.Prey!.GuideMode?RaidRewardMode.Guide:RaidRewardMode.Normal,
        10=>SiroccoRewardMode(winner),
        12=>CosmoRewardMode(winner.DungeonId),
        _=>RaidRewardMode.Normal
    };

    private static bool RaidStageEligible(GameSession winner,GameSession p,int stage,bool final)
    {
        if(!final)return true;
        if(winner.SpecialRunKind==12 && winner.CosmoFiend is {Field:not null} war)
            return war.ClearCounts.GetValueOrDefault(p.Selected.Id)>0;
        if(winner.SpecialRunKind==9 && winner.Prey is {} prey)
        {
            return prey.RewardEligible((uint)p.Selected.Id);
        }
        if(winner.SpecialRunKind==10 && winner.Sirocco is {} si)
            return SiroccoRun.IsTeamMap(winner.DungeonId) ? si.FlipEligible(p.Selected.Id) : si.Cleared.Count>=2;
        return true;
    }

    private static bool RaidSplitsRewardChannels(GameSession winner)=>winner.SpecialRunKind switch
    {
        9=>winner.Prey is {Link.Team:true,GuideMode:false},
        12=>winner.CosmoFiend is {Link.Team:true} && CosmoFiendWarRun.IsRaidMap(winner.DungeonId),
        10=>SiroccoRewardMode(winner) is RaidRewardMode.Guide or RaidRewardMode.Normal or RaidRewardMode.Hard,
        8=>OzmaRewardMode(winner.DungeonId) is RaidRewardMode.Guide or RaidRewardMode.Normal,
        _=>false
    };

    // Sirocco guide and Ozma guide/normal deliver N588/N587 only after the
    // client confirms town return and the scene restore has been sent.
    private static bool RaidSettlesInTown(GameSession winner)=>winner.SpecialRunKind switch
    {
        9=>winner.Prey is {Link.Team:true,GuideMode:false},
        12=>winner.CosmoFiend is {Link.Team:true} && CosmoFiendWarRun.IsRaidMap(winner.DungeonId),
        10=>SiroccoRewardMode(winner)==RaidRewardMode.Guide || winner.Sirocco is {Link.Team:true},
        8=>OzmaRewardMode(winner.DungeonId) is RaidRewardMode.Guide or RaidRewardMode.Normal,
        _=>false
    };

    // Called once per cleared phase by the raid MarkCleared transition.
    // Every participating member receives a PVF-backed roll, persisted before
    // the native N588/N587 reward presentation; no automatic op71 claim.
    private async Task SettleRaidStageAsync(GameSession winner,int stage,bool final,int clearSeconds=-1)
    {
        var run=ModernRun(winner);
        if(run==null)return;
        var members=_online.Values.Where(p=>ReferenceEquals(ModernRun(p),run) &&
            p.GamePort==winner.GamePort && p.PartyId!=0 && p.SpecialRunPartyId==p.PartyId &&
            p.Selected!=null && p.Selected.AccountId==p.Account && CurrentPlayer(p)).ToArray();
        if(members.Length==0)return;
        var now=DateTimeOffset.UtcNow;
        if(final && !CloseRaidEntries(winner,members,true))
            _log.Write($"DIAG raid-close-failed kind={winner.SpecialRunKind}");
        await FlushOldRaidDrawsAsync(members,now);
        string key=(final?"raid-final:":"raid-p1:")+Guid.NewGuid().ToString("N");
        int seconds=clearSeconds>=0?clearSeconds:Math.Max(0,(int)(now-RaidStageStart(winner)).TotalSeconds);
        byte[] result=AntonPackets.Result(new AntonRaid{Phase=stage,ClearSeconds=seconds});
        bool deferred=RaidSettlesInTown(winner), split=RaidSplitsRewardChannels(winner);
        bool ozmaNextPhase=winner.SpecialRunKind==8 && !final && stage==1;
        var draw=new SiroccoDraw(key,now,result,(byte)stage,deferred,split,ozmaNextPhase);
        foreach(var p in members)draw.Add(p);
        var grantedMembers=new List<GameSession>();
        foreach(var p in members)
        {
            if(!RaidStageEligible(winner,p,stage,final))
            {
                _log.Write($"DIAG raid-reward-ineligible kind={winner.SpecialRunKind} stage={stage} char={p.Selected.Id}");
                continue;
            }
            var rewards=RollRaidStage(winner,p,stage,final);
            var items=rewards.All;
            if(items.Length==0)continue;
            int gold=(int)SettlementCardRound.RollGold(p.Selected.Level);
            CharRow row;
            bool granted=true;
            if(final)
            {
                row=_store.ReserveRaidCard(p.Selected,p.SpecialRunKind,key,items,gold,now,out granted);
                if(row==null)
                {
                    var fresh=_store.FindCharacter(p.Selected.Id);
                if(fresh!=null && fresh.AccountId==p.Account &&
                    CharStore.RaidDebitId(fresh)==CharStore.RaidDebitId(p.Selected))
                        row=_store.ReserveRaidCard(fresh,p.SpecialRunKind,key,items,gold,now,out granted);
                }
                if(row==null || !granted)
                {
                    _log.Write($"DIAG raid-reserve rejected char={p.Selected.Id} stage={stage} failed={row==null}");
                    continue;
                }
            }
            else
            {
                row=_store.ReserveRaidStage(p.Selected,key,items,gold);
                if(row==null)
                {
                    var fresh=_store.FindCharacter(p.Selected.Id);
                    if(fresh!=null && fresh.AccountId==p.Account)
                        row=_store.ReserveRaidStage(fresh,key,items,gold);
                }
                if(row==null)
                {
                    _log.Write($"DIAG raid-stage-reserve rejected char={p.Selected.Id} stage={stage}");
                    continue;
                }
            }
            ApplyTicketRow(p,row);
            grantedMembers.Add(p);
            p.RaidFinalKey=key;
            p.RaidFinalGold=(uint)gold;
            p.RaidFinalItems=items;
            draw.Items[p.Selected.Id]=items;
            draw.PartyItems[p.Selected.Id]=rewards.Party;
            draw.SquadItems[p.Selected.Id]=rewards.Squad;
            _log.Write($"DIAG raid-reward-roll kind={winner.SpecialRunKind} stage={stage} mode={ActiveRewardMode(winner)} char={p.Selected.Id} party=[{string.Join(",",rewards.Party.Select(r=>$"{r.Item}x{r.Count}"))}] squad=[{string.Join(",",rewards.Squad.Select(r=>$"{r.Item}x{r.Count}"))}] items=[{string.Join(",",items.Select(r=>$"{r.Item}x{r.Count}"))}]");
            if(final)
            {
                try { await SeasonRaidAsync(p); }
                catch(Exception e) { _log.Write($"season raid notification char={p.Selected?.Id} failed: {e.Message}"); }
            }
        }
        if(final)
        {
            StartRaidSale(run,winner.DungeonId,grantedMembers,now);
            foreach(var p in grantedMembers)
            {
                try{await WeeklyProgressAsync(p.Stream,p,WeeklyEvent.Raid,key);}
                catch(Exception e){_log.Write("weekly-raid "+e.GetType().Name);}
            }
        }
        foreach(var p in members)
        {
            try
            {
                // Deliver the reserved items on victory. The same draw's
                // Granted set prevents the result presentation from paying twice.
                if(final && (draw.FiendWarTeam || draw.PreyTeam))await GrantRaidDrawAsync(draw,p,now);
                if(final && !draw.FiendWarTeam && p.PartyId!=winner.PartyId)
                {
                    if(draw.PreyTeam){
                        p.PreDungeonTown=59;p.PreDungeonArea=2;p.PreDungeonX=550;p.PreDungeonY=230;p.PreDungeonDir=5;
                        if(p.Phase=="Town"){
                            p.Town=59;p.Area=2;p.X=550;p.Y=230;p.Dir=5;
                            p.KnownTownActors.Clear();
                            await SendTownAreaAsync(p.Stream,p);
                        }
                    }
                    if(p.Phase is "Dungeon" or "DungeonSelect")
                    {
                        if(p.SettlementStarted && !p.SettlementPublished)
                            await SpecialDispatchAsync(p,"raid-finish",46,[]);
                        await SpecialDispatchAsync(p,"raid-finish",42,[]);
                    }
                    await SendRaidClockAsync(p,now);
                    await SendDungeonCountsAsync(p.Stream,p);
                }
                else if(!final)
                {
                    await SendRaidClockAsync(p,now);
                    await SendDungeonCountsAsync(p.Stream,p);
                }
            }
            catch(Exception e) when(e is IOException or ObjectDisposedException or System.Net.Sockets.SocketException)
            {
                _log.Write($"DIAG raid-finish disconnected char={p.Selected.Id}");
            }
        }
        if(final)
        {
            foreach(var p in members.Where(p=>!draw.FiendWarTeam && p.PartyId!=winner.PartyId))
            {
                p.SpecialRunKind=0;p.SpecialRunPartyId=0;p.SpecialRunMembers=0;
                p.Ozma=null;p.Prey=null;p.Sirocco=null;p.CosmoFiend=null;
                p.DungeonId=0;p.MapId=0;p.AutoCardDue=default;p.PlayerDead=false;
                p.SettlementStarted=p.SettlementPublished=false;p.CardRound=null;
                ResetRaidCards(p);
            }
            await RefreshRaidClocksAsync(winner,now);
        }
        if(deferred)
        {
            foreach(var p in members.Where(p=>draw.Has(p) && (p.Phase=="Town" || draw.FiendWarTeam && p.SettlementPublished)))
                await BeginDeferredRaidDrawAsync(p,now);
            _log.Write($"DIAG raid-draw-deferred-wait key={key} stage={stage} members={draw.Members.Count}");
        }
        else
        {
            await DeliverImmediateRaidDrawAsync(draw,now);
        }
    }
}
