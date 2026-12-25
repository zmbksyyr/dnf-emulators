using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Threading.Tasks;
using S=FreshRoot.CharStore.BladeSongState;
namespace FreshRoot;
public sealed partial class GameServer
{
    private static void UpdateJournal(S st,CharRow row,uint dungeon=0,int raid=0,DateTimeOffset? clock=null)
    {
        Blade2021.Refresh(st,row.Level,CharStore.FatigueDay(clock??DateTimeOffset.UtcNow),
            BladeSongRestrictions.Parse(row).Claimed,dungeon,raid);
    }

    // Use the character's atomic inventory/receipt transaction for all prizes.
    // Reprojecting an account after a disconnect never issues a second prize.
    private async Task<bool> JournalGrant(Stream stream,GameSession s,string key,List<(long,int)> items)
    {
        var tx=_store.BladeSongClaimTx(s.Selected,key,items,key);
        if(tx.Result==CharStore.BladeSongTxResult.Ok){
            await SendBladeSongUpdatesAsync(stream,s,tx,"blade21-claim14");
            return true;
        }
        _log.Write($"DIAG blade21 rejected char={s.Selected.Id} key={key} result={tx.Result}");
        return false;
    }

    private async Task JournalChapters(Stream stream,GameSession s,S st)
    {
        var paid=BladeSongRestrictions.Parse(s.Selected).Claimed.ToHashSet();
        for(int a=0;a<3;a++){
            string key="blade21/title/"+a;
            if(!paid.Contains(key)&&Blade2021.Region(a).All(i=>Blade2021.Chapter(st.Journal,i)==5))
                await JournalGrant(stream,s,key,[(400330381L+a,1)]);
        }
    }

    // The five-tab UI displays the XP milestones above the task list. Deliver
    // earned tiers on an explicit interaction, never on ordinary town entry.
    private async Task DeliverJournalMilestones(Stream stream, GameSession s, S st)
    {
        var paid=BladeSongRestrictions.Parse(s.Selected).Claimed.ToHashSet();
        foreach(int id in Blade2021.Half.Concat(Blade2021.Levels)){
            var reward=Blade2021.Get(id);
            var (progress,count)=Blade2021.Status(st.Journal,reward,paid);
            if(count==0 && progress>=reward.Goal &&
                !await JournalGrant(stream,s,Blade2021.Key(id,1),Blade2021.Grants(reward)))return;
        }
    }

    private async Task JournalClaim(Stream stream,GameSession s,int id,bool nativeRoad=false)
    {
        await _bladeSongClaimGate.WaitAsync();
        try{
            var st=_store.GetBladeSong(s.Account);
            bool ok=false;
            bool node=nativeRoad && Blade2021.IsNode(id);
            if((node || (id>=1 && id<=71 && !Blade2021.Retired(id) && !Blade2021.Shop(id))) && st.CharId==s.Selected.Id && IsBladeSongChar(s.Selected)
                && BladeSongRestrictions.IsBladeSongChar(s.Selected) && s.Phase=="Town"){
                UpdateJournal(st,s.Selected);
                var spec=node?Blade2021.NodeProduct(id):Blade2021.Get(id);
                var receipts=BladeSongRestrictions.Parse(s.Selected).Claimed.ToHashSet();
                var (value,paid)=Blade2021.Status(st.Journal,spec,receipts);
                int slot=id-Blade2021.RoadBase;
                if(!node && Blade2021.ChapterLimit(id)>0){
                    int next=Blade2021.ClaimedChapters(id,receipts)+1;
                    if(next<=Blade2021.Chapter(st.Journal,id)){
                        ok=await JournalGrant(stream,s,Blade2021.ChapterReceipt(id,next),
                            [(490022512L,Blade2021.Badges(id,next))]);
                    }
                    // Also retry an earned tier after a full inventory or interrupted grant.
                    if(ok || next>1)await DeliverJournalMilestones(stream,s,st);
                    if(ok)_store.SaveBladeSong(st);
                }
                else if(paid<spec.Limit && value>=spec.Goal &&
                   (!node || (s.Selected.Level>=100 && Blade2021.Available(slot,Blade2021.Completed(receipts))))){
                    ok=await JournalGrant(stream,s,node && slot!=30?Blade2021.NodeKey(slot):Blade2021.Key(spec.Id,paid+1),Blade2021.Grants(spec));
                    if(ok){
                        UpdateJournal(st,s.Selected);
                        // Inventory and receipts committed together. Balance is a recoverable projection.
                        if(!_store.SaveBladeSong(st)){
                            st=_store.GetBladeSong(s.Account);
                            if(st.CharId==s.Selected.Id)UpdateJournal(st,s.Selected);
                        }
                    }
                }
                await SendBladeSongInfoAsync(stream,s,st,refreshRoad:true);
            }
            await SendBladeSongReplyAsync(stream,s,680,ok,eventId:node?368u:851u);
        }finally{_bladeSongClaimGate.Release();}
    }

