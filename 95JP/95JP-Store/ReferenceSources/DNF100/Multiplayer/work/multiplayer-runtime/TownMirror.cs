using System.Buffers.Binary;
using System.Diagnostics;
using Dnf100.Multiplayer.Raids;

namespace Dnf100.Multiplayer;

internal sealed class MirrorPeer(Guid id,Func<IReadOnlyList<(ushort Opcode,byte[] Body)>,Task> send)
{
    internal Guid Id {get;}=id;
    internal Func<IReadOnlyList<(ushort Opcode,byte[] Body)>,Task> Send {get;}=send;
    internal Func<ushort,byte[],Task>? Reply;
    internal Func<ushort,byte[],Task>? NativeCommand;
    internal Action? Disconnect;
    internal Func<byte,ushort,byte[],Task>? ObserveNative;
    internal Task NativeDrain=Task.CompletedTask;
    internal NativeAssetHandoff? AssetHandoff;
    internal bool AuthenticatedTrade;
    internal bool AuctionAnnounced;
    internal bool RoleFriendsAnnounced;
    internal uint GuardianBuff;
    internal bool GuardianBuffNeedsTownRestore;
    internal readonly NativeGuildHallRoute GuildHallRoute=new();
    internal ulong RoleFriendsRevision;
    internal LauncherLoginBinding? SharedDungeonLogin;
    internal LauncherLoginBinding? RaidRecruitmentLogin {get;set;}
    internal LauncherLoginBinding? SocialLogin=>RaidChannel is null?SharedDungeonLogin:
        RaidRecruitmentLogin is {Established:true} login&&login.Mid==NativeRoutingKey?login:null;
    internal bool RaidSelectionConfirmed;
    internal bool RaidMenuInitialized;
    internal uint? RaidRejoinOffer,RaidRejoinRequest;
    internal ushort? SelectionSlot;
    internal ulong SelectionGeneration;
    internal ulong? RaidAwardRecoveryGeneration;
    internal (DateTimeOffset ReturnedAt,TaskCompletionSource Loaded)? RewardCampLoad;
    internal byte[]? GoldRow;
    internal readonly NativeTradeInventorySnapshot TradeInventory=new();
    internal ushort Actor;
    internal byte[]? Profile;
    internal byte[]? Binding;
    internal PeerEquipmentSnapshot? InspectEquipment;
    internal NativeCreatureLevels CreatureLevels {get;}=new();
    internal uint Town;
    internal byte Area,Direction,State;
    internal ushort X,Y;
    internal bool Located,Ready,Closed;
    internal readonly Dictionary<Guid,ushort> Known=[];
    internal long LastChat;
    internal System.Net.IPAddress? RemoteAddress;
    internal byte[]? UdpRegistrationKey;
    internal PartyTransport.Member RelayMember()=>new(Id,Actor,RemoteAddress!,UdpRegistrationKey);
    internal uint NativeRoutingKey,PathMtu=512;
    internal byte NativeChannelType;
    internal RaidClient100Channel? RaidChannel;
    internal RaidClient100Channel? OrdinaryChannel;
    internal NativeChannelClock? RaidClock;
    internal RaidCampReturn? RaidCamp;
    internal bool InRaidDungeon;
    internal PreyWingEntry? PreyWing;
    internal uint? NativeRaidKey;
    internal (ulong Selection,long Timestamp)? PendingRaidPartyLeave;
    internal PartyMemberVitals? PartyVitals;
    internal ushort ReportedUdpPort;
}

// Presence is a projection of profiles and locations received from the native
// host. It cannot create characters, grant assets, or commit a trade. A new
// connection owns an actor only after its server-authored self profile arrives.
internal sealed partial class TownMirror(IEnumerable<string> publicAreas,Action<object> diagnostic,bool includeState=false,bool includeBinding=false,bool enablePeerMenu=false,bool profileGuard=false,bool enableInvitations=false,bool enableParties=false,PartyTransport? transport=null,bool enableSharedDungeonDiagnostics=false,Func<ReservedGoldTradeTicket,CancellationToken,Task<bool>>? reservedGoldTradeCommit=null,Func<MirrorPeer,MirrorPeer,CancellationToken,Task<NativeTradeOfferBook>>? openItemTrade=null,bool enableRaidLobbyDiagnostics=false,bool enablePeerInspection=false,NativeTownAuction? auction=null,bool partyOnly=false,bool ordinaryRaidRecruitment=false,NativeRaidStartHandoff? raidStartHandoff=null,NativeTownDirectory? townDirectory=null,NativeRoleFriends? roleFriends=null,NativeNamedChat? raidChat=null)
{
    private bool includeState=includeState,includeBinding=includeBinding;
    private bool enablePeerMenu=enablePeerMenu;
    private readonly bool profileGuard=profileGuard,enableInvitations=enableInvitations;
    private readonly bool enableParties=enableParties;
    private sealed record PendingInvite(long Created,MirrorPeer Anchor,TownParty? Party,uint Token);
    private readonly Dictionary<(Guid Source,Guid Target,byte Mode),PendingInvite> pending=[];
    private readonly HashSet<string> publicAreas=new(publicAreas,StringComparer.Ordinal);
    private readonly SemaphoreSlim gate=new(1);
    private readonly Dictionary<Guid,MirrorPeer> peers=[];
    private readonly Dictionary<ushort,Guid> owners=[];
    private readonly System.Collections.Concurrent.ConcurrentDictionary<Guid,SharedDungeonSession> dungeonSessions=[];
    internal bool FreezeTownPosition(MirrorPeer peer)=>dungeonSessions.TryGetValue(peer.Id,out var run)&&run.TownPositionFrozen;
    internal bool FilterNative(MirrorPeer peer,byte classification,ushort opcode,byte[] body)=>
        peer.AssetHandoff is {} handoff ? handoff.Native(classification,opcode,body) :
        classification==0&&opcode is 23 or 24&&Volatile.Read(ref peer.RaidCamp) is not null||
        dungeonSessions.TryGetValue(peer.Id,out var run)&&run.Native(peer,classification,opcode,body);

