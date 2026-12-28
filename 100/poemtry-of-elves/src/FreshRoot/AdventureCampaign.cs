using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Npgsql;
using static System.BitConverter;

namespace FreshRoot;

// V34 region 01..08. Dungeon ids are global, clear counts in N1881 are per region.
internal sealed class AdventureCampaign
{
    internal const int Size=50, Regions=8, Total=Size*Regions;
    public int Normal {get;set;}
    public int Hard {get;set;}
    internal bool Valid=>Normal is >=0 and <=Total && Hard is >=0 and <=Total && (Hard==0 || Normal==Total);
    internal int Cleared(int region,int difficulty)=>
        Math.Clamp((difficulty==0?Normal:Hard)-(region-1)*Size,0,Size);

    internal bool Allows(int region,int dungeon,int difficulty)
    {
        if(region is <1 or >Regions || difficulty is <0 or >1 || dungeon is <1 or >10400)return false;
        if(difficulty==1 && Normal<Total)return false;
        int index=dungeon-difficulty*10000;
        return index>(region-1)*Size && index<=region*Size && index<=(difficulty==0?Normal:Hard)+1;
    }

    // Region 01..08 [limit] sections in aradadventure/region/*.rgn.
    internal bool BladeDaily(int region,int dungeon,int difficulty) =>
        difficulty==2 && dungeon is >=20001 and <=20032 &&
        region==(dungeon-20001)/4+1 && Normal>=(region-1)*Size;

    internal bool Advance(AdventureRun run)
    {
        if(!Allows(run.Region,run.Dungeon,run.Difficulty))return false;
        int index=run.Dungeon-run.Difficulty*10000;
        if(index<=(run.Difficulty==0?Normal:Hard))return false;
        if(run.Difficulty==0)Normal=index;else Hard=index;
        return true;
    }
}

// Completed stages belong to the account. An active run needs the issuing
// session or its single, authenticated handoff. Blade daily never leaves it.
internal sealed record AdventureRun(string Account,int Actor,int Region,int Dungeon,int Difficulty,long Started)
{
    internal byte[] TeamRequest {get;init;}=[];
    internal int GameDay {get;init;}
    internal int Normal {get;init;}
    internal int Hard {get;init;}
    internal static bool Overlap(byte[] request,byte[] dispatch)
    {
        if(request.Length!=68 || dispatch.Length!=96)return true;
        for(int i=20;i<68;i+=12)
        {
            int hire=ToInt32(request,i),character=ToInt32(request,i+8);
            if(hire==0 && character==0)continue;
            for(int j=0;j<96;j+=12)
                if(ToInt32(dispatch,j)==hire && ToInt32(dispatch,j+8)==character)return true;
        }
        return false;
    }
    internal static bool Team(byte[] body,AdventureLedger data,HashSet<int> owned)
    {
        if(body.Length!=68)return false;
        var seen=new HashSet<(int,int)>();
        for(int offset=20;offset<68;offset+=12){
            int hire=ToInt32(body,offset),server=ToInt32(body,offset+4),character=ToInt32(body,offset+8);
            if(hire==0 && server==0 && character==0)continue;
            // V34 also sends hired mercenaries as (0,0,rosterId) in C1793.
            // Prefer an owned local character on collisions. Never map a foreign world.
            if(hire==0 && server==0 && character>0 && !owned.Contains(character)){
                hire=character;
                character=0;
            }
            if(hire!=0){
                if(hire<0 || server!=0 || character!=0 || !data.Hires.Any(h=>h.Id==hire))return false;
            }else if(server is not (0 or 1) || character<=0 || !owned.Contains(character))return false;
            if(!seen.Add((hire,character)))return false;
        }
        return seen.Count>0;
    }

    internal byte[] Summary(int award,bool first)
    {
        // Success byte, two display flags and four little-endian result fields.
        int seconds=(int)Math.Clamp((Environment.TickCount64-Started)/1000,0,int.MaxValue);
        return [1,(byte)(first?1:0),0,..GetBytes(seconds),..GetBytes(award),..GetBytes(0),..GetBytes(0)];
    }
}

public sealed partial class CharStore
{
    internal AdventureRun BeginAdventure(CharRow actor,byte[] request,bool allowBladeDaily=false)
    {
        if(request.Length!=68)return null;
        int region=ToInt32(request,0),dungeon=ToInt32(request,4),difficulty=ToInt32(request,12);
        var data=AdventureSnapshot(actor.AccountId);
        if(!data.Campaign.Allows(region,dungeon,difficulty) &&
            !(allowBladeDaily && data.Campaign.BladeDaily(region,dungeon,difficulty)))return null;
        var owned=ListCharacters(actor.AccountId).Where(c=>c.AccountId==actor.AccountId && ConquestBook.CanList(c))
            .Select(c=>c.Id).ToHashSet();
        if(!AdventureRun.Team(request,data,owned))return null;
        if(!allowBladeDaily && data.Conquest.Trips.Values.Any(t=>AdventureRun.Overlap(request,t.Members)))return null;
        return new(actor.AccountId,actor.Id,region,dungeon,difficulty,Environment.TickCount64)
        {
            TeamRequest=request.ToArray(),GameDay=AdventureLedger.Day(DateTimeOffset.UtcNow),
            Normal=data.Campaign.Normal,Hard=data.Campaign.Hard
        };
    }

