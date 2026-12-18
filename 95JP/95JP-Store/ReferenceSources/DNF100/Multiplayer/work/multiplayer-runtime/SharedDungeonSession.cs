using System.Buffers.Binary;
using System.Threading.Channels;

namespace Dnf100.Multiplayer;

// Isolated integration of the native carrier with the shared
// owner. Full navigation, private loot and settlement must pass before this can
// be enabled for players. All callbacks post events; no sibling response pump is
// awaited while a town/party lock is held.
internal sealed class SharedDungeonSession
{
    internal enum Stage { Selecting, Selected, Entering, Moving, Loading, Active, Cleared, Reopening, Retiring, Returned, Ended }
    private sealed record Event(MirrorPeer Peer,bool Native,byte Classification,ushort Opcode,byte[] Body,bool Departing=false);
    private sealed class Member(MirrorPeer peer,byte slot)
    {
        internal readonly MirrorPeer Peer=peer;
        internal readonly byte Slot=slot;
        internal byte[]? Selector,Info;
        internal bool SelectorResponseKnown,SelectorRejected;
        internal byte[]? SelectorFailure;
        internal NativeDungeonRoom? Room;
        internal byte[]? Revisit;
        internal bool RequestedLoad,NativeLoadSent,NativeLoadAck,NativeLoadFinish,Retired;
        internal bool TransportLost;
        internal bool Unavailable=>Peer.Closed||TransportLost;
        internal bool EntryAckSeen,NativeEntered,EntryRejected;
        internal bool EntryRoomReceived,AdmissionTownReady;
        internal Event? EntryAcknowledgement;
        internal Event? ResultExitAck;
        internal byte[]? EntryFailure;
        internal bool MoveReplyPending;
        internal bool MoveRejected;
        internal NativeDungeonRoom? MoveRoom;
        internal byte[]? MoveRevisit;
        internal byte[]? MoveFailure;
        internal string? MoveError;
        internal bool Dead;
        internal bool ReviveAck;
        internal ushort LifePending;
        internal long LifeStarted;
        internal readonly List<Event> Held=[];
        internal readonly Queue<Effect> Pending=[];
        internal readonly Queue<(Effect? Effect,long Started)> Rosters=[];
        internal PrivateSceneKeys Keys=null!;
        internal Pickup? Pickup;
        internal Event? ClearNotice;
        internal byte[]? DeferredResult;
        internal readonly Dictionary<ushort,ushort> ActorRoutes=[];
    }
    private sealed class Pickup(ushort world,uint native){internal readonly ushort World=world;internal readonly uint Native=native;internal readonly long Started=Environment.TickCount64;internal bool Ack;internal byte[]? Notice;}
    private sealed class Effect(SharedDungeonWorld.DeathFact? fact,SharedPassiveObjects.Fact? passive,byte[] body)
    {
        internal readonly SharedDungeonWorld.DeathFact? Fact=fact;
        internal readonly SharedPassiveObjects.Fact? Passive=passive;
        internal readonly byte[] Body=body;
        internal Guid Id=>Fact?.Id??Passive!.Id;
        internal readonly long Started=Environment.TickCount64;
        internal bool Sent,Ack,Notice;
    }
    private readonly SharedPassiveObjects passiveObjects=new();
    private Member[] members;
    private readonly System.Collections.Concurrent.ConcurrentDictionary<Guid,(MirrorPeer Peer,ushort Opcode,long Started)> departing=[];
    private readonly Action<SharedDungeonSession,MirrorPeer>? memberReleased;
    private readonly HashSet<ushort> admittedActors;
    private SharedDungeonSettlement settlement;
    private ushort retirementOpcode=42;
    private MirrorPeer leader;
    private readonly Func<MirrorPeer,(MirrorPeer Peer,byte Slot)[],IReadOnlyDictionary<Guid,(ushort Opcode,byte[] Body)[]>>? buildPartyViews;
    private SharedDungeonWorld world;
    private readonly SceneKeySpace sceneKeys;
    private readonly HashSet<ushort> retiredDeaths=[];
    private readonly HashSet<(byte X,byte Y)> visited=[];
    private readonly HashSet<Guid> nativeClears=[];
    private NativeDungeonRoom? canonicalRoom;
    private sealed class CachedRoom(SharedDungeonWorld world,NativeDungeonRoom canonical,Dictionary<Guid,NativeDungeonRoom> native)
    {
        internal readonly SharedDungeonWorld World=world;internal readonly NativeDungeonRoom Canonical=canonical;internal readonly Dictionary<Guid,NativeDungeonRoom> Native=native;
        internal Dictionary<ushort,SharedDungeonWorld.DeathFact> Facts=[];
    }
    private readonly Dictionary<(byte X,byte Y),CachedRoom> cachedRooms=[];
    private CachedRoom? reloading;
    private CertifiedDungeon3.Layout? layout;
    private uint requestedDungeon;
    private byte requestedDifficulty;
    private byte[]? lastEntryRequest;
    private byte? nextResultOption;
    private byte expectedX,expectedY;
    private readonly Channel<Event> mailbox=Channel.CreateBounded<Event>(new BoundedChannelOptions(512){SingleReader=true,AllowSynchronousContinuations=false});
    private readonly Dictionary<ushort,SharedDungeonWorld.DeathFact> facts=[];
    private readonly Dictionary<Guid,List<MirrorPeer>> requesters=[];
    private readonly Action<object> log;
    private readonly Action<SharedDungeonSession> ended;
    private int phase=(int)Stage.Selecting;
    private long stageSince=Environment.TickCount64;
    private long queuedBytes;
    private long clearStarted;
    private readonly object routingGate=new();
    private bool normalDetach;
    private bool drainTownFrames;
    private bool recoveringAdmission;
    private string? admissionError;
    private bool cancellingSelection;
    private bool refusedSelection;
    private bool recoveringMovement;
    private bool recoveringLoading;
    internal Stage CurrentStage=>(Stage)Volatile.Read(ref phase);
    internal bool Ended=>CurrentStage==Stage.Ended;
    internal bool RosterFrozen=>CurrentStage is not (Stage.Returned or Stage.Ended);
    internal bool TownPositionFrozen=>PositionFrozen(CurrentStage);
    private bool PositionFrozen(Stage stage)=>stage is Stage.Selecting or Stage.Selected or Stage.Entering or Stage.Loading||
        stage==Stage.Retiring&&(recoveringAdmission||cancellingSelection);
    internal Task Completion {get;}

    internal static bool CanJoin(MirrorPeer peer) => peer.NativeCommand is not null&&peer.Reply is not null&&
        (peer.NativeRoutingKey is >=1906110601 and <=1906110604||
         peer.SharedDungeonLogin is {Established:true} login&&login.Mid==peer.NativeRoutingKey);

    internal SharedDungeonSession(MirrorPeer leader,(MirrorPeer Peer,byte Slot)[] roster,Action<object> log,Action<SharedDungeonSession> ended,
        Func<MirrorPeer,(MirrorPeer Peer,byte Slot)[],IReadOnlyDictionary<Guid,(ushort Opcode,byte[] Body)[]>>? buildPartyViews=null,
        Action<SharedDungeonSession,MirrorPeer>? memberReleased=null)
    {
        if(roster.Length is <1 or >4||roster.Any(r=>!CanJoin(r.Peer))||roster.Select(r=>r.Peer.NativeRoutingKey).Distinct().Count()!=roster.Length||!roster.Any(r=>r.Peer==leader))
            throw new InvalidDataException("Shared carrier diagnostics require up to four distinct authorized native identities");
        this.leader=leader;this.log=log;this.ended=ended;members=roster.Select(r=>new Member(r.Peer,r.Slot)).ToArray();
        this.buildPartyViews=buildPartyViews;this.memberReleased=memberReleased;
        admittedActors=roster.Select(r=>r.Peer.Actor).ToHashSet();
        sceneKeys=new(roster.Select(r=>(uint)r.Peer.Actor));foreach(var member in members)member.Keys=new(sceneKeys);world=NewWorld();
        settlement=NewSettlement();
        Completion=Run();
    }