    internal async Task<bool> MergePartyVitals(MirrorPeer peer,byte classification,ushort opcode,byte[] body)
    {
        if(classification!=0||opcode!=153||peer.AssetHandoff is not null)return false;
        await gate.WaitAsync();
        try
        {
            if(peer.AssetHandoff is not null||!Current(peer)||PartyOf(peer) is not {} party)return false;
            var vitals=TownPartyWire.ReadVitals(body,peer.Actor);
            bool changed=vitals.HasValue&&peer.PartyVitals!=vitals;
            if(changed)peer.PartyVitals=vitals;
            var merged=PartyVitalsBody(party);
            foreach(var member in party.Members.Where(member=>Current(member)&&(changed||member==peer)))
                await Send(member,[(153,merged)]);
            return true;
        }
        finally{gate.Release();}
    }

    internal async Task<NativeAssetHandoff> BeginReservedAssetHandoff(MirrorPeer peer,Func<CancellationToken,Task> released,bool publishInventory=true)
    {
        await gate.WaitAsync();
        try{return BeginAssetHandoff(peer,released,publishInventory);}
        finally{gate.Release();}
    }

    private NativeAssetHandoff BeginAssetHandoff(MirrorPeer peer,Func<CancellationToken,Task> released,bool publishInventory,
        NativeGuildHallRoute.Step[]? guildRoute=null)
    {
        if(!CanStartAssetHandoff(peer,guildRoute)||dungeonSessions.TryGetValue(peer.Id,out var run)&&!run.TryCloseReturned("town asset settlement"))
            throw new InvalidOperationException("Native handoff cannot replace an active character owner");
        ClearPending(peer);
        var raidRoute=RaidTradeTown(peer)?raidStartHandoff!.Camp:null;
        var handoff=new NativeAssetHandoff(peer,released,Install,diagnostic,holdPublication:!publishInventory,guildRoute:guildRoute,
            raidCamp:raidRoute,raidTownTrade:raidRoute is not null);peer.AssetHandoff=handoff;
        handoff.Start();_ = Finish(handoff);return handoff;
        async Task Install(byte[] binding,byte[] inventory)
        {
            await gate.WaitAsync();try
            {
                if(!Current(peer))throw new InvalidOperationException("Reserved handoff actor ownership changed");
                peer.Binding=binding.ToArray();peer.InspectEquipment=new(peer.Actor,peer.Binding,peer.CreatureLevels);peer.InspectEquipment.ObserveBag(13,inventory);
                peer.GoldRow=NativeGoldSnapshot.Read(13,inventory,null);
                if(openItemTrade is not null)peer.TradeInventory.Observe(13,inventory);
                if(publishInventory&&!await Send(peer,[(13,inventory)]))throw new IOException("Reserved handoff inventory delivery failed");
            }finally{gate.Release();}
        }
        async Task Finish(NativeAssetHandoff completed)
        {
            try{await completed.Completion;await completed.PublicationReleased;}catch{return;}
            await gate.WaitAsync();try{if(peer.AssetHandoff==completed)peer.AssetHandoff=null;}finally{gate.Release();}
        }
    }

    private bool CanStartAssetHandoff(MirrorPeer peer,NativeGuildHallRoute.Step[]? guildRoute=null)=>
        (enableSharedDungeonDiagnostics&&(guildRoute is {Length:>0}?Current(peer)&&peer.Ready&&peer.Located&&peer.Town==8&&peer.RaidChannel is null:
            EconomyRoom(peer)&&NativeAssetHandoff.SupportsAuctionScene(peer.Town,peer.Area))||guildRoute is null&&RaidTradeTown(peer))&&peer.AssetHandoff is null&&
        (!dungeonSessions.TryGetValue(peer.Id,out var run)||run.CurrentStage==SharedDungeonSession.Stage.Returned);

    private static bool RaidSeriaRoom(MirrorPeer p)=>p.RaidChannel?.Channel switch
    {
        67=>p.Town==83&&p.Area==0,
        76=>p.Town==98&&p.Area==0,
        _=>false
    };
    private bool Public(MirrorPeer p)=>p.Located&&!p.InRaidDungeon&&!RaidSeriaRoom(p)&&(p.RaidCamp is not null||publicAreas.Contains($"{p.Town}/{p.Area}"));
    private bool Current(MirrorPeer p)=>!p.Closed&&p.Actor!=0&&p.Profile is not null&&owners.GetValueOrDefault(p.Actor)==p.Id;
    private bool Visible(MirrorPeer p)=>Current(p)&&p.Ready&&Public(p);
    private bool EconomyRoom(MirrorPeer p)=>Current(p)&&p.Ready&&p.Located&&(Public(p)||
        p.RaidChannel is null&&p.SharedDungeonLogin is {Established:true}&&NativeAssetHandoff.IsSeriaRoom(p.Town,p.Area));
    private bool Same(MirrorPeer a,MirrorPeer b)=>Visible(a)&&Visible(b)&&a.Town==b.Town&&a.Area==b.Area&&a.RaidCamp?.Battle==b.RaidCamp?.Battle;
    private bool PartyPeer(MirrorPeer a,MirrorPeer b)=>Current(a)&&Current(b)&&PartyOf(a) is {} party&&PartyOf(b)==party;
    private bool OrdinaryTownActor(MirrorPeer peer)=>townDirectory is not null&&Current(peer)&&peer.Located&&
        peer.SharedDungeonLogin is {Established:true}&&peer.RaidChannel is null&&!dungeonSessions.ContainsKey(peer.Id);
    private bool OtherTownRoom(MirrorPeer a,MirrorPeer b)=>
        OrdinaryTownActor(a)&&OrdinaryTownActor(b)&&a.Ready&&b.Ready&&!Same(a,b);
    private bool KeepTownIdentity(MirrorPeer source,MirrorPeer target)=>
        OrdinaryTownActor(source)&&OrdinaryTownActor(target)||RaidRosterPeers(source,target);
    private bool RaidRosterPeers(MirrorPeer a,MirrorPeer b)=>a!=b&&a.RaidChannel is not null&&
        a.RaidChannel==b.RaidChannel&&Current(a)&&Current(b)&&RaidOf(a) is {} lobby&&lobby.Members.Contains(b);
    private bool AuthenticatedRaidPeer(MirrorPeer peer)=>ordinaryRaidRecruitment&&peer.RaidChannel is not null&&peer.SocialLogin is {Established:true};
    private bool CanInspect(MirrorPeer peer)=>peer.RaidChannel is null?
        enablePeerInspection||enableSharedDungeonDiagnostics&&IsReservedProfilePeer(peer):AuthenticatedRaidPeer(peer);
    private static ushort U16(ReadOnlySpan<byte> b,int n)=>BinaryPrimitives.ReadUInt16LittleEndian(b[n..]);
    private static uint U32(ReadOnlySpan<byte> b,int n)=>BinaryPrimitives.ReadUInt32LittleEndian(b[n..]);
    private static bool ProfileChannelMatches(MirrorPeer peer,byte[] body)=>(peer.OrdinaryChannel??peer.RaidChannel) is {} channel?
        body[3]==channel.Group&&body[4]==channel.Channel:body[3]==1&&body[4]==11;

