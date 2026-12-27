using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using System.Threading.Tasks;
namespace FreshRoot;

public static class Stella21
{
    public const int Note=490022806, Gold=490022821, Box=490022998;
    public record Offer(int Id,int Price,int Limit,string Period="",bool Special=false)
    {
        public string Key=>Period+"stella21/"+Id;
        public int Currency=>Special?Gold:Note;
    }
    public static readonly Offer[] Items=[
        new(490022824,200,1,"w/"),new(490023182,20,1,"w/"),new(490022822,10,3,"d/"),
        new(490022825,250,1),new(490022826,250,1),new(490022827,150,3),
        new(490022828,150,1),new(490022829,150,1),new(490022830,150,1),new(490022831,50,1),
        new(490022832,50,1,"w/"),new(490022834,10,1,"w/"),new(490022836,10,2,"w/"),new(490022837,10,2,"w/"),
        new(490022838,400,0,"",true),new(490022839,200,2,"",true),new(490023018,230,1,"",true)];
    public static bool Eligible(CharRow row,uint dungeon)=>row?.Level>=17 && Packets.SeasonRecommended(row,dungeon);
    public static bool Shop(uint shop,uint npc,int town,int area)=> (shop,npc) switch {
        (100000390,100000827)=>town==39 && area==0,
        (100000388,100000828)=>town==132 && area==0,
        (100000389,100000830)=>town==133 && area==0,
        _=>false};
    public static (int Id,int Count) Contents(long id)=>id switch {
        Box=>(Note,100),490022822=>(Gold,5),490022823=>(Gold,20),490022824=>(Gold,120),
        490023182=>(490022512,230),490022830=>(490022845,1),490022831=>(2660239,1),
        490022832=>(490022833,5),490022834=>(15,2),490022836=>(490021188,1),
        490022837=>(490022995,100),490022838=>(490022807,1),_=>(0,0)};
}
public sealed partial class CharStore
{
    internal NpcBuyResult BuyStella21(CharRow row,uint item,uint qty,bool encounter,DateTimeOffset now){
        if(row==null||qty is 0 or >65535)return null;
        var o=encounter?new Stella21.Offer(490022823,10,0):Stella21.Items.SingleOrDefault(x=>x.Id==item);
        if(o==null||o.Id!=item||encounter&&qty!=1)return null;
        var st=GetSeason(row.AccountId);st.Reset(now);
        var inv=GetInventory(row);
        if(o.Limit>0&&!st.Take(o.Key,o.Limit,(int)qty))return null;
        var updates=new List<(int Slot,long Item,long Count)>();
        if(!BladeSongConsume(inv,o.Currency,(long)o.Price*qty,updates)||
           !BladeSongGrant(inv,item,qty,updates,GetExpansionExtraSlots(row)))return null;
        var next=SaveSeason(row,st,inv);
        return next==null?null:new(next,updates[^1].Slot,item,updates[^1].Count);
    }
}
public sealed partial class GameServer
{
    private void StellaDrop(GameSession s,List<DungeonGroundDrop> loot){
        if(!Activities.Active(426)||!Stella21.Eligible(s.Selected,s.DungeonId))return;
        // Local rates. Tencent only published the contents, not the odds.
        int roll=Random.Shared.Next(10000);
        if(roll>=1500)return;
        var drop=new DungeonGroundDrop(300000u+(uint)(++s.GroundDropCounter),
            (ushort)(1999+s.GroundDropCounter%60000),roll<20?Stella21.Box:Stella21.Note,1,s.MapId);
        s.GroundDrops.Add(drop.Key,drop);loot.Add(drop);
    }
    private async Task UseSummer21(Stream stream,GameSession s,byte[] body,int slot,long id,long code){
        var inv=CharStore.GetInventory(s.Selected);
        var idx=inv.FindIndex(x=>x.Slot==slot&&x.ItemId==id&&x.Count>0);
        var st=_store.GetSeason(s.Account);st.Reset(DateTimeOffset.UtcNow);
        bool voucher=id==BladePass2021.PremiumVoucher;
        bool ok=idx>=0&&CurrentPlayer(s)&&s.Phase=="Town"&&(code==0||code==id)&&
            (voucher?Activities.Active(802)&&st.BladePass.Matches(s.Selected)&&!st.BladePass.Premium:
              Activities.Active(426)&&(id!=490023182||BladeSongOpen()&&_store.GetBladeSong(s.Account).CharId==s.Selected.Id));
        if(ok){
            var count=inv[idx].Count;
            if(count==1)inv.RemoveAt(idx);else inv[idx]=(slot,id,count-1);
            if(voucher)st.BladePass.Premium=true;
            else {var grant=Stella21.Contents(id);st.Grant(grant.Id,grant.Count);}
            ok=await CommitSeasonAsync(stream,s,st,inv);
        }
        await SendAsync(stream,s,1,44,ok?new byte[]{1}.Concat(body.Take(11)).ToArray():Packets.Fail(20),"summer21-use");
        if(ok&&voucher)await SendPass21(stream,s,st);
    }
}
public sealed partial class GameServer
{
    private async Task StellaBuff(Stream stream,GameSession s,bool request)
    {
        if(!CurrentPlayer(s)||!Activities.Active(426)||s.Phase!="Town"||IsDuelChannel(s))return;
        var now=DateTimeOffset.UtcNow.ToOffset(TimeSpan.FromHours(8));
        var st=_store.GetSeason(s.Account);st.Reset(now);
        string key="d/stella21/buff/"+s.Selected.Id;
        if(!st.Counts.ContainsKey(key)){
            if(!request||s.Town!=39||s.Area!=0||!st.Take(key)||!await CommitSeasonAsync(stream,s,st))return;
        }
        var reset=now.Date.AddHours(6);
        if(reset<=now.DateTime)reset=reset.AddDays(1);
        await SendAsync(stream,s,0,473,Packets.VariousBuff473(347,(uint)Math.Max(1,(reset-now.DateTime).TotalSeconds)),"stella21-buff");
    }
}
