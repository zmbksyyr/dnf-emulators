using System;
using System.Linq;
using System.Threading.Tasks;

namespace FreshRoot;
public sealed partial class GameServer
{
    // Keep the raid UI's state and remaining-time notification together.
    // The original run owns the deadline, including the intermission.
    private async Task SendRaidClockAsync(GameSession s,DateTimeOffset now,bool force=true,bool refreshMaps=false)
    {
        var run=ModernRun(s);
        if(run==null || s.Stream==null || s.PartyId==0 || s.SpecialRunPartyId!=s.PartyId)return;
        var timer=run switch{
            OzmaRun a=>a.TimerPacket(now), PreyRun b=>b.TimerPacket(now),
            SiroccoRun c=>c.TimerPacket(now), CosmoFiendWarRun d=>d.TimerPacket(now),
            _=>null
        };
        if(timer==null)return;
        int left=BitConverter.ToInt32(timer,9);
        uint due=BitConverter.ToUInt32(timer,5);
        bool pause=run is SiroccoRun {InBreak:true} or OzmaRun {InBreak:true};
        bool finished=run is SiroccoRun {Finished:true} or OzmaRun {Finished:true} or PreyRun {Finished:true} or CosmoFiendWarRun {Finished:true};
        byte phase=run is SiroccoRun {Phase:2} or OzmaRun {Phase:2} or PreyRun {Phase:2}?(byte)1:(byte)0;
        var state=finished?AntonState.Reward:left==0?AntonState.Failed:pause?AntonState.Intermission:AntonState.Fighting;
        if(s.Anton is {} raid){raid.State=state;raid.Phase=phase;}
        if(run is OzmaRun && !finished && left>0 && s.Phase=="Town" && !force)
            await SyncOzmaMeterAsync(s,"tick");
        if(!force && s.RaidClockDue==due && s.RaidClockPhase==phase && s.RaidClockState==state){
            if(refreshMaps && !finished && left>0){
                await SendLinkedMapsAsync(s,run);
                await SyncRaidMarksAsync(s,run);
            }
            return;
        }
        if(run is SiroccoRun {Phase:2} && s.RaidClockPhase==0)
            await SendToSessionAsync(s,0,581,Array.Empty<byte>(),"sirocco-phase2-prepare581");
        await SendToSessionAsync(s,0,574,[(byte)state,phase],"raid-clock574");
        await SendToSessionAsync(s,0,583,timer,"raid-clock583");
        await SendToSessionAsync(s,0,584,AntonPackets.Remaining(timer[0],left),$"raid-remaining584 char={s.Selected?.Id} phase={phase} seconds={left}");
        if(!finished && left>0 && run is not OzmaRun)await SendLinkedMapsAsync(s,run);
        // N574 creates the map panel; replay the full roster after initialization,
        // including when the squad returns to town or explicitly synchronizes.
        if(!finished && left>0 && (run,s.Anton?.RaidType) is
            (SiroccoRun,6) or (OzmaRun,7) or (PreyRun,3) or (CosmoFiendWarRun,2)){
            var seats=DisplayRoster(s);
            await BindRaidRosterAsync(s,seats);
            _log.Write($"DIAG raid-map-roster viewer={s.Selected.Id} seats={string.Join(",",seats.Select(x=>$"{x.Row.Id}@{x.Squad}.{x.Position}"))}");
        }
        if(!finished && left>0 && run is OzmaRun)await SendLinkedMapsAsync(s,run);
        await SyncRaidMarksAsync(s,run,replay:true);
        s.RaidClockDue=due;s.RaidClockPhase=phase;s.RaidClockState=state;
    }

    private async Task RefreshRaidClocksAsync(GameSession s,DateTimeOffset now)
    {
        var run=ModernRun(s);
        if(run==null)return;
        if(run is PreyRun {Failed:true} or CosmoFiendWarRun {Failed:true} or OzmaRun {Failed:true} or SiroccoRun {Failed:true})
        {
            if(!CloseRaidEntries(s,LinkedPlayers(s).ToArray(),true))_log.Write("DIAG raid-loss-close-failed");
        }
        else SyncRaidPhaseDebits(s,run);
        foreach(var peer in _online.Values.Where(p=>p.GamePort==s.GamePort && CurrentPlayer(p) && ReferenceEquals(ModernRun(p),run)))
            await SendRaidClockAsync(peer,now,force:false,refreshMaps:true);
    }
}