    internal async Task Add(MirrorPeer peer){await gate.WaitAsync();try{peers.Add(peer.Id,peer);}finally{gate.Release();}}
    private void ForgetDirectoryPeer(MirrorPeer peer)
    {
        roleFriends?.Forget(peer);
        var departed=townDirectory?.Remove(peer);
        roleFriends?.PresenceChanged(departed);
    }
    internal async Task Remove(MirrorPeer peer)
    {
        peer.AssetHandoff?.Abort("peer disconnected");
        await gate.WaitAsync();try{peer.Closed=true;ForgetDirectoryPeer(peer);peer.Ready=false;ClearPending(peer);await RemoveRaidMember(peer,disconnected:true);await CancelGoldTrade(peer);await LeaveParty(peer);await Reconcile();peers.Remove(peer.Id);if(owners.GetValueOrDefault(peer.Actor)==peer.Id)owners.Remove(peer.Actor);if(peer.Profile is not null)Array.Clear(peer.Profile);if(peer.Binding is not null)Array.Clear(peer.Binding);peer.Profile=null;peer.Binding=null;peer.GoldRow=null;peer.TradeInventory.Clear();}finally{gate.Release();}
    }

    internal async Task Configure(bool state,bool binding,bool menu=false)
    {
        await gate.WaitAsync();try{
            if(state==includeState&&binding==includeBinding&&menu==enablePeerMenu)return;
            includeState=state;includeBinding=binding;enablePeerMenu=menu;
            foreach(var target in peers.Values.Where(Visible).ToArray()){
                foreach(var source in peers.Values.Where(p=>p!=target&&Same(p,target)&&target.Known.ContainsKey(p.Id)).ToArray())
                    await Send(target,Projection(source,false));
            }
            diagnostic(new{kind="projection-configured",includeState,includeBinding,enablePeerMenu});
        }finally{gate.Release();}
    }

    private List<(ushort Opcode,byte[] Body)> Projection(MirrorPeer source,bool fresh)
    {
        var batch=new List<(ushort Opcode,byte[] Body)>();
        if(fresh)batch.Add((2,PartyOf(source) is null?source.Profile!:PartyActorProfile(source)));
        if(includeBinding&&source.Binding is not null)batch.Add((2,source.Binding));
        if(includeState){var state=new byte[4];state[0]=1;BinaryPrimitives.WriteUInt16LittleEndian(state.AsSpan(1),source.Actor);batch.Add((3,state));}
        if(fresh&&!RaidSeriaRoom(source))batch.Add((23,Placement(source)));
        if(source.RaidCamp!=null&&RaidOf(source) is {} lobby&&lobby.OzmaGauges.TryGetValue(source.Id,out var gauge))
            batch.Add((LateRaidBoard100.OzmaSanityOpcode,LateRaidBoard100.OzmaSanity((source.Actor,gauge))));
        return batch;
    }