    // These facts are emitted only after the corresponding game operation succeeds.
    private async Task JournalFact(Stream stream,GameSession s,Action<BladeJournal> apply,bool publish=true)
    {
        if(!Blade2021.Enabled||!CurrentPlayer(s)||!IsBladeSongChar(s.Selected)||!BladeSongOpen()||
            !BladeSongRestrictions.IsBladeSongChar(s.Selected))return;
        for(int n=0;n<3;n++){
            var st=_store.GetBladeSong(s.Account);
            if(st.CharId!=s.Selected.Id)return;
            apply(st.Journal);
            UpdateJournal(st,s.Selected);
            if(!_store.SaveBladeSong(st))continue;
            if(publish)await SendBladeSongInfoAsync(stream,s,st);
            return;
        }
        _log.Write($"DIAG blade21 fact conflict char={s.Selected.Id}");
    }

    // The shared story drop table explicitly excludes SpecialDungeons.
    private List<DungeonGroundDrop> RollJournalDrops(GameSession s,ushort actor){
        var result=new List<DungeonGroundDrop>();
        if(!BladeSongOpen() || !IsBladeSongChar(s.Selected)||!BladeSongRestrictions.IsBladeSongChar(s.Selected))return result;
        var layout=BladeSongDungeons.Find(s.DungeonId);
        if(layout==null || !Blade2021.Special(s.MapId,actor) && Random.Shared.Next(100)>=12)return result;
        long item=Blade2021.GearAt(layout.Stage,Random.Shared);
        var drop=new DungeonGroundDrop(200000u+(uint)(++s.GroundDropCounter),
            (ushort)(1999+s.GroundDropCounter%60000),item,1,s.MapId);
        s.GroundDrops.Add(drop.Key,drop);
        result.Add(drop);
        return result;
    }

    private async Task JournalClear(Stream stream,GameSession s)
    {
        uint d=s.DungeonId;
        if(s.Blade21Settled)return;
        s.Blade21Settled=true;
        await JournalFact(stream,s,b=>{
            if(BladeSongDungeons.IsActivityDungeon(d)){
                int region=(int)((d-400001401)/10);
                Blade2021.Bump(b,2);
                Blade2021.RegisterKills(b,region,s.KilledByMap.SelectMany(pair=>
                    pair.Value.Select(actor=>((uint)pair.Key,(uint)actor))));
            }
            if(s.Selected.Level<100)return;
            int step=d switch{
                >=400001401 and <=400001550=>0,
                100000151 or 100002511=>2,100000178=>4,>=100000179 and <=100000181=>5,
                BlackCrowRun.DailyRuined=>8,BlackCrowRun.DailyDespair=>9,
                BlackCrowRun.DailyLosChest=>10,BlackCrowRun.DailyFear=>11,
                _ when BlackCrowRun.IsChargedDungeon(d)=>12,
                _ when s.SpecialRunKind==6 && s.Oculus?.Completed==true=>6,
                _ when s.SpecialRunKind==7 && ExileRun.IsFinalDungeon(d)=>7,
                _ when Packets.IsStorm(d)=>3,_=>-1};
            Blade2021.Road(b,step);
        });
    }
}
