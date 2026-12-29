using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class GameServer
{
    private const string BidHold="raid_bid_hold";
    private sealed record Bidder(int Id,string Account);
    private sealed class RaidSale(int port,Bidder[] participants,AssaultAuction.Lot[] lots,DateTimeOffset now)
    {
        internal readonly int Port=port;
        internal readonly Bidder[] Players=participants;
        internal readonly AssaultAuction.Lot[] Lots=lots;
        internal readonly string Id=Guid.NewGuid().ToString("N");
        internal readonly Dictionary<int,GameSession> Shown=new();
        internal int Index;
        internal bool Started,Open,TeamPresentation;
        internal DateTimeOffset PreviewAfter;
        internal int High,Price;
        internal DateTimeOffset Due=now.AddSeconds(90);
        internal string Key=>Id+"-"+Index;
        internal bool Includes(GameSession s)=>s.GamePort==Port && s.Selected!=null &&
            Players.Any(p=>p.Id==s.Selected.Id && p.Account==s.Account);
    }
    private readonly List<RaidSale> _sales=new();
    private readonly ConditionalWeakTable<object,RaidSale> _saleRuns=new();

    private static int LootPool(object run,uint final)=>run switch
    {
        SiroccoRun {Finished:true,TrialMode:false,FirstGate:SiroccoRun.HardGate}
            when SiroccoDungeons.IsPhase2Final(final) && SiroccoRun.IsTeamMap(final)=>0,
        OzmaRun {Finished:true,ChaosLevel:>=1 and <=3} oz when OzmaRun.IsPhase2Final(final) &&
            !OzmaRun.IsGuideDungeon(final) && !OzmaRun.IsSquadDungeon(final)=>oz.ChaosLevel,
        _=>-1
    };
    private void StartRaidSale(object run,uint final,List<GameSession> granted,DateTimeOffset now)
    {
        int pool=LootPool(run,final);
        if(pool<0 || granted.Count is <1 or >16 || _saleRuns.TryGetValue(run,out _))return;
        var players=granted.Select(p=>new Bidder(p.Selected.Id,p.Account)).OrderBy(p=>p.Id).ToArray();
        if(players.Select(p=>p.Account).Distinct().Count()!=players.Length ||
            _sales.Any(sale=>sale.Players.Intersect(players).Any()))return;
        var sale=new RaidSale(granted[0].GamePort,players,AssaultAuction.Roll(pool,CharStore.PreyWeek(now)),now);
        sale.TeamPresentation=run is OzmaRun {Link.Team:true} or SiroccoRun {Link.Team:true};
        _saleRuns.Add(run,sale);
        _sales.Add(sale);
        _=RunRaidSaleAsync(sale);
    }

    // The clock belongs to the raid. It also closes a paid lot with no active sockets.
    private async Task RunRaidSaleAsync(RaidSale sale)
    {
        while(true)
        {
            await Task.Delay(500);
            await _testCommandGate.WaitAsync();
            try
            {
                if(!_sales.Contains(sale))return;
                _testCommandContext.Value=true;
                await AdvanceRaidSaleAsync(sale,DateTimeOffset.UtcNow);
            }
            catch(Exception ex){_log.Write("raid-sale: "+ex.GetType().Name);}
            finally{_testCommandContext.Value=false;_testCommandGate.Release();}
        }
    }

    private GameSession BidSession(Bidder buyer)=>
        _online.TryGetValue(buyer.Id,out var p) && p.Account==buyer.Account && CurrentPlayer(p)?p:null;
    private bool AtSale(GameSession p,RaidSale sale)=>p!=null && CurrentPlayer(p) && sale.Includes(p) &&
        p.Phase=="Town" && p.SpecialRunKind==0 && p.RaidDraw==null && p.Stream!=null;
    private static bool Held(JsonObject root,RaidSale sale)=>
        root[BidHold] is JsonObject hold && hold["id"]?.GetValue<string>()==sale.Key &&
        hold["price"]?.GetValue<int>()==sale.Price && hold["item"]?.GetValue<uint>()==sale.Lots[sale.Index].Item;

    private async Task ReturnOrphanBidAsync(GameSession p)
    {
        var row=p.Selected;
        if(!row.StateJson.Contains(BidHold,StringComparison.Ordinal))return;
        var root=JsonNode.Parse(row.StateJson).AsObject();
        if(root[BidHold] is not JsonObject hold || hold["id"]?.GetValue<string>() is not {} id ||
            hold["price"]?.GetValue<int>() is not int price || price is <=0 or >100000000 ||
            _sales.Any(x=>x.Key==id && x.High==row.Id))return;
        root.Remove(BidHold);
        CharStore.QueueFourth(root,"refund:"+id,"竞拍退还",0,price);
        var saved=row with {StateJson=root.ToJsonString()};
        if(_store.CommitPartyStates([row],[saved]))ApplyTicketRow(p,saved);
        await DeliverFourthMailAsync(p);
    }

    private async Task<bool> SaveBidsAsync(CharRow[] before,JsonObject[] roots)
    {
        var after=before.Select((row,i)=>row with {StateJson=roots[i].ToJsonString()}).ToArray();
        if(!_store.CommitPartyStates(before,after))return false;
        foreach(var row in after)
            if(BidSession(new(row.Id,row.AccountId)) is {} p)ApplyTicketRow(p,row);
        foreach(var row in after)
        {
            if(BidSession(new(row.Id,row.AccountId)) is not {} p)continue;
            try
            {
                await SendToSessionAsync(p,0,14,Packets.GoldWallet14((uint)CharStore.GetGold(row)),"raid-sale-wallet");
                await DeliverFourthMailAsync(p);
            }
            catch(Exception ex){_log.Write("raid-sale-delivery "+ex.GetType().Name);}
        }
        return true;
    }

    private async Task<bool> RaiseBidAsync(GameSession s,RaidSale sale,int price)
    {
        var row=s.Selected;
        int gold=CharStore.GetGold(row);
        var lot=sale.Lots[sale.Index];
        if(price<lot.Cost || price<=sale.Price || price>100000000 || sale.High==row.Id || gold<price)return false;
        var root=JsonNode.Parse(row.StateJson).AsObject();
        if(root.ContainsKey(BidHold))return false;
        root["gold"]=gold-price;
        root[BidHold]=new JsonObject{["id"]=sale.Key,["price"]=price,["item"]=lot.Item};
        if(sale.High==0)
        {
            if(!await SaveBidsAsync([row],[root]))return false;
        }
        else
        {
            var old=_store.FindCharacter(sale.High);
            if(old==null || !sale.Players.Contains(new Bidder(old.Id,old.AccountId)))return false;
            var refund=JsonNode.Parse(old.StateJson).AsObject();
            if(!Held(refund,sale))return false;
            refund.Remove(BidHold);
            int previous=CharStore.GetGold(old);
            if(previous<=int.MaxValue-sale.Price)refund["gold"]=previous+sale.Price;
            else CharStore.QueueFourth(refund,"return:"+sale.Key+":"+sale.Price,"竞拍退还",0,sale.Price);
            if(!await SaveBidsAsync([row,old],[root,refund]))return false;
        }
        sale.High=row.Id;sale.Price=price;
        return true;
    }

    private async Task<CharRow> ClosePaidLotAsync(RaidSale sale)
    {
        var rows=sale.Players.Select(p=>_store.FindCharacter(p.Id)).ToArray();
        if(rows.Where((p,i)=>p==null || p.AccountId!=sale.Players[i].Account).Any())return null;
        var roots=rows.Select(p=>JsonNode.Parse(p.StateJson).AsObject()).ToArray();
        int index=Array.FindIndex(rows,r=>r.Id==sale.High);
        if(index<0 || !Held(roots[index],sale))return null;
        roots[index].Remove(BidHold);
        int n=rows.Length-1,rank=0;
        for(int i=0;i<rows.Length;i++)
        {
            if(i==index)
                CharStore.QueueFourth(roots[i],"loot:"+sale.Key,"攻坚竞拍",(int)sale.Lots[sale.Index].Item,0);
            else
            {
                int gold=sale.Price/n+(rank++<sale.Price%n?1:0);
                if(gold>0)CharStore.QueueFourth(roots[i],"share:"+sale.Key,"竞拍分红",0,gold);
            }
        }
        return await SaveBidsAsync(rows,roots)?rows[index]:null;
    }
    private static byte[] BidItem(uint item,int price)
    {
        var start=new List<byte>();
        Wire.PutU32(start,item);Wire.PutU32(start,item==0 ? 0u : 1u);Wire.PutI32(start,price);
        return start.ToArray();
    }

    // The timer never charges or delivers an item. Login, a character change,
    // leaving the channel, the next dungeon or a timeout voids unclaimed lots.
    private static byte[] BidResult(CharRow row,int index,int gold,byte result)
    {
        var data=new List<byte>{1};
        Wire.PutU16(data,(ushort)(row?.Id??0));
        PutDStr(data,row?.Name??"",31);
        data.Add((byte)index);
        Wire.PutI32(data,gold);Wire.PutI32(data,0);Wire.PutI32(data,gold);
        data.Add(result);
        return data.ToArray();
    }


    private async Task NotifySaleAsync(RaidSale sale,byte type,ushort op,byte[] data)
    {
        foreach(var p in sale.Players.Select(BidSession).Where(p=>AtSale(p,sale)))
            try{await SendToSessionAsync(p,type,op,data,"raid-sale");}
            catch(Exception ex) when(ex is IOException or ObjectDisposedException or System.Net.Sockets.SocketException)
            {sale.Shown.Remove(p.Selected.Id);}
    }

    private async Task ShowSaleAsync(RaidSale sale,GameSession p)
    {
        if(sale.Shown.GetValueOrDefault(p.Selected.Id)==p)return;
        var roster=new List<byte>();
        Wire.PutU32(roster,(uint)sale.Players.Length);
        foreach(var peer in sale.Players){Wire.PutU16(roster,(ushort)peer.Id);roster.Add(1);}
        if(!sale.TeamPresentation)await SendToSessionAsync(p,0,2069,roster.ToArray(),"raid-sale-members");
        var goods=new List<byte>();
        Wire.PutU32(goods,(uint)sale.Lots.Length);
        foreach(var lot in sale.Lots)
        {
            Wire.PutU32(goods,lot.Item);Wire.PutU32(goods,1);
            goods.Add(0);goods.Add(lot.Kind==1?(byte)1:(byte)0);goods.Add(lot.Kind==2?(byte)1:(byte)0);
        }
        await SendToSessionAsync(p,0,2068,goods.ToArray(),"raid-sale-list");
        if(sale.TeamPresentation){
            await SendToSessionAsync(p,0,2069,roster.ToArray(),"raid-sale-members");
            if(!sale.Started)sale.PreviewAfter=DateTimeOffset.UtcNow.AddSeconds(18);
            else await SendToSessionAsync(p,0,574,[(byte)(sale.Open?9:sale.Index==0?8:10),1],"ozma-sale-resync");
        }
        if(sale.Open)
        {
            var lot=sale.Lots[sale.Index];
            await SendToSessionAsync(p,0,2067,BidItem(lot.Item,lot.Cost),"raid-sale-rejoin");
            if(sale.High!=0)await SendToSessionAsync(p,1,1901,BidResult(_store.FindCharacter(sale.High),sale.Index,sale.Price,0),"raid-sale-price");
        }
        sale.Shown[p.Selected.Id]=p;
    }

    private async Task AdvanceRaidSaleAsync(RaidSale sale,DateTimeOffset now)
    {
        if(!_sales.Contains(sale))return;
        var ready=sale.Players.Select(BidSession).Where(p=>AtSale(p,sale)).ToArray();
        if(!sale.Started)
        {
            // AtSale excludes players still returning or drawing cards. Keep the existing
            // deadline so a single stalled client cannot hold every bidder indefinitely.
            if(now<sale.Due && ready.Length<sale.Players.Count(b=>BidSession(b)!=null))return;
            if(ready.Length==0 && now<sale.Due)return;
            if(sale.TeamPresentation && now<sale.PreviewAfter)return;
            if(sale.TeamPresentation)await NotifySaleAsync(sale,0,574,[8,1]);
            sale.Started=true;sale.Due=now.AddSeconds(10);
        }
        foreach(var p in ready)
            try{await ShowSaleAsync(sale,p);}catch(Exception ex) when(ex is IOException or ObjectDisposedException or System.Net.Sockets.SocketException)
            {sale.Shown.Remove(p.Selected.Id);}
        if(now<sale.Due)return;
        if(!sale.Open)
        {
            var lot=sale.Lots[sale.Index];
            sale.Open=true;sale.Due=now.AddSeconds(18);
            if(sale.TeamPresentation)await NotifySaleAsync(sale,0,574,[9,1]);
            await NotifySaleAsync(sale,0,2067,BidItem(lot.Item,lot.Cost));
            return;
        }
        CharRow winner=null;
        if(sale.High!=0 && (winner=await ClosePaidLotAsync(sale))==null)return;
        var result=BidResult(winner,sale.Index,sale.Price,(byte)(winner==null?2:1));
        sale.Open=false;sale.High=sale.Price=0;sale.Index++;
        sale.Due=now.AddSeconds(10);
        bool ended=sale.Index>=sale.Lots.Length;
        if(ended)_sales.Remove(sale);
        await NotifySaleAsync(sale,1,1901,result);
        if(sale.TeamPresentation)await NotifySaleAsync(sale,0,574,[(byte)(ended?11:10),1]);
        else if(ended)await NotifySaleAsync(sale,0,2067,BidItem(0,0));
    }

    private async Task HandleRaidBidAsync(Stream stream,GameSession s,byte[] body)
    {
        int price=body.Length==5 && body[0] is 0 or 1 ? BitConverter.ToInt32(body,1) : 0;
        var sale=_sales.FirstOrDefault(x=>x.Includes(s));
        if(sale==null || !AtSale(s,sale) || !sale.Open || sale.Due<=DateTimeOffset.UtcNow ||
            sale.Shown.GetValueOrDefault(s.Selected.Id)!=s || !await RaiseBidAsync(s,sale,price))
        {await SendAsync(stream,s,1,1901,Packets.Fail(20),"raid-sale-denied");return;}
        await NotifySaleAsync(sale,1,1901,BidResult(s.Selected,sale.Index,price,0));
    }
}
