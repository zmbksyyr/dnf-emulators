using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Npgsql;

namespace FreshRoot;

public sealed partial class GameSession
{
    internal (int Character,long Day,long Frame)? PassCommunityRefresh;
}

public sealed partial class GameServer
{
    // Activity 2520 only. Current V34 etc/chn_battlepass.etc entry 2021071,
    // [community give reward exp] and [community take reward exp info].
    private static readonly (int Required,int Experience)[] CommunityTiers = [(5,100),(10,150),(20,200)];

    private byte[] PassCommunityView(CharStore.BattlePassState st,long day)
    {
        var body = new byte[8];
        BitConverter.TryWriteBytes(body.AsSpan(1,4),_store.PassBoostCount(st.AccountId,day));
        if (st.BoostDay != day) return body;
        body[0]=(byte)(st.BoostGiven?1:0);
        for (int i=0;i<3;i++) body[i+5]=(byte)((st.BoostClaims>>i)&1);
        return body;
    }

    private async Task ApplyPassCommunityAsync(Stream stream,GameSession s,byte action,byte tier)
    {
        Task Reject(ushort code=20) => SendAsync(stream,s,1,1772,[0,..BitConverter.GetBytes(code)],"pass-community-reject");
        if ((action is 0 or 2 ? tier!=0 : action!=1 || tier>=CommunityTiers.Length) || s.Account != s.Selected.AccountId)
        {
            await Reject(); return;
        }
        long now=Environment.TickCount64;
        long day=BattlePassDayNow();
        if (action==2 && s.PassCommunityRefresh is {} previous && previous.Character==s.Selected.Id && previous.Day==day &&
            now-previous.Frame<10_000) { await Reject(2);return; }

        var st=_store.GetBattlePass(s.Account);
        if (st.AccountId!=s.Account || st.BoostDay>day || st.Level is <1 or >100 || st.Experience<0)
        {
            await Reject();return;
        }
        if (action==2)
        {
            s.PassCommunityRefresh=(s.Selected.Id,day,now);
            await SendAsync(stream,s,0,1863,PassCommunityView(st,day),"pass-community-info");
            await SendAsync(stream,s,1,1772,[1],"pass-community-refresh");
            return;
        }
        BattlePassRefresh(st);
        if (st.BoostDay!=day)
        {
            st.BoostDay=day;
            st.BoostGiven=false;
            st.BoostClaims=0;
        }
        if (st.Experience>int.MaxValue-200) {await Reject();return;}
        string[] friends=[];
        if (action==0)
        {
            if (st.BoostGiven) {await Reject();return;}
            st.BoostGiven=true;
            BattlePassGainExperience(st,50);
            friends=_store.CommitPassBoost(st);
            if (friends==null || friends.Length==0) {await Reject(friends==null?(ushort)20:(ushort)21);return;}
        }
        else
        {
            var bonus=CommunityTiers[tier];
            if ((st.BoostClaims & 1<<tier)!=0 || _store.PassBoostCount(s.Account,day)<bonus.Required)
            {
                await Reject();return;
            }
            st.BoostClaims|=(byte)(1<<tier);
            BattlePassGainExperience(st,bonus.Experience);
            if (!SaveBattlePass(s,st)) {await Reject();return;}
        }
        await SendAsync(stream,s,1,1772,[1],"pass-community-awarded");
        await SendBattlePassProjectionAsync(stream,s,st);
        await SendAsync(stream,s,0,1863,PassCommunityView(st,day),"pass-community-info");
        if (friends.Length!=0)
            await Task.WhenAll(friends.Where(account=>FindOnlineByAccount(account)!=null)
                .Select(account=>NotifyPassBoostAsync(account,day)));
    }

    private GameSession FindOnlineByAccount(string account) =>
        _online.Values.FirstOrDefault(p=>p.Account==account && CurrentPlayer(p));

    private async Task NotifyPassBoostAsync(string account,long day)
    {
        try
        {
            var peer=FindOnlineByAccount(account);
            if (peer==null || peer.Phase!="Town" || !BattlePassOpen()) return;
            var body=PassCommunityView(_store.GetBattlePass(account),day);
            if (peer.Account==account && CurrentPlayer(peer))
                await SendToSessionAsync(peer,0,1863,body,"pass-community-incoming");
        }
        catch (Exception e) when (e is IOException or InvalidOperationException or NpgsqlException or JsonException or OperationCanceledException)
        {
            // The inbox is durable. An offline recipient can refresh it on the next login.
            _log.Write($"DIAG pass-community-notice deferred {e.GetType().Name}");
        }
    }
}
