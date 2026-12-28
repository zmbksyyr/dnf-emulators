using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using System.Threading.Tasks;
namespace FreshRoot;

// V34 mileageshop_chn.etc: one price per commodity line, not per unit.
public static class MileageShop
{
    public sealed record Offer(int Item, int Count, int Price, int Limit=0, string Window="all/", int Credit=0);
    public static readonly IReadOnlyDictionary<uint,Offer> Offers = new Dictionary<uint,Offer>
    {
        [1000288]=new(490710931,1,0,1,"w/",50),
        [1000289]=new(490710932,1,0,1,"d/",20),
        [1000292]=new(490710922,1,1500,1),
        [1000293]=new(490710935,1,3500,1),
        [1000294]=new(490710936,1,2000,1),
        [1000295]=new(490710937,1,1500,2),
        [1000296]=new(490710938,1,2500,1),
        [1000297]=new(490710939,1,10),
        [1000298]=new(490710939,10,100),
        [1000299]=new(490710940,1,100,20,"w/"),
        [1000300]=new(490710941,1,200,1,"w/"),
        [1000301]=new(490710945,1,50),
        [1000302]=new(490710945,10,500)
    };
    public static int Earn(uint code,long price) => code switch
    {
        100817 => 2,
        100882 => 2,
        100539 => 2,
        100540 => 2,
        100541 => 2,
        100537 => 2,
        100538 => 2,
        103938 => 0,
        103939 => 0,
        103940 => 0,
        103941 => 0,
        106198 => 3,
        106199 => 28,
        106200 => 118,
        106201 => 230,
        106051 or 106052 or 106053 or 106054 or 106055 or 106043 or 106044 or 106045 or 106047 or 106048 or 1999001 or 1999002 => (int)(price/100),
        _ => checked((int)(price*3/100))
    };
}
public sealed partial class CharStore
{
    public CharRow RedeemMileage(CharRow row,uint[] codes,DateTimeOffset now,out string reason)
    {
        reason="invalid";
        if(row==null || codes.Length is <1 or >32)return null;
        var state=GetSeason(row.AccountId);
        state.Reset(now);
        var inv=GetInventory(row);
        int cost=0,credit=0;
        foreach(var code in codes)
        {
            if(!MileageShop.Offers.TryGetValue(code,out var offer))return null;
            if(offer.Limit>0 && !state.Take(offer.Window+"mileage/"+code,offer.Limit))
            { reason="limit";return null; }
            cost+=offer.Price;
            credit+=offer.Credit;
            if(offer.Credit==0 && !BladeSongGrant(inv,offer.Item,offer.Count,new(),GetExpansionExtraSlots(row)))
            { reason="full";return null; }
        }
        if(state.Mileage<cost || state.Mileage-cost>int.MaxValue-credit){ reason="balance";return null; }
        state.Mileage=state.Mileage-cost+credit;
        reason="conflict";
        var saved=SaveSeason(row,state,inv);
        if(saved!=null)reason="ok";
        return saved;
    }
    private CharRow SaveMileagePurchase(CharRow row,string next,int cost,int credit,bool weddingDiscount=false,SeasonState season=null,ExpeditionSnapshot? team=null)
    {
        if(team==null&&season==null&&credit<=0&&!weddingDiscount)return CommitCharacterState(row,next,cost);
        var state=season??GetSeason(row.AccountId);
        if(weddingDiscount&&!state.Take("all/wedding/102401"))return null;
        credit=Math.Min(credit,Math.Max(0,20000-state.MileageCash));
        if(team==null&&season==null&&credit==0&&!weddingDiscount)return CommitCharacterState(row,next,cost);
        state.MileageCash+=credit;
        state.Mileage=checked(state.Mileage+credit);
        return CommitSeasonState(row,state,row with{StateJson=next},cost,team);
    }
}
public sealed partial class GameServer
{
    private async Task SendMileageAsync(Stream stream,GameSession s)
    {
        if(!CurrentPlayer(s))return;
        var state=_store.GetSeason(s.Account);
        var data=new List<byte>();
        Wire.PutU32(data,(uint)state.Mileage);
        Wire.PutU32(data,(uint)state.MileageCash);
        Wire.PutU32(data,(uint)state.Counts.GetValueOrDefault("d/mileage"));
        await SendAsync(stream,s,0,428,data.ToArray(),"mileage428");
    }
    private async Task HandleMileageAsync(Stream stream,GameSession s,byte[] body)
    {
        var ids=new List<uint>();
        bool valid=CurrentPlayer(s)&&s.Phase=="Town"&&body.Length>=19&&body[0]==1&&body[1]==0&&
            body[2] is >=1 and <=32&&body[3]==0&&body.Length==4+15*body[2];
        if(valid)for(int i=4;i<body.Length;i+=15)
        {
            var code=BitConverter.ToUInt32(body,i+3);
            ids.Add(code);
            if(body[i]!=0 || BitConverter.ToUInt64(body,i+7)!=0 || !MileageShop.Offers.ContainsKey(code))
            {valid=false;break;}
        }
        if(valid)await EnsureBackpackInitAsync(stream,s);
        var before=s.Selected;
        string reason="request";
        var next=valid?_store.RedeemMileage(before,ids.ToArray(),DateTimeOffset.UtcNow,out reason):null;
        _log.Write($"DIAG mileage64 char={before?.Id} ids={string.Join(",",ids)} result={reason}");
        if(next==null)
            await SendAsync(stream,s,1,64,Packets.CashShopRejected(20,ids.FirstOrDefault()),"mileage-reject64");
        else
        {
            ApplyTicketRow(s,next);
            if(ids.Count==1)await SendAsync(stream,s,1,64,Packets.CashShopPurchased(ids[0],0,0),"mileage-purchased64");
            else await SendBasketResultsAsync(stream,s,ids.ToArray(),"mileage-purchased64");
            await SendCraftChangesAsync(stream,s,before);
        }
        await SendMileageAsync(stream,s);
    }
}