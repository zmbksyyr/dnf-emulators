using System.Buffers.Binary;

namespace Dnf100.Multiplayer;

// Transient membership belongs to authenticated connection generations, never
// to reusable actor numbers. The native host still owns all character assets.
internal sealed partial class TownMirror
{
    private sealed record RaidPartyScope(Guid Battle,byte Area,byte Squad=0);

    private sealed class TownParty(ushort id,MirrorPeer leader,RaidPartyScope? raid=null)
    {
        internal readonly ushort Id=id;
        internal readonly byte Channel=(leader.OrdinaryChannel??leader.RaidChannel)?.Channel??11;
        internal readonly byte Group=(leader.OrdinaryChannel??leader.RaidChannel)?.Group??1;
        internal readonly RaidPartyScope? Raid=raid;
        internal MirrorPeer Leader=leader;
        internal readonly MirrorPeer?[] Slots=new MirrorPeer?[4];
        internal readonly HashSet<(Guid Target,Guid Peer)> PublishedRoutes=[];
        internal SharedDungeonSession? Dungeon;
        internal IEnumerable<MirrorPeer> Members=>Slots.OfType<MirrorPeer>();
    }
    private readonly Dictionary<Guid,TownParty> memberParties=[];
    private ushort nextParty=0x6000;
    private TownParty? PartyOf(MirrorPeer peer)=>memberParties.GetValueOrDefault(peer.Id);
    private TownParty AllocateParty(MirrorPeer leader,RaidPartyScope? raid=null)
    {
        // Do not reuse a live model key when the counter wraps.
        while(memberParties.Values.Any(p=>p.Id==nextParty)||nextParty is 0 or ushort.MaxValue)nextParty++;
        return new(nextParty++,leader,raid);
    }
    private static byte[] ResponseAck(ushort actor,byte mode){var b=new byte[mode==1?5:4];b[0]=1;BinaryPrimitives.WriteUInt16LittleEndian(b.AsSpan(1),actor);b[3]=mode;return b;}

    private bool InviteAnchor(MirrorPeer source,MirrorPeer target,out MirrorPeer anchor,out TownParty? party)
    {
        var a=PartyOf(source);var b=PartyOf(target);anchor=source;party=a;
        if(RosterFrozen(source)||RosterFrozen(target))return false;
        if((RaidOf(source) is not null||RaidOf(target) is not null)&&
           (!CanReformRaidParty(source,target,out var scope)||a is not null&&a.Raid!=scope||b is not null&&b.Raid!=scope))return false;
        if(a is not null){return b is null&&a.Leader==source&&a.Members.Count()<4;}
        if(b is not null){anchor=target;party=b;return b.Leader==target&&b.Members.Count()<4;}
        return true;
    }

    private bool RosterFrozen(MirrorPeer peer)=>dungeonSessions.TryGetValue(peer.Id,out var run)&&run.RosterFrozen;