    private static byte[] Placement(MirrorPeer source){var b=new byte[13];BinaryPrimitives.WriteUInt16LittleEndian(b,source.Actor);BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(2),source.Town);b[6]=source.Area;BinaryPrimitives.WriteUInt16LittleEndian(b.AsSpan(7),source.X);BinaryPrimitives.WriteUInt16LittleEndian(b.AsSpan(9),source.Y);b[11]=source.Direction;b[12]=source.State;return b;}

    internal async Task Server(MirrorPeer peer,byte classification,ushort opcode,byte[] body)
    {
        await gate.WaitAsync();try{
            if(peer.Closed)return;
            // Preserve the native login identity. The 100 success reader uses
            // this u32 as its own NoPack route key; an invented party ID here
            // aliases reliable-UDP actors.
            if(classification==1&&opcode==1&&body.Length>=13&&body[0]==1){peer.NativeRoutingKey=U32(body,5);peer.NativeChannelType=body[3];diagnostic(new{kind="party-native-identity",id=peer.Id,available=peer.NativeRoutingKey!=0});return;}
            if(ordinaryRaidRecruitment&&classification==1&&opcode==4)
                peer.RaidSelectionConfirmed=peer.SelectionSlot is not null&&body is [1,..];
            if(classification==1&&opcode==36&&body is [0,..]&&peer.RaidRejoinRequest.HasValue)
            {
                peer.RaidRejoinRequest=null;
                await RaidFailure(peer,RaidClient100Wire.Rejoin);
            }
            if(RaidRecruitmentEnabled&&classification==1&&body.Length>0&&body[0]==1)
            {
                if(opcode==656&&body.Length>=5)peer.NativeRaidKey=U32(body,1);
                if(opcode==657)peer.NativeRaidKey=null;
            }
            if(classification==1&&opcode==19)peer.InspectEquipment?.AcknowledgeMove(body);
            if(classification!=0)return;
            if(opcode==LateRaidBoard100.OzmaSanityOpcode&&RaidOf(peer) is {} battle&&battle.OzmaGauges.TryGetValue(peer.Id,out var previousGauge)&&
               LateRaidBoard100.ReadSanity(body)?.TryGetValue(peer.Actor,out var gauge)==true&&gauge!=previousGauge)
            {
                diagnostic(new{kind="ozma-native-gauge-changed",battle.Key,actor=peer.Actor,current=gauge.Current,maximum=gauge.Maximum,state=gauge.Transformed});
                battle.OzmaGauges[peer.Id]=gauge;
                var update=LateRaidBoard100.OzmaSanity((peer.Actor,gauge));
                foreach(var other in battle.Members.Where(other=>other!=peer&&Current(other)))await Send(other,[(opcode,update)]);
            }
            if(opcode==30&&Current(peer)&&peer.GuardianBuff!=0)
            {
                peer.GuardianBuffNeedsTownRestore=true;
                await Send(peer,GuardianBuffNotices(peer.GuardianBuff,peer.GuardianBuff,rebuild:true));
            }
            if(opcode==105&&Current(peer)&&CanInspect(peer))
            {
                peer.CreatureLevels.Observe(body);
            }
            if(opcode is 102 or 106&&Current(peer)&&CanInspect(peer))
            {
                // Refresh pet levels independently of the verified worn rows.
                peer.CreatureLevels.Clear();
            }
            if(opcode is 13 or 14 && Current(peer) && body.Length>0){
                if(body[0]==0&&(openItemTrade is not null||RaidRecruitmentEnabled&&RaidDefinition(peer) is not null))
                    peer.TradeInventory.Observe(opcode,body);
                if(body[0]==0&&reservedGoldTradeCommit is not null)
                {
                    peer.GoldRow=NativeGoldSnapshot.Read(opcode,body,peer.GoldRow);
                    if(goldTrades.TryGetValue(peer.Id,out var activeTrade)&&!activeTrade.Committing&&!TradeCurrent(activeTrade))await CancelGoldTrade(activeTrade);
                }
                if(body[0]==3)peer.InspectEquipment?.ObserveWorn(opcode,body);
                if(body[0] is 0 or 1 or 7)peer.InspectEquipment?.ObserveBag(opcode,body);
            }
            if(opcode==153&&Current(peer)&&TownPartyWire.ReadVitals(body,peer.Actor) is {} vitals&&peer.PartyVitals!=vitals)
            {
                peer.PartyVitals=vitals;
                if(PartyOf(peer) is {} party)
                    foreach(var member in party.Members.Where(p=>p!=peer&&Current(p)))
                        await Send(member,[(153,PartyVitalsBody(party))]);
            }
            if(opcode==2&&body.Length>=156&&body[0]==0&&U16(body,1)==1&&ProfileChannelMatches(peer,body)){
                ushort actor=U16(body,145);uint nameBytes=U32(body,147);
                if(actor==0||nameBytes is <1 or >30||151+nameBytes+5>body.Length)return;
                int tail=151+(int)nameBytes;if(body[tail]>=16||body[tail+1]>=128||body[tail+2] is <1 or >100)return;
                if(peer.Actor!=0&&peer.Actor!=actor)return; // unrelated native peer profile
                bool changed=peer.Profile is null||!peer.Profile.AsSpan().SequenceEqual(body);
                if(peer.Actor==0){if(owners.TryGetValue(actor,out var old)&&peers.TryGetValue(old,out var retired)){ForgetDirectoryPeer(retired);retired.AssetHandoff?.Abort("native actor ownership replaced");ClearPending(retired);await RemoveRaidMember(retired,disconnected:true);await CancelGoldTrade(retired);await LeaveParty(retired);}peer.Actor=actor;owners[actor]=peer.Id;}
                if(owners.GetValueOrDefault(actor)!=peer.Id)return;
                peer.Profile=body.ToArray();
                if(changed)
                {
                    // The native carrier may refresh a profile while its actor is already loaded
                    // in a shared raid scene. That scene keeps its identity until the next door.
                    foreach(var target in peers.Values)
                        if(!(peer.InRaidDungeon&&target.InRaidDungeon&&PartyPeer(peer,target)))target.Known.Remove(peer.Id);
                    await Reconcile();
                }
                diagnostic(new{kind="self-profile",id=peer.Id,actor,bytes=body.Length});
            }
            else if(opcode==2&&body.Length>=173&&body[0]==1&&U16(body,1)==1&&ProfileChannelMatches(peer,body)&&Current(peer)){
                if(U16(body,26)!=peer.Actor||U32(body,36)!=89)return;
                peer.Binding=body.ToArray();
                if(CanInspect(peer))peer.InspectEquipment=new(peer.Actor,peer.Binding,peer.CreatureLevels);
                if(includeBinding)foreach(var target in peers.Values.Where(p=>p!=peer&&Same(peer,p)&&p.Known.ContainsKey(peer.Id)).ToArray())await Send(target,[(2,peer.Binding)]);
                diagnostic(new{kind="self-binding",id=peer.Id,actor=peer.Actor,bytes=body.Length});
            }
            else if(opcode==23&&body.Length>=13&&Current(peer)&&U16(body,0)==peer.Actor){
                uint town=U32(body,2);byte area=body[6];ushort x=U16(body,7),y=U16(body,9);byte direction=body[11];
                if(town==0||x>32767||y>32767||direction is >1 and not 5){diagnostic(new{kind="town-position-rejected",id=peer.Id,actor=peer.Actor,town,area,x,y,direction});return;}
                var previousObservers=peers.Values.Where(target=>target!=peer&&Same(peer,target)).ToHashSet();
                peer.Ready=false;await Reconcile();
                peer.Town=town;peer.Area=area;peer.X=x;peer.Y=y;peer.Direction=direction;peer.State=body[12];peer.Located=true;
                if(RaidRecruitmentEnabled&&!RaidTown(peer))await RemoveRaidMember(peer,sendLeave:true);
                // NOTI6 also removes a party member from the native client.
                // Keep its actor and move it to the native-authorized scene,
                // matching the 90 implementation's party transition rule.
                foreach(var target in peers.Values.Where(p=>p!=peer&&p.Known.ContainsKey(peer.Id)&&
                    (PartyPeer(peer,p)||previousObservers.Contains(p)&&KeepTownIdentity(peer,p))).ToArray())
                {
                    var placement=Placement(peer);
                    if(RaidSeriaRoom(peer)||!PartyPeer(peer,target)&&!Public(peer))placement.AsSpan(7,4).Clear();
                    await Send(target,[(23,placement)]);
                }
            }
            else if(opcode==24&&body.Length>=16&&Current(peer)&&U16(body,5)==1&&U16(body,7)==peer.Actor){
                uint town=U32(body,0);byte area=body[4];ushort x=U16(body,9),y=U16(body,11);byte direction=body[13];
                if(!peer.Located||peer.Town!=town||peer.Area!=area||x>32767||y>32767||direction is >1 and not 5){diagnostic(new{kind="town-roster-rejected",id=peer.Id,actor=peer.Actor,town,area,x,y,direction,peer.Located});return;}
                bool sceneChanged=!peer.Ready;
                peer.X=x;peer.Y=y;peer.Direction=direction;peer.State=body[14];peer.Ready=true;
                if(sceneChanged&&peer.AssetHandoff is null&&peer.GuildHallRoute.Arrived(town,area,x,y,direction) is {} landed&&town==8)
                    diagnostic(new{kind="guild-hall-travel-confirmed",id=peer.Id,actor=peer.Actor,town,area,x,y,direction,opcode=landed.Opcode,
                        sourceX=landed.SourceX,sourceY=landed.SourceY,request=Convert.ToHexString(landed.Body),utc=DateTimeOffset.UtcNow});
                var presence=sceneChanged?townDirectory?.Publish(peer,this):null;
                roleFriends?.PresenceChanged(presence);
                if(roleFriends is not null&&!peer.RoleFriendsAnnounced&&TryFriendOwner(peer,out var friendOwner))
                {
                    peer.RoleFriendsAnnounced=true;
                    RegisterAdventureFriends(roleFriends.Adventure,peer,friendOwner);
                    QueueRoleFriendList(roleFriends,peer,friendOwner);
                }
                if(sceneChanged&&roleFriends is not null)QueueGuildHall(roleFriends.Guilds,peer,0,default);
                // The original client starts its ESC search cooldown after N1220.
                if(sceneChanged&&RaidEligible(peer)&&!peer.RaidMenuInitialized)
                    peer.RaidMenuInitialized=await Send(peer,[(RaidClient100Wire.PostCharacterInfo,[0])]);
                await Reconcile(sceneChanged?peer:null);
                if(sceneChanged&&PartyOf(peer) is {} party)await RefreshPartyScene(party,peer);
                if(sceneChanged&&RaidRecruitmentEnabled)await PublishRaidDirectory(peer);
                if(sceneChanged&&peer.RaidChannel?.Channel is 67 or 76)await ObserveRaidRejoin(peer);
                if(auction is not null&&!peer.AuctionAnnounced&&peer.AuthenticatedTrade&&EconomyRoom(peer)&&NativeAssetHandoff.SupportsAuctionScene(town,area))
                    peer.AuctionAnnounced=await Send(peer,[(183,[0,1])]);
                diagnostic(new{kind="town-ready",id=peer.Id,actor=peer.Actor,town,area,x,y,direction,publicArea=Public(peer)});
            }
            else if(opcode==29){peer.Ready=false;peer.Located=false;await RemoveRaidMember(peer,sendLeave:true);await Reconcile();}
        }finally{gate.Release();}
    }

    private void ClearPending(MirrorPeer peer){foreach(var key in pending.Keys.Where(k=>k.Source==peer.Id||k.Target==peer.Id).ToArray())pending.Remove(key);}

    internal async Task<bool> Request(MirrorPeer peer,ushort opcode,byte[] body)
    {
        await gate.WaitAsync();try{
            if(peer.Closed)return false;
            // Native C15 captures the admission position. A follower may still
            // send town coordinates while only the leader sees the selector.
            if(opcode==35&&FreezeTownPosition(peer))return true;
            // The first bidder (and the previous leader being refunded) may currently be
            // restoring a wallet. Let the raid serialize offers for this same open lot.
            if(opcode==RaidBiddingClient100Wire.BidOpcode&&RaidOf(peer) is {Auction.Pending:not null} busyRaid)
            {
                if(!TryOzmaBid(busyRaid,peer,body))await RefuseOzmaBid(peer);
                return true;
            }
            if(peer.AssetHandoff is {BlocksClient:true} handoff)
            {
                if(auction is not null&&NativeAuctionWire.IsListingQuery(opcode))QueueAuctionQueryAfterRestore(auction,peer,handoff,opcode,body);
                handoff.Freeze(opcode);return true;
            }
            if(partyOnly&&(openItemTrade is null||NativeAuctionWire.IsMutation(opcode)||NativeAuctionWire.IsListingQuery(opcode)||opcode==NativeAuctionWire.OwnBids)&&await RejectFinanceCommand(peer,opcode,body))return true;
            if(await RaidCommand(peer,opcode,body))return true;
            if(await TradeCommand(peer,opcode,body))return true;
            if(auction is not null&&await AuctionCommand(auction,peer,opcode,body))return true;
            if(roleFriends is not null&&await RoleFriendCommand(roleFriends,peer,opcode,body))return true;
            if(roleFriends is not null&&await AdventureFriendCommand(roleFriends.Adventure,peer,opcode,body))return true;
            if(roleFriends is not null&&GuildDirectoryCommand(roleFriends.Guilds,peer,opcode,body))return true;
            if(roleFriends is not null&&GuildApplicationCommand(roleFriends.Guilds,peer,opcode,body))return true;
            if(roleFriends is not null&&await GuildTrainingPurchaseCommand(roleFriends.Guilds,peer,opcode,body))return true;
            if(roleFriends is not null&&GuildHallCommand(roleFriends.Guilds,peer,opcode,body))return true;
            if((raidChat??roleFriends?.NamedChat) is {} chat&&townDirectory is not null&&opcode==17&&body.Length>0&&NativeNamedChat.IsNamed(body[0]))
            {
                QueueNamedChat(chat,townDirectory,peer,body);
                return true;
            }
            if(opcode==17&&body.Length>=11&&body[0] is 11 or 13&&Current(peer))
                diagnostic(new{kind="native-megaphone-request",actor=peer.Actor,mode=body[0],utc=DateTimeOffset.UtcNow});
            if(opcode==798&&townDirectory is not null&&Current(peer)&&peer.SharedDungeonLogin is {Established:true}&&peer.Reply is {} channelReply)
            {
                var result=townDirectory.Follow(body);
                if(result[0]==1&&peer.Profile is {} requester&&result[^2]==requester[3]&&result[^1]==requester[4])
                {
                    var name=body.AsSpan(5,checked((int)U32(body,1))).ToArray();
                    var target=peers.Values.FirstOrDefault(p=>p!=peer&&OrdinaryTownActor(p)&&p.Profile is {} profile&&
                        profile.AsSpan(151,checked((int)U32(profile,147))).SequenceEqual(name));
                    if(target is not null&&(peer.Known.ContainsKey(target.Id)||await Send(peer,[(2,target.Profile!)])))
                        peer.Known[target.Id]=target.Actor;
                }
                await channelReply(opcode,result);
                diagnostic(new{kind="town-channel-follow",id=peer.Id,actor=peer.Actor,resolved=result[0]==1});
                return true;
            }
            if(opcode==19)peer.InspectEquipment?.BeginMove(body);
            if(opcode is 36 or NativeGuildHallRoute.ExitSeria&&Current(peer)&&peer.Ready)
                peer.GuildHallRoute.Depart(opcode,peer.Town,peer.Area,peer.X,peer.Y,body);
            if(transport is not null&&opcode==2&&body.Length==32&&body[31]==0){
                uint mtu=U32(body,11);if(mtu is 512 or 1024 or 1280 or 1472)peer.PathMtu=mtu;
                peer.ReportedUdpPort=System.Buffers.Binary.BinaryPrimitives.ReadUInt16BigEndian(body.AsSpan(9));
                if(PartyOf(peer) is {} currentParty)transport.SeedFromProbe(currentParty.Id,peer.Id,peer.ReportedUdpPort);
                diagnostic(new{kind="party-client-path",id=peer.Id,peer.Actor,mtu=peer.PathMtu,nat=body[0],reportedPort=peer.ReportedUdpPort});
            }
            if(transport is not null&&opcode is 97 or 434 or 966 or 1295){diagnostic(new{kind="party-transport-report",id=peer.Id,peer.Actor,opcode,bodyBytes=body.Length,party=PartyOf(peer)?.Id});}
            if(enableParties&&Current(peer)&&await PartyCommand(peer,opcode,body))return true;
            if(opcode==1395&&Current(peer)&&body.Length>=2&&U16(body,0) is var adventureActor&&adventureActor!=0&&adventureActor!=peer.Actor)
            {
                // The native single-player handler cannot resolve another online owner.
                await peer.Reply!(1395,[0,3,0]);
                diagnostic(new{kind="peer-adventure-profile-unavailable",id=peer.Id,actor=peer.Actor,target=adventureActor});
                return true;
            }
            if(opcode==8&&Current(peer)&&body.Length==8&&(profileGuard||AuthenticatedRaidPeer(peer)&&body[2]==3)&&!(U16(body,0)==ushort.MaxValue&&body[2]==2&&body.AsSpan(3).IndexOfAnyExcept((byte)0)<0)){
                if(CanInspect(peer)&&body[2]==3&&body.AsSpan(3).IndexOfAnyExcept((byte)0)<0){
                    ushort actor=U16(body,0);
                    if(owners.TryGetValue(actor,out var owner)&&peers.TryGetValue(owner,out var target)&&
                        Current(target)&&CanInspect(target)&&
                        (target==peer||PartyPeer(peer,target)||Same(peer,target)&&peer.Known.ContainsKey(target.Id)||OtherTownRoom(peer,target)||
                         AuthenticatedRaidPeer(peer)&&AuthenticatedRaidPeer(target)&&peer.RaidChannel==target.RaidChannel)){
                        if(target!=peer&&!peer.Known.ContainsKey(target.Id)){
                            if(!await Send(peer,[(2,target.Profile!)]))return true;
                            peer.Known[target.Id]=actor;
                        }
                        if(target.InspectEquipment?.Project() is {} profile){await Send(peer,[(2,profile)]);return true;}
                        if(AuthenticatedRaidPeer(target)&&target.InspectEquipment?.PublicSummary() is {} summary)
                        {
                            await Send(peer,[(2,summary)]);
                            diagnostic(new{kind="raid-public-profile-summary",actor=peer.Actor,target=actor,rows=summary[122]});
                            return true;
                        }
                    }
                }
                diagnostic(new{kind="peer-profile-deferred",id=peer.Id,actor=peer.Actor,target=U16(body,0),subtype=body[2],reason="no verified public state for requester"});
                if(peer.Reply is not null)await peer.Reply(8,[0,19,0]);return true;
            }
            if(opcode==10&&PeerSelection.TryRead(body,out var selection)){
                var target=peers.Values.FirstOrDefault(p=>p.Actor==selection.Target&&Current(p));
                bool targetAvailable=target is not null&&target!=peer&&target.AssetHandoff is not {BlocksClient:true}&&!goldTrades.ContainsKey(target.Id);
                bool remoteTown=targetAvailable&&((selection.Mode is 0 or 15)&&CanReformRaidParty(peer,target!,out _)&&!Same(peer,target!)||
                    OtherTownRoom(peer,target!)&&(selection.Mode is 0 or 15||selection.Mode==1&&ReservedGoldTradePeer(peer)&&ReservedGoldTradePeer(target!))||
                    selection.Mode is 1 or 15&&SameRaidTradeTowns(peer,target!)&&!Same(peer,target!));
                bool eligible=targetAvailable&&(remoteTown||Same(peer,target!)&&peer.Known.ContainsKey(target!.Id));
                diagnostic(new{kind="peer-request",id=peer.Id,actor=peer.Actor,target=selection.Target,mode=selection.Mode,selection.Value0,selection.Value1,selection.Value2,eligible});
                if(enablePeerMenu&&selection.Mode==15&&Current(peer)&&peer.Reply is not null){
                    if(!eligible||remoteTown&&!await Send(peer,[(2,target!.Profile!)])){await peer.Reply(10,[0,19,0]);return true;}
                    await peer.Reply(10,[1]);
                    bool partyPresent=PartyOf(target!) is not null;
                    if(await Send(peer,[(7,selection.MenuNotice(partyPresent))]))diagnostic(new{kind="peer-menu-replied",id=peer.Id,actor=peer.Actor,target=selection.Target,partyPresent});
                    return true;
                }
                if(enableInvitations&&selection.Mode is 0 or 1&&Current(peer)&&peer.Reply is not null){
                    if(!eligible){await peer.Reply(10,[0,19,0]);return true;}
                    var key=(peer.Id,target!.Id,selection.Mode);long now=Stopwatch.GetTimestamp();
                    foreach(var stale in pending.Where(r=>Stopwatch.GetElapsedTime(r.Value.Created,now)>TimeSpan.FromSeconds(30)).Select(r=>r.Key).ToArray())pending.Remove(stale);
                    if(pending.TryGetValue(key,out var previous)&&Stopwatch.GetElapsedTime(previous.Created,now)<TimeSpan.FromSeconds(1)){await peer.Reply(10,[1]);return true;}
                    if(!pending.ContainsKey(key)&&pending.Keys.Count(k=>k.Source==peer.Id)>=4){await peer.Reply(10,[0,19,0]);return true;}
                    var anchor=peer;TownParty? party=null;
                    if(enableParties&&selection.Mode==0&&!InviteAnchor(peer,target!,out anchor,out party)){await peer.Reply(10,[0,19,0]);return true;}
                    var invite=new byte[selection.Mode==0?17:11];BinaryPrimitives.WriteUInt16LittleEndian(invite,peer.Actor);invite[2]=selection.Mode;BinaryPrimitives.WriteUInt32LittleEndian(invite.AsSpan(3),selection.Value0);
                    if(selection.Mode==0){BinaryPrimitives.WriteUInt16LittleEndian(invite.AsSpan(11),selection.Value1);BinaryPrimitives.WriteUInt32LittleEndian(invite.AsSpan(13),selection.Value2);}else BinaryPrimitives.WriteUInt32LittleEndian(invite.AsSpan(7),selection.Value2);
                    if(selection.Mode==1&&ReservedGoldTradePeer(peer)&&ReservedGoldTradePeer(target))BinaryPrimitives.WriteUInt32LittleEndian(invite.AsSpan(7),checked((uint)DateTimeOffset.UtcNow.ToUnixTimeSeconds()));
                    pending[key]=new(now,anchor,party,selection.Value0);
                    IReadOnlyList<(ushort Opcode,byte[] Body)> notices=remoteTown?[(2,peer.Profile!),(7,invite)]:[(7,invite)];
                    if(await Send(target,notices))
                    {
                        if(remoteTown)target.Known[peer.Id]=peer.Actor;
                        await peer.Reply(10,[1]);
                        diagnostic(new{kind="peer-invitation-relayed",id=peer.Id,actor=peer.Actor,target=target.Actor,mode=selection.Mode,remoteTown});
                    }
                    else{pending.Remove(key);await peer.Reply(10,[0,19,0]);}
                    return true;
                }
            }
            if(enableInvitations&&opcode==11&&body.Length>=7&&body[2] is 0 or 1&&Current(peer)&&peer.Reply is not null){
                ushort sourceActor=U16(body,0);byte mode=body[2];var source=peers.Values.FirstOrDefault(p=>p.Actor==sourceActor&&Current(p));
                bool refused=body.Length>=9&&U16(body,7)==0x85&&body.AsSpan(9).IndexOfAnyExcept((byte)0)<0;
                bool acceptedShape=body.AsSpan(7).IndexOfAnyExcept((byte)0)<0;
                PendingInvite? invitation=null;
                bool valid=source is not null&&(Same(source,peer)||mode==0&&(OtherTownRoom(source,peer)||CanReformRaidParty(source,peer,out _))||mode==1&&TradeLocationValid(source,peer))&&
                    (refused||acceptedShape)&&pending.Remove((source.Id,peer.Id,mode),out invitation)&&Stopwatch.GetElapsedTime(invitation.Created)<=TimeSpan.FromSeconds(30);
                if(!valid){await peer.Reply(11,[0,19,0,mode]);return true;}
                bool joined=false;
                if(refused){
                    if(mode==0){await peer.Reply(11,ResponseAck(sourceActor,mode));var notice=new byte[7];BinaryPrimitives.WriteUInt16LittleEndian(notice,peer.Actor);await Send(source!,[(8,notice)]);}
                    // ServerS5A9 TradeHandler.Release 通知发起方取消；100 ACK11 成功会打开交易窗口，拒绝不能发送它。
                    else await Send(source!,[(16,new byte[2])]);
                }
                else if(enableParties&&mode==0)joined=await AcceptParty(source!,peer,invitation!);
                else if(mode==1&&reservedGoldTradeCommit is not null)joined=await AcceptGoldTrade(source!,peer,invitation!);
                else await peer.Reply(11,[0,19,0,mode]);
                diagnostic(new{kind="peer-invitation-answered",id=peer.Id,actor=peer.Actor,target=sourceActor,mode,refused,joined,acceptedDeferred=!refused&&!joined});
                return true;
            }
            if(opcode is 3 or 4 or 7){
                peer.SelectionGeneration++;
                peer.GuardianBuff=0;
                peer.GuardianBuffNeedsTownRestore=false;
                peer.GuildHallRoute.Clear();
                ForgetDirectoryPeer(peer);
                peer.RoleFriendsAnnounced=false;
                peer.AuctionAnnounced=false;
                peer.RaidSelectionConfirmed=false;
                peer.RaidRejoinOffer=peer.RaidRejoinRequest=null;
                peer.SelectionSlot=opcode==4&&body.Length>=2&&body.AsSpan(2).IndexOfAnyExcept((byte)0)<0?U16(body,0):null;
                peer.RaidMenuInitialized=false;
                await RemoveRaidMember(peer);peer.NativeRaidKey=null;peer.CreatureLevels.Clear();peer.Ready=false;peer.Located=false;peer.InspectEquipment=null;peer.GoldRow=null;peer.TradeInventory.Clear();ClearPending(peer);await LeaveParty(peer);await Reconcile();if(owners.GetValueOrDefault(peer.Actor)==peer.Id)owners.Remove(peer.Actor);peer.Actor=0;peer.PartyVitals=null;if(peer.Profile is not null)Array.Clear(peer.Profile);if(peer.Binding is not null)Array.Clear(peer.Binding);peer.Profile=null;peer.Binding=null;
            }
            // N23 and N24 commit a native room change. A refused C36 leaves
            // the player in the previous room with its original roster.
            else if(opcode==35&&Visible(peer)&&body.Length==8&&body[7]==0&&body[4] is >=1 and <=9){
                ushort x=U16(body,0),y=U16(body,2);if(x>32767||y>32767)return false;
                peer.X=x;peer.Y=y;var notification=new byte[9];BinaryPrimitives.WriteUInt16LittleEndian(notification,peer.Actor);body.AsSpan(0,7).CopyTo(notification.AsSpan(2));
                foreach(var target in peers.Values.Where(p=>p!=peer&&Same(peer,p)&&p.Known.ContainsKey(peer.Id)).ToArray())await Send(target,[(22,notification)]);
            }
            else if(opcode==17&&Current(peer)&&body.Length>=11&&(body[0] is 0 or 3||body[0]==2&&PartyOf(peer) is not null)){
                if(ChatLine(peer,body) is not {} notification)return false;
                int delivered=0;
                foreach(var target in peers.Values.Where(p=>Current(p)&&(body[0]==2?PartyOf(p)==PartyOf(peer):p==peer||Same(peer,p))).ToArray())
                {
                    if(!await Send(target,[(12,notification)]))continue;
                    delivered++;
                }
                diagnostic(new{kind=body[0]==2?"party-chat":"area-chat",id=peer.Id,actor=peer.Actor,mode=body[0],messageBytes=U32(body,7),delivered});
                if(body[0]==2&&PartyOf(peer)?.Raid is not null)return true;
            }
            return false;
        }finally{gate.Release();}
    }

    private static byte[]? ChatLine(MirrorPeer peer,byte[] body)
    {
        if(body.Length<11||peer.Profile is not {Length:>=151} profile)return null;
        int length=BinaryPrimitives.ReadInt32LittleEndian(body.AsSpan(7));
        if(length is <1 or >256||11+length>body.Length||body.AsSpan(11,length).Contains((byte)0))return null;
        var tail=body.AsSpan(11+length);
        // Some CN100 chat producers retain an empty target string and group
        // byte. A raid line must never acquire a named target from this tail.
        if(tail.IndexOfAnyExcept((byte)0)>=0&&!(body[0] is 57 or 58&&tail.Length>=5&&
           BinaryPrimitives.ReadUInt32LittleEndian(tail)==0&&tail[4]==1&&tail[5..].IndexOfAnyExcept((byte)0)<0))return null;
        uint nameSize=U32(profile,147);
        if(nameSize>profile.Length-151)return null;
        long now=Stopwatch.GetTimestamp();
        if(peer.LastChat!=0&&Stopwatch.GetElapsedTime(peer.LastChat,now)<TimeSpan.FromMilliseconds(250))return null;
        peer.LastChat=now;
        int nameLength=(int)nameSize;
        var notification=new byte[12+length+nameLength];
        notification[0]=body[0];
        BinaryPrimitives.WriteUInt16LittleEndian(notification.AsSpan(1),peer.Actor);
        notification[3]=profile[3];
        BinaryPrimitives.WriteInt32LittleEndian(notification.AsSpan(4),length);
        body.AsSpan(11,length).CopyTo(notification.AsSpan(8));
        BinaryPrimitives.WriteInt32LittleEndian(notification.AsSpan(8+length),nameLength);
        profile.AsSpan(151,nameLength).CopyTo(notification.AsSpan(12+length));
        return notification;
    }

    private static bool IsReservedProfilePeer(MirrorPeer peer) => peer.NativeRoutingKey is 1906110601 or 1906110602;

    private async Task Reconcile(MirrorPeer? reloadedScene=null,IReadOnlySet<Guid>? reloaded=null)
    {
        bool SceneChanged(MirrorPeer peer)=>peer==reloadedScene||reloaded?.Contains(peer.Id)==true;
        foreach(var target in peers.Values.ToArray()){
            if(target.Closed)continue;
            foreach(var receipt in target.Known.ToArray()){
                if(!peers.TryGetValue(receipt.Key,out var source)||(!Same(source,target)&&!PartyPeer(source,target)&&!KeepTownIdentity(source,target))){
                    var leave=new byte[2];BinaryPrimitives.WriteUInt16LittleEndian(leave,receipt.Value);
                    if(await Send(target,[(6,leave)]))target.Known.Remove(receipt.Key);
                }
            }
            if(!target.Ready||!Current(target))continue;
            foreach(var source in peers.Values.Where(p=>p!=target&&p.Ready&&(Same(p,target)||KeepTownIdentity(p,target))).ToArray()){
                // Native N24 recreates the receiving client's scene. Party
                // actors are retained globally, so Known alone is insufficient
                // to decide whether their sprites have been placed in this scene.
                bool same=Same(source,target);
                bool known=target.Known.ContainsKey(source.Id);
                if(!same)
                {
                    // N28 owns actor creation inside a raid dungeon. A town identity here can replace its combat actor.
                    if(target.InRaidDungeon)continue;
                    if(!known||SceneChanged(target)||SceneChanged(source)&&RaidRosterPeers(source,target))
                    {
                        var identity=new List<(ushort Opcode,byte[] Body)>{(2,PartyPeer(source,target)?PartyActorProfile(source):source.Profile!)};
                        if(RaidRosterPeers(source,target)&&!source.InRaidDungeon&&!target.InRaidDungeon)
                        {
                            var location=Placement(source);
                            location.AsSpan(7,4).Clear();
                            identity.Add((23,location));
                        }
                        if(RaidRosterPeers(source,target)&&RaidOf(source) is {} lobby&&lobby.OzmaGauges.TryGetValue(source.Id,out var gauge))
                            identity.Add((LateRaidBoard100.OzmaSanityOpcode,LateRaidBoard100.OzmaSanity((source.Actor,gauge))));
                        if(await Send(target,identity))target.Known[source.Id]=source.Actor;
                    }
                    continue;
                }
                if(!SceneChanged(target)&&!SceneChanged(source)&&known)continue;
                if(await Send(target,Projection(source,true))){target.Known[source.Id]=source.Actor;diagnostic(new{kind="peer-published",source=source.Id,target=target.Id,actor=source.Actor,town=source.Town,area=source.Area,includeState,includeBinding,bindingAvailable=source.Binding is not null});}
            }
        }
    }

    private async Task<bool> Send(MirrorPeer target,IReadOnlyList<(ushort Opcode,byte[] Body)> batch)
    {
        try{await target.Send(batch);return true;}
        catch(Exception e)when(e is IOException or OperationCanceledException or ObjectDisposedException or System.Net.Sockets.SocketException){target.Closed=true;target.Ready=false;diagnostic(new{kind="peer-delivery-failed",id=target.Id,error=e.GetType().Name});return false;}
    }
}
