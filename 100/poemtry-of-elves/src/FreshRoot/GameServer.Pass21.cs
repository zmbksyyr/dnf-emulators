using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Threading.Tasks;
namespace FreshRoot;

public sealed partial class GameServer
{
    private Task SendPass21(Stream stream,GameSession s,CharStore.SeasonState st)
    {
        var pass=st.BladePass;
        pass.RefreshPeriod(DateTimeOffset.UtcNow);
        int index=s.Roster.FindIndex(c=>pass.Matches(c));
        return SendAsync(stream,s,0,2089,pass.Packet(index,s.Selected),"bladepass21-2089");
    }
    private async Task Pass21Fact(Stream stream,GameSession s,BladePass2021.Fact fact,int count=1,bool publish=false)
    {
        if(!Activities.Active(802)||!CurrentPlayer(s)||count<=0)return;
        var st=_store.GetSeason(s.Account);var p=st.BladePass;
        if(p.Matches(s.Selected)){
            var now=DateTimeOffset.UtcNow;st.Reset(now);
            var progress=p.Progress.ToArray();int old=p.Day;
            p.Record(s.Selected,now,fact,count);
            if(old!=p.Day||!progress.SequenceEqual(p.Progress)){
                if(!await CommitSeasonAsync(stream,s,st))return;
                publish=true;
            }
        }
        if(publish)await SendPass21(stream,s,st);
    }
    private async Task DeliverPass21(GameSession s,CharStore.SeasonState st){
        var pass=st.BladePass;
        if(!pass.Matches(s.Selected)||pass.Outbox.Count==0||!CurrentPlayer(s))return;
        var row=s.Selected;
        var mail=await EnsureAuctionStateAsync();
        bool delivered=false;
        await _auctionLock.WaitAsync();
        try{
            if(row!=s.Selected||!CurrentPlayer(s))return;
            foreach(var (key,parcel) in pass.Outbox.ToArray()){
                string title=(key.Contains("/premium/")?"刃影尊享通行券":"刃影通行券")+" Lv."+key.Split('/').Last();
                if(!QueueThirdMail(mail,row,$"{row.AccountId}/{row.Id}/{key}","刃影通行券",title,[(parcel.Item,parcel.Count)]))break;
                pass.Outbox.Remove(key);delivered=true;
            }
            if(delivered&&_store.SaveSeason(row,st,CharStore.GetInventory(row)) is {} saved)ApplyTicketRow(s,saved);
        }finally{_auctionLock.Release();}
        if(delivered)await AlarmMailboxAsync(row.Id);
    }
    private async Task Pass21Request(Stream stream,GameSession s,ushort op,byte[] body)
    {
        if(string.IsNullOrEmpty(s.Account)||!Activities.Active(802)){
            await SendBladeSongReplyAsync(stream,s,op,false,eventId:802);return;
        }
        var st=_store.GetSeason(s.Account);var p=st.BladePass;
        var now=DateTimeOffset.UtcNow;st.Reset(now);
        int mode=body.Length>=8?BitConverter.ToInt32(body,4):-1;
        int arg=body.Length>=12?BitConverter.ToInt32(body,8):-1;
        bool ok=false;
        if(op==681&&body.Length==12&&mode==1&&arg>=0&&arg<s.Roster.Count){
            var row=_store.ListCharacters(s.Account).FirstOrDefault(r=>r.Id==s.Roster[arg].Id);
            if(row!=null&&p.Designate(s.Account,row)){
                if(s.Selected?.Id==row.Id&&CurrentPlayer(s)){
                    p.Record(row,now,BladePass2021.Fact.Attendance);
                    ok=await CommitSeasonAsync(stream,s,st);
                }else if(s.Selected==null)ok=_store.SaveSeason(row,st,CharStore.GetInventory(row))!=null;
            }
        }else if(op==680&&body.Length==12&&mode is >=0 and <=2&&arg is >=0 and <=40&&
                 CurrentPlayer(s)&&s.Phase=="Town"&&p.Matches(s.Selected)&&arg<=p.Level&&(mode==0||p.Premium)){
            // A repeated click or an empty eligible tier is a refresh, not an expired event.
            int n=p.Claim(s.Selected,mode,arg,st);
            ok=n==0||await CommitSeasonAsync(stream,s,st);
        }else if(op==681&&mode==4&&body.Length==16&&CurrentPlayer(s)&&p.Matches(s.Selected)){
            int mission=BitConverter.ToInt32(body,12),before=p.ConfirmedMissions;
            if(p.ConfirmMission(s.Selected,now,arg,mission))
                ok=before==p.ConfirmedMissions||await CommitSeasonAsync(stream,s,st);
            _log.Write($"DIAG pass21 mission page={arg} id={mission} confirmed={p.ConfirmedMissions} xp={p.Experience} ok={ok}");
        }
        if(op==680&&CurrentPlayer(s))await DeliverPass21(s,_store.GetSeason(s.Account));
        _log.Write($"DIAG pass21 op={op} mode={mode} arg={arg} size={body.Length} ok={ok} char={s.Selected?.Id} bound={p.Character} level={p.Level} premium={p.Premium}");
        await SendBladeSongReplyAsync(stream,s,op,ok,eventId:802);
        await SendPass21(stream,s,ok?st:_store.GetSeason(s.Account));
    }
}