    private async Task<bool> AcceptParty(MirrorPeer source,MirrorPeer target,PendingInvite invitation)
    {
        if(!InviteAnchor(source,target,out var anchor,out var party)||anchor!=invitation.Anchor||party!=invitation.Party){await target.Reply!(11,[0,19,0]);return false;}
        var joining=anchor==source?target:source;
        if(transport is not null){
            var prospective=(party?.Members??new[]{anchor}).Append(joining).ToArray();
            if(prospective.Any(p=>p.NativeRoutingKey==0||p.RemoteAddress is null)||prospective.Select(p=>p.NativeRoutingKey).Distinct().Count()!=prospective.Length){await target.Reply!(11,[0,19,0]);diagnostic(new{kind="party-transport-admission-deferred",reason="native login identity unavailable"});return false;}
        }
        if(party is null){
            CanReformRaidParty(source,target,out var scope);
            party=AllocateParty(anchor,scope);party.Slots[0]=anchor;memberParties[anchor.Id]=party;
        }
        int slot=Array.FindIndex(party.Slots,p=>p is null);
        if(slot<0){await target.Reply!(11,[0,20,0]);return false;}
        party.Slots[slot]=joining;memberParties[joining.Id]=party;
        foreach(var member in party.Members)ClearPending(member);
        try{if(transport is not null)transport.Sync(party.Id,party.Members.Select(p=>p.RelayMember()).ToArray());}
        catch(Exception e)when(e is IOException or System.Net.Sockets.SocketException){await LeaveParty(joining);await target.Reply!(11,[0,19,0]);diagnostic(new{kind="party-transport-unavailable",error=e.GetType().Name});return false;}
        await target.Reply!(11,ResponseAck(source.Actor,0));
        if(party.Raid is {Squad:>0} raid&&RaidOf(anchor) is {Admission:{} launch} battle)
        {
            foreach(var admitted in party.Members)
            {
                byte old=RaidRoomKey(battle,launch,admitted);
                if(battle.LateRooms.TryGetValue(old,out var pending)&&pending.World is null)
                {battle.LateRooms.Remove(old);pending.Retire();}
                battle.Squads[admitted.Id]=raid.Squad;
            }
            await PublishRaid(battle);
        }
        await PublishParty(party);
        if(party.Raid is {Squad:>0}&&RaidOf(anchor) is {} active)
            foreach(var member in party.Members)await PublishRaidGauges(active,member);
        diagnostic(new{kind="town-party-joined",party=party.Id,leader=party.Leader.Actor,members=party.Members.Select(p=>p.Actor).ToArray(),sharedDungeonImplemented=false});
        return true;
    }

    private async Task PublishParty(TownParty party)
    {
        // A failed publication can close several recipients before their
        // individual Remove calls acquire the town gate. Retire those slots
        // together; never hand an empty/singleton roster to PartyTransport.
        foreach(var departed in party.Members.Where(p=>!Current(p)).ToArray())
        {
            party.Slots[Array.IndexOf(party.Slots,departed)]=null;
            if(memberParties.GetValueOrDefault(departed.Id)==party)memberParties.Remove(departed.Id);
            ClearPending(departed);party.Dungeon?.MemberDisconnected(departed);
        }
        var members=party.Members.Where(Current).ToArray();
        if(members.Length==0)
        {
            transport?.Remove(party.Id);
            party.PublishedRoutes.Clear();return;
        }
        bool leaderChanged=!members.Contains(party.Leader);
        if(leaderChanged)party.Leader=members[0];
        byte leader=(byte)Array.IndexOf(party.Slots,party.Leader);
        var body=TownPartyWire.Snapshot(party.Id,leader,party.Slots.Select((p,i)=>(Peer:p,Slot:(byte)i)).Where(r=>r.Peer is not null).Select(r=>(r.Slot,r.Peer!.Actor)).ToArray(),party.Channel,party.Group);
        if(members.Length==1){transport?.Remove(party.Id);party.PublishedRoutes.Clear();}
        else if(transport is not null)transport.Sync(party.Id,members.Select(p=>p.RelayMember()).ToArray());
        // The 100 N11 reader resolves already-created actor objects (RVA
        // 3434ef5). Install missing profiles for ALL recipients first; do not
        // recreate established actors on a leader/roster-only refresh.
        foreach(var target in members)foreach(var source in members.Where(p=>p!=target&&!target.Known.ContainsKey(p.Id))){
            if(await Send(target,Projection(source,true)))target.Known[source.Id]=source.Actor;
        }
        if(transport is not null&&members.Length>=2){
            foreach(var member in members)transport.SeedFromProbe(party.Id,member.Id,member.ReportedUdpPort);
            party.PublishedRoutes.RemoveWhere(r=>!members.Any(p=>p.Id==r.Target)||!members.Any(p=>p.Id==r.Peer));
            var additions=members.Select(target=>(Target:target,Peers:members.Where(p=>p!=target&&!party.PublishedRoutes.Contains((target.Id,p.Id))).ToArray())).Where(r=>r.Peers.Length>0).ToArray();
            // Reference90 uses a party-wide N11 barrier before the first N9:
            // the roster starts native peer-controller formation. A per-peer
            // N9/N11 loop lets one member transmit before others have routes.
            // The 100 wire layout is independently decoded, not copied from 90.
            var notices=additions.Select(r=>(r.Target,r.Peers,Body:PartyEndpoints(party,r.Target,r.Peers))).ToArray();
            foreach(var notice in notices)if(await Send(notice.Target,[(11,notice.Body)]))foreach(var remote in notice.Peers)party.PublishedRoutes.Add((notice.Target.Id,remote.Id));
        }
        // Leadership changes and removals update membership without replaying
        // unchanged N11 rows, which would reset an established peer link.
        var vitals=PartyVitalsBody(party);
        bool activeDungeon=party.Dungeon is {RosterFrozen:true}||party.Raid is not null&&members.Any(p=>p.InRaidDungeon);
        (ushort Opcode,byte[] Body)[] noticesForRoster=leaderChanged&&activeDungeon?[(9,body),(26,[leader]),(153,vitals)]:[(9,body),(153,vitals)];
        foreach(var target in members)await Send(target,noticesForRoster);
        // Send may have marked more sockets closed. Each iteration removes at
        // least one of four slots, and keeps any surviving pair's UDP ports.
        if(party.Members.Any(p=>!Current(p)))await PublishParty(party);
    }

