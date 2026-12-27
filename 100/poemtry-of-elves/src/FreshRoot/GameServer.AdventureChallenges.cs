using System;
using System.Linq;
using System.IO;
using System.Text.Json.Serialization;
using System.Threading.Tasks;
namespace FreshRoot;

internal sealed partial class ChallengeLedger
{
    public int Featured {get;set;}
    public int LoginDay {get;set;}
    public int Consecutive {get;set;}
}

public sealed partial class CharStore
{
    internal CharRow ChallengeProgress(CharRow row,int category=0,GameSession clear=null,bool login=false)
    {
        lock(_gate)
        {
            var team=AdventureData(row.AccountId);
            var data=team.Data.Challenges??=new();
            bool changed=false;
            var roster=ListCharacters(row.AccountId);
            if(!roster.Contains(row))return null;
            if(category!=0)
            {
                var rules=ChallengeCatalog.Rules.Where(r=>r.Category==category).ToArray();
                if(rules.Length==0 || rules.Any(r=>!data.Finished.ContainsKey(r.Id)))return null;
                data.Featured=category;
                return CommitTeamAndCharacter(row,team,row.StateJson,row.Level);
            }
            int today=TrialDay();
            if(login && today>data.LoginDay)
            {
                data.Consecutive=data.LoginDay+1==today?data.Consecutive+1:1;
                data.LoginDay=today;
                changed=true;
            }
            var done=roster.ToDictionary(c=>c.Id,c=>GetCompletedQuests(c).ToHashSet());
            foreach(var rule in ChallengeCatalog.Rules)
            {
                switch(rule.Kind)
                {
                    case "adventure level":data.Observe(rule,team.Data.Level);break;
                    case "create character":data.Observe(rule,roster.Count(c=>c.Level==100));break;
                    case "continuous login":data.Observe(rule,data.Consecutive);break;
                    case "quest clear":data.Observe(rule,done.Values.Count(q=>q.Contains((uint)rule.Sub)));break;
                    case "get title":data.Observe(rule,roster.Count(c=>(rule.Category!=2001 || c.Level==100) &&
                        rule.Conditions.All(id=>done[c.Id].Contains((uint)id))));break;
                    case "evildom war clear" when rule.Category==2008:
                        data.Observe(rule,data.GatheringStreakAt(today));break;
                    case "specific dungeon clear" when clear!=null && rule.Conditions.Contains((int)clear.DungeonId):
                    case "miang devil palace dungeon clear" when clear?.MiangRun?.Cleared==true:
                    case "prey clear" when clear?.SpecialRunKind==9 && clear.Prey?.Finished==true:
                        data.Add(rule);break;
                }
            }
            if(!data.Dirty && !changed)return row;
            return CommitTeamAndCharacter(row,team,row.StateJson,row.Level);
        }
    }
    internal CharRow ReceiveChallenges(CharRow row)
    {
        lock(_gate)
        {
            var team=AdventureData(row.AccountId);
            if(team.Data.Challenges is not {} log)return row;
            var bag=GetInventory(row);
            bool changed=false;
            foreach(var rule in ChallengeCatalog.Rules)
            {
                if(rule.Item<=0 || rule.Quantity<=0 || !log.Finished.ContainsKey(rule.Id) || log.Claimed.Contains(rule.Id))continue;
                if(!PlaceInBag(row,bag,rule.Item,rule.Quantity,out _))continue;
                log.Claimed.Add(rule.Id);
                changed=true;
            }
            if(!changed)return row;
            var state=WriteReceivedItems(row,row.StateJson,bag);
            return state==null?null:CommitTeamAndCharacter(row,team,state,row.Level);
        }
    }
    internal byte[] ChallengePacket(string account,bool visit)
    {
        var data=AdventureSnapshot(account).Challenges??new();
        return Packets.AdventureChallenges(ChallengeCatalog.Rules.Select(data.View).ToArray(),data.Featured,visit);
    }
}

public sealed partial class GameServer
{
    private async Task PublishChallengesAsync(Stream stream,GameSession s,bool visit=false,string account=null)
    {
        if(!CurrentPlayer(s))return;
        if(!visit && s.Phase=="Town" && _store.ReceiveChallenges(s.Selected) is {} saved && saved!=s.Selected)
            await SendObjectiveAsync(stream,s,saved);
        await SendAsync(stream,s,0,(ushort)(visit?1773:1763),_store.ChallengePacket(account??s.Account,visit),"adventure-challenges");
    }
}
