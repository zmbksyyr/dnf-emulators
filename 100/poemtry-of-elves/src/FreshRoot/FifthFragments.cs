using System;
using System.Linq;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
namespace FreshRoot;

internal sealed partial class AdventureLedger
{
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public int[] CompassFragments {get;set;}
}

public sealed partial class CharStore
{
    internal int[] FragmentBalance(CharRow row)=>AdventureSnapshot(row.AccountId).CompassFragments;

    internal CharRow SettleFragments(GameSession s,MiangRunState run)
    {
        var row=s.Selected;
        if(!s.SettlementStarted || s.DungeonEnteredAt==default || s.DungeonId!=run.Compass.DungeonId ||
            !run.Compass.Party || run.Compass.Damaged || run.Loading!=null || row.AccountId!=s.Account)return null;
        lock(_gate)
        {
            var root=JsonNode.Parse(row.StateJson);
            long admission=s.DungeonEnteredAt.UtcTicks;
            if((root["miang_fragment_admission"]?.GetValue<long>()??0)>=admission)return null;
            var team=AdventureData(row.AccountId);
            var wallet=team.Data.CompassFragments??=new int[4];
            int index=run.Compass.Floor switch {<=5=>0,<=8=>1,<=13=>2,_=>3};
            int amount=1;
            if(!run.Compass.Special)
            {
                amount=Random.Shared.Next(1,3);
                foreach(byte option in run.Options)
                {
                    if(option==0 || !MiangCatalog.Current.Data.Effects.TryGetValue(option,out var effect))continue;
                    int percent=effect.Type=="PartyCompassAdditionalDrop"?effect.Value:0;
                    foreach(var c in effect.Components)if(c.Type=="PartyCompassAdditionalDrop")percent+=c.Value;
                    if(percent<=0)continue;
                    int rolls=percent/100+(Random.Shared.Next(100)<percent%100?1:0);
                    for(int i=0;i<rolls;i++)amount+=Random.Shared.Next(1,3);
                }
            }
            if(wallet.Length!=4 || wallet[index]<0 || wallet[index]>int.MaxValue-amount)return null;
            wallet[index]+=amount;
            root["miang_fragment_admission"]=admission;
            return CommitTeamAndCharacter(row,team,root.ToJsonString(),row.Level);
        }
    }

    private NpcBuyResult ExchangeFragments(CharRow row,long item,uint quantity,long cost)
    {
        lock(_gate)
        {
            int index=(int)item-490017338;
            var team=AdventureData(row.AccountId);
            var wallet=team.Data.CompassFragments??=new int[4];
            if(wallet.Length!=4 || wallet[index]<0 || cost<=0 || cost>int.MaxValue)return null;
            int fromTeam=Math.Min(wallet[index],(int)cost);
            int need=(int)cost-fromTeam;
            var root=JsonNode.Parse(row.StateJson).AsObject();
            var bag=GetInventory(row);
            foreach(var entry in bag.Where(x=>x.ItemId==item-4 && !EpicLocked(root,x.Slot)).ToArray())
            {
                if(need==0)break;
                int count=(int)Math.Min(need,entry.Count);
                if(!EpicSpend(root,bag,entry.Slot,entry.ItemId,count))return null;
                need-=count;
            }
            if(need!=0 || !PlaceInBag(row,bag,item,(int)quantity,out var place))return null;
            var state=WriteReceivedItems(row,root.ToJsonString(),bag);
            if(state==null)return null;
            wallet[index]-=fromTeam;
            var next=CommitTeamAndCharacter(row,team,state,row.Level);
            return next==null?null:new NpcBuyResult(next,place.Slot,item,quantity);
        }
    }
}