    private async Task LeaveParty(MirrorPeer peer,bool kicked=false,bool preserveRaidAssignment=false)
    {
        if(PartyOf(peer) is not {} party)return;
        bool returnFromRaid=false;
        RaidLobby? changedRaid=null;
        if(party.Raid is {Squad:>0} scope&&RaidOf(peer) is {Admission:{Late:not null} launch} lobby&&launch.Receipt.Battle.Id==scope.Battle)
        {
            returnFromRaid=peer.InRaidDungeon&&Current(peer);
            if(!await LeaveLateRaidRoom(lobby,peer)&&!peer.Closed)return;
            if(!preserveRaidAssignment){lobby.Squads[peer.Id]=0;changedRaid=lobby;}
        }
        memberParties.Remove(peer.Id);
        if(dungeonSessions.TryGetValue(peer.Id,out var dungeon))dungeon.MemberDeparted(peer);
        int slot=Array.IndexOf(party.Slots,peer);if(slot>=0)party.Slots[slot]=null;
        var deleted=TownPartyWire.Delete(party.Id,party.Channel,party.Group);
        if(!peer.Closed)
        {
            // The 100 N10 reader resolves the old party slot before showing
            // the kick dialog. Keep the notice and roster removal ordered.
            if(kicked&&slot>=0)await Send(peer,[(10,[(byte)slot,0]),(9,deleted)]);
            else await Send(peer,[(9,deleted)]);
        }
        ClearPending(peer);
        foreach(var member in party.Members)ClearPending(member);
        await PublishParty(party);
        if(returnFromRaid&&RaidOf(peer) is {} raid)await PublishPersonalRaidReturn(raid,peer);
        if(changedRaid is not null)await PublishRaid(changedRaid);
        diagnostic(new{kind="town-party-left",party=party.Id,actor=peer.Actor,remaining=party.Members.Select(p=>p.Actor).ToArray()});
        await Reconcile(returnFromRaid?peer:null);
    }

