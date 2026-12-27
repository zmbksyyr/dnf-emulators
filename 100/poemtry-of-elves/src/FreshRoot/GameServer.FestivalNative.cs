using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Threading.Tasks;
namespace FreshRoot;

public sealed partial class CharStore
{
    internal NpcBuyResult BuyFestivalService(CharRow row,int id,uint qty,SeasonState st,FestivalOffer trade)
    {
        if(qty==0 || qty>100 || row.AccountId!=st.AccountId)return null;
        var inv=GetInventory(row);
        long output=id,amount=qty;
        if(trade!=null)
        {
            if(trade.Limit>0 && (!st.Take(FestivalShop.Key(trade),trade.Limit,(int)qty)))return null;
            if(!BladeSongConsume(inv,trade.Currency,trade.Price*(long)qty,new()))return null;
            output=trade.Item;amount=trade.Count*(long)qty;
        }
        else if(inv.Where(x=>x.ItemId==id).Sum(x=>x.Count)+qty>100)return null;
        var updates=new List<(int Slot,long Item,long Count)>();
        if(!BladeSongGrant(inv,output,amount,updates,GetExpansionExtraSlots(row)))return null;
        var saved=SaveSeason(row,st,inv);
        return saved==null?null:new(saved,updates.Last().Slot,output,amount);
    }
}
public sealed partial class GameServer
{
    private const int FestivalFirst=490009752, FestivalTradeStart=490009764, FestivalEnd=490009792;
    private bool ServiceEnabled(int action)=>action switch
    {
        0=>Activities.Active(Festival.Road),1=>Activities.Active(Festival.Other),2=>true,
        3=>Activities.Read().Events.Any(e=>Festival.Owns(e.Id)&&Activities.Active(e.Id)),
        4=>Activities.Active(4171),>=5 and <12=>Activities.Active(Festival.Mining),_=>false
    };
    private CharStore.NpcBuyResult BuyFestivalService(GameSession s,int id,uint qty)
    {
        if(s.Account!=s.Selected.AccountId || qty is 0 or >100)return null;
        FestivalOffer trade=null;
        if(id>=FestivalTradeStart){
            trade=FestivalShop.Offers[id-FestivalTradeStart];
            if(!Activities.Active(trade.Event))return null;
        }else if(!ServiceEnabled(id-FestivalFirst))return null;
        var st=_store.GetSeason(s.Account);st.Reset(DateTimeOffset.UtcNow);
        return _store.BuyFestivalService(s.Selected,id,qty,st,trade);
    }
    private async Task FestivalReport(GameSession s,CharStore.SeasonState st)
    {
        int N(string key)=>st.Counts.GetValueOrDefault(key);
        var mine=st.Mines;int zone=Math.Clamp(N("fest/zone"),0,Math.Max(0,mine.Zones.Count-1));
        string info="采矿尚未启动";
        if(mine.Zones.Count>0){
            var z=mine.Zones[zone];long now=DateTimeOffset.UtcNow.ToUnixTimeSeconds();mine.Advance(st,now,s.MineLoginMs);
            info=$"矿区 {zone+1}/{mine.Zones.Count}  晶炭 {mine.Coal}  工厂 Lv.{z.Factory}\n存量 {z.Stored}/{z.Capacity}  每小时 {z.Hourly(zone,now)}  最低追击者 Lv.{z.Units.Min()}\n今日熔炼 {N("d/mine/forge")}/{(mine.Zones.Count>=6?10:5)}";
        }
        string msg=$"畅玩探索 Lv.{Festival.Level(N("fest/xp"))}  虎虎新春 {Festival.TigerPaid.Take(12).Count(st.Counts.ContainsKey)}/12\n本周推荐图 {N("w/strong/clear")}/3  达标 {N("fest/strong")} 周\n今日裂缝 {N("d/fest/watcher")}/10  本周 {N("w/fest/watcher")}/50\n本周史诗之路 {N("w/fest/road")}/30  今日免费剩 {10-N("d/fest/free")}\n魂·异界次元等级 {Math.Max(1,N("fest/dimension-level"))}  阶段 {N("fest/dimension-tier")}/13  累计 {N("fest/other")}  金秋已购 {N("fest/buy/1999006")} 套\n"+info;
        var auction=await EnsureAuctionStateAsync();
        await _auctionLock.WaitAsync();
        try{
            const string title="活动进度与矿区报告";
            var old=auction.Mails.FirstOrDefault(m=>m.ToCharId==s.Selected.Id&&m.Sender=="活动中心"&&m.Title==title&&!m.Saved&&m.Items.Count==0&&m.Gold==0&&m.Cera==0);
            if(old==null)AppendAuctionMail(auction,s.Selected.Id,s.Account,"活动中心",title,msg,0,0,null);
            else{old.Body=msg;old.Read=false;old.CreatedAt=AuctionNow();old.ExpiresAt=old.CreatedAt+AuctionMailExpireDays*86400L;SaveAuctionState(auction);}
        }finally{_auctionLock.Release();}
        await AlarmMailboxAsync(s.Selected.Id);
    }
    private async Task FestivalUseAsync(Stream stream,GameSession s,byte[] body,ushort slot,long id,uint code)
    {
        Task Reject()=>SendAsync(stream,s,1,44,Packets.Fail(20),"festival-invalid44");
        int action=(int)id-FestivalFirst;
        if(!CurrentPlayer(s)||s.Phase!="Town"||s.Account!=s.Selected.AccountId||!ServiceEnabled(action)||(code!=0&&code!=id)){await Reject();return;}
        var before=s.Selected;var inv=CharStore.GetInventory(before);int at=inv.FindIndex(x=>x.Slot==slot&&x.ItemId==id&&x.Count>0);
        if(at<0){await Reject();return;}
        var item=inv[at];if(item.Count==1)inv.RemoveAt(at);else inv[at]=(slot,id,item.Count-1);
        var now=DateTimeOffset.UtcNow;var st=_store.GetSeason(s.Account);st.Reset(now);
        bool travel=action is 0 or 1 or 2 or 4;
        if(travel)
        {
            if(action==2?s.Town is not (138 or 144 or 135):
                before.Level<100||s.SpecialRunKind!=0||_parties.Members(s.PartyId).Count>1||
                action==1&&(CharStore.GetGrowType(before)>>4)<2||
                action==4&&!CharStore.GetCompletedQuests(before).Contains(8884u)){await Reject();return;}
            if(action!=2&&!inv.Any(x=>x.ItemId==FestivalFirst+2))st.Grant(FestivalFirst+2);
        }
        else if(action>=5)
        {
            var mine=st.Mines;int area=Math.Clamp(st.Counts.GetValueOrDefault("fest/zone"),0,Math.Max(0,mine.Zones.Count-1));
            if(mine.Zones.Count==0&&action!=5){await Reject();return;}
            if(action==11)st.Counts["fest/zone"]=(area+1)%mine.Zones.Count;
            else{
                int unit=action==7?mine.Zones[area].Units.IndexOf(mine.Zones[area].Units.Min()):action==9?2:0;
                try{
                    if(action==5)mine.Run(st,"mine-start",area,unit,now.ToUnixTimeSeconds(),s.MineLoginMs);
                    mine.Run(st,new[]{"mine-all","mine-up","mine-unit","mine-unlock","mine-buff","mine-smelt"}[action-5],area,unit,now.ToUnixTimeSeconds(),s.MineLoginMs);
                }
                catch(InvalidDataException){await Reject();return;}
                if(action==8)st.Counts["fest/zone"]=mine.Zones.Count-1;
            }
        }
        var saved=_store.SettleSeason(before,st,inv);
        if(saved==null){await Reject();return;}
        ApplyTicketRow(s,saved);
        await SendAsync(stream,s,1,44,new byte[]{1}.Concat(body.Take(11)).ToArray(),"festival-use44");
        await SendCraftChangesAsync(stream,s,before);
        if(action==3)await FestivalReport(s,st);
        if(action>=5){await PublishFestivalPanelsAsync(stream,s,st,Festival.Mining);await PublishFestivalPanelsAsync(stream,s,st,Festival.Tiger);}
        if(!travel)return;
        (s.Town,s.Area,s.X,s.Y)=action switch{0=>(144u,0u,590,345),1=>(138u,2u,870,260),4=>(135u,0u,490,260),_=>(38u,1u,450,234)};
        s.Dir=5;await TownBurstAsync(stream,s);await SyncTownPresenceAsync(s,36,Array.Empty<byte>());
    }
}
