using System;
using System.Linq;
using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
namespace FreshRoot;

internal sealed partial class AdventureLedger
{
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public ChallengeLedger Challenges {get;set;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public PitBook Pits {get;set;}
}
internal sealed record PitBook(int Day)
{
    public Dictionary<int,int> Shallow {get;init;}=new();
    public Dictionary<int,bool> Deep {get;init;}=new();
    public Dictionary<int,Guid> Active {get;init;}=new();
}

public sealed partial class CharStore
{
    internal static int TrialDay()=>DateOnly.FromDateTime(DateTime.UtcNow.AddHours(2)).DayNumber;
    private static GriefTowerCN.State GriefRecord(CharRow row)=>
        (JsonNode.Parse(row.StateJson)["grief_tower_cn"]?.Deserialize<GriefTowerCN.State>()??new()).On(GriefTowerCN.Today());
    internal GriefTowerCN.Page GriefView(CharRow row)
    {
        var page=GriefRecord(row);
        if(page==null)return null;
        int used=ListCharacters(row.AccountId).Count(p=>GriefRecord(p)?.Tries>0);
        return new(page,used,GriefTowerCN.Limit(AdventureSnapshot(row.AccountId).Level));
    }
    internal CharRow ResetPit(CharRow row,int slot)
    {
        lock(_gate)
        {
            var team=AdventureData(row.AccountId);
            if(team.Data.Pits is not {} pit || pit.Day!=TrialDay() || !pit.Deep.GetValueOrDefault(row.Id) ||
                !AllowedBagPosition(row,10316420,slot) ||
                PrepareBagRemoval(row,[(0u,slot,10316420,1L)],out var bag) is not {} node ||
                WriteReceivedItems(row,node.ToJsonString(),bag) is not {} state)return null;
            pit.Deep.Remove(row.Id);
            pit.Active.Remove(row.Id);
            return CommitTeamAndCharacter(row,team,state,row.Level);
        }
    }

    internal CharRow StartTrial(GameSession s,uint id,byte difficulty,out SirocoQuestChain.Layout route)
    {
        route=null;
        var row=s.Selected;
        int day=TrialDay(),fatigue=0;
        var node=JsonNode.Parse(row.StateJson).AsObject();
        var bag=GetInventory(row);
        var done=QuestCatalog.EffectiveCompleted(row);
        bool valley=s.Town==38 && s.Area==5;
        var team=AdventureData(row.AccountId);
        long ticket=0;
        Guid token=Guid.NewGuid();
        if(GriefTowerCN.Handles(id))
        {
            if(!valley || row.Level<90 || !done.Contains(3280u) || GriefView(row) is not {Allowed:true} page ||
                id!=5115 && id!=page.Role.Dungeon)return null;
            if(page.Role.Tries>0)ticket=bag.Any(x=>x.ItemId==10161065)?10161065:4473;
            var record=page.Role with {Tries=page.Role.Tries+1,Entry=token};
            node["grief_tower_cn"]=JsonSerializer.SerializeToNode(record);
            s.Grief=new(row,record);
            route=s.Grief.Route;
        }
        else if(id==9608)
        {
            if(s.Town!=63 || s.Area!=0 || row.Level<95 ||
                !ListCharacters(row.AccountId).Any(c=>GetCompletedQuests(c).Contains(6308u)) ||
                team.Data.Challenges?.GatheringDenied(day,row.Id)!=null)return null;
            s.Gathering=new(row,day);
            route=s.Gathering.Route;
            token=s.Gathering.Entry;
        }
        else if(AbaddonCN.Resolve(id,difficulty) is {} area)
        {
            if(!valley || row.Level<(area.Deep?96:95) || !done.Contains(6071u) || team.Data.Pits?.Day>day)return null;
            if(team.Data.Pits?.Day!=day)team.Data.Pits=new(day);
            var pit=team.Data.Pits;
            if(area.Deep)
            {
                if(pit.Deep.GetValueOrDefault(row.Id))return null;
                if(pit.Deep.TryAdd(row.Id,false))fatigue=area.Fatigue;
            }
            else if(!pit.Shallow.ContainsKey(row.Id))
            {
                if(pit.Shallow.Count>=3)return null;
                pit.Shallow.Add(row.Id,0);
                fatigue=area.Fatigue;
            }
            s.Abaddon=new(area,row.Id,row.AccountId,day,difficulty);
            route=s.Abaddon.Route;
            token=s.Abaddon.Entry;
            pit.Active[row.Id]=token;
        }
        else if(id is 11006 or 11007 && BloodAltar.CanEnter(s,id))
        {
            string key=id==11006?"infinite_altar_entries":"ultimate_altar_entries";
            if(node["altar_entry_day"]?.GetValue<string>()!=GriefTowerCN.Today())
            {
                node["altar_entry_day"]=GriefTowerCN.Today();
                node["infinite_altar_entries"]=0;
                node["ultimate_altar_entries"]=0;
            }
            int used=node[key]?.GetValue<int>()??0;
            if(used is <0 or >=3)return null;
            node[key]=used+1;
            s.Altar=new(row.Id,id);
            route=s.Altar.Route();
        }
        else if((SoulTournament.PublicEvent(id)??SoulTournament.Find(id)) is {} rules)
        {
            uint step=0;
            if(id is 120 or 121)
            {
                if(!SoulTournament.CanCompete(s,rules,difficulty))return null;
                ticket=id==120?4726:4727;
                fatigue=2;
            }
            else if((step=SoulTournament.EligibleStep(row,rules))==0)return null;
            s.Tournament=new(rules,step,row.Id);
            route=new(0,id,rules.Map,rules.Map,0,[new(rules.Map,0,0,false)],0);
        }
        else return null;
        if(ticket!=0)
        {
            var payment=bag.FirstOrDefault(x=>x.ItemId==ticket && !EpicLocked(node,x.Slot));
            if(payment.Count<1 || !EpicSpend(node,bag,payment.Slot,ticket,1))return null;
        }
        if(fatigue>GetFatigue(row))return null;
        node["trial_admission"]=token;
        string state=WriteReceivedItems(row,node.ToJsonString(),bag);
        if(state==null)return null;
        if(fatigue>0)state=WithFatigue(state,GetFatigue(row)-fatigue);
        s.TrialCharacter=row.Id;
        s.TrialAdmission=token;
        return s.Abaddon==null?CommitCharacterState(row,state):CommitTeamAndCharacter(row,team,state,row.Level);
    }

    internal CharRow NextShonan(CharRow row)=>GetFatigue(row)<2?null:
        CommitCharacterState(row,WithFatigue(row.StateJson,GetFatigue(row)-2));

    internal CharRow FinishTrial(GameSession s,bool partial=false)
    {
        var row=s.Selected;
        var node=JsonNode.Parse(row.StateJson).AsObject();
        if(node["trial_admission"]?.GetValue<Guid>()!=s.TrialAdmission || s.TrialAdmission==Guid.Empty)return null;
        var bag=GetInventory(row);
        var team=AdventureData(row.AccountId);
        bool Give(long item,int count)=>count==0 || PlaceInBag(row,bag,item,count,out _);
        if(s.Grief is {} grief)
        {
            if(!grief.Won(s) || grief.Start.Entry!=s.TrialAdmission)return null;
            foreach(var reward in grief.Prizes)if(!Give(reward.Item,(int)reward.Count))return null;
            node["grief_tower_cn"]=JsonSerializer.SerializeToNode(grief.Start with {Passed=grief.Start.Floor,Cleared=true,Entry=Guid.Empty});
        }
        else if(s.Gathering is {} match)
        {
            if(!match.Won(s) || !(team.Data.Challenges??=new()).RecordGathering(match.Day,row.Id,TrialDay()))return null;
            foreach(var reward in match.Prize())if(!Give(reward.Key,reward.Value))return null;
        }
        else if(s.Abaddon is {} pit)
        {
            var book=team.Data.Pits;
            if(book?.Day!=pit.Day || book.Active.GetValueOrDefault(row.Id)!=pit.Entry || !partial && !pit.Won(s))return null;
            if(pit.Source.Deep)
            {
                if(partial || book.Deep.GetValueOrDefault(row.Id) || !Give(10313060,pit.Source.Stage switch {3=>14,4=>18,_=>20}))return null;
                book.Deep[row.Id]=true;
            }
            else
            {
                int count=0;
                for(int i=book.Shallow[row.Id]+1;i<=pit.Depth;i++)count+=i>=9?20:i>=5?10:0;
                if(!Give(490014289,count))return null;
                book.Shallow[row.Id]=Math.Max(book.Shallow[row.Id],pit.Depth);
            }
            if(!partial)book.Active.Remove(row.Id);
        }
        else if(s.Tournament is {} duel)
        {
            if(!duel.Crowned || !Give(duel.Rules.Material,duel.PublicMatch?(int)duel.PrizeCount:1))return null;
            if(!duel.PublicMatch)ProveObjective(node,duel.Quest);
        }
        else if(s.Altar?.Won!=true)return null;
        if(!partial)node.Remove("trial_admission");
        var state=WriteReceivedItems(row,node.ToJsonString(),bag);
        if(state==null)return null;
        if(s.Tournament is {PublicMatch:true} shonan && row.Level<100)
        {
            ulong total=Math.Min(TotalExpForLevel(100),Math.Max(GetExp(row),TotalExpForLevel(row.Level))+shonan.PrizeExp);
            int level=LevelForTotalExp(total);
            return CommitCharacterState(row,WithExpAndLevel(state,total,level),level:level);
        }
        return s.Gathering!=null || s.Abaddon!=null?CommitTeamAndCharacter(row,team,state,row.Level):CommitCharacterState(row,state);
    }
}