    private async Task<bool> PartyCommand(MirrorPeer peer,ushort opcode,byte[] body)
    {
        var party=PartyOf(peer);
        if(opcode==166&&party is not null&&body.Length==0)
        {
            await Send(peer,[(153,PartyVitalsBody(party))]);
            return true;
        }
        if(dungeonSessions.TryGetValue(peer.Id,out var existing)&&!existing.Ended){
            if(party is not null&&(opcode==132&&existing.CurrentStage==SharedDungeonSession.Stage.Loading||opcode==42&&
                (existing.CurrentStage is SharedDungeonSession.Stage.Active or SharedDungeonSession.Stage.Loading or SharedDungeonSession.Stage.Moving||
                    existing.CurrentStage==SharedDungeonSession.Stage.Cleared&&party.Leader!=peer)))
            {
                if(body.AsSpan().IndexOfAnyExcept((byte)0)>=0){await peer.Reply!(opcode,[0,19,0]);return true;}
                await LeaveParty(peer);return true;
            }
            if(existing.RosterFrozen&&opcode is 3 or 4 or 7 && !existing.TryCloseUnenteredSelection("character changing before entering")){
                await peer.Reply!(opcode,[0,19,0]);return true;
            }
            // Once both native carriers have returned, the same party may
            // change leader or start a fresh run. Retire the old publisher;
            // Start waits for its drain outside this town lock.
            if(existing.CurrentStage==SharedDungeonSession.Stage.Returned&&opcode is 15 or 121)existing.Abort("returned party starts a new admission");
            else if(existing.Request(peer,opcode,body))return true;
        }
        if(enableSharedDungeonDiagnostics&&party is not null&&opcode==15){
            var roster=party.Slots.Select((p,i)=>(Peer:p,Slot:(byte)i)).Where(r=>r.Peer is not null).Select(r=>(Peer:r.Peer!,r.Slot)).ToArray();
            // Each native carrier decides whether this location is a dungeon
            // entrance. The party must share the leader's current location.
            bool eligible=party.Leader==peer&&roster.Length is >=1 and <=4&&roster.All(r=>Current(r.Peer)&&r.Peer.Ready&&r.Peer.Located&&r.Peer.Town==peer.Town&&r.Peer.Area==peer.Area&&SharedDungeonSession.CanJoin(r.Peer));
            if(!eligible||body.Length!=8||body.AsSpan().IndexOfAnyExcept((byte)0)>=0){await peer.Reply!(15,[0,19,0]);return true;}
            IReadOnlyDictionary<Guid,(ushort Opcode,byte[] Body)[]> views;
            try{views=DungeonPartyViews(party,party.Leader,roster);}
            catch(ArgumentException e){
                diagnostic(new{kind="shared-party-selector-refused",party=party.Id,actor=peer.Actor,reason=e.Message});
                await peer.Reply!(15,[0,19,0]);return true;
            }
            void ReleaseMember(SharedDungeonSession run,MirrorPeer member) =>
                ((ICollection<KeyValuePair<Guid,SharedDungeonSession>>)dungeonSessions).Remove(new(member.Id,run));
            var run=new SharedDungeonSession(peer,roster,diagnostic,ended=>{foreach(var row in roster)ReleaseMember(ended,row.Peer);},
                (leader,active)=>active.Length==roster.Length?views:DungeonPartyViews(party,leader,active),ReleaseMember);
            party.Dungeon=run;foreach(var row in roster)if(!dungeonSessions.TryAdd(row.Peer.Id,run)){run.Abort("duplicate shared admission");throw new InvalidDataException("Shared admission generation already exists");}
            run.Start(body);return true;
        }
        if(opcode==13){
            if(body.AsSpan().IndexOfAnyExcept((byte)0)>=0){await peer.Reply!(13,[0,19,0]);return true;}
            if(peer.Reply is not null)await peer.Reply(13,[1]);await LeaveParty(peer);return true;
        }
        if(opcode is 14 or 121){
            bool valid=party is not null&&party.Leader==peer&&body.Length>=1&&body[0]<4&&body.AsSpan(1).IndexOfAnyExcept((byte)0)<0;
            var target=valid?party!.Slots[body[0]]:null;
            if(target is null||target==peer){if(peer.Reply is not null)await peer.Reply(opcode,[0,19,0]);return true;}
            if(opcode==14){
                if(peer.Reply is not null)await peer.Reply(14,[1]);await LeaveParty(target,kicked:true);
            }
            else{party!.Leader=target;foreach(var member in party.Members)ClearPending(member);await PublishParty(party);diagnostic(new{kind="town-party-leader",party=party.Id,leader=target.Actor});}
            return true;
        }
        if(party is not null&&opcode is 12 or 15 or 16 or 335 or >=664 and <=670){
            // The backend still runs independent solo dungeon instances. Keep
            // requests out of that path until shared instance ownership exists.
            if(peer.Reply is not null)await peer.Reply(opcode,[0,19,0]);
            diagnostic(new{kind="town-party-command-deferred",actor=peer.Actor,opcode,party=party.Id,reason="shared native instance not integrated"});return true;
        }
        return false;
    }

