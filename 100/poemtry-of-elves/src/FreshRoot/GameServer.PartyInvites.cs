using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
namespace FreshRoot;
public sealed partial class GameServer
{
    private sealed record Invitation(GameSession From,GameSession To,DateTime Expires,bool Application,uint PartyId);
    private readonly Dictionary<int,Invitation> _invitations=new();
    private readonly SemaphoreSlim _partyGate=new(1,1);
    private bool CurrentPlayer(GameSession s)=>s.Authed&&s.Selected!=null&&s.Account==s.Selected.AccountId&&_online.TryGetValue(s.Selected.Id,out var live)&&live==s;
    // C10 context varies in native requests (captured 12, 13 and 18).
    // Context/fatigue are presentation data; membership is authorized from live sessions.
    public static bool IsPartyInvitePayload(byte[] body) => body.Length == 13 && body[2] == 0
        && BitConverter.ToUInt32(body,9) == 0;
    private async Task HandlePartyInviteAsync(GameSession from,byte[] body)
    {
        if(body.Length==13&&body[2]==10){await HandleRaidInviteAsync(from,body);return;}
        await _partyGate.WaitAsync();try{
        if(!IsPartyInvitePayload(body)||!CurrentPlayer(from)||!_online.TryGetValue(BitConverter.ToUInt16(body,0),out var to)||!CurrentPlayer(to)||from==to||!SharesTown(from,to)||from.Town==38&&from.Area==1)return;
        // DIAG blade-song-party: Lv100前活动角色不能组队（etc [system constraints] [party]），邀请/申请双方都挡。
        if(BladeSongRestricted(from)||BladeSongRestricted(to)){_log.Write($"DIAG blade-song-party-rejected invite from={from.Selected.Id} to={to.Selected.Id}");return;}
        bool application=from.PartyId==0&&to.PartyId!=0;
        if(application){var head=_parties.Members(to.PartyId).FirstOrDefault();if(!_online.TryGetValue((int)head.Item2,out var leader)||!CurrentPlayer(leader)||leader.PartyId!=to.PartyId||!SharesTown(from,leader))return;to=leader;}
        else if(to.PartyId!=0)return;
        if(BlockedPair(from,to))return;
        var owner=application?to:from;
        if(owner.PartyId!=0&&(owner.SpecialRunPartyId==owner.PartyId||_parties.Members(owner.PartyId).FirstOrDefault().Item2!=(uint)owner.Selected.Id||_parties.Members(owner.PartyId).Count>=_parties.Capacity(owner.PartyId)))return;
        foreach(var id in _invitations.Where(x=>x.Value.Expires<=DateTime.UtcNow).Select(x=>x.Key).ToArray())_invitations.Remove(id);
        if(_invitations.TryGetValue(to.Selected.Id,out var old)&&old.From!=from)return;
        _invitations[to.Selected.Id]=new(from,to,DateTime.UtcNow.AddSeconds(60),application,owner.PartyId);
        if(!to.KnownTownActors.ContainsKey(from.Selected.Id))await SendTownPeerInfoAsync(to,from);
        var packet=new List<byte>();Wire.PutU16(packet,(ushort)from.Selected.Id);packet.Add(0);Wire.PutU32(packet,0);Wire.PutU16(packet,(ushort)Math.Clamp(CharStore.GetFatigue(from.Selected),0,ushort.MaxValue));Wire.PutU16(packet,100);Wire.PutU16(packet,(ushort)from.Selected.Level);Wire.PutU32(packet,0);
        _log.Write($"DIAG party-request from={from.Selected.Id} to={to.Selected.Id} application={application} party={owner.PartyId} context={BitConverter.ToUInt32(body,3)}");
        await SendToSessionAsync(to,0,7,packet.ToArray(),$"party-invite7 from={from.Selected.Id}");
        }finally{_partyGate.Release();}
    }
    private async Task HandlePartyReplyAsync(Stream stream,GameSession to,byte[] body)
    {
        if(body.Length>=3&&body[2]==1&&body.Length is 7 or 9){await HandleTradeReplyAsync(stream,to,body);return;}
        if(body.Length==7&&body[2]==10){await HandleRaidReplyAsync(stream,to,body);return;}
        await _partyGate.WaitAsync();try{
        if(body.Length!=7||body[2]!=0||BitConverter.ToUInt32(body,3)>255||!CurrentPlayer(to)||!_invitations.TryGetValue(to.Selected.Id,out var invite)||invite.To!=to||invite.From.Selected?.Id!=BitConverter.ToUInt16(body,0))return;
        _invitations.Remove(to.Selected.Id);var from=invite.From;if(invite.Expires<=DateTime.UtcNow||!CurrentPlayer(from)||!SharesTown(from,to))return;
        // DIAG blade-song-party: 接受组队时再挡一次限制中的活动角色。
        if(BladeSongRestricted(from)||BladeSongRestricted(to)){_log.Write($"DIAG blade-song-party-rejected reply from={from.Selected.Id} to={to.Selected.Id}");return;}
        if(BlockedPair(from,to))return;
        var leader=invite.Application?to:from;var applicant=invite.Application?from:to;
        if(applicant.PartyId!=0||leader.PartyId!=invite.PartyId||leader.Account==applicant.Account)return;
        uint choice=BitConverter.ToUInt32(body,3);
        var response=new List<byte>();Wire.PutU16(response,(ushort)to.Selected.Id);response.Add(0);Wire.PutU32(response,choice);
        if(choice!=0){await SendToSessionAsync(from,0,8,response.ToArray(),"party-declined8");return;}
        if(leader.PartyId!=0&&(leader.SpecialRunPartyId==leader.PartyId||_parties.Members(leader.PartyId).FirstOrDefault().Item2!=(uint)leader.Selected.Id||_parties.Members(leader.PartyId).Count>=_parties.Capacity(leader.PartyId)))return;
        var formed=_parties.Join(leader.PartyId,leader.Account,(uint)leader.Selected.Id);leader.PartyId=formed.PartyId;var joined=_parties.Join(leader.PartyId,applicant.Account,(uint)applicant.Selected.Id);applicant.PartyId=joined.PartyId;applicant.SpecialPartyMode=leader.SpecialPartyMode;
        var ack=new List<byte>{1};Wire.PutU16(ack,(ushort)from.Selected.Id);ack.Add(0);await SendAsync(stream,to,1,11,ack.ToArray(),"party-accept11");
        // Membership changes may introduce a character from another area.
        // Cache only new member identities before N9; do not reset known peers.
        foreach(var member in joined.Members)if(_online.TryGetValue((int)member.Item2,out var viewer))
            foreach(var peerMember in joined.Members)if(peerMember.Item2!=member.Item2&&_online.TryGetValue((int)peerMember.Item2,out var peer)&&!viewer.KnownTownActors.ContainsKey(peer.Selected.Id))
                await SendTownPeerInfoAsync(viewer,peer);
        // N11 installs actor+44. Native43432FC copies that value into the
        // connection at N9 initialization; a later N11 cannot repair its cached
        // zero destination. Prime endpoints before membership starts networking.
        await RefreshPartyEndpointsAsync(to, includeHosts:false);
        foreach(var member in joined.Members)if(_online.TryGetValue((int)member.Item2,out var s))await SendToSessionAsync(s,0,9,NativePartyInfo(s),"party-members9");
        foreach(var member in joined.Members)if(_online.TryGetValue((int)member.Item2,out var s))await SendPartyHostAsync(s,joined.Members);
        await RebindMiangPartyAsync(joined.Members);
        await SyncRecruitingRaidPartyAsync(leader);
        }finally{_partyGate.Release();}
    }
    private async Task HandlePartyCreateAsync(Stream stream,GameSession s,byte[] body)
    {
        // DIAG blade-song-party: 限制中的活动角色不能建队（含特殊频道建队路径）。
        if(BladeSongRestricted(s)){_log.Write($"DIAG blade-song-party-rejected create char={s.Selected.Id}");await SendAsync(stream,s,1,12,Packets.Fail(20),"blade-song-party-create-rejected");return;}
        if(await HandleOculusCreateAsync(stream,s,body))return;
        // Native preset ordinary party; never reinterpret an untrusted U32 as a join permission.
        await _partyGate.WaitAsync();try{
        // At raid start the client requests its already allocated "Party : N".
        if(CurrentPlayer(s) && s.Phase=="Town" && s.PartyId!=0 && s.SpecialRunPartyId==s.PartyId &&
           s.Anton?.State==AntonState.Fighting && ModernRun(s)!=null && body.Length==28 &&
           s.Anton.SquadNumbers.TryGetValue(s.PartyId,out var squad) && squad is >=1 and <=8 &&
           body.AsSpan(0,14).SequenceEqual("\0\0\x09\0\0\0Party : "u8) && body[14]=='0'+squad &&
           body.AsSpan(15).SequenceEqual(new byte[]{4,255,255,255,255,5,0,0,0,0,0,0,7}) &&
           SpecialMembers(s).FirstOrDefault()==s){
            await SendAsync(stream,s,1,12,Packets.Ack(),"raid-existing-party12");
            await SendAsync(stream,s,0,9,NativePartyInfo(s),"raid-existing-party9");
            return;
        }
        bool valid=CurrentPlayer(s)&&s.Phase=="Town"&&s.PartyId==0&&body.Length==15&&body[0]<=1&&body[1]==1&&body[2]==4;
        if(valid)for(int i=3;i<14;i++)if(body[i]!=0)valid=false;
        if(!valid||body[14]>7){await SendAsync(stream,s,1,12,Packets.Fail(20),"party-create-rejected");return;}
        s.PartyId=_parties.Join(0,s.Account,(uint)s.Selected.Id).PartyId;_parties.SetCapacity(s.PartyId,body[2]);_log.Write($"DIAG party-capacity char={s.Selected?.Id} party={s.PartyId} capacity={body[2]}");
        await SendAsync(stream,s,1,12,new byte[]{1},"party-created12");await SendAsync(stream,s,0,9,NativePartyInfo(s),"party-created9");
        }finally{_partyGate.Release();}
    }
    private async Task HandlePartyLeaveAsync(Stream stream,GameSession s,byte[] body)
    {
        if(body.Length!=4||!CurrentPlayer(s))return;
        // C13 always removes the authenticated sender only; never use its raw word as a target UID.
        _log.Write($"DIAG party-self-leave char={s.Selected.Id} raw={BitConverter.ToUInt32(body,0)} party={s.PartyId}");
        await _partyGate.WaitAsync();try{uint oldParty=s.PartyId;var remaining=_parties.Leave(oldParty,s.Account);s.PartyId=0;await SendAsync(stream,s,1,13,new byte[]{1},"party-leave13");await SendAsync(stream,s,0,9,NativePartyRemoval(s,oldParty),"party-removed9");foreach(var m in remaining)if(_online.TryGetValue((int)m.Item2,out var member))await SendToSessionAsync(member,0,9,NativePartyInfo(member),"party-remaining9");await RebindMiangPartyAsync(remaining,s);}finally{_partyGate.Release();}
    }
    private async Task ClearPartyOnDisconnectAsync(GameSession s)
    {
        await _partyGate.WaitAsync();
        try
        {
            foreach(var key in _invitations.Where(x=>x.Value.From==s||x.Value.To==s).Select(x=>x.Key).ToArray())
                _invitations.Remove(key);
            var oldParty=s.PartyId;
            var run=ModernRun(s);
            ReserveRaidSeat(s, run, DateTimeOffset.UtcNow);
            var left=_parties.Leave(oldParty,s.Account??"");
            s.PartyId=0;
            await RebindMiangPartyAsync(left,s);
            foreach(var m in left)
            {
                if(!_online.TryGetValue((int)m.Item2,out var member) || member.Account!=m.Item1 || member.PartyId!=oldParty)continue;
                // Keep the frozen card indices, but validate later commands against the survivors.
                if(run!=null && member.SpecialRunPartyId==oldParty && ReferenceEquals(ModernRun(member),run))
                    member.SpecialRunMembers=left.Count;
                await SendToSessionAsync(member,0,9,NativePartyInfo(member),"party-disconnect9");
            }
        }
        finally{_partyGate.Release();}
    }
    private byte[] NativePartyRemoval(GameSession s,uint partyId)
    {var channel=ChannelOp1For(s);var b=new List<byte>();Wire.PutU16(b,1);Wire.PutU16(b,9999);Wire.PutU16(b,(ushort)partyId);b.Add(channel[7]);b.Add(channel[9]);b.Add(0);b.Add(3);b.Add(0);return b.ToArray();}
    private byte[] NativePartyInfo(GameSession s, bool refresh = false, bool listing = false)
    {
        var channel=ChannelOp1For(s);var b=new List<byte>();Wire.PutU16(b,1);Wire.PutU16(b,s.PartyId==0?(ushort)9999:(ushort)s.PartyId);Wire.PutU16(b,(ushort)s.PartyId);b.Add(channel[7]);b.Add(channel[9]);b.Add(0);b.Add(s.PartyId==0?(byte)3:refresh?(byte)1:(byte)0);b.Add(0);
        if(s.PartyId==0)return b.ToArray();
        // This client reads wire[14] as party+5C (capacity / free-slot check).
        // wire[13] and the roster-tail repeat hold the minimum member count.
        byte capacity=(byte)Math.Clamp(_parties.Capacity(s.PartyId),1,4);
        var members=_parties.Members(s.PartyId);
        byte kind=SpecialPartyKind(s);
        // Black Purgatory (kind 11) start dialog (DNF.exe 0x0087A43D) hard-requires
        // currentMembers >= party+0x5C (wire[14]). Keep wire[14]=capacity in area 1
        // so leaders can recruit up to 4 members, and shrink wire[14] to members.Count
        // in area 2 (歌兰蒂斯 start room) when 2-4 players are ready to start.
        byte clientMax=(kind==11&&s.Town==85&&s.Area==2&&s.SpecialPartyMode==0&&members.Count is >=2 and <=4)?(byte)members.Count:capacity;
        byte minimum=(byte)(kind!=0&&s.SpecialPartyMode is not (2 or 5 or 6)?Math.Min(2,(int)capacity):1);
        // Same-channel native3068570: detail0/titleStyle1, no title string.
        b.Add(0);b.Add(1);b.Add(minimum);b.Add(clientMax);Wire.PutU32(b,0);b.Add(0);Wire.PutU16(b,0);b.Add(0);b.Add(0);Wire.PutU16(b,0);b.AddRange(new byte[4]);Wire.PutU32(b,0);b.AddRange(new byte[5]);
        int rosterStart=-1;
        if(!refresh){
            b.Add((byte)members.Count);int slot=0;
            foreach(var m in members){b.Add((byte)slot++);Wire.PutU16(b,(ushort)m.Item2);b.AddRange(new byte[6]);Wire.PutU32(b,0);}
            // Current-client roster tail (11B): 0, minimum,
            // leaderSlot=0, Z(5), kind@+8, mode@+9..10. The old tail (U32(0)+0) sat where S100 puts
            // U32(count)+fatigue rows, so the client read no fatigue and no Fiend War counts.
            rosterStart=b.Count;
            b.Add(0);b.Add(minimum);b.AddRange(new byte[9]);
        }
        // Fatigue rows: U32(count) then U16(used)+U16(max) per member (used = limit - remaining).
        // ContentKind: 5 = Fiend War (U32 daily + U32 weekly per member), 14 = Exile (U16/U16/U32/U32).
        var now=DateTimeOffset.UtcNow;
        var statuses=new List<(ushort Used,ushort Max,int Daily,int Weekly)>();
        foreach(var m in members){
            if(listing){statuses.Add((0,0,0,0));continue;}
            CharRow row=null;
            if(_online.TryGetValue((int)m.Item2,out var ms)&&ms.Selected!=null)row=ms.Selected;
            else row=_store.FindCharacter((int)m.Item2);
            int limit=156,remaining=156,daily=0,weekly=0;
            if(row!=null){
                limit=Math.Clamp(CharStore.GetFatigueLimit(row),1,ushort.MaxValue);
                remaining=Math.Clamp(CharStore.GetFatigue(row),0,limit);
                var c=_store.DisplayDungeonCounts(row,now);
                if(kind==5){daily=c.FiendDaily;weekly=c.FiendWeekly;}
                else if(kind==7){daily=c.ExileDaily;weekly=c.ExileWeekly;}
            }
            statuses.Add(((ushort)(limit-remaining),(ushort)limit,daily,weekly));
        }
        Wire.PutU32(b,(uint)members.Count);
        foreach(var st in statuses){Wire.PutU16(b,st.Used);Wire.PutU16(b,st.Max);}
        byte contentKind=kind==5?(byte)5:kind==7?(byte)14:(byte)0;
        b.Add(contentKind);
        if(kind==5){
            // Content 5 repeats counts only. Only content 14 repeats the fatigue pair.
            Wire.PutU32(b,(uint)members.Count);
            foreach(var st in statuses){Wire.PutU32(b,(uint)Math.Max(0,st.Daily));Wire.PutU32(b,(uint)Math.Max(0,st.Weekly));}
        }else if(kind==7){
            Wire.PutU32(b,(uint)members.Count);
            foreach(var st in statuses){Wire.PutU16(b,st.Used);Wire.PutU16(b,st.Max);Wire.PutU32(b,(uint)Math.Max(0,st.Daily));Wire.PutU32(b,(uint)Math.Max(0,st.Weekly));}
        }
        var packet=b.ToArray();
        // Client 0x03A8C3E0 checks word [party+0x92] in {5=Evildom, 6=Oculus, 7=Exile, 8=BlackCrow}.
        // FreshRoot uses internal SpecialPartyKind=11 for BlackCrow, so map 11 -> 8 on the wire.
        byte wireKind=kind==11?(byte)8:kind;
        if(wireKind!=0){packet[23]=wireKind;BitConverter.GetBytes(s.SpecialPartyMode).CopyTo(packet,24);if(rosterStart>=0){packet[rosterStart+8]=wireKind;BitConverter.GetBytes(s.SpecialPartyMode).CopyTo(packet,rosterStart+9);}}
        _log.Write($"DIAG party-op9 char={s.Selected?.Id} party={s.PartyId} refresh={(refresh?1:0)} capacity={capacity} clientMaxMembers={packet[14]} minMembers={minimum} members={members.Count} kind={kind} wireKind={wireKind} contentKind={contentKind}");
        return packet;
    }
}
