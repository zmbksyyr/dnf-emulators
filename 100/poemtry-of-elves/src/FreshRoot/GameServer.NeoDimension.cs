#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading.Tasks;

namespace FreshRoot;

internal static partial class NeoDimensionCN
{
    internal static readonly uint[] Quests=[8891,8892,8893];
    internal static bool Jar(long id) => id is BeginnerJar or ShopJar;
    internal static Relic OpenJar(long source)
    {
        if (source==BeginnerJar) return Items[RandomNumberGenerator.GetInt32(28)];
        if (source!=ShopJar) throw new ArgumentOutOfRangeException(nameof(source));
        int ticket=RandomNumberGenerator.GetInt32(Items.Sum(r=>r.Weight));
        foreach (var relic in Items)
            if ((ticket-=relic.Weight)<0) return relic;
        throw new InvalidDataException("无可用的次元罐奖励");
    }
    internal static bool Shop(uint shop,uint npc) => shop is >=400000216 and <=400000225 ||
        npc is 400001345 or 400001346 or >=400001394 and <=400001401;

    internal static int Shelf(int level) => level switch { >=50=>4,>=32=>3,>=23=>2,>=9=>1,_=>0 };
    internal static uint Captain(bool ship,int level)
    {
        int n=Shelf(level);
        if (ship) return n==0 ? 400001345u : (uint)(400001393+n);
        return n==0 ? 400001346u : (uint)(400001397+n);
    }
    internal static uint Counter(bool ship,int level)
    {
        int n=Shelf(level);
        if (ship) return n==4 ? 400000216u : (uint)(400000217+n);
        return (uint)(400000221+n);
    }

}

internal sealed partial class AdventureLedger
{
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public NeoDimensionCN.Book? Dimension {get;set;}
}

public sealed partial class CharStore
{
    internal static int DimensionDay()=>AdventureLedger.Day(DateTimeOffset.UtcNow);
    internal bool HasNeo(CharRow row)=>row.Level>=100 && (GetGrowType(row)>>4)>=2 && ListCharacters(row.AccountId).Any(x=>GetCompletedQuests(x).Contains(8891u));
    internal NeoDimensionCN.Book? Dimension(CharRow row)
    {
        lock(_gate)
        {
            var team=AdventureData(row.AccountId);
            int today=DimensionDay();
            var old=team.Data.Dimension??new();
            if(old.Day>today)return null;
            if(old.Day==today)return old;
            team.Data.Dimension=old.ForDay(today);
            return CommitTeamAndCharacter(row,team,row.StateJson,row.Level)==null?null:team.Data.Dimension;
        }
    }

    internal CharRow? EditDimension(CharRow row,ushort op,byte[] body,ushort slot=0,long item=0)
    {
        lock(_gate)
        {
            var team=AdventureData(row.AccountId);
            var book=team.Data.Dimension;
            if(book==null || book.Day!=DimensionDay())return null;
            string state=row.StateJson;
            if(op==44)
            {
                if(!AllowedBagPosition(row,item,slot))return null;
                var root=PrepareBagRemoval(row,[(0u,slot,item,1L)],out var bag);
                if(root==null || WriteReceivedItems(row,root.ToJsonString(),bag) is not {} json)return null;
                var prize=NeoDimensionCN.Jar(item)?NeoDimensionCN.OpenJar(item):NeoDimensionCN.Tickets.GetValueOrDefault(item);
                if(prize==null || book.Store(prize.Code) is not {} next)return null;
                team.Data.Dimension=next;
                state=json;
            }
            else
            {
                var edit=NeoDimensionCN.Apply(book,row.Id,op,body,out _);
                if(edit==null)return null;
                team.Data.Dimension=edit.After;
                if(edit.Pieces>0)
                {
                    var bag=GetInventory(row);
                    if(!PlaceInBag(row,bag,NeoDimensionCN.Fragment,edit.Pieces,out _) ||
                        WriteReceivedItems(row,state,bag) is not {} json)return null;
                    state=json;
                }
            }
            return CommitTeamAndCharacter(row,team,state,row.Level);
        }
    }