    private byte[] PartyEndpoints(TownParty party,MirrorPeer target,MirrorPeer[] members)=>
        PartyEndpointWire.Build(members.Select(p=>(p.Actor,transport!.Advertise,checked((ushort)transport.Endpoint(party.Id,target.Id,p.Id)),
            p.NativeRoutingKey,p.PathMtu,(p.PartyVitals??PartyMemberVitals.InitialTown).Percent)).ToArray());

    private Dictionary<Guid,(ushort Opcode,byte[] Body)[]> DungeonPartyViews(TownParty party,MirrorPeer leader,(MirrorPeer Peer,byte Slot)[] roster,bool advertiseEndpoints=true)
    {
        byte leaderSlot=roster.Single(r=>r.Peer==leader).Slot;
        var snapshot=TownPartyWire.Snapshot(party.Id,leaderSlot,roster.Select(r=>(r.Slot,r.Peer.Actor)).ToArray(),party.Channel,party.Group);
        var views=new Dictionary<Guid,(ushort Opcode,byte[] Body)[]>();
        foreach(var (target,_) in roster)
        {
            var remotes=roster.Where(r=>r.Peer!=target).Select(r=>r.Peer).ToArray();
            var view=new List<(ushort,byte[])>();
            foreach(var source in remotes)
            {
                view.Add((2,PartyActorProfile(source)));
                if(source.Binding is {} binding)view.Add((2,binding.ToArray()));
                else if(source.SharedDungeonLogin is {Established:true})
                    throw new ArgumentException("A party member has no current native dungeon actor binding");
            }
            if(advertiseEndpoints&&transport is not null&&remotes.Length!=0)view.Add((11,PartyEndpoints(party,target,remotes)));
            view.Add((9,snapshot));
            view.Add((26,[leaderSlot]));
            view.Add((153,PartyVitalsBody(party)));
            views.Add(target.Id,view.ToArray());
        }
        return views;
    }

    private byte[] PartyVitalsBody(TownParty party)=>TownPartyWire.Vitals(party.Slots.Select((p,i)=>(Peer:p,Slot:(byte)i))
        .Where(row=>row.Peer is {} peer&&Current(peer))
        .Select(row=>(row.Peer!.Actor,row.Slot,row.Peer!.PartyVitals??PartyMemberVitals.InitialTown)).ToArray());

    private async Task RefreshPartyScene(TownParty party,MirrorPeer changed)
    {
        var members=party.Members.Where(Current).ToArray();
        var batch=new List<(ushort Opcode,byte[] Body)>();
        foreach(var member in members)
            if(member!=changed&&!member.Ready)batch.Add((2,PartyActorProfile(member)));
        var vitals=PartyVitalsBody(party);
        batch.Add((153,vitals));
        await Send(changed,batch);
        foreach(var member in members)
            if(member!=changed)await Send(member,[(153,vitals)]);
    }

    private static byte[] PartyActorProfile(MirrorPeer peer)=>TownPartyWire.TownProfile(peer.Profile!,peer.PartyVitals?.Percent??100);
}

internal readonly record struct PartyMemberVitals(byte Percent,byte Status,byte Secondary=0)
{
    // The client starts with a full in-town status when no native update has
    // been received. This is a UI seed; combat damage and MP remain native.
    internal static PartyMemberVitals InitialTown=>new(100,0);
}

