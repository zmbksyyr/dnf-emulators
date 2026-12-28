using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

public sealed partial class LocalPartyWorld
{
    // Type 2 points to the inviter's existing CH251 room. No ordinary party is created,
    // no seat is reserved, and a recycled room number cannot satisfy an old invitation.
    private sealed record DuelInvitation(Peer Source,Peer Target,DuelRoom Room,ushort SourceActor,ushort TargetActor,
        long SourceEpoch,long TargetEpoch,long SourceSelection,long TargetSelection,long Created);
    private readonly Dictionary<Guid,DuelInvitation> _duelInvitations=[];

    private static long DuelSelection(Peer p)=>p.Session.Snapshot.Get<LocalChannelState>()?.SelectionGeneration??-1;
    private static long DuelEpoch(Peer p)=>p.Session.Snapshot.Get<LocalAccountSnapshot>()?.Epoch??-1;

    private bool CanInviteToDuel(Peer source,Peer target)
        =>source!=target&&DuelViewer(source)&&DuelViewer(target)&&source.Located&&target.Located&&target.Duel==null
            &&source.Duel is {Phase:DuelPhase.Waiting,Request.Password.Length:0} room
            &&_duelRooms.GetValueOrDefault(room.Id)==room&&room.Members.Any(s=>s.Player==source&&s.Slot<4)
            &&room.Seats.Any(s=>s.Team==255&&s.Player==null)
            &&_relay!=null&&target.RoutingKey is not (0 or LocalEntryPackets.DefaultRoutingKey)
            &&room.Players.All(p=>DuelViewer(p)&&p.RoutingKey is not (0 or LocalEntryPackets.DefaultRoutingKey)
                &&p.RoutingKey!=target.RoutingKey);

    private bool DuelInvitationCurrent(DuelInvitation pending)
        =>pending.Source.Duel==pending.Room&&pending.Source.Actor==pending.SourceActor&&pending.Target.Actor==pending.TargetActor
            &&FindActor(pending.SourceActor)==pending.Source&&FindActor(pending.TargetActor)==pending.Target
            &&DuelEpoch(pending.Source)==pending.SourceEpoch&&DuelEpoch(pending.Target)==pending.TargetEpoch
            &&DuelSelection(pending.Source)==pending.SourceSelection&&DuelSelection(pending.Target)==pending.TargetSelection
            &&_clock.GetElapsedTime(pending.Created)<TimeSpan.FromSeconds(_options.InvitationSeconds)
            &&CanInviteToDuel(pending.Source,pending.Target);

    private void RetireDuelInvitations(Peer peer)
    {
        _duelInvitations.Remove(peer.Id);
        foreach(var id in _duelInvitations.Where(i=>i.Value.Source==peer).Select(i=>i.Key).ToArray())
            _duelInvitations.Remove(id);
    }
    private void RetireDuelInvitations(DuelRoom room)
    {
        foreach(var id in _duelInvitations.Where(i=>i.Value.Room==room).Select(i=>i.Key).ToArray())
            _duelInvitations.Remove(id);
    }

    private async ValueTask RequestDuelInvitation(Peer source,LocalPartyWorldPackets.PeerRequest request,ushort sequence,
        HashSet<ushort> blockers,CancellationToken token)
    {
        var target=FindActor(request.Target);
        async ValueTask Reply(byte[] body)=>await ReplyAsync(source,10,sequence,body,token);
        if(target==null||blockers.Contains(request.Target)||!Online(target)||source.ChannelId!=target.ChannelId)
        {
            await Reply(LocalPartyWorldPackets.PeerRejected(3,2));
            return;
        }
        if(request.Value0!=0||request.Value1!=0||request.Value2!=0||!CanInviteToDuel(source,target))
        {
            await Reply(LocalPartyWorldPackets.PeerRejected(19,2));
            return;
        }
        if(_duelInvitations.TryGetValue(target.Id,out var previous)&&DuelInvitationCurrent(previous))
        {
            await Reply(previous.Source==source?LocalPartyWorldPackets.CommandAccepted():LocalPartyWorldPackets.PeerRejected(19,2));
            return;
        }
        _duelInvitations.Remove(target.Id);
        // N7 discards a request if its local actor registry does not contain the source.
        if(!await RegisterRemoteActorAsync(target,source,token))
        {
            await Reply(LocalPartyWorldPackets.PeerRejected(3,2));
            return;
        }
        var pending=new DuelInvitation(source,target,source.Duel!,source.Actor,target.Actor,
            DuelEpoch(source),DuelEpoch(target),DuelSelection(source),DuelSelection(target),_clock.GetTimestamp());
        if(!await SendFramesAsync(target,0,[(0,7,LocalPartyWorldPackets.DuelInvitation(source.Actor))],token))
        {
            await Reply(LocalPartyWorldPackets.PeerRejected(3,2));
            return;
        }
        _duelInvitations[target.Id]=pending;
        await Reply(LocalPartyWorldPackets.CommandAccepted());
    }

    private async ValueTask AnswerDuelInvitation(Peer target,LocalPartyWorldPackets.PeerAnswer answer,ushort sequence,
        bool blocked,CancellationToken token)
    {
        async ValueTask Reject()=>await ReplyAsync(target,11,sequence,LocalPartyWorldPackets.AnswerRejected(2),token);
        if(!_duelInvitations.TryGetValue(target.Id,out var pending)||pending.SourceActor!=answer.Source)
        {
            await Reject();
            return;
        }
        _duelInvitations.Remove(target.Id);
        if(blocked||!DuelInvitationCurrent(pending))
        {
            await Reject();
            return;
        }
        if(answer.Refused)
        {
            // N8 has no type 2 text branch. A party decline would display the wrong invitation.
            await ReplyAsync(target,11,sequence,LocalPartyWorldPackets.DuelInvitationAnswered(answer.Source),token);
            return;
        }
        var empty=pending.Room.Seats.First(s=>s.Team==255&&s.Player==null);
        if(!await JoinDuelCore(target,pending.Room,empty,answer.Source,sequence,token))await Reject();
    }
}