    internal NpcBuyResult? DimensionBuy(CharRow row,bool ship,uint shop,uint npc,uint item,uint qty)
    {
        lock(_gate)
        {
            var team=AdventureData(row.AccountId);
            var book=team.Data.Dimension;
            if(book==null || !NeoDimensionCN.Goods.TryGetValue(item,out var offer) || book.Level<offer.Level ||
                NeoDimensionCN.Captain(ship,book.Level)!=npc || NeoDimensionCN.Counter(ship,book.Level)!=shop ||
                qty<1 || qty>int.MaxValue/offer.Price)return null;
            int week=(int)((DateTimeOffset.UtcNow.AddHours(2).ToUnixTimeSeconds()/86400)/7);
            var orders=book.Purchases.Where(p=>week==book.Week ||
                !NeoDimensionCN.Goods.TryGetValue(p.Key,out var old) || !old.Weekly).ToDictionary();
            if(offer.Limit>0)
            {
                int prior=orders.GetValueOrDefault(item);
                if(prior<0 || qty>offer.Limit-prior)return null;
                orders[item]=prior+(int)qty;
            }
            var lines=new List<(uint,int,long,long)>();
            if(!PlanLandMaterial(row,offer.Currency,(int)qty*offer.Price,lines) ||
                PrepareBagRemoval(row,lines,out var bag) is not {} root ||
                !PlaceInBag(row,bag,item,(int)qty,out var place) ||
                WriteReceivedItems(row,root.ToJsonString(),bag) is not {} state)return null;
            team.Data.Dimension=book with {Week=week,Purchases=orders};
            var saved=CommitTeamAndCharacter(row,team,state,row.Level);
            return saved==null?null:new(saved,place.Slot,item,qty);
        }
    }

    internal CharRow? DimensionWin(CharRow row,uint id,int stage,int day)
    {
        lock(_gate)
        {
            var team=AdventureData(row.AccountId);
            if(team.Data.Dimension is not {} book || book.Day!=day || day!=DimensionDay() ||
                stage<1 || stage>NeoDimensionCN.Gates.Length)return null;
            int index=Array.IndexOf(book.Missions,id);
            var gate=NeoDimensionCN.Gates[stage-1];
            if(index<0 || (book.Paid&(1<<index))!=0 || book.Level<gate.Min || book.Level>gate.Max ||
               book.Power(row.Id)<gate.Power)return null;
            var bag=GetInventory(row);
            if(!PlaceInBag(row,bag,NeoDimensionCN.DailyLetter,1,out _) ||
                WriteReceivedItems(row,row.StateJson,bag) is not {} state)return null;
            team.Data.Dimension=book.Experience(NeoDimensionCN.MissionExperience[NeoDimensionCN.Rating(book.Level)])
                with {Paid=book.Paid|(1<<index)};
            return CommitTeamAndCharacter(row,team,state,row.Level);
        }
    }
}

public sealed partial class GameServer
{
    private bool DimensionOpen(GameSession s)=>CurrentPlayer(s) && Activities.Active(Festival.Other) && _store.HasNeo(s.Selected!);
    private async Task DimensionPanelAsync(Stream stream,GameSession s)
    {
        if(DimensionOpen(s) && _store.Dimension(s.Selected!) is {} book)
            await SendAsync(stream,s,0,2144,book.Info(s.Selected!.Id),"dimension2144");
    }
    private async Task NeoActionAsync(Stream stream,GameSession s,ushort op,byte[] body,ushort slot=0,long item=0)
    {
        var before=s.Selected;
        CharRow? saved=null;
        if(before!=null && DimensionOpen(s) && StandardEquipmentTown(s) &&
            (op!=44 || body.Length==15 && body[2]==0 && BitConverter.ToUInt32(body,7)==item) &&
            !EpicReplay(s,op,s.EpicSequence) && _store.Dimension(before)!=null)
        {
            RememberEpic(s,op,s.EpicSequence);
            saved=_store.EditDimension(before,op,body,slot,item);
        }
        if(saved!=null)
        {
            ApplyTicketRow(s,saved);
            if(op==44)await SendAsync(stream,s,1,44,[1,..body[..11]],"dimension44");
            await SendCraftChangesAsync(stream,s,before!);
        }
        else if(op==44)await SendAsync(stream,s,1,44,Packets.Fail(20),"dimension-denied");
        if(op is 1938 or 1939 or 1942)
        {
            var reply=new byte[op switch {1938=>5,1939=>9,_=>6}];
            reply[0]=1;reply[1]=(byte)(saved==null?4:0);
            await SendAsync(stream,s,1,op,reply,"dimension-action");
        }
        await DimensionPanelAsync(stream,s);
    }
}