internal static class TownPartyWire
{
    internal static byte[] TownProfile(byte[] profile,byte percent)
    {
        // S9A1's native Mode0 tail stores the shared town-bar percentage
        // fifteen bytes from the logical end, before encryption padding.
        int first=Math.Max(151,profile.Length-22);
        int found=-1;
        for(int at=first;at<=profile.Length-15;at++)
        {
            if(profile[at-5]!=6||profile.AsSpan(at-17,12).IndexOfAnyExcept((byte)0)>=0||
               profile.AsSpan(at-4,4).IndexOfAnyExcept((byte)0)>=0||profile[at]>100||
               profile.AsSpan(at+1,8).IndexOfAnyExcept((byte)0)>=0||profile[at+9]>1||
               profile.AsSpan(at+10).IndexOfAnyExcept((byte)0)>=0)continue;
            if(found>=0)return profile;
            found=at;
        }
        if(found<0||profile[found]==percent)return profile;
        var response=profile.ToArray();response[found]=percent;return response;
    }

    // The current 100 N153 reader consumes count plus six bytes per actor.
    internal static byte[] Vitals((ushort Actor,byte Slot,PartyMemberVitals Vitals)[] members)
    {
        var body=new byte[1+6*members.Length];
        body[0]=(byte)members.Length;
        for(int i=0;i<members.Length;i++)
        {
            var row=members[i];int at=1+6*i;
            BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(at),row.Actor);
            body[at+2]=row.Vitals.Percent;
            body[at+3]=row.Vitals.Secondary;
            body[at+4]=row.Slot;
            body[at+5]=row.Vitals.Status;
        }
        return body;
    }

    internal static PartyMemberVitals? ReadVitals(byte[] body,ushort actor)
    {
        if(body.Length==0||body[0]>4)return null;
        int end=1+6*body[0];
        if(end>body.Length||body.Length-end>=16||body.AsSpan(end).IndexOfAnyExcept((byte)0)>=0)return null;
        for(int at=1;at<end;at+=6)
            if(BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan(at))==actor&&body[at+2]<=100&&body[at+5]<=1)
                return new(body[at+2],body[at+5],body[at+3]);
        return null;
    }
    // Decoded from this 100 EXE's NOTI9 reader (RVA 3407020), not from the
    // shorter 90-version layout. Title kind 0 calls RVA 4fb41d0, which reads
    // a u32 byte length and the corresponding title bytes. A zero length uses
    // localized default text; it STILL consumes the four-byte length. Its
    // effect trailer consumes u32 + u8
    // even when both counts/discriminators are zero.
    internal static byte[] Snapshot(ushort party,byte leader,(byte Slot,ushort Actor)[] members,byte channel=11,byte group=1)
    {
        if(members.Length is <1 or >4||members.Any(m=>m.Slot>=4||m.Actor is 0 or ushort.MaxValue)||members.Select(m=>m.Slot).Distinct().Count()!=members.Length||members.Select(m=>m.Actor).Distinct().Count()!=members.Length||!members.Any(m=>m.Slot==leader))throw new ArgumentException("Invalid party snapshot");
        using var stream=new MemoryStream();using var w=new BinaryWriter(stream);
        Header(w,party,0,channel,group);
        w.Write(group);w.Write((byte)0);w.Write(0u);w.Write(channel);w.Write((byte)4);
        w.Write(0u);w.Write((byte)0);w.Write((ushort)0);w.Write((byte)0);w.Write((byte)0);w.Write((ushort)0);
        w.Write(new byte[13]);
        w.Write((byte)members.Length);
        foreach(var member in members){w.Write(member.Slot);w.Write(member.Actor);w.Write(new byte[6]);w.Write(0u);}
        // Extra-list count, channel metadata, leader slot, override, seven flags.
        w.Write((byte)0);w.Write(channel);w.Write(leader);w.Write(new byte[8]);
        w.Write(0u);w.Write((byte)0);
        return stream.ToArray();
    }
    internal static byte[] Delete(ushort party,byte channel=11,byte group=1){using var stream=new MemoryStream();using var w=new BinaryWriter(stream);Header(w,party,3,channel,group);return stream.ToArray();}
    private static void Header(BinaryWriter w,ushort party,byte kind,byte channel,byte group){w.Write((ushort)1);w.Write((ushort)9999);w.Write(party);w.Write(group);w.Write(channel);w.Write((byte)0);w.Write(kind);w.Write((byte)0);w.Write((byte)0);}
}
