using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

public sealed partial class LocalPartyWorld
{
    public async ValueTask ReserveLeaveAsync(GameSession session,bool enabled,ushort sequence,CancellationToken token)
    {
        const ushort opcode=LocalPartyWorldPackets.ReserveLeaveOpcode;
        await _gate.WaitAsync(token);
        try
        {
            if(!_peers.TryGetValue(session.Id,out var peer)||!peer.Current)return;
            if(PartyOfCore(peer) is not {Raid.Team:0,Settings.SemiRaidType:0} party||party.Leader==peer.Id)
            {
                await ReplyAsync(peer,opcode,sequence,LocalPartyWorldPackets.CommandRejected(),token);
                return;
            }
            bool changed=enabled?party.ReservedLeaves.Add(peer.Id):party.ReservedLeaves.Remove(peer.Id);
            byte[] ack=LocalPartyWorldPackets.ReserveLeaveAck(enabled,peer.Actor);
            if(!changed){await ReplyAsync(peer,opcode,sequence,ack,token);return;}
            // S683 自带对应队员的预约/取消消息。N86/23 是预约生效时间说明，只给当前队伍。
            foreach(var member in party.Members.ToArray())
            {
                await ReplyAsync(member,opcode,member==peer?sequence:(ushort)0,ack,token);
                if(enabled)await SendFramesAsync(member,0,[(0,86,LocalEventNoticePackets.ReservedLeave())],token);
            }
        }
        finally{_gate.Release();}
    }

    public async ValueTask CompleteReservedLeavesAsync(GameSession leader,CancellationToken token)
    {
        List<GameSession>? registrations=null;
        await _gate.WaitAsync(token);
        try
        {
            if(!_peers.TryGetValue(leader.Id,out var owner)||PartyOfCore(owner) is not {} party
                ||party.Leader!=leader.Id||party.ReservedLeaves.Count==0)return;
            foreach(var member in party.Members.Where(m=>party.ReservedLeaves.Contains(m.Id)).ToArray())
            {
                if(PartyOfCore(member)!=party||member.Id==party.Leader)continue;
                await LeavePartyCoreAsync(member,requested:true,sequence:0,kicked:false,deleteToLeaver:true,token);
                if(member.Session.Snapshot.Get<LocalOrdinaryPartyState>() is {Active:true})
                    (registrations??=[]).Add(member.Session);
            }
        }
        finally{_gate.Release();}
        if(registrations is not null)
            foreach(var session in registrations)await session.SubmitAsync(new LocalPartyLeaveCommand(0),token);
    }
}