    private SharedDungeonSettlement NewSettlement()=>
        new(members.Select(m=>(m.Peer,m.Slot,(IReadOnlyDictionary<ushort,ushort>)m.ActorRoutes)).ToArray(),log,
            async (peer,opcode,body)=>{await Deliver(new(peer,false,1,opcode,body));},
            async (peer,rows)=>{await PublishToMember(peer,()=>peer.Send(rows));});
    internal void Start(byte[] selector)
    {
        var ready=Task.WhenAll(members.Select(m=>m.Peer.NativeDrain));
        if(ready.IsCompletedSuccessfully)Post(new(leader,false,1,15,selector.ToArray()));else _=StartAfterDrain(ready,selector.ToArray());
    }
    private async Task StartAfterDrain(Task ready,byte[] selector)
    {
        try{await ready;lock(routingGate){if(!Ended)Post(new(leader,false,1,15,selector));}}
        catch(Exception e){Abort("previous native publisher did not drain: "+e.GetType().Name);}
    }
    internal bool Request(MirrorPeer peer,ushort opcode,byte[] body)
    {
        var stage=CurrentStage;
        if(stage==Stage.Ended)return false;
        if(opcode==132&&PositionFrozen(stage))
        {
            if(body.Length==0&&(stage==Stage.Loading||stage==Stage.Selected&&peer==leader))
                Post(new(peer,false,1,opcode,body));
            return true;
        }
        if(opcode==8&&CurrentStage is not (Stage.Selecting or Stage.Selected or Stage.Returned)&&
            body.Length==8&&BinaryPrimitives.ReadUInt16LittleEndian(body)==ushort.MaxValue&&body[2]==2&&body.AsSpan(3).IndexOfAnyExcept((byte)0)<0)
        {Post(new(peer,false,1,opcode,body.ToArray()));return true;}
        if(opcode is 12 or 15 or 16 or 37 or 39 or 40 or 41 or 42 or 43 or 45 or 46 or 66 or 69 or 70 or 71 or 72 or 117 or 121 or 335 or >=664 and <=670){Post(new(peer,false,1,opcode,body.ToArray()));return true;}
        return false;
    }
    internal bool Native(MirrorPeer peer,byte classification,ushort opcode,byte[] body)
    {
        lock(routingGate){var stage=CurrentStage;if(stage==Stage.Ended)return false;
            if(stage is Stage.Selecting or Stage.Selected&&!departing.ContainsKey(peer.Id)&&
               !(classification==0&&opcode==27||classification==1&&opcode==15))return false;
            Post(new(peer,true,classification,opcode,body.ToArray()));return true;}
    }
    private void Post(Event item){long size=item.Body.Length;if(size>4*1024*1024){Abort("shared event byte envelope exceeded");return;}if(Interlocked.Add(ref queuedBytes,size)>8*1024*1024){Interlocked.Add(ref queuedBytes,-size);Abort("shared mailbox byte envelope exceeded");return;}if(!mailbox.Writer.TryWrite(item)){Interlocked.Add(ref queuedBytes,-size);Abort("shared mailbox unavailable");}}
    internal void Abort(string reason)
    {
        lock(routingGate){if(Ended)return;
            if(CurrentStage==Stage.Returned){Detach(reason,drainTown:true);return;}
            Set(Stage.Ended);RetireWorlds();mailbox.Writer.TryComplete();foreach(var m in members)m.Peer.Disconnect?.Invoke();ended(this);log(new{kind="shared-diagnostic-aborted",world=world.Id,reason});}
    }

    internal bool TryCloseUnenteredSelection(string reason)
    {
        lock(routingGate)
        {
            if(CurrentStage!=Stage.Selected)return Ended;
            RetireWorlds();
            Detach(reason,drainTown:false);
            return true;
        }
    }

    internal bool TryCloseReturned(string reason)
    {
        lock(routingGate)
        {
            if(Ended)return true;
            if(CurrentStage!=Stage.Returned)return false;
            Detach(reason,drainTown:true);
            return true;
        }
    }

    internal void MemberDisconnected(MirrorPeer peer)=>MemberDeparted(peer);

    internal void MemberDeparted(MirrorPeer peer)
    {
        lock(routingGate)
        {
            if(!Ended)Post(new(peer,false,0,0,[],Departing:true));
        }
    }

    private void Detach(string reason,bool drainTown)
    {
        normalDetach=true;
        drainTownFrames=drainTown;
        foreach(var member in members)member.Peer.NativeDrain=Completion;
        Set(Stage.Ended);
        mailbox.Writer.TryComplete();
        ended(this);
        log(new{kind="shared-diagnostic-closed",world=world.Id,reason});
    }
    private async Task Run()
    {
        try{
            while(!Ended||normalDetach){
                using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(1));bool available;
                try{available=await mailbox.Reader.WaitToReadAsync(timeout.Token);}catch(OperationCanceledException){await CheckDeadlines();continue;}
                if(!available)break;
                while(mailbox.Reader.TryRead(out var item)){
                    Interlocked.Add(ref queuedBytes,-item.Body.Length);
                    if(Ended){if(drainTownFrames&&item.Native&&!item.Peer.Closed&&!(refusedSelection&&((item.Classification,item.Opcode) is (0,27) or (1,15)))&&!DiscardFailedAdmissionFrame(item)){try{await Deliver(item);}catch(Exception e){log(new{kind="shared-diagnostic-drain-recipient-closed",error=e.GetType().Name});}}continue;}
                    foreach(var lost in members.Where(m=>m.Unavailable).ToArray())await RemoveMember(lost);
                    if(!Ended)await CheckDeadlines();
                    var member=members.SingleOrDefault(m=>m.Peer==item.Peer);
                    if(member is null){await DepartingEvent(item);continue;}
                    if(item.Departing)await RemoveMember(member);
                    else if(!Ended&&item.Native)await NativeEvent(member,item);
                    else if(!Ended)await RequestEvent(member,item);
                }
            }
        }catch(Exception e){Abort(e.GetType().Name+": "+e.Message);}
        finally{while(mailbox.Reader.TryRead(out _)){}foreach(var member in members){member.Held.Clear();member.Pending.Clear();member.Rosters.Clear();}facts.Clear();requesters.Clear();cachedRooms.Clear();}
    }

    private async Task RemoveMember(Member source)
    {
        var peer=source.Peer;
        var stage=CurrentStage;
        members=members.Where(member=>member!=source).ToArray();
        if(peer==leader&&members.Length!=0)leader=members[0].Peer;
        foreach(var active in cachedRooms.Values.Select(room=>room.World).Append(world).Distinct())active.RemoveMember(peer.Id);
        nativeClears.Remove(peer.Id);
        if(nativeClears.Count==0)clearStarted=0;
        foreach(var requests in requesters.Values)requests.Remove(peer);
        foreach(var effect in source.Pending)
            if(effect.Passive is {} passive&&!members.Any(m=>m.Pending.Any(e=>e.Id==passive.Id)))passive.Completed=true;

        if(source.Unavailable||stage==Stage.Returned||source.Retired)memberReleased?.Invoke(this,peer);
        else
        {
            ushort command=stage switch{Stage.Selecting or Stage.Selected=>132,Stage.Retiring=>retirementOpcode,_=>42};
            departing[peer.Id]=(peer,command,Environment.TickCount64);
            try
            {
                if(stage!=Stage.Retiring)await peer.NativeCommand!(command,[]);
            }
            catch(Exception error)when(error is IOException or System.Net.Sockets.SocketException or ObjectDisposedException or OperationCanceledException)
            { ReleaseDeparting(peer,disconnect:true); }
        }

        await settlement.RemoveMember(peer);
        log(new{kind="shared-member-departed",world=world.Id,actor=peer.Actor,disconnected=source.Unavailable,
            remaining=members.Select(member=>member.Peer.Actor).ToArray(),stage=stage.ToString(),utc=DateTimeOffset.UtcNow});
        if(members.Length==0){RetireWorlds();Set(Stage.Returned);CloseEmptyRun();return;}
        foreach(var fact in requesters.Keys.ToArray())await ReleaseAcknowledgements(fact);

        switch(stage)
        {
            case Stage.Selecting:await FinishSelection();break;
            case Stage.Entering:await FinishAdmission();break;
            case Stage.Moving:await FinishMovement();break;
            case Stage.Loading:await FinishLoading();break;
            case Stage.Active:
                if(canonicalRoom?.Actors.FirstOrDefault(actor=>actor.Type==3&&facts.ContainsKey(actor.NativeId)) is {Type:3} boss)
                    await FinishBossRoom(facts[boss.NativeId]);
                await TryClear();break;
            case Stage.Reopening:await FinishReopening();break;
            case Stage.Retiring:FinishRetirement();break;
        }
    }

    private async Task DepartingEvent(Event item)
    {
        if(!departing.TryGetValue(item.Peer.Id,out var leave))return;
        if(item.Peer.Closed){ReleaseDeparting(item.Peer);return;}
        if(!item.Native)return;
        if(item.Classification==1&&item.Opcode==leave.Opcode&&item.Body is [0,..])
        {ReleaseDeparting(item.Peer,disconnect:true);return;}
        if(item.Classification==1&&item.Opcode is 42 or 72 or 132||item.Classification==0&&item.Opcode is 2 or 3 or 23 or 24)
        {
            try{await Deliver(item);}
            catch(Exception error)when(error is IOException or System.Net.Sockets.SocketException or ObjectDisposedException or OperationCanceledException)
            {ReleaseDeparting(item.Peer,disconnect:true);return;}
        }
        if(item is {Classification:0,Opcode:24}||leave.Opcode==132&&item is {Classification:1,Opcode:132})ReleaseDeparting(item.Peer);
    }

    private void ReleaseDeparting(MirrorPeer peer,bool disconnect=false)
    {
        departing.TryRemove(peer.Id,out _);
        memberReleased?.Invoke(this,peer);
        if(disconnect)peer.Disconnect?.Invoke();
        CloseEmptyRun();
    }

    private void CloseEmptyRun()
    {
        lock(routingGate)
            if(!Ended&&members.Length==0&&departing.Count==0)Detach("last dungeon member departed",drainTown:false);
    }
    private async Task RequestEvent(Member source,Event item)
    {
        switch(item.Opcode){
            case 8:
                await RequestRoster(source,null);break;
            case 40 when CurrentStage==Stage.Active:
                if(item.Body.Length!=16||item.Body.AsSpan(4).IndexOfAnyExcept((byte)0)>=0){await source.Peer.Reply!(40,[0,19,0]);break;}
                if(source.Dead||source.LifePending!=0)break;
                source.LifePending=40;source.LifeStarted=Environment.TickCount64;
                await source.Peer.NativeCommand!(40,item.Body.AsSpan(0,6).ToArray());break;
            case 41 when CurrentStage==Stage.Active:
                if(item.Body.Length!=8||item.Body.AsSpan(2).IndexOfAnyExcept((byte)0)>=0){await source.Peer.Reply!(41,[0,19,0]);break;}
                if(source.LifePending!=0)break;
                source.LifePending=41;source.ReviveAck=false;source.LifeStarted=Environment.TickCount64;
                await source.Peer.NativeCommand!(41,item.Body.AsSpan(0,2).ToArray());break;
            case 15 when CurrentStage==Stage.Selecting&&source.Peer==leader:
                if(item.Body.Length!=8||item.Body.AsSpan().IndexOfAnyExcept((byte)0)>=0)throw new InvalidDataException("Only the native generic selector is certified");
                foreach(var member in members)await member.Peer.NativeCommand!(15,new byte[4]);break;
            case 132 when CurrentStage==Stage.Loading:
                await RecoverLoading("A participant cancelled loading");break;
            case 132:
                lock(routingGate)
                {
                    if(CurrentStage!=Stage.Selected)break;
                    cancellingSelection=true;
                    retirementOpcode=0;
                    Set(Stage.Retiring);
                }
                foreach(var member in members.Where(m=>!m.Unavailable))
                    await member.Peer.NativeCommand!(132,[]);
                lock(routingGate)
                {
                    if(CurrentStage!=Stage.Retiring)break;
                    RetireWorlds();
                    Set(Stage.Returned);
                    cancellingSelection=false;
                }
                log(new{kind="shared-selector-cancelled",partyKept=true});
                break;
            case 16 when CurrentStage==Stage.Selected&&source.Peer==leader:
                if(!SharedDungeonCatalog.AcceptsEntry(item.Body)){
                    await source.Peer.Reply!(16,[0,19,0]);
                    break;
                }
                var loginChecks=members.Select(m=>m.Peer.SharedDungeonLogin).OfType<LauncherLoginBinding>()
                    .Select(login=>login.CheckCurrent(CancellationToken.None));
                if((await Task.WhenAll(loginChecks)).Contains(false))
                {
                    TryCloseUnenteredSelection("launcher admission expired before dungeon entry");
                    await source.Peer.Reply!(16,[0,19,0]);
                    break;
                }
                lock(routingGate)
                {
                    if(CurrentStage!=Stage.Selected)break;
                    requestedDungeon=BinaryPrimitives.ReadUInt32LittleEndian(item.Body);
                    requestedDifficulty=item.Body[4];
                    lastEntryRequest=item.Body.ToArray();
                    Set(Stage.Entering);
                }
                foreach(var member in members)await member.Peer.NativeCommand!(16,item.Body.AsSpan(0,25).ToArray());break;
            case 37 when CurrentStage==Stage.Loading:
                if(item.Body.Length!=16||item.Body.AsSpan().IndexOfAnyExcept((byte)0)>=0){await source.Peer.Reply!(37,[0,19,0]);break;}
                if(source.RequestedLoad)break;source.RequestedLoad=true;
                log(new{kind="shared-loading-client-ready",world=world.Id,actor=source.Peer.Actor,utc=DateTimeOffset.UtcNow});
                await FinishLoading();break;
            case 39 when CurrentStage is Stage.Active or Stage.Cleared:
                if(NativePassiveDeathReport.IsCandidate(item.Body)){await RequestPassive(source,item.Body);break;}
                var report=new NativeDeathReport(item.Body);if(report.Entity>=ushort.MaxValue)throw new InvalidDataException("Shared death actor differs");ushort actor=(ushort)report.Entity;
                if(retiredDeaths.Contains(actor)){report.ForCarrier(1,source.Peer.Actor,members.Select(m=>m.Peer.Actor).ToHashSet());await source.Peer.Reply!(39,[1]);break;}
                if((CurrentStage==Stage.Cleared||nativeClears.Count>0)&&!facts.ContainsKey(actor)){
                    var remaining=canonicalRoom?.Actors.SingleOrDefault(a=>a.NativeId==actor);
                    // Native maze 1 reports clear when the boss dies, but its
                    // remaining regular actor can still die before result commit.
                    bool lateNativeEffect=canonicalRoom?.Map==76126&&remaining is {Attached:false,Type:0}&&world.CurrentPhase==SharedDungeonWorld.Phase.Active;
                    if(!lateNativeEffect){
                        if(remaining is {Attached:true}){report.ForCarrier(1,source.Peer.Actor,members.Select(m=>m.Peer.Actor).ToHashSet());await source.Peer.Reply!(39,[1]);}
                        else await source.Peer.Reply!(39,[0,19,0]);
                        break;
                    }
                }
                // Validate all author/member fields before creating a world fact.
                var admitted=members.Select(m=>m.Peer.Actor).ToHashSet();
                var bodies=members.Select(member=>report.ForCarrier(world.NativeActor(member.Peer.Id,actor),member.Peer.Actor,admitted)).ToArray();
                if(!facts.TryGetValue(actor,out var fact))
                {
                    fact=QueueDeath(source,actor,bodies);
                    foreach(var member in members)await DispatchEffect(member);
                }
                requesters[fact.Id].Add(source.Peer);await ReleaseAcknowledgements(fact);break;
            case 42 when CurrentStage is Stage.Active or Stage.Cleared:
                if(item.Body.AsSpan().IndexOfAnyExcept((byte)0)>=0){await source.Peer.Reply!(42,[0,19,0]);break;}
                if(source.Peer!=leader){await source.Peer.Reply!(42,[0,19,0]);break;}
                if(settlement.Pending||members.Any(m=>m.Pending.Count!=0||m.Pickup is not null||m.LifePending!=0)){await source.Peer.Reply!(42,[0,19,0]);break;}
                retirementOpcode=42;Set(Stage.Retiring);foreach(var member in members)await member.Peer.NativeCommand!(42,[]);break;
            case 46 when CurrentStage==Stage.Cleared:
                try{NativeSettlementProjection.PlayResult(item.Body,source.Peer.Actor,admittedActors);}catch(InvalidDataException){await source.Peer.Reply!(46,[0,19,0]);break;}
                if(world.CurrentPhase==SharedDungeonWorld.Phase.Active&&members.Any(m=>m.Pending.Count!=0)){source.DeferredResult??=item.Body;break;}
                if(world.CurrentPhase==SharedDungeonWorld.Phase.Active)world.BeginSettlement();
                await settlement.Request(source.Peer,item.Opcode,item.Body);break;
            case 69 or 70 or 71 when CurrentStage==Stage.Cleared:
                await settlement.Request(source.Peer,item.Opcode,item.Body);break;
            case 72 when CurrentStage==Stage.Cleared:
                if(item.Body.Length!=16||item.Body[0] is not (1 or 2)||item.Body[1]>3||
                    item.Body[2]>1||item.Body.AsSpan(3).IndexOfAnyExcept((byte)0)>=0||
                    item.Body[0]==2&&item.Body[2]!=1){await source.Peer.Reply!(72,[0,19,0]);break;}
                if(item.Body[0]==2)
                {
                    await source.Peer.NativeCommand!(72,item.Body.AsSpan(0,3).ToArray());
                    break;
                }
                if(source.Peer!=leader||item.Body[1]>2||settlement.Pending||
                    members.Any(m=>m.LifePending!=0||m.Pending.Count!=0||m.Pickup is not null))
                {await source.Peer.Reply!(72,[0,19,0]);break;}
                byte option=item.Body[1];
                retirementOpcode=72;
                if(option==2)Set(Stage.Retiring);
                else
                {
                    nextResultOption=option;
                    foreach(var member in members)
                    {
                        member.Selector=null;member.SelectorResponseKnown=member.SelectorRejected=false;
                        member.SelectorFailure=null;member.ResultExitAck=null;
                    }
                    Set(Stage.Reopening);
                }
                foreach(var member in members)await member.Peer.NativeCommand!(72,[1,option,1]);
                break;
            case 72 when nextResultOption is not null&&item.Body is [1,3,1,..]&&item.Body.AsSpan(3).IndexOfAnyExcept((byte)0)<0:
                // The client can acknowledge the settlement transition after
                // its native carrier has already opened the selector.
                break;
            case 72 when CurrentStage==Stage.Reopening:break;
            case 43 when CurrentStage is Stage.Active or Stage.Cleared:
                byte[] nativePickup;
                try{nativePickup=NativeGroundNotice.PickupRequest(item.Body,0);}catch(InvalidDataException){await source.Peer.Reply!(43,[0,21,0]);break;}
                uint worldKey=BinaryPrimitives.ReadUInt32LittleEndian(item.Body);
                if(source.Pickup is not null||worldKey>=ushort.MaxValue){await source.Peer.Reply!(43,[0,21,0]);break;}
                uint nativeKey;try{nativeKey=source.Keys.BeginPickup(worldKey);}catch(InvalidDataException){await source.Peer.Reply!(43,[0,21,0]);break;}
                BinaryPrimitives.WriteUInt32LittleEndian(nativePickup,nativeKey);
                source.Pickup=new((ushort)worldKey,nativeKey);await source.Peer.NativeCommand!(43,nativePickup);break;
            case 45 when CurrentStage==Stage.Active&&source.Peer==leader:
                if(item.Body.Length!=112||item.Body.AsSpan(100).IndexOfAnyExcept((byte)0)>=0){await source.Peer.Reply!(45,[0,19,0]);break;}
                if(canonicalRoom is null||item.Body[10]!=0||members.Any(m=>m.Pending.Count!=0||m.Pickup is not null||m.LifePending!=0)||nativeClears.Count!=0){await source.Peer.Reply!(45,[0,19,0]);break;}
                byte targetX=item.Body[0],targetY=item.Body[1];
                if(Math.Abs(targetX-canonicalRoom.X)+Math.Abs(targetY-canonicalRoom.Y)!=1){await source.Peer.Reply!(45,[0,19,0]);break;}
                if(layout is not null)
                {
                    try{CertifiedDungeon3.Move(canonicalRoom.X,canonicalRoom.Y,targetX,targetY,layout);}catch(InvalidDataException){await source.Peer.Reply!(45,[0,19,0]);break;}
                    var current=CertifiedDungeon3.Check(canonicalRoom,layout);if(canonicalRoom.Actors.Where(current.Requires).Any(a=>!facts.ContainsKey(a.NativeId))){await source.Peer.Reply!(45,[0,19,0]);break;}
                }
                // Keep the active room, actors and loot until every carrier has
                // accepted the transition. A rejection must not retire that world.
                reloading=cachedRooms.GetValueOrDefault((targetX,targetY));expectedX=targetX;expectedY=targetY;
                foreach(var member in members){member.MoveRoom=null;member.MoveRevisit=null;member.MoveFailure=null;member.MoveError=null;member.MoveRejected=false;member.Held.Clear();member.MoveReplyPending=true;}
                Set(Stage.Moving);foreach(var member in members)await member.Peer.NativeCommand!(45,item.Body.AsSpan(0,100).ToArray());break;
            case 42 when CurrentStage==Stage.Retiring:break;
            default:await source.Peer.Reply!(item.Opcode,[0,19,0]);break;
        }
    }
    private async Task NativeEvent(Member source,Event item)
    {
        if(item.Classification==0&&item.Opcode==2&&item.Body.Length>=15&&item.Body[0]==2&&source.Rosters.TryDequeue(out var roster))
        {
            if(roster.Effect is {} effect)
            {
                if(!source.Pending.TryPeek(out var head)||head!=effect||effect.Passive is null||!effect.Sent||!effect.Ack||effect.Notice)
                    throw new InvalidDataException("Native passive completion barrier is not owned by the current effect");
                effect.Notice=true;await CommitEffect(source,effect);
            }
            else await Deliver(item);
            return;
        }
        if(item.Classification==1&&item.Opcode==8&&source.Rosters.Count!=0&&item.Body is [0,..])
            throw new InvalidDataException("Native ordered roster request was refused");
        if(refusedSelection&&((item.Classification,item.Opcode) is (0,27) or (1,15)))return;
        if(item.Classification==0&&item.Opcode==32&&CurrentStage is Stage.Active or Stage.Cleared)
        {
            if(item.Body.Length<4||item.Body.Length-4>=16||item.Body.AsSpan(4).IndexOfAnyExcept((byte)0)>=0||
                BinaryPrimitives.ReadUInt16LittleEndian(item.Body)!=source.Peer.Actor||item.Body[2]>1||item.Body[3]!=0)
                throw new InvalidDataException("Native character life notification differs");
            source.Dead=item.Body[2]==0;
            if(source.LifePending==40)source.LifePending=0;
            if(source.LifePending==41&&source.ReviveAck&&!source.Dead)source.LifePending=0;
            foreach(var recipient in members.Where(m=>!m.Unavailable))
                await PublishToMember(recipient.Peer,()=>recipient.Peer.Send([(32,item.Body.AsSpan(0,4).ToArray())]));
            log(new{kind="shared-native-life",actor=source.Peer.Actor,dead=source.Dead,members=members.Count(m=>!m.Unavailable)});
            return;
        }
        if(item.Classification==1&&item.Opcode==41&&source.LifePending==41)
        {
            if(item.Body.Length<3||item.Body[0]>1)throw new InvalidDataException("Native revival acknowledgement differs");
            if(item.Body[0]==1&&(item.Body.Length<4||BinaryPrimitives.ReadUInt16LittleEndian(item.Body.AsSpan(1))!=source.Peer.Actor))
                throw new InvalidDataException("Native revival acknowledgement names another character");
            source.ReviveAck=item.Body[0]==1;
            if(!source.ReviveAck||!source.Dead)source.LifePending=0;
            await Deliver(item);return;
        }
        // A refused shared layout never reached the clients. Consume native
        // entry/exit envelopes while restoring each private carrier to town.
        if(DiscardFailedAdmissionFrame(item))return;
        if(recoveringLoading&&((item.Classification,item.Opcode) is (0,28 or 29 or 30 or 31 or 115) or (1,37)))return;
        if(recoveringMovement&&((item.Classification==0&&item.Opcode is 28 or 29 or 30 or 115)||(item.Classification==1&&item.Opcode==45)))return;
        if(CurrentStage==Stage.Entering&&item.Classification==1&&item.Opcode==16){
            if(item.Body.Length==0||item.Body[0]>1||source.EntryAckSeen||item.Body[0]==0&&source.NativeEntered)
                admissionError??="Native entry acknowledgement differs";
            else if(item.Body[0]==0)
            {
                source.EntryAckSeen=source.EntryRejected=true;
                source.EntryFailure=item.Body;
                admissionError??="A native participant refused admission";
                log(new{kind="shared-admission-native-rejected",world=world.Id,actor=source.Peer.Actor,
                    dungeon=requestedDungeon,difficulty=requestedDifficulty,
                    code=item.Body.Length>=3?(int?)BinaryPrimitives.ReadUInt16LittleEndian(item.Body.AsSpan(1)):null});
            }
            else
            {
                source.EntryAckSeen=source.NativeEntered=true;
                source.EntryAcknowledgement=item;
            }
            await FinishAdmission();return;
        }
        if(item.Classification==1&&item.Opcode==16&&CurrentStage!=Stage.Returned)return;
        if((CurrentStage==Stage.Cleared||CurrentStage==Stage.Retiring&&item.Classification==1&&item.Opcode==71)&&
            await settlement.Native(source.Peer,item.Classification,item.Opcode,item.Body))
        {
            return;
        }
        if(CurrentStage==Stage.Selecting&&item.Classification==1&&item.Opcode==15)
        {
            if(item.Body.Length==0||item.Body[0]>1)throw new InvalidDataException("Native selector acknowledgement differs");
            if(item.Body[0]==0)
            {
                if(source.SelectorResponseKnown)throw new InvalidDataException("Duplicate or contradictory native selector rejection");
                source.SelectorResponseKnown=source.SelectorRejected=true;source.SelectorFailure=item.Body;
                await FinishSelection();
            }
            return;
        }
        if(CurrentStage==Stage.Moving){await MovementEvent(source,item);return;}
        if(CurrentStage==Stage.Reopening){await ReopeningEvent(source,item);return;}
        if(item.Classification==1&&item.Body.Length>0&&item.Body[0]==0&&item.Opcode is 15 or 16 or 37 or 39 or 42 or 45)throw new InvalidDataException("Native shared carrier refused opcode "+item.Opcode);
        if(item.Classification==0&&item.Opcode==115&&item.Body.Length>=4&&item.Body[0]==1&&item.Body[1]==1){ushort native=BinaryPrimitives.ReadUInt16LittleEndian(item.Body.AsSpan(2));if(!source.ActorRoutes.TryGetValue(native,out ushort mapped))throw new InvalidDataException("Native boss confirmation actor is outside its scene route");var body=item.Body.ToArray();BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(2),mapped);item=item with{Body=body};}
        switch(CurrentStage){
            case Stage.Selecting:
                if(item.Classification==0&&item.Opcode==27){if(source.SelectorResponseKnown)throw new InvalidDataException("Duplicate or contradictory native selector");source.Selector=item.Body;source.SelectorResponseKnown=true;await FinishSelection();}
                break;
            case Stage.Selected:break;
            case Stage.Entering:
                await AdmissionFrame(source,item);
                break;
            case Stage.Loading:
                source.Held.Add(item);if(source.Held.Count>256||source.Held.Sum(e=>e.Body.Length)>4*1024*1024)throw new InvalidDataException("Native loading envelope exceeded");
                if(item.Classification==1&&item.Opcode==37){
                    if(item.Body is not [1,..]||item.Body.AsSpan(1).IndexOfAnyExcept((byte)0)>=0){
                        await RecoverLoading("A native participant refused loading");break;
                    }
                    source.NativeLoadAck=true;
                }
                if(item.Classification==0&&item.Opcode==30)source.NativeLoadFinish=true;
                await FinishLoading();break;
            case Stage.Active:
            case Stage.Cleared:
                if(item.Classification==1&&item.Opcode==39){var effect=source.Pending.TryPeek(out var pending)?pending:throw new InvalidDataException("Unowned native death acknowledgement");if(!effect.Sent||effect.Ack||item.Body.Length==0||item.Body[0]!=1||item.Body.AsSpan(1).IndexOfAnyExcept((byte)0)>=0)throw new InvalidDataException("Native death acknowledgement differs");effect.Ack=true;if(effect.Passive is not null)await RequestRoster(source,effect);else await CommitEffect(source,effect);}
                else if(item.Classification==0&&item.Opcode==38){
                    var effect=source.Pending.TryPeek(out var pending)?pending:throw new InvalidDataException("Unowned native death notification");
                    if(!effect.Sent||effect.Fact is null||effect.Notice||item.Body.Length<4||BinaryPrimitives.ReadUInt16LittleEndian(item.Body)!=world.NativeActor(source.Peer.Id,effect.Fact.WorldActor))throw new InvalidDataException("Native death notification identity differs");
                    var mapped=new NativeGroundNotice(item.Body).Project(effect.Fact.WorldActor,source.Keys);
                    if(await Deliver(item with{Body=mapped})){effect.Notice=true;await CommitEffect(source,effect);}
                }else if(item.Classification==1&&item.Opcode==43){var pickup=source.Pickup??throw new InvalidDataException("Native pickup acknowledgement is unowned");if(item.Body.Length==0)throw new InvalidDataException("Empty native pickup acknowledgement");if(item.Body[0]==0){source.Keys.Complete(pickup.World,pickup.Native,false);source.Pickup=null;await Deliver(item);}else if(item.Body[0]==1){pickup.Ack=true;await CommitPickup(source,pickup);}else throw new InvalidDataException("Native pickup acknowledgement differs");}
                else if(item.Classification==0&&item.Opcode==39){var pickup=source.Pickup??throw new InvalidDataException("Native pickup notification is unowned");if(pickup.Notice is not null)throw new InvalidDataException("Repeated native pickup notification");pickup.Notice=NativeGroundNotice.PickupNotice(item.Body,pickup.Native,pickup.World,source.Peer.Actor,source.Slot);await CommitPickup(source,pickup);}
                else if(item.Classification==0&&item.Opcode==31){if(!nativeClears.Add(source.Peer.Id))throw new InvalidDataException("Repeated native run-clear receipt");if(clearStarted==0)clearStarted=Environment.TickCount64;world.NativeCleared(source.Peer.Id);source.ClearNotice=item;await TryClear();}
                else await Deliver(item);
                break;
            case Stage.Retiring:
                if(!(recoveringAdmission&&item.Classification==1&&item.Opcode==42))await Deliver(item);
                if(item.Classification==1&&item.Opcode==retirementOpcode){if(item.Body.Length==0||item.Body[0]!=1)throw new InvalidDataException("Native shared result return was refused");source.Retired=true;FinishRetirement();}break;
            // Keep one ordered publisher for the remainder of this cohort's
            // lifetime. Detaching at the ACK would lose queued town packets.
            case Stage.Returned:await Deliver(item);break;
        }
    }

    private async Task FinishLoading()
    {
        if(members.Any(m=>!m.RequestedLoad))return;
        foreach(var member in members.Where(m=>!m.NativeLoadSent))
        {
            member.NativeLoadSent=true;
            await member.Peer.NativeCommand!(37,new byte[8]);
        }
        if(members.Any(m=>!m.NativeLoadAck||!m.NativeLoadFinish))return;
        foreach(var member in members)world.Loaded(member.Peer.Id);
        var states=members.Select(m=>((ushort)3,State(m.Peer.Actor,1))).ToArray();
        foreach(var member in members)
        {
            foreach(var held in member.Held)await Deliver(held);
            member.Held.Clear();
            await PublishToMember(member.Peer,()=>member.Peer.Send(states));
            uint guardian=member.Peer.GuardianBuff;
            if(guardian!=0)
            {
                member.Peer.GuardianBuffNeedsTownRestore=true;
                await PublishToMember(member.Peer,()=>member.Peer.Send(TownMirror.GuardianBuffNotices(guardian,guardian,rebuild:true)));
            }
        }
        Set(Stage.Active);log(new{kind="shared-diagnostic-active",world=world.Id});
    }

    private void FinishRetirement()
    {
        if(members.Any(m=>!m.Retired))return;
        RetireWorlds();Set(Stage.Returned);
        log(new{kind="shared-diagnostic-retired",world=world.Id});
    }
    private async Task AdmissionFrame(Member source,Event item)
    {
        // Each carrier owns its own native selector and admission response.
        if(item.Classification==0&&item.Opcode==27)return;
        try
        {
            if(item.Classification==0&&item.Opcode==29)source.EntryRoomReceived=true;
            if(item.Classification==0&&item.Opcode is 28 or 29)
            {
                if(source.EntryRejected)throw new InvalidDataException("Rejected native carrier sent dungeon data");
                source.NativeEntered=true;
            }
            if(admissionError is null)
            {
                source.Held.Add(item);
                if(source.Held.Count>256||source.Held.Sum(e=>e.Body.Length)>4*1024*1024)
                    throw new InvalidDataException("Native entry publication envelope exceeded");
                if(item.Classification==0&&item.Opcode==28)
                {
                    if(source.Info is not null)throw new InvalidDataException("Duplicate native maze information");
                    source.Info=item.Body;
                }
                if(item.Classification==0&&item.Opcode==29)
                {
                    if(source.Info is null)throw new InvalidDataException("Native room precedes its maze information");
                    if(source.Room is not null)throw new InvalidDataException("Duplicate native fresh room publication");
                    source.Room=new(item.Body);
                }
            }
        }
        catch(InvalidDataException e){admissionError??=e.Message;}
        await FinishAdmission();
    }

    private async Task FinishAdmission()
    {
        if(members.Any(m=>!m.EntryRejected&&!m.EntryRoomReceived))return;
        byte[][]? projections=null;
        if(admissionError is null)
        {
            try
            {
                var first=members[0];var info=first.Info!;
                if(members.Any(m=>m.EntryAcknowledgement is null))throw new InvalidDataException("An admitted native carrier did not acknowledge entry");
                if(members.Any(m=>m.Info is not {Length:>=10} data||BinaryPrimitives.ReadUInt32LittleEndian(data)!=requestedDungeon||data[4]!=requestedDifficulty))
                    throw new InvalidDataException("Native admission differs from the requested dungeon or difficulty");
                if(members.Any(m=>!m.Info!.AsSpan(5,5).SequenceEqual(info.AsSpan(5,5))))
                    throw new InvalidDataException("Party members selected different native quest mazes or boss coordinates");
                layout=SharedDungeonCatalog.KnownLayout(info);
                if(members.Select(m=>m.Info!).Any(data=>!data.AsSpan().SequenceEqual(info)&&
                    (layout is null||data.Length<14||info.Length<14||!data.AsSpan(10,4).SequenceEqual(info.AsSpan(10,4)))))
                    throw new InvalidDataException("Native dungeon information differs outside the verified route metadata");
                expectedX=layout?.StartX??first.Room!.X;expectedY=layout?.StartY??first.Room!.Y;
                for(int i=0;i<members.Length;i++)
                {
                    var member=members[i];var room=member.Room!;
                    ValidateRoom(room);
                    if(layout is not null)CertifiedDungeon3.Check(room,layout);
                    if(room.X!=expectedX||room.Y!=expectedY)throw new InvalidDataException("Native room differs from the admitted movement target");
                    if(world.Prepare(member.Peer.Id,room)!=(i==members.Length-1))
                        throw new InvalidDataException("Shared native room preparation barrier differs");
                }
                projections=members.Select(m=>world.Projection(m.Peer.Id)).ToArray();
                canonicalRoom=new(projections[0]);
                for(int i=0;i<members.Length;i++)
                {
                    var member=members[i];var projected=new NativeDungeonRoom(projections[i]);
                    for(int j=0;j<projected.Actors.Length;j++)
                        if(!member.ActorRoutes.TryAdd(member.Room!.Actors[j].NativeId,projected.Actors[j].NativeId))
                            throw new InvalidDataException("Native fresh room reused an earlier actor identity");
                }
            }
            catch(InvalidDataException e){admissionError=e.Message;}
        }
        if(admissionError is not null){await RecoverAdmission(admissionError);return;}

        // Commit only after every carrier has agreed on a valid first room.
        var location=(expectedX,expectedY);
        visited.Add(location);
        cachedRooms.Add(location,new(world,canonicalRoom!,members.ToDictionary(m=>m.Peer.Id,m=>m.Room!)));
        Set(Stage.Loading);
        // A stock client leaves the selector on its own native admission reply.
        foreach(var member in members)await Deliver(member.EntryAcknowledgement!);
        if(!await PublishRoom(false,projections))return;
        log(new{kind="shared-diagnostic-room-published",world=world.Id,dungeon=requestedDungeon,maze=members[0].Info![7],map=canonicalRoom!.Map,members=members.Select(m=>m.Peer.Actor).ToArray()});
    }

    private async Task ReopeningEvent(Member source,Event item)
    {
        if(item is {Classification:1,Opcode:72})
        {
            if(item.Body.Length==0||item.Body[0]>1||source.ResultExitAck is not null||
                item.Body[0]==1&&(item.Body.Length<3||item.Body[1]!=1||item.Body[2]!=nextResultOption))
                throw new InvalidDataException("Native settlement exit acknowledgement differs");
            source.ResultExitAck=item;
        }
        else if(item is {Classification:0,Opcode:27})
        {
            source.Selector=item.Body;
            source.SelectorResponseKnown=true;
        }
        else if(item is {Classification:0,Opcode:24}&&source.ResultExitAck?.Body[0]==1&&!source.SelectorResponseKnown)
        {
            // Some native routes return to the entrance and then need C15.
            await source.Peer.NativeCommand!(15,new byte[4]);
        }
        else if(item is {Classification:1,Opcode:15,Body:[0,..]})
        {
            source.SelectorRejected=true;source.SelectorFailure=item.Body;
            source.SelectorResponseKnown=true;
        }
        else if(item is not {Classification:0,Opcode:3 or 23 or 28 or 29 or 30 or 31 or 38 or 115}&&item.Opcode!=15)
        {
            await Deliver(item);
        }

        await FinishReopening();
    }

    private async Task FinishReopening()
    {
        if(members.Any(m=>m.ResultExitAck is null))return;
        var rejected=members.FirstOrDefault(m=>m.ResultExitAck!.Body[0]==0);
        if(rejected is not null)
        {
            if(members.All(m=>m.ResultExitAck!.Body[0]==0))
            {
                byte[] failure=rejected.ResultExitAck!.Body;
                foreach(var member in members)member.ResultExitAck=null;
                nextResultOption=null;Set(Stage.Cleared);
                await leader.Reply!(72,failure);
                return;
            }
            await ReturnAfterReopenFailure("Native settlement exit was refused for part of the party");
            return;
        }
        if(members.Any(m=>!m.SelectorResponseKnown))return;
        if(members.Any(m=>m.SelectorRejected))
        {
            await ReturnAfterReopenFailure("A native participant could not reopen the dungeon selector");
            return;
        }

        byte option=nextResultOption!.Value;
        foreach(var member in members)
            if(!await Deliver(member.ResultExitAck!))return;
        ResetAfterSettlement();
        Set(Stage.Selecting);
        await FinishSelection();
        if(option==0&&CurrentStage==Stage.Selected&&lastEntryRequest is {} entry)
            await RequestEvent(members.Single(m=>m.Peer==leader),new(leader,false,1,16,entry));
        log(new{kind="shared-result-transition",world=world.Id,option,utc=DateTimeOffset.UtcNow});
    }

    private async Task ReturnAfterReopenFailure(string reason)
    {
        retirementOpcode=72;
        Set(Stage.Retiring);
        foreach(var member in members)
        {
            bool exited=member.ResultExitAck!.Body[0]==1;
            member.Retired=exited;
            if(exited)
            {
                if(member.SelectorResponseKnown&&!member.SelectorRejected)await member.Peer.NativeCommand!(132,[]);
                await member.Peer.Reply!(72,[1,1,2]);
            }
            else await member.Peer.NativeCommand!(72,[1,2,1]);
        }
        nextResultOption=null;
        if(members.All(m=>m.Retired)){RetireWorlds();Set(Stage.Returned);}
        log(new{kind="shared-result-returned",reason,utc=DateTimeOffset.UtcNow});
    }

    private void ResetAfterSettlement()
    {
        foreach(var cached in cachedRooms.Values)
            foreach(var actor in cached.Canonical.Actors)retiredDeaths.Add(actor.NativeId);
        RetireWorlds();cachedRooms.Clear();visited.Clear();facts.Clear();requesters.Clear();nativeClears.Clear();
        clearStarted=0;canonicalRoom=null;reloading=null;layout=null;admissionError=null;
        recoveringAdmission=recoveringMovement=recoveringLoading=false;
        foreach(var member in members)
        {
            member.Held.Clear();member.ActorRoutes.Clear();member.DeferredResult=null;member.ClearNotice=null;
            member.EntryAcknowledgement=null;member.EntryFailure=null;member.ResultExitAck=null;
            member.EntryAckSeen=member.NativeEntered=member.EntryRejected=member.EntryRoomReceived=member.AdmissionTownReady=false;
            member.RequestedLoad=member.NativeLoadSent=member.NativeLoadAck=member.NativeLoadFinish=member.Retired=false;
            member.Info=null;member.Room=null;member.Revisit=null;member.Dead=false;
        }
        world=NewWorld();settlement=NewSettlement();
    }

    private async Task FinishSelection()
    {
        if(members.Any(m=>!m.SelectorResponseKnown))return;
        if(members.Any(m=>m.SelectorRejected))
        {
            refusedSelection=true;RetireWorlds();Set(Stage.Returned);
            // No C16 was dispatched, so no carrier owns an entered dungeon and
            // no C42/exit or compensating asset write is appropriate here.
            await leader.Reply!(15,members.First(m=>m.SelectorRejected).SelectorFailure!);
            log(new{kind="shared-selector-refused",partyKept=true,noDungeonEntered=true,rejectedActors=members.Where(m=>m.SelectorRejected).Select(m=>m.Peer.Actor).ToArray()});
            return;
        }
        foreach(var member in members)
        {
            if(CurrentStage!=Stage.Selecting)return;
            if(!await Deliver(new(member.Peer,false,1,15,[1]))||
                !await Deliver(new(member.Peer,false,0,27,member.Selector!)))return;
            log(new{kind="shared-selector-published",world=world.Id,actor=member.Peer.Actor,leader=member.Peer==leader,utc=DateTimeOffset.UtcNow});
        }
        lock(routingGate){if(CurrentStage==Stage.Selecting)Set(Stage.Selected);}
        log(new{kind="shared-diagnostic-selected",world=world.Id,members=members.Select(m=>m.Peer.Actor).ToArray()});
    }

    private static void ValidateRoom(NativeDungeonRoom room)
    {
        // 分层和原生个人掉落重载需要各自的编号映射。NOTI29 的 21 字节 Objects
        // 来自 DropService；PVF OrdinaryPassiveObjects 并不在这张个人掉落表内。
        if(room.Variant!=2||room.PrivateObjectKeys.Length!=0)
            throw new InvalidDataException("Native room requires an unimplemented layer or passive-object adapter");
    }

    private async Task MovementEvent(Member source,Event item)
    {
        source.Held.Add(item);
        if(source.Held.Count>256||source.Held.Sum(e=>e.Body.Length)>4*1024*1024)throw new InvalidDataException("Native movement envelope exceeded");
        if((item.Classification,item.Opcode)==(1,45))
        {
            if(item.Body.Length==0||item.Body[0]>1)throw new InvalidDataException("Malformed native movement acknowledgement");
            if(item.Body[0]==0)
            {
                if(!source.MoveReplyPending)throw new InvalidDataException("Duplicate or contradictory native movement rejection");
                source.MoveReplyPending=false;source.MoveRejected=true;source.MoveFailure=item.Body;
            }
        }
        else if((item.Classification,item.Opcode)==(0,29))
        {
            if(!source.MoveReplyPending)throw new InvalidDataException("Repeated native movement publication");
            source.MoveReplyPending=false;
            try
            {
                if(reloading is not null)
                {
                    NativeRevisitProjection.Project(item.Body,reloading.Native[source.Peer.Id],reloading.Canonical.Seed,NativeDungeonRoom.AllPartyMembers);
                    source.MoveRevisit=item.Body;
                }
                else
                {
                    var room=new NativeDungeonRoom(item.Body);ValidateRoom(room);
                    if((room.X,room.Y)!=(expectedX,expectedY))throw new InvalidDataException("Native movement target differs from the requested coordinates");
                    if(layout is not null)CertifiedDungeon3.Check(room,layout);
                    source.MoveRoom=room;
                }
            }
            catch(InvalidDataException e){source.MoveError=e.Message;}
        }
        else if((item.Classification,item.Opcode)==(0,28))source.MoveError="Native movement unexpectedly changed the dungeon admission";
        await FinishMovement();
    }

    private async Task FinishMovement()
    {
        if(members.Any(m=>m.MoveReplyPending))return;
        if(members.All(m=>m.MoveRejected&&m.MoveError is null))
        {
            var failure=members.First(m=>m.Peer==leader).MoveFailure!;
            reloading=null;Set(Stage.Active);
            foreach(var member in members)
            {
                foreach(var held in member.Held)if((held.Classification,held.Opcode)!=(1,45))await Deliver(held);
                member.Held.Clear();member.MoveFailure=null;member.MoveError=null;
            }
            await leader.Reply!(45,failure);
            log(new{kind="shared-movement-refused",world=world.Id,partyKept=true,currentRoomKept=true});
            return;
        }
        if(members.Any(m=>m.MoveRejected||m.MoveError is not null))
        {
            await RecoverMovement(members.FirstOrDefault(m=>m.MoveError is not null)?.MoveError??"Not all native participants accepted the room");
            return;
        }
        if(reloading is null&&members.Any(m=>m.MoveRoom is null||!members[0].MoveRoom!.SameWorld(m.MoveRoom)))
        {
            await RecoverMovement("Native participants selected different destination rooms");return;
        }
        var previous=canonicalRoom??throw new InvalidDataException("Movement lost its active source room");
        cachedRooms[(previous.X,previous.Y)].Facts=new(facts);
        foreach(ushort dead in facts.Keys)retiredDeaths.Add(dead);
        facts.Clear();requesters.Clear();
        if(reloading is not null)
        {
            world=reloading.World;world.BeginReload();canonicalRoom=reloading.Canonical;
            foreach(var cachedFact in reloading.Facts){facts.Add(cachedFact.Key,cachedFact.Value);requesters.Add(cachedFact.Value.Id,[]);}
            foreach(var member in members){member.Keys.ActivateRoom(world.Id);member.Room=reloading.Native[member.Peer.Id];member.Revisit=member.MoveRevisit;}
        }
        else
        {
            world=NewWorld();
            for(int i=0;i<members.Length;i++)
            {
                var member=members[i];member.Room=member.MoveRoom!;member.Revisit=null;
                if(world.Prepare(member.Peer.Id,member.Room)!=(i==members.Length-1))throw new InvalidDataException("Native room preparation barrier differs");
            }
            canonicalRoom=new(world.Projection(members[0].Peer.Id));visited.Add((expectedX,expectedY));
            foreach(var member in members)
            {
                var projection=new NativeDungeonRoom(world.Projection(member.Peer.Id));
                for(int i=0;i<member.Room!.Actors.Length;i++)
                {
                    ushort native=member.Room.Actors[i].NativeId;
                    if(!member.ActorRoutes.TryAdd(native,projection.Actors[i].NativeId))throw new InvalidDataException("Native fresh room reused an earlier actor identity");
                }
            }
            cachedRooms.Add((expectedX,expectedY),new(world,canonicalRoom,members.ToDictionary(m=>m.Peer.Id,m=>m.Room!)));
        }
        foreach(var member in members){member.RequestedLoad=member.NativeLoadSent=member.NativeLoadAck=member.NativeLoadFinish=false;member.MoveRoom=null;member.MoveRevisit=null;}
        Set(Stage.Loading);await PublishRoom(reloading is not null);
        log(new{kind=reloading is null?"shared-diagnostic-room-published":"shared-diagnostic-room-reloaded",world=world.Id,dungeon=requestedDungeon,maze=members[0].Info![7],map=canonicalRoom.Map,members=members.Select(m=>m.Peer.Actor).ToArray()});
    }

    private async Task RecoverMovement(string reason)
    {
        recoveringMovement=true;retirementOpcode=42;
        foreach(var member in members){member.Held.Clear();member.Retired=false;}
        Set(Stage.Retiring);await leader.Reply!(45,[0,19,0]);
        foreach(var member in members)await member.Peer.NativeCommand!(42,[]);
        log(new{kind="shared-movement-recovered",reason,partyKept=true,carriersReturningToTown=true});
    }

    private async Task RecoverLoading(string reason)
    {
        recoveringLoading=true;retirementOpcode=42;
        foreach(var member in members){member.Held.Clear();member.Retired=member.Unavailable;}
        Set(Stage.Retiring);
        log(new{kind="shared-loading-return",world=world.Id,reason,waitingFor=members.Where(m=>!m.RequestedLoad).Select(m=>m.Peer.Actor).ToArray(),utc=DateTimeOffset.UtcNow});
        foreach(var member in members.Where(m=>!m.Retired))await member.Peer.NativeCommand!(42,[]);
        if(members.All(m=>m.Retired)){RetireWorlds();Set(Stage.Returned);}
    }

    private async Task RecoverAdmission(string reason)
    {
        recoveringAdmission=true;retirementOpcode=42;
        foreach(var member in members){member.Held.Clear();member.Retired=!member.NativeEntered;member.AdmissionTownReady=!member.NativeEntered;}
        Set(Stage.Retiring);
        var failure=members.Single(m=>m.Peer==leader).EntryFailure??members.Select(m=>m.EntryFailure).FirstOrDefault(body=>body is not null);
        await leader.Reply!(16,failure??[0,19,0]);
        foreach(var member in members.Where(m=>m.NativeEntered))await member.Peer.NativeCommand!(42,[]);
        if(members.All(m=>m.Retired)){RetireWorlds();Set(Stage.Returned);}
        log(new{kind="shared-admission-refused",reason,carriersReturningToTown=true,partyKept=true,members=members.Select(m=>m.Peer.Actor).ToArray()});
    }

    private bool DiscardFailedAdmissionFrame(Event item)
    {
        if(!recoveringAdmission)return false;
        var member=members.Single(m=>m.Peer==item.Peer);
        if(item.Classification==0&&item.Opcode==24)member.AdmissionTownReady=true;
        return !member.AdmissionTownReady&&((item.Classification,item.Opcode) is
            (0,3 or 27 or 28 or 29 or 30 or 33 or 115) or (1,16));
    }
    private async Task CommitEffect(Member member,Effect effect)
    {
        if(!effect.Ack||!effect.Notice)return;
        if(effect.Fact is {} fact&&!world.Applied(member.Peer.Id,fact.Id))throw new InvalidDataException("Shared effect receipt repeated");
        if(!member.Pending.TryDequeue(out var current)||current!=effect)throw new InvalidDataException("Native effect queue ownership differs");
        if(effect.Passive is {} passive)
        {
            if(!members.Any(m=>m.Pending.Any(e=>e.Id==passive.Id)))passive.Completed=true;
            await ReleaseAcknowledgements(passive.Id);
            log(new{kind="shared-native-passive-effect",world=world.Id,member=member.Peer.Actor,code=passive.Report.Code,passive.Completed});
        }
        else
        {
            await ReleaseAcknowledgements(effect.Fact!);
            log(new{kind="shared-diagnostic-native-effect",world=world.Id,member=member.Peer.Actor,actor=effect.Fact!.WorldActor,revision=effect.Fact.Revision});
            if(canonicalRoom?.Actors.Any(actor=>actor.NativeId==effect.Fact.WorldActor&&actor.Type==3)==true)
                await FinishBossRoom(effect.Fact);
        }
        await DispatchEffect(member);
        await TryClear();
    }
    private SharedDungeonWorld.DeathFact QueueDeath(Member source,ushort actor,byte[][] bodies)
    {
        var fact=world.Defeat(source.Peer.Id,actor)??throw new InvalidDataException("Shared death ledger differs");
        facts.Add(actor,fact);requesters.Add(fact.Id,[]);
        for(int i=0;i<members.Length;i++){
            var member=members[i];
            if(!world.Claim(member.Peer.Id,fact.Id))throw new InvalidDataException("Shared private effect was already dispatched");
            member.Pending.Enqueue(new(fact,null,bodies[i]));
        }
        return fact;
    }

    private async Task FinishBossRoom(SharedDungeonWorld.DeathFact boss)
    {
        if(CurrentStage!=Stage.Active||nativeClears.Count!=0||
            canonicalRoom is not {} room||layout is not {Id:0}||
            !layout.Rooms.TryGetValue((room.X,room.Y),out var definition)||!definition.Boss)
            return;

        var hostiles=room.Actors.Where(actor=>!actor.Attached&&definition.Requires(actor)).ToArray();
        if(hostiles.Any(actor=>actor.Type is not (0 or 3))||
            hostiles.Where(actor=>actor.Type==3).Any(actor=>!facts.TryGetValue(actor.NativeId,out var fact)||
                members.Any(member=>member.Pending.Any(effect=>effect.Id==fact.Id))))
            return;

        var remaining=hostiles.Where(actor=>actor.Type==0&&!facts.ContainsKey(actor.NativeId)).ToArray();
        if(remaining.Length==0)return;
        var source=members.FirstOrDefault(member=>member.Peer.Actor==boss.Reporter)??members[0];
        foreach(var actor in remaining)
        {
            var bodies=members.Select(member=>NativeDeathReport.BossRoomCleanup(world.NativeActor(member.Peer.Id,actor.NativeId))).ToArray();
            QueueDeath(source,actor.NativeId,bodies);
        }
        log(new{kind="shared-boss-room-cleanup",world=world.Id,dungeon=requestedDungeon,map=room.Map,boss=boss.WorldActor,
            remaining=remaining.Select(actor=>actor.NativeId).ToArray(),utc=DateTimeOffset.UtcNow});
        foreach(var member in members)await DispatchEffect(member);
    }

    private async Task DispatchEffect(Member member)
    {
        if(member.Unavailable||!member.Pending.TryPeek(out var effect)||effect.Sent)return;
        effect.Sent=true;await member.Peer.NativeCommand!(39,effect.Body);
    }
    private async Task RequestRoster(Member source,Effect? effect)
    {
        if(source.Rosters.Count>=32)throw new InvalidDataException("Too many native roster requests");
        source.Rosters.Enqueue((effect,Environment.TickCount64));
        await source.Peer.NativeCommand!(8,[255,255,2,0,0,0,0,0]);
    }
    private async Task RequestPassive(Member source,byte[] body)
    {
        var report=new NativePassiveDeathReport(body);
        if(canonicalRoom is null||world.CurrentPhase!=SharedDungeonWorld.Phase.Active||settlement.Pending||members.Any(m=>m.Pending.Count>=256))
        {await source.Peer.Reply!(39,[0,19,0]);return;}
        var fact=passiveObjects.Report(world.Id,canonicalRoom.Map,report,members.Contains(source),out bool fresh);
        if(fact is null){await source.Peer.Reply!(39,[0,19,0]);return;}
        if(fresh)
        {
            requesters.Add(fact.Id,[]);
            foreach(var member in members)member.Pending.Enqueue(new(null,fact,report.ForCarrier()));
            foreach(var member in members)await DispatchEffect(member);
        }
        // On revisiting an existing room, keep its consumed source slots. The
        // first completed report remains idempotent across the room's visits.
        if(fact.Completed){await source.Peer.Reply!(39,[1]);return;}
        if(requesters[fact.Id].Count>=64){await source.Peer.Reply!(39,[0,19,0]);return;}
        requesters[fact.Id].Add(source.Peer);await ReleaseAcknowledgements(fact.Id);
    }
    private async Task<bool> PublishRoom(bool revisit,byte[][]? firstRoomProjections=null)
    {
        var starts=new int[members.Length];
        // Establish each client's maze and actor state before releasing any first room.
        if(firstRoomProjections is not null)
        {
            var partyViews=buildPartyViews?.Invoke(leader,members.Select(m=>(m.Peer,m.Slot)).ToArray());
            for(int i=0;i<members.Length;i++)
            {
                var member=members[i];
                int room=member.Held.FindIndex(held=>held is {Classification:0,Opcode:29});
                if(room<0)throw new InvalidDataException("Validated first room is missing from admission");
                for(int j=0;j<room;j++)
                {
                    var held=member.Held[j];
                    if(!await Deliver(held))return false;
                    if(held is {Classification:0,Opcode:28})
                    {
                        // The 100 client switches scene here. Replay the
                        // native profile and binding into the dungeon scene
                        // before its party HUD tries to draw a remote actor.
                        if(partyViews is not null&&!await PublishToMember(member.Peer,()=>member.Peer.Send(partyViews[member.Peer.Id])))return false;
                        var states=members.Where(m=>m!=member).Select(m=>((ushort)3,State(m.Peer.Actor,1))).ToArray();
                        if(!await PublishToMember(member.Peer,()=>member.Peer.Send(states)))return false;
                    }
                }
                starts[i]=room;
            }
        }
        for(int i=0;i<members.Length;i++)
        {
            var member=members[i];
            if(member.Unavailable)continue;
            for(int j=starts[i];j<member.Held.Count;j++)
            {
                var held=member.Held[j];
                var body=held.Body;
                if(held.Classification==0&&held.Opcode==29)
                    body=firstRoomProjections?[i]??(revisit?NativeRevisitProjection.Project(body,member.Room!,canonicalRoom!.Seed,NativeDungeonRoom.AllPartyMembers):world.Projection(member.Peer.Id));
                if(!await Deliver(held with{Body=body}))return false;
                if(held is {Classification:0,Opcode:29})
                    log(new{kind="shared-room-client-published",world=world.Id,actor=member.Peer.Actor,member.Slot,partySlot=NativeDungeonRoom.AllPartyMembers,map=canonicalRoom!.Map,revisit,utc=DateTimeOffset.UtcNow});
            }
            member.Held.Clear();
        }
        return true;
    }
    private void RetireWorlds(){foreach(var previous in cachedRooms.Values.Select(c=>c.World).Append(world).Distinct())previous.Retire();}
    private async Task TryClear()
    {
        if(nativeClears.Count!=members.Length||members.Any(m=>m.Pending.Count!=0))return;
        if(CurrentStage!=Stage.Cleared){
            Set(Stage.Cleared);
            foreach(var member in members)await Deliver(member.ClearNotice??throw new InvalidDataException("Native clear receipt is incomplete"));
            log(new{kind="shared-diagnostic-cleared",world=world.Id,rooms=visited.Count});
        }
        if(!members.Any(m=>m.DeferredResult is not null))return;
        world.BeginSettlement();
        foreach(var member in members){if(member.DeferredResult is not {} result)continue;member.DeferredResult=null;await settlement.Request(member.Peer,46,result);}
    }
    private SharedDungeonWorld NewWorld(){var value=new SharedDungeonWorld(members.Select(m=>new SharedDungeonWorld.Member(m.Peer.Id,m.Peer.Actor,m.Slot)),sceneKeys,allowSolo:true,bindAllPartyMembers:true);foreach(var member in members)member.Keys.ActivateRoom(value.Id);return value;}
    private async Task CommitPickup(Member member,Pickup pickup)
    {
        if(!pickup.Ack||pickup.Notice is null)return;
        member.Keys.Complete(pickup.World,pickup.Native,true);
        member.Pickup=null;
        if(await Deliver(new(member.Peer,false,1,43,[1])))await Deliver(new(member.Peer,true,0,39,pickup.Notice));
        log(new{kind="shared-diagnostic-native-pickup",world=world.Id,member=member.Peer.Actor,scene=pickup.World});
    }
    private async Task ReleaseAcknowledgements(SharedDungeonWorld.DeathFact fact)
        =>await ReleaseAcknowledgements(fact.Id);
    private async Task ReleaseAcknowledgements(Guid id)
    {
        if(members.Any(m=>m.Pending.Any(e=>e.Id==id)))return;
        foreach(var requester in requesters[id])await Deliver(new(requester,false,1,39,[1]));
        requesters[id].Clear();
    }
    private async Task<bool> Deliver(Event item)
    {
        if(!await PublishToMember(item.Peer,()=>item.Classification==0?item.Peer.Send([(item.Opcode,item.Body)]):item.Peer.Reply!(item.Opcode,item.Body)))
            return false;
        if(item.Native&&item.Peer.ObserveNative is not null)await item.Peer.ObserveNative(item.Classification,item.Opcode,item.Body);
        return true;
    }

    private async Task<bool> PublishToMember(MirrorPeer peer,Func<Task> publish)
    {
        var recipient=members.SingleOrDefault(m=>m.Peer==peer);
        if(peer.Closed||recipient?.Unavailable==true)return false;
        try
        {
            await publish();
        }
        catch(Exception e) when (recipient is not null&&(e is IOException or System.Net.Sockets.SocketException or OperationCanceledException or ObjectDisposedException))
        {
            recipient.TransportLost=true;
            recipient.Peer.Disconnect?.Invoke();
            Post(new(recipient.Peer,false,0,0,[],Departing:true));
            log(new{kind="shared-diagnostic-recipient-disconnected",actor=recipient.Peer.Actor,error=e.GetType().Name});
            return false;
        }
        return true;
    }
    private static byte[] State(ushort actor,byte state){var result=new byte[]{1,0,0,state};BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(1),actor);return result;}
    private async Task CheckDeadlines()
    {
        settlement.CheckDeadline();
        if(members.Any(m=>m.Rosters.Any(r=>Environment.TickCount64-r.Started>15000)))throw new IOException("Native ordered roster response timed out");
        if(members.Any(m=>m.LifePending!=0&&Environment.TickCount64-m.LifeStarted>15000))throw new IOException("Native life receipt timed out");
        if(Environment.TickCount64-stageSince>30000&&CurrentStage is not (Stage.Selected or Stage.Active or Stage.Cleared or Stage.Returned))
        {
            if(CurrentStage==Stage.Loading){await RecoverLoading("Party loading timed out");return;}
            throw new IOException("Shared admission or retirement timed out");
        }
        if(clearStarted!=0&&nativeClears.Count<members.Length&&Environment.TickCount64-clearStarted>15000)throw new IOException("Shared native clear barrier timed out");
        foreach(var leave in departing.Values.Where(leave=>Environment.TickCount64-leave.Started>15000).ToArray())
            ReleaseDeparting(leave.Peer,disconnect:true);
        if(members.Any(m=>m.Pending.Any(e=>Environment.TickCount64-e.Started>15000)||m.Pickup is {} p&&Environment.TickCount64-p.Started>15000))throw new IOException("Native private effect receipt timed out");
    }
    private void Set(Stage value){stageSince=Environment.TickCount64;Volatile.Write(ref phase,(int)value);}
}