    internal (AdventureLedger Ledger,int Award,bool First) FinishAdventure(CharRow actor,AdventureRun run,int outcome)
    {
        if(run==null || run.Account!=actor.AccountId || run.Actor!=actor.Id || outcome is <0 or >2)return default;
        var before=AdventureRead(actor.AccountId);
        var data=Ledger(before);
        if(!data.Campaign.Allows(run.Region,run.Dungeon,run.Difficulty))return default;
        if(outcome!=1 || !data.Campaign.Advance(run))return (data,0,false);
        // The client dgn tables contain no payout. Local rule: one account token per first clear.
        int award=data.Points[3]<10000?1:0;
        data.Points[3]+=award;
        AradGabriel.Encounter(data.Gabriel??=new(),AdventureServiceDay());
        if(AdventureSave(actor,actor,before,data)==null)return default;
        return (data,award,true);
    }
}

public sealed partial class GameServer
{
    private bool BladeDailyEligible(GameSession s,int dungeon,out CharStore.BladeSongState state)
    {
        state=null;
        if(dungeon is <20001 or >20032 || s.Selected?.Level!=100 || !BladeTownGuideEnabled(s) || !BladeTraveller(s))return false;
        state=_store.GetBladeSong(s.Account);
        var j=state.Journal;
        return state.CharId==s.Selected.Id && (j.AdventureDay!=CharStore.FatigueDay(DateTimeOffset.UtcNow) ||
              (j.AdventureDailyClears & (1u<<(dungeon-20001)))==0);
    }

    private async Task HandleAdventureBattleAsync(Stream stream,GameSession s,ushort op,byte[] body)
    {
        var actor=s.Selected;
        int id=body.Length>=8?ToInt32(body,4):0;
        Task Reject(string why)=>SendAsync(stream,s,1,op,[0,3,0],
            $"adventure-battle-rejected reason={why} char={actor?.Id} size={body.Length} stage={id}");
        if(!CurrentPlayer(s)){await Reject("session");return;}
        try{
            if(string.IsNullOrEmpty(_store.GetAdventureGroup(s.Account))){await Reject("group");return;}
            if(op==1793){
                if(s.Phase!="Town" || s.AdventureBattle!=null){await Reject("busy");return;}
                bool daily=id is >=20001 and <=20032;
                if(daily && !BladeDailyEligible(s,id,out _)){await Reject("daily");return;}
                var battle=_store.BeginAdventure(actor,body,daily);
                if(battle==null){
                    _log.Write($"adventure-start invalid char={actor.Id} fields={Convert.ToHexString(body.AsSpan(0,Math.Min(68,body.Length)))}");
                    await Reject("stage-or-team");return;
                }
                s.AdventureBattle=battle;
                await SendAsync(stream,s,1,op,[1],$"adventure-start char={actor.Id} region={battle.Region} stage={id}");
                return;
            }
            if(body.Length!=4){await Reject("length");return;}
            var run=s.AdventureBattle;
            int value=ToInt32(body,0);
            if(op==1876){
                if(value!=0 && value!=run?.Dungeon){await Reject("play-stage");return;}
                await SendAsync(stream,s,1,op,[1],$"adventure-play char={actor.Id} stage={value}");
                return;
            }
            if(run==null){await Reject("no-start");return;}
            if(run.Dungeon is >=20001 and <=20032)
            {
                s.AdventureBattle=null;
                if(value is <0 or >2 || run.Actor!=actor.Id || run.Account!=s.Account || s.Phase!="Town"
                   || !BladeDailyEligible(s,run.Dungeon,out var state)){await Reject("daily-result");return;}
                if(value==1){
                    var j=state.Journal;
                    string day=CharStore.FatigueDay(DateTimeOffset.UtcNow);
                    if(j.AdventureDay!=day){j.AdventureDay=day;j.AdventureDailyClears=0;}
                    j.AdventureDailyClears|=1u<<(run.Dungeon-20001);
                    Blade2021.Road(j,1);
                    RefreshBladeSongProgress(state,actor);
                    if(!_store.SaveBladeSong(state)){await Reject("daily-conflict");return;}
                }
                await SendAsync(stream,s,1,op,run.Summary(0,value==1),"blade-daily-result");
                if(value==1)await SendBladeSongInfoAsync(stream,s,state,refreshRoad:true);
                return;
            }
            var result=_store.FinishAdventure(actor,run,value);
            if(result.Ledger==null){await Reject("result");return;}
            s.AdventureBattle=null;
            if(result.First){
                if(result.Ledger.Gabriel?.Open==true)await PublishGabrielAsync(stream,s,result.Ledger);
                await SendAdventureRegionsAsync(stream,s,result.Ledger.Campaign);
                if(result.Award>0){
                    int balance=result.Ledger.Points[3];
                    await AdventureTokenAsync(stream,s,balance);
                    await SendAsync(stream,s,0,1343,[..GetBytes(balance-result.Award),..GetBytes(balance),3],"adventure-battle-points");
                }
            }
            await SendAsync(stream,s,1,op,run.Summary(result.Award,result.First),
                $"adventure-result char={actor.Id} stage={run.Dungeon} outcome={value} first={result.First} token={result.Award}");
        }catch(Exception e) when(e is IOException or JsonException or NpgsqlException or InvalidDataException or OverflowException){
            _log.Write($"adventure-battle op={op} char={actor.Id} error={e.GetType().Name}");
            await Reject("store");
        }
    }
}
