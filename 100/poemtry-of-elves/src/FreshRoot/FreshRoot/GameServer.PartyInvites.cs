using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
namespace FreshRoot;
public sealed partial class GameServer
{
    private sealed record Invitation(GameSession From,GameSession To,DateTime Expires);
    private readonly Dictionary<int,Invitation> _invitations=new();
    private readonly SemaphoreSlim _partyGate=new(1,1);
    private bool CurrentPlayer(GameSession s)=>s.Authed&&s.Selected!=null&&s.Account==s.Selected.AccountId&&_online.TryGetValue(s.Selected.Id,out var live)&&live==s;
    private async Task HandlePartyInviteAsync(GameSession from,byte[] body)
    {
        await _partyGate.WaitAsync();try{
        if(!CurrentPlayer(from)||!_online.TryGetValue(BitConverter.ToUInt16(body,0),out var to)||!CurrentPlayer(to)||!SharesTown(from,to)||to.PartyId!=0||from.Town==38&&from.Area==1)return;
        if(BitConverter.ToUInt32(body,3)!=0||BitConverter.ToUInt32(body,9)!=0)return;
        if(from.PartyId!=0&&(_parties.Members(from.PartyId).FirstOrDefault().Item2!=(uint)from.Selected.Id||_parties.Members(from.PartyId).Count>=4))return;
        foreach(var id in _invitations.Where(x=>x.Value.Expires<=DateTime.UtcNow).Select(x=>x.Key).ToArray())_invitations.Remove(id);
        if(_invitations.TryGetValue(to.Selected.Id,out var old)&&old.From!=from)return;
        _invitations[to.Selected.Id]=new(from,to,DateTime.UtcNow.AddSeconds(60));
        var packet=new List<byte>();Wire.PutU16(packet,(ushort)from.Selected.Id);packet.Add(0);Wire.PutU32(packet,0);Wire.PutU16(packet,(ushort)Math.Clamp(CharStore.GetFatigue(from.Selected),0,ushort.MaxValue));Wire.PutU16(packet,100);Wire.PutU16(packet,(ushort)from.Selected.Level);Wire.PutU32(packet,0);
        await SendToSessionAsync(to,0,7,packet.ToArray(),$"party-invite7 from={from.Selected.Id}");
        }finally{_partyGate.Release();}
    }
    private async Task HandlePartyReplyAsync(Stream stream,GameSession to,byte[] body)
    {
        await _partyGate.WaitAsync();try{
        if(body.Length!=7||body[2]!=0||BitConverter.ToUInt32(body,3)>255||!CurrentPlayer(to)||!_invitations.TryGetValue(to.Selected.Id,out var invite)||invite.To!=to||invite.From.Selected?.Id!=BitConverter.ToUInt16(body,0))return;
        _invitations.Remove(to.Selected.Id);var from=invite.From;if(invite.Expires<=DateTime.UtcNow||!CurrentPlayer(from)||!SharesTown(from,to)||to.PartyId!=0)return;
        uint choice=BitConverter.ToUInt32(body,3);
        var response=new List<byte>();Wire.PutU16(response,(ushort)to.Selected.Id);response.Add(0);Wire.PutU32(response,choice);
        if(choice!=0){await SendToSessionAsync(from,0,8,response.ToArray(),"party-declined8");return;}
        if(from.PartyId!=0&&(_parties.Members(from.PartyId).FirstOrDefault().Item2!=(uint)from.Selected.Id||_parties.Members(from.PartyId).Count>=4))return;
        var leader=_parties.Join(from.PartyId,from.Account,(uint)from.Selected.Id);from.PartyId=leader.PartyId;var joined=_parties.Join(from.PartyId,to.Account,(uint)to.Selected.Id);to.PartyId=joined.PartyId;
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
        }finally{_partyGate.Release();}
    }
    private async Task HandlePartyCreateAsync(Stream stream,GameSession s,byte[] body)
    {
        // Native preset ordinary party; never reinterpret an untrusted U32 as a join permission.
        await _partyGate.WaitAsync();try{
        bool valid=CurrentPlayer(s)&&s.Phase=="Town"&&s.PartyId==0&&body.Length==15&&body[0]<=1&&body[1]==1&&body[2]==4;
        if(valid)for(int i=3;i<14;i++)if(body[i]!=0)valid=false;
        if(!valid||body[14]>7){await SendAsync(stream,s,1,12,Packets.Fail(20),"party-create-rejected");return;}
        s.PartyId=_parties.Join(0,s.Account,(uint)s.Selected.Id).PartyId;
        await SendAsync(stream,s,1,12,new byte[]{1},"party-created12");await SendAsync(stream,s,0,9,NativePartyInfo(s),"party-created9");
        }finally{_partyGate.Release();}
    }
    private async Task HandlePartyLeaveAsync(Stream stream,GameSession s,byte[] body)
    {
        if(body.Length!=4||!CurrentPlayer(s))return;
        // C13 always removes the authenticated sender only; never use its raw word as a target UID.
        _log.Write($"DIAG party-self-leave char={s.Selected.Id} raw={BitConverter.ToUInt32(body,0)} party={s.PartyId}");
        await _partyGate.WaitAsync();try{uint oldParty=s.PartyId;var remaining=_parties.Leave(oldParty,s.Account);s.PartyId=0;await SendAsync(stream,s,1,13,new byte[]{1},"party-leave13");await SendAsync(stream,s,0,9,NativePartyRemoval(s,oldParty),"party-removed9");foreach(var m in remaining)if(_online.TryGetValue((int)m.Item2,out var member))await SendToSessionAsync(member,0,9,NativePartyInfo(member),"party-remaining9");}finally{_partyGate.Release();}
    }
    private async Task ClearPartyOnDisconnectAsync(GameSession s)
    {
        await _partyGate.WaitAsync();try{foreach(var key in _invitations.Where(x=>x.Value.From==s||x.Value.To==s).Select(x=>x.Key).ToArray())_invitations.Remove(key);var left=_parties.Leave(s.PartyId,s.Account??"");s.PartyId=0;foreach(var m in left)if(_online.TryGetValue((int)m.Item2,out var member))await SendToSessionAsync(member,0,9,NativePartyInfo(member),"party-disconnect9");}finally{_partyGate.Release();}
    }
    private byte[] NativePartyRemoval(GameSession s,uint partyId)
    {var channel=ChannelOp1For(s);var b=new List<byte>();Wire.PutU16(b,1);Wire.PutU16(b,9999);Wire.PutU16(b,(ushort)partyId);b.Add(channel[7]);b.Add(channel[9]);b.Add(0);b.Add(3);b.Add(0);return b.ToArray();}
    private byte[] NativePartyInfo(GameSession s)
    {
        var channel=ChannelOp1For(s);var b=new List<byte>();Wire.PutU16(b,1);Wire.PutU16(b,s.PartyId==0?(ushort)9999:(ushort)s.PartyId);Wire.PutU16(b,(ushort)s.PartyId);b.Add(channel[7]);b.Add(channel[9]);b.Add(0);b.Add(s.PartyId==0?(byte)3:(byte)0);b.Add(0);
        if(s.PartyId==0)return b.ToArray();
        // Same-channel native3068570: detail0/titleStyle1, no title string.
        b.Add(0);b.Add(1);b.Add(0);b.Add(4);Wire.PutU32(b,0);b.Add(0);Wire.PutU16(b,0);b.Add(0);b.Add(0);Wire.PutU16(b,0);b.AddRange(new byte[4]);Wire.PutU32(b,0);b.AddRange(new byte[5]);
        var members=_parties.Members(s.PartyId);b.Add((byte)members.Count);int slot=0;
        foreach(var m in members){b.Add((byte)slot++);Wire.PutU16(b,(ushort)m.Item2);b.AddRange(new byte[6]);Wire.PutU32(b,0);}
        b.Add(0);b.AddRange(new byte[10]);Wire.PutU32(b,0);b.Add(0);return b.ToArray();
    }
}
