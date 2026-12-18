using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Text.Json;
using Dnf100.ClientNetwork;
using Dnf100.Multiplayer.Raids;

namespace Dnf100.Multiplayer;

internal sealed record ShadowConfig(string ListenHost,int ListenPort,string BackendHost,int BackendPort,string LogPath,bool EnableTownMirror=false,string[]? PublicAreas=null,bool EnablePeerState=false,bool EnablePeerBinding=false,bool EnablePeerMenu=false,bool GuardPeerProfile=false,bool EnableInvitations=false,bool EnableParties=false,bool EnablePartyTransport=false,string RelayBindHost="127.0.0.1",string RelayAdvertisedHost="127.0.0.1",int RelayPortBase=30000,int RelayPortCount=400,bool EnableUdpProbe=false,int ProbeFirstPort=12311,int ProbeSecondPort=12312,bool UsePvfPublicScenes=false,bool EnableNativeCarrier=false,bool EnableSharedDungeonDiagnostics=false,bool EnableRaidLobbyDiagnostics=false,bool EnablePeerInspection=false,LauncherGameAuthConfig? LauncherAuthentication=null,NativePilotConfig? NativePilot=null,bool EnableAuthenticatedRaidPilot=false,AuthenticatedChannel11Config? AuthenticatedChannel11=null,bool EnableAuthenticatedRaidRecruitment=false,AuthenticatedRaidCombatConfig? AuthenticatedRaidCombat=null);

// Original frames are preserved. The optional compatibility projection adds
// presence, movement and free area chat in explicitly configured public areas.
// Asset, party and dungeon commands remain owned by the native backend.
internal sealed class ShadowGateway : IDisposable
{
    private readonly ShadowConfig config;
    private readonly StreamWriter log;
    private readonly object logLock=new();
    private readonly SemaphoreSlim capacity=new(128);
    private readonly ConcurrentDictionary<Guid,Task> sessions=new();
    private int disposed;
    private readonly TownMirror? mirror;
    private readonly PartyTransport? transport;
    private readonly PartyUdpProbe? udpProbe;
    private readonly string? configPath;
    private readonly Func<MirrorPeer,byte,ushort,CancellationToken,Task>? beforeNativeTestFrame;
    private readonly NativeGoldTradeStore? nativeTradeStore;
    private readonly NativeRaidStartHandoff? raidStartHandoff;
    private readonly LauncherGameAuthentication? launcherAuthentication;
    private readonly bool allowAuthenticatedSharedDungeon;
    private readonly NativeTownAuction? auction;
    private readonly HashSet<uint>? pilotMids;
    private readonly ConcurrentDictionary<Guid,IPAddress>? pilotUdpOwners;
    private sealed class RaidConnectionReservation(uint mid)
    {
        internal uint Mid {get;}=mid;
        internal volatile bool Closing;
        internal readonly TaskCompletionSource Released=new(TaskCreationOptions.RunContinuationsAsynchronously);
    }
    private readonly ConcurrentDictionary<uint,RaidConnectionReservation>? raidRecruitmentConnections;
    private static readonly HashSet<ushort> Commands=[2,3,4,7,8,10,11,12,13,14,15,16,17,19,24,35,36,97,121,132,166,335,434,656,657,658,664,665,666,667,668,669,670,966,1295];
    private static readonly HashSet<ushort> Notifications=[1,2,7,8,9,11,12,15,16,17,18,23,24,29,65,118,153];

    public ShadowGateway(ShadowConfig config,string? configPath=null,Func<MirrorPeer,byte,ushort,CancellationToken,Task>? beforeNativeTestFrame=null,Func<ReservedGoldTradeTicket,CancellationToken,Task<bool>>? reservedGoldTradeCommit=null,NativeGoldTradeStore? nativeTradeStore=null,NativeTradeItemCatalog? nativeItemCatalog=null,bool allowAuthenticatedSharedDungeon=false,NativeTownAuction? auction=null,bool loopbackRaidFixture=false,NativeRaidStartHandoff? raidStartHandoff=null,NativeTownDirectory? townDirectory=null,NativeRoleFriends? roleFriends=null,NativeNamedChat? raidChat=null)
    {
        this.config=config;
        this.configPath=configPath;
        var listen=IPAddress.Parse(config.ListenHost);
        bool loopback=IPAddress.IsLoopback(listen);
        bool ordinaryChannel=config.AuthenticatedChannel11 is not null;
        bool partyOnly=config.AuthenticatedChannel11?.PartyOnly==true;
        bool networkPilot=!loopback&&config.NativePilot is not null;
        bool networkNativeServices=networkPilot||ordinaryChannel;
        bool raidPilot=config.EnableAuthenticatedRaidPilot;
        bool raidRecruitment=config.EnableAuthenticatedRaidRecruitment;
        bool combat=config.AuthenticatedRaidCombat is not null;
        bool raidTrade=combat&&raidRecruitment&&config.BackendPort is 10067 or 10076&&config.EnableInvitations&&
            nativeTradeStore?.AllowsOrdinaryAccounts==true&&ReferenceEquals(nativeTradeStore,raidStartHandoff?.Owners)&&nativeItemCatalog is not null;
        if(combat)
        {
            AuthenticatedRaidCombatRuntime.Validate(config,listen);
            if(raidStartHandoff is null||loopbackRaidFixture)
                throw new ArgumentException("Configured raid combat requires its authenticated services");
        }
        if(raidStartHandoff is not null&&(!raidRecruitment||!combat&&(!loopbackRaidFixture||!loopback)||
            RaidClient100Definition.ForPort(config.BackendPort)!=raidStartHandoff.Raid))
            throw new ArgumentException("Raid start handoff needs the matching native raid listener");
        this.raidStartHandoff=raidStartHandoff;
        if(raidPilot&&raidRecruitment)throw new ArgumentException("Reserved and ordinary raid routes require separate listeners");
        if(raidPilot)pilotMids=ValidateRaidPilot(config,listen);
        if(raidRecruitment)
        {
            bool fixture=loopbackRaidFixture&&configPath is null;
            if(!combat){
                bool fiendwarParties=config.BackendPort==10045&&config.EnableParties;
                ValidateRaidRoute(config,listen,AuthenticatedChannel11Network.RaidPort(config.BackendPort),fixture||listen.Equals(IPAddress.Loopback),
                    allowRelay:fiendwarParties||fixture&&raidStartHandoff is not null,allowParties:fiendwarParties);
                if(fiendwarParties)ValidateRaidPartyTransport(config,listen,AuthenticatedChannel11Network.FiendwarPartyTransport);
            }
            if(!raidTrade&&(nativeTradeStore is not null||nativeItemCatalog is not null)||auction is not null||reservedGoldTradeCommit is not null)
                throw new ArgumentException("Raid trade requires the authenticated combat inventory owner and its item catalog");
            raidRecruitmentConnections=new();
        }
        if(config.NativePilot is not null)
        {
            var pilot=NativePilotRuntime.Validate(config);
            if(nativeTradeStore is null||nativeItemCatalog is null||auction is null||reservedGoldTradeCommit is not null)
                throw new ArgumentException("The native pilot must be started with its authenticated services");
            pilotMids=pilot.AllowedMids.ToHashSet();
        }
        if(ordinaryChannel)
        {
            _=AuthenticatedChannel11Runtime.Validate(config);
            if(partyOnly)
            {
                if(nativeTradeStore is not null||nativeItemCatalog is not null||auction is not null||reservedGoldTradeCommit is not null)
                    throw new ArgumentException("Party-only channel 11 cannot attach trade or auction services");
            }
            else if(nativeTradeStore?.AllowsOrdinaryAccounts!=true||nativeItemCatalog is null||config.BackendPort==10011&&auction is null||reservedGoldTradeCommit is not null)
                throw new ArgumentException("Authenticated channel 11 requires its configured native services");
        }
        if(networkNativeServices||combat)pilotUdpOwners=new();
        if(config.EnablePeerInspection&&(!config.EnableTownMirror||!config.GuardPeerProfile||config.EnableRaidLobbyDiagnostics))
            throw new ArgumentException("Peer inspection requires the guarded channel-11 town mirror");
        if(nativeTradeStore is not null&&(!IPAddress.TryParse(config.BackendHost,out var nativeAddress)||!IPAddress.IsLoopback(nativeAddress)))
            throw new ArgumentException("Native trade owner binding requires the local original backend");
        this.nativeTradeStore=nativeTradeStore;
        if(nativeItemCatalog is not null&&nativeTradeStore is null)throw new ArgumentException("Native item quotes require a native transaction store");
        if(nativeTradeStore?.AllowsOrdinaryAccounts==true&&(config.LauncherAuthentication is null||nativeItemCatalog is null))
            throw new ArgumentException("Ordinary trade requires authenticated launcher connections and the native item catalog");
        if(nativeTradeStore is not null&&reservedGoldTradeCommit is null)reservedGoldTradeCommit=nativeTradeStore.Commit;
        if(auction is not null&&((!loopback&&!networkNativeServices)||config.LauncherAuthentication is null||!config.EnableSharedDungeonDiagnostics||
            nativeTradeStore?.AllowsOrdinaryAccounts!=true||!ReferenceEquals(auction.Owners,nativeTradeStore)||!ReferenceEquals(auction.Catalog,nativeItemCatalog)||
            auction.SweepInterval<=TimeSpan.Zero||auction.SweepInterval>TimeSpan.FromHours(1)))
            throw new ArgumentException("Auction requires an authenticated isolated native inventory adapter");
        this.auction=auction;
        if(allowAuthenticatedSharedDungeon&&((!loopback&&!networkNativeServices)||!config.EnableSharedDungeonDiagnostics||config.LauncherAuthentication is null))
            throw new ArgumentException("Ordinary shared dungeon trials require an authenticated isolated channel");
        this.allowAuthenticatedSharedDungeon=allowAuthenticatedSharedDungeon;
        if(config.LauncherAuthentication is not null&&
            (!IPAddress.TryParse(config.BackendHost,out var target)||!IPAddress.IsLoopback(target)))
            throw new ArgumentException("Authenticated game channels require a local native backend");
        if(beforeNativeTestFrame is not null && (!IPAddress.IsLoopback(listen)||!config.EnableSharedDungeonDiagnostics))
            throw new ArgumentException("Native timing tests require isolated loopback diagnostics");
        this.beforeNativeTestFrame=beforeNativeTestFrame;
        if(reservedGoldTradeCommit is not null&&!raidTrade&&((!loopback&&!networkNativeServices)||!config.EnableSharedDungeonDiagnostics||!config.EnableInvitations))
            throw new ArgumentException("Reserved trade commits require explicit isolated diagnostics");
        if(config.EnableSharedDungeonDiagnostics&&(!config.EnableNativeCarrier||!config.EnableTownMirror||!config.EnableParties||!config.EnablePartyTransport||!loopback&&!networkNativeServices&&config.ListenPort!=27121))throw new ArgumentException("Shared diagnostics require native carrier, party transport and a configured endpoint");
        if(!loopback&&!raidPilot&&!raidRecruitment&&(!config.EnablePartyTransport||!config.EnableParties||!config.EnableTownMirror||listen.AddressFamily!=AddressFamily.InterNetwork||listen.Equals(IPAddress.Any)))throw new ArgumentException("A concrete IPv4 party listener requires explicit transport configuration");
        if(config.EnableRaidLobbyDiagnostics&&(!loopback&&!raidPilot&&!raidRecruitment||RaidClient100Definition.ForPort(config.BackendPort) is null||!config.EnableTownMirror||!config.EnableNativeCarrier||config.EnableSharedDungeonDiagnostics))
            throw new ArgumentException("Raid lobby diagnostics require an isolated or authenticated raid native carrier");
        if(config.BackendPort!=10011&&!config.EnableRaidLobbyDiagnostics&&!ordinaryChannel)throw new ArgumentException("The backend has no authenticated multiplayer route");
        int? expectedRoute=ordinaryChannel||raidRecruitment?AuthenticatedChannel11Network.TcpPort:networkPilot||raidPilot?NativePilotNetwork.TcpPort:null;
        launcherAuthentication=config.LauncherAuthentication is {} auth?LauncherGameAuthentication.Open(auth,expectedRoute,raidRecruitment):null;
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(config.LogPath))!);
        log=new StreamWriter(new FileStream(config.LogPath,FileMode.Append,FileAccess.Write,FileShare.Read)){AutoFlush=true};
        var probeObservations=new UdpProbeObservations();
        if(config.EnablePartyTransport)transport=new PartyTransport(config.RelayBindHost,config.RelayAdvertisedHost,config.RelayPortBase,config.RelayPortCount,Record,probeObservations);
        if(config.EnableUdpProbe){
            if(!config.EnablePartyTransport)throw new ArgumentException("UDP probes require party transport");
            udpProbe=new PartyUdpProbe(config.RelayBindHost,config.ProbeFirstPort,config.ProbeSecondPort,Record,probeObservations,
                pilotUdpOwners is null?null:address=>pilotUdpOwners.Any(owner=>owner.Value.Equals(address)));
        }
        if(config.EnableTownMirror){
            var areas=config.UsePvfPublicScenes?TownSceneCatalog.PublicAreas:config.PublicAreas;
            if(areas is null||areas.Length==0||areas.Contains("38/1"))throw new ArgumentException("Explicit public street allowlist required");
            mirror=new TownMirror(areas,Record,config.EnablePeerState,config.EnablePeerBinding,config.EnablePeerMenu,config.GuardPeerProfile,config.EnableInvitations,config.EnableParties,transport,config.EnableSharedDungeonDiagnostics,reservedGoldTradeCommit,
                nativeItemCatalog is null?null:(a,b,token)=>nativeTradeStore!.OpenItems(a,b,nativeItemCatalog,token),config.EnableRaidLobbyDiagnostics,config.EnablePeerInspection,auction,
                partyOnly||raidRecruitment,ordinaryRaidRecruitment:raidRecruitment,raidStartHandoff:raidStartHandoff,townDirectory:townDirectory,roleFriends:roleFriends,raidChat:raidChat);
        }
    }

    internal static HashSet<uint> ValidateRaidPilot(ShadowConfig config,IPAddress listen)
    {
        ValidateRaidRoute(config,listen,NativePilotNetwork.RaidPort(config.BackendPort));
        return [1906110601,1906110602,1906110603,1906110604];
    }

    internal static void ValidateRaidRoute(ShadowConfig config,IPAddress listen,int? expectedPort,bool loopbackFixture=false,bool allowRelay=false,bool allowParties=false)
    {
        var raid=RaidClient100Definition.ForPort(config.BackendPort);
        if(raid is null||config.LauncherAuthentication is null||config.NativePilot is not null||config.AuthenticatedChannel11 is not null||config.BackendHost!="127.0.0.2"||
           config.ListenPort!=expectedPort||!(loopbackFixture?listen.Equals(IPAddress.Loopback):NativePilotRuntime.IsAssignedListener(listen))||
           !config.EnableRaidLobbyDiagnostics||!config.EnableTownMirror||!config.EnableNativeCarrier||config.UsePvfPublicScenes||
           (config.EnableInvitations||config.EnableParties)&&(!allowParties||!config.EnableInvitations||!config.EnableParties||!config.EnablePartyTransport||!config.EnableUdpProbe)||
           (config.EnablePartyTransport||config.EnableUdpProbe)&&(!allowRelay||loopbackFixture&&
              (config.RelayBindHost!="127.0.0.1"||config.RelayAdvertisedHost!="127.0.0.1"))||
           config.EnableSharedDungeonDiagnostics||config.EnablePeerInspection)
            throw new ArgumentException("Raid recruitment requires the dedicated TLS listener and its original local raid backend");
        string[] areas=raid.StagingArea is {} staging?[$"{raid.Town}/{raid.Area}",$"{raid.Town}/{staging}"]:[$"{raid.Town}/{raid.Area}"];
        if(config.PublicAreas is null||!config.PublicAreas.SequenceEqual(areas))
            throw new ArgumentException("Raid public areas must match its native recruitment town");
    }

    internal static void ValidateRaidPartyTransport(ShadowConfig config,IPAddress listen,AuthenticatedChannel11Network.RaidTransport ports)
    {
        if(!config.EnablePartyTransport||!config.EnableUdpProbe||
           !IPAddress.TryParse(config.RelayBindHost,out var bind)||!listen.Equals(bind)||
           !IPAddress.TryParse(config.RelayAdvertisedHost,out var advertised)||
           !(IPAddress.IsLoopback(listen)?advertised.Equals(listen):NativePilotRuntime.IsRoutableUnicast(advertised))||
           config.RelayPortBase!=ports.RelayBase||config.RelayPortCount!=AuthenticatedChannel11Network.RelayPortCount||
           config.ProbeFirstPort!=ports.ProbeFirst||config.ProbeSecondPort!=ports.ProbeSecond)
            throw new ArgumentException("The authenticated raid requires its dedicated party transport");
    }

    private void Record(object value)
    {
        // A full disk or an unavailable diagnostic log must not interrupt a
        // player's otherwise valid connection.
        try{lock(logLock)log.WriteLine(JsonSerializer.Serialize(value));}
        catch(IOException){}
        catch(ObjectDisposedException){}
    }

    internal Task<NativeAssetHandoff> BeginReservedAssetHandoff(MirrorPeer peer,Func<CancellationToken,Task> released)=>
        (mirror??throw new InvalidOperationException("Town mirror is unavailable")).BeginReservedAssetHandoff(peer,released);

    public async Task Run(CancellationToken token,Action? ready=null,bool ownsAuctionWorker=true,string? raidAdminDirectory=null)
    {
        var listener=new TcpListener(IPAddress.Parse(config.ListenHost),config.ListenPort);
        using var reloadStop=CancellationTokenSource.CreateLinkedTokenSource(token);
        var reload=Reload(reloadStop.Token);
        var expiry=Task.CompletedTask;
        var raidExpiry=Task.CompletedTask;
        var raidAdmin=OperatingSystem.IsWindows()&&raidAdminDirectory is not null&&
            raidStartHandoff?.Raid.Channel is 67 or 76&&mirror is not null
            ?RaidRoomAdmin.Run(raidAdminDirectory,mirror.ControlRaidRoom,reloadStop.Token):Task.CompletedTask;
        try{
            listener.Start();
            if(auction is not null&&ownsAuctionWorker)
            {
                await auction.Escrow.Initialize(token);
                expiry=auction.Sweep(Record,reloadStop.Token);
            }
            if(raidStartHandoff?.Bidding is {} bidding)
            {
                await bidding.Escrow.Initialize(token);
                raidExpiry=bidding.Escrow.Sweep(Record,reloadStop.Token);
            }
            Record(new{kind="ready",utc=DateTimeOffset.UtcNow,config.ListenHost,config.ListenPort,config.BackendHost,config.BackendPort,mode=mirror is null?"observe-only":"town-presence-and-area-chat",config.PublicAreas});
            ready?.Invoke();
            while(!token.IsCancellationRequested){
                var client=await listener.AcceptTcpClientAsync(token);
                if(!await capacity.WaitAsync(0,token)){client.Dispose();continue;}
                var id=Guid.NewGuid();var task=Handle(id,client,token);sessions[id]=task;
                _=task.ContinueWith(t=>{sessions.TryRemove(id,out _);capacity.Release();},TaskScheduler.Default);
            }
        }catch(OperationCanceledException)when(token.IsCancellationRequested){}
        finally{listener.Stop();reloadStop.Cancel();await Task.WhenAll(reload,expiry,raidExpiry,raidAdmin);await Task.WhenAll(sessions.Values);}
    }

    private async Task Reload(CancellationToken token)
    {
        if(configPath is null||mirror is null)return;
        using var timer=new PeriodicTimer(TimeSpan.FromSeconds(2));DateTime stamp=File.GetLastWriteTimeUtc(configPath);
        try{while(await timer.WaitForNextTickAsync(token)){
            DateTime changed=File.GetLastWriteTimeUtc(configPath);if(changed==stamp)continue;
            try{
                var next=JsonSerializer.Deserialize<ShadowConfig>(await File.ReadAllTextAsync(configPath,token),new JsonSerializerOptions(JsonSerializerDefaults.Web))??throw new InvalidDataException("Missing config");
                if(next.EnableRaidLobbyDiagnostics!=config.EnableRaidLobbyDiagnostics||next.EnableAuthenticatedRaidPilot!=config.EnableAuthenticatedRaidPilot||
                    next.EnableAuthenticatedRaidRecruitment!=config.EnableAuthenticatedRaidRecruitment||next.AuthenticatedRaidCombat!=config.AuthenticatedRaidCombat)
                    throw new InvalidDataException("Raid ownership cannot be reloaded");
                if(next.EnablePeerInspection!=config.EnablePeerInspection)throw new InvalidDataException("Peer inspection cannot be reloaded");
                if(next.LauncherAuthentication!=config.LauncherAuthentication||next.NativePilot is not null||next.AuthenticatedChannel11 is not null)throw new InvalidDataException("Launcher authentication or native services cannot be reloaded");
                if(next.ListenHost!=config.ListenHost||next.ListenPort!=config.ListenPort||next.BackendHost!=config.BackendHost||next.BackendPort!=config.BackendPort||next.LogPath!=config.LogPath||next.EnableTownMirror!=config.EnableTownMirror||next.GuardPeerProfile!=config.GuardPeerProfile||next.EnableInvitations!=config.EnableInvitations||next.EnableParties!=config.EnableParties||next.EnablePartyTransport!=config.EnablePartyTransport||next.RelayBindHost!=config.RelayBindHost||next.RelayAdvertisedHost!=config.RelayAdvertisedHost||next.RelayPortBase!=config.RelayPortBase||next.RelayPortCount!=config.RelayPortCount||next.EnableUdpProbe!=config.EnableUdpProbe||next.ProbeFirstPort!=config.ProbeFirstPort||next.ProbeSecondPort!=config.ProbeSecondPort||next.UsePvfPublicScenes!=config.UsePvfPublicScenes||next.EnableNativeCarrier!=config.EnableNativeCarrier||next.EnableSharedDungeonDiagnostics!=config.EnableSharedDungeonDiagnostics||!(next.PublicAreas??[]).SequenceEqual(config.PublicAreas??[]))throw new InvalidDataException("Only peer projection flags can be reloaded");
                await mirror.Configure(next.EnablePeerState,next.EnablePeerBinding,next.EnablePeerMenu);stamp=changed;
            }catch(Exception e)when(e is IOException or System.Text.Json.JsonException or InvalidDataException){Record(new{kind="config-reload-rejected",error=e.GetType().Name});}
        }}catch(OperationCanceledException)when(token.IsCancellationRequested){}
    }

    private async Task Handle(Guid id,TcpClient client,CancellationToken stopping)
    {
        using var ownedClient=client;
        using var backend=new TcpClient();
        using var lifetime=CancellationTokenSource.CreateLinkedTokenSource(stopping);
        NativeWire? wire=null;
        NativeBackendSender? carrier=null;
        MirrorPeer? peer=null;
        byte[]? udpRegistrationKey=null;
        RaidConnectionReservation? raidReservation=null;
        uint? launcherMid=null;
        string connectionStage="launcher-session";
        using var clientWrite=new SemaphoreSlim(1);
        using var backendWrite=new SemaphoreSlim(1);
        try{
            client.NoDelay=backend.NoDelay=true;
            using var secureClient=launcherAuthentication is null?null:new SslStream(client.GetStream(),leaveInnerStreamOpen:true);
            using var binding=secureClient is null?null:await launcherAuthentication!.Accept(secureClient,lifetime.Token);
            launcherMid=binding?.Mid;
            if(pilotMids is not null&&(binding is null||!pilotMids.Contains(binding.Mid)))
            {
                Record(new{kind="native-pilot-account-denied",id});
                throw new AuthenticationException("Launcher account is outside the native pilot");
            }
            if(raidRecruitmentConnections is not null)
            {
                if(binding is null)throw new AuthenticationException("Raid connection requires a launcher session");
                var next=new RaidConnectionReservation(binding.Mid);
                var previous=raidRecruitmentConnections.GetOrAdd(binding.Mid,next);
                if(previous!=next)
                {
                    if(!previous.Closing)throw new AuthenticationException("This account has an active raid connection");
                    await previous.Released.Task.WaitAsync(TimeSpan.FromSeconds(8),lifetime.Token);
                    if(!raidRecruitmentConnections.TryAdd(binding.Mid,next))
                        throw new AuthenticationException("This account has an active raid connection");
                }
                raidReservation=next;
            }
            Stream clientStream=secureClient is null?client.GetStream():secureClient;
            if(binding is not null)lifetime.CancelAfter(TimeSpan.FromSeconds(20));
            connectionStage="native-hello";
            await backend.ConnectAsync(config.BackendHost,config.BackendPort,lifetime.Token);
            var backendStream=backend.GetStream();
            var hello=await NativeWire.ReadFrame(backendStream,lifetime.Token);
            if(pilotUdpOwners is not null&&client.Client.RemoteEndPoint is IPEndPoint accepted)pilotUdpOwners.TryAdd(id,accepted.Address);
            if(config.EnableUdpProbe){
                if(transport is not null&&binding is not null&&secureClient!.NegotiatedApplicationProtocol==Dnf100.ClientNetwork.LauncherChannelTls.RelayRegistrationProtocol)
                    udpRegistrationKey=System.Security.Cryptography.RandomNumberGenerator.GetBytes(PartyUdpRegistration.KeySize);
                hello=ChannelUdpHello.Enrich(hello,config.RelayAdvertisedHost,config.ProbeFirstPort,config.ProbeSecondPort,udpRegistrationKey);
                Record(new{kind="channel-udp-initialization",id,address=config.RelayAdvertisedHost,firstPort=config.ProbeFirstPort,secondPort=config.ProbeSecondPort,relayRegistration=udpRegistrationKey is not null});
            }
            await clientStream.WriteAsync(hello,lifetime.Token);
            try{
                var material=NativeWire.ReadHelloMaterial(hello);
                try{wire=new NativeWire(material);}finally{System.Security.Cryptography.CryptographicOperations.ZeroMemory(material);}
            }catch(Exception e){Record(new{kind="codec-unavailable",id,error=e.GetType().Name});}
            if(binding is not null&&wire is null)throw new InvalidDataException("Authenticated login requires a verified native codec");
            if(config.EnableNativeCarrier){if(wire is null)throw new InvalidDataException("Native carrier requires a verified codec");carrier=new NativeBackendSender(wire,backendStream,backendWrite);}
            if(mirror is not null&&wire is not null){
                var codec=wire;
                async Task SendBatch(byte classification,IReadOnlyList<(ushort Opcode,byte[] Body)> batch){
                    using var sendTimeout=CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);sendTimeout.CancelAfter(TimeSpan.FromSeconds(3));
                    var frames=new List<byte[]>(batch.Count);lock(codec)foreach(var item in batch)frames.Add(codec.Encode(classification,item.Opcode,item.Body));
                    await clientWrite.WaitAsync(sendTimeout.Token);
                    try{foreach(var frame in frames)await clientStream.WriteAsync(frame,sendTimeout.Token);}
                    catch{lifetime.Cancel();throw;}
                    finally{clientWrite.Release();}
                }
                peer=new MirrorPeer(id,batch=>SendBatch(0,batch)){Reply=(opcode,body)=>SendBatch(1,[(opcode,body)]),Disconnect=lifetime.Cancel,
                    RemoteAddress=(client.Client.RemoteEndPoint as IPEndPoint)?.Address,UdpRegistrationKey=udpRegistrationKey,
                    NativeCommand=carrier is null?null:async (opcode,body)=>{using var deadline=CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);deadline.CancelAfter(TimeSpan.FromSeconds(3));try{await carrier.Command(opcode,body,deadline.Token);}catch{lifetime.Cancel();throw;}}};
                if(config.EnableRaidLobbyDiagnostics)
                {
                    peer.RaidChannel=RaidClient100Channel.Read(hello);
                    peer.RaidClock=NativeChannelClock.Read(hello);
                    if(peer.RaidChannel.Group!=1||peer.RaidChannel.Channel!=RaidClient100Definition.ForPort(config.BackendPort)!.Channel)
                        throw new InvalidDataException("Raid backend does not match its native channel identity");
                }
                else if(config.AuthenticatedChannel11 is not null&&config.BackendPort!=10011)
                    peer.OrdinaryChannel=RaidClient100Channel.Read(hello);
                if(config.EnableSharedDungeonDiagnostics)peer.ObserveNative=(kind,opcode,body)=>mirror.Server(peer,kind,opcode,body);
                await mirror.Add(peer);
            }
            connectionStage="game-traffic";
            Record(new{kind="connected",id,mid=launcherMid,utc=DateTimeOffset.UtcNow,helloBytes=hello.Length});
            var c2s=Pump(id,"c2s",clientStream,backendStream,backend.Client,wire,lifetime,backendWrite,peer,carrier,binding);
            var s2c=Pump(id,"s2c",backendStream,clientStream,client.Client,wire,lifetime,clientWrite,peer,loginBinding:binding);
            using var raidWatchStop=raidReservation is not null?CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token):null;
            var raidWatch=raidWatchStop is null?Task.CompletedTask:WatchRaidSession(id,binding!,lifetime,raidWatchStop.Token);
            try{await Task.WhenAll(c2s,s2c);}
            finally{if(raidWatchStop is not null)await raidWatchStop.CancelAsync();await raidWatch;}
        }catch(Exception e){Record(new{kind="connection-ended",id,mid=launcherMid,stage=connectionStage,error=e.GetType().Name,utc=DateTimeOffset.UtcNow});lifetime.Cancel();}
        finally
        {
            if(raidReservation is not null)raidReservation.Closing=true;
            pilotUdpOwners?.TryRemove(id,out _);
            if(!ReferenceEquals(nativeTradeStore,raidStartHandoff?.Owners))nativeTradeStore?.Forget(id);
            raidStartHandoff?.Owners.Forget(id);
            try{if(peer is not null)await mirror!.Remove(peer);}
            finally
            {
                if(raidReservation is {} reservation)
                {
                    backend.Dispose();
                    raidRecruitmentConnections!.TryRemove(new KeyValuePair<uint,RaidConnectionReservation>(reservation.Mid,reservation));
                    reservation.Released.TrySetResult();
                }
                if(udpRegistrationKey is not null)System.Security.Cryptography.CryptographicOperations.ZeroMemory(udpRegistrationKey);
                wire?.Dispose();Record(new{kind="closed",id,utc=DateTimeOffset.UtcNow});
            }
        }
    }

    private async Task WatchRaidSession(Guid id,LauncherLoginBinding binding,CancellationTokenSource connection,CancellationToken token)
    {
        using var timer=new PeriodicTimer(TimeSpan.FromSeconds(10));
        try
        {
            while(await timer.WaitForNextTickAsync(token))
                if(binding.Established&&!await binding.CheckCurrent(token))
                {
                    Record(new{kind="raid-session-check-ended",id,mid=binding.Mid,utc=DateTimeOffset.UtcNow});
                    await connection.CancelAsync();
                    return;
                }
        }
        catch(OperationCanceledException)when(token.IsCancellationRequested){}
    }

    private static bool IsRaidSessionOperation(ushort opcode,byte[] body)=>opcode is 4 or 650 or 656 or 657 or 658 or 659 or 660 or 661 or 662 or 814 or 825 or 1353||
        opcode is 10 or 11&&body.Length>=3&&body[2]==10;

    private async Task Pump(Guid id,string direction,Stream input,Stream output,Socket destination,NativeWire? wire,CancellationTokenSource lifetime,SemaphoreSlim outputGate,MirrorPeer? peer,NativeBackendSender? carrier=null,LauncherLoginBinding? loginBinding=null)
    {
        var firstKinds=new HashSet<(byte,ushort)>();
        var prefix=new byte[7];var scratch=new byte[65536];
        ushort? lastOpcode=null;
        try{
            while(true){
                int first=await input.ReadAsync(prefix.AsMemory(0,1),lifetime.Token);
                if(first==0){
                    if(config.EnableRaidLobbyDiagnostics)Record(new{kind="pump-end",id,direction,kindOfEnd="eof",lastOpcode,utc=DateTimeOffset.UtcNow});
                    if(output is SslStream secure)
                    {
                        await outputGate.WaitAsync(lifetime.Token);
                        try{await secure.ShutdownAsync().WaitAsync(lifetime.Token);}
                        finally{outputGate.Release();}
                    }
                    try{destination.Shutdown(SocketShutdown.Send);}catch(SocketException){}return;
                }
                await input.ReadExactlyAsync(prefix.AsMemory(1,6),lifetime.Token);
                uint length=BinaryPrimitives.ReadUInt32LittleEndian(prefix.AsSpan(3));
                if(length<7)throw new InvalidDataException("Invalid game frame prefix");
                ushort opcode=BinaryPrimitives.ReadUInt16LittleEndian(prefix.AsSpan(1));
                lastOpcode=opcode;
                byte packetClass=prefix[0];
                if(direction=="c2s")loginBinding?.CheckClientHeader(packetClass,opcode,length);
                bool bindingFrame=loginBinding is not null&&packetClass==1&&
                    (opcode==1||direction=="c2s"&&opcode==1554);
                if(bindingFrame&&length>4096)throw new AuthenticationException("Native login frame exceeds its envelope");
                // Large valid frames stream directly instead of allocating their
                // advertised length or narrowing the native transport's limit.
                if(length>262144&&!(direction=="c2s"&&carrier is not null||config.EnableSharedDungeonDiagnostics)){
                    await outputGate.WaitAsync(lifetime.Token);
                    try{await output.WriteAsync(prefix,lifetime.Token);uint left=length-7;
                        while(left>0){int n=(int)Math.Min(left,(uint)scratch.Length);await input.ReadExactlyAsync(scratch.AsMemory(0,n),lifetime.Token);await output.WriteAsync(scratch.AsMemory(0,n),lifetime.Token);left-=(uint)n;}
                    }finally{outputGate.Release();}
                    continue;
                }
                if((carrier is not null&&direction=="c2s"||config.EnableSharedDungeonDiagnostics)&&length>16*1024*1024)throw new InvalidDataException("Native command exceeds the verified carrier envelope");
                var packet=new byte[checked((int)length)];prefix.CopyTo(packet,0);
                await input.ReadExactlyAsync(packet.AsMemory(7),lifetime.Token);
                if(direction=="c2s")carrier?.CheckClientSequence(packet);
                byte[] forwarded=packet;ushort? replacementOpcode=null;
                async Task Forward(){
                    if(direction=="c2s"&&carrier is not null){
                        await carrier.Client(forwarded,lifetime.Token,opcode==35&&peer is not null?()=>mirror!.FreezeTownPosition(peer):null);
                        return;
                    }
                    await outputGate.WaitAsync(lifetime.Token);try{await output.WriteAsync(forwarded,lifetime.Token);}finally{outputGate.Release();}
                }
                bool suppressNative=false;
                byte[]? decodedNativeBody=null;
                bool fresh=firstKinds.Add((packetClass,opcode));
                bool inspectionUpdate=config.EnablePeerInspection&&direction=="s2c"&&
                    (packetClass==0&&opcode is 13 or 14 or 102 or 105 or 106||packetClass==1&&opcode==19);
                bool observeBeforeForward=(inspectionUpdate||bindingFrame)&&!config.EnableSharedDungeonDiagnostics;
                if(direction=="s2c"&&!config.EnableSharedDungeonDiagnostics&&!config.EnableRaidLobbyDiagnostics&&!observeBeforeForward)await Forward();
                bool watched=config.EnableSharedDungeonDiagnostics||config.EnableRaidLobbyDiagnostics||inspectionUpdate||bindingFrame||
                    (direction=="c2s"?Commands.Contains(opcode)||config.EnablePeerInspection&&opcode==18:Notifications.Contains(opcode));
                if(!fresh&&!watched){if(direction=="c2s")await Forward();continue;}
                string decoded="not-requested";int? bodyBytes=null;object? location=null;
                int headerBytes=direction=="c2s"?13:16;
                if(bindingFrame&&packet.Length<headerBytes)throw new AuthenticationException("Incomplete native login frame");
                if(wire is not null&&watched&&packet.Length>=headerBytes){
                    try{
                        byte[] body;lock(wire)body=wire.Decode(opcode,packet.AsSpan(headerBytes));
                        decoded="decoded-padding-retained";bodyBytes=body.Length;
                        if(direction=="c2s"&&NativeWire.RequestChecksum(BinaryPrimitives.ReadUInt16LittleEndian(packet.AsSpan(11)),body)!=BinaryPrimitives.ReadUInt32LittleEndian(packet.AsSpan(7)))
                            decoded="checksum-mismatch";
                        if(bindingFrame)
                        {
                            if(decoded=="checksum-mismatch")throw new AuthenticationException("Native login checksum differs");
                            if(direction=="c2s")loginBinding!.CheckClientIdentity(opcode,body);
                            else
                            {
                                loginBinding!.CheckNativeLogin(body);
                                if(loginBinding.Established)
                                {
                                    lifetime.CancelAfter(Timeout.InfiniteTimeSpan);
                                    if(allowAuthenticatedSharedDungeon&&peer is not null)peer.SharedDungeonLogin=loginBinding;
                                    if(config.EnableAuthenticatedRaidRecruitment&&peer is not null)peer.RaidRecruitmentLogin=loginBinding;
                                    if(raidStartHandoff is not null&&peer is not null&&opcode==1){
                                        await raidStartHandoff.Owners.Authenticate(id,loginBinding.Mid,lifetime.Token,loginBinding);
                                        peer.AuthenticatedTrade=ReferenceEquals(nativeTradeStore,raidStartHandoff.Owners);
                                    }
                                }
                            }
                        }
                        if(peer is not null&&decoded!="checksum-mismatch"){
                            if(direction=="c2s"&&packetClass==1)
                            {
                                if(config.EnableAuthenticatedRaidRecruitment&&(IsRaidSessionOperation(opcode,body)||
                                   raidStartHandoff is not null&&opcode is 15 or 16 or 36 or 37 or 42)&&
                                   !await loginBinding!.CheckCurrent(lifetime.Token))
                                    throw new AuthenticationException("Raid recruitment session expired or was revoked");
                                ushort sequence=BinaryPrimitives.ReadUInt16LittleEndian(packet.AsSpan(11));
                                if(await mirror!.Request(peer,opcode,body)){lock(wire)forwarded=wire.EncodeRequest(0,sequence,[]);replacementOpcode=0;}
                                else if(opcode==324&&peer.Actor!=0&&peer.SharedDungeonLogin is {Established:true}&&
                                    peer.RaidChannel is null&&peer.Profile is {} profile&&NormalizeLocalMailRecipient(body,profile[3]))
                                {
                                    lock(wire)forwarded=wire.EncodeRequest(opcode,sequence,body);
                                    Record(new{kind="native-local-mail-recipient",id,actor=peer.Actor,channel=profile[4]});
                                }
                            }
                            else if(direction=="s2c"){
                                if(config.EnableSharedDungeonDiagnostics){
                                    // Capture the native owner before the successful login reaches the client.
                                    if(nativeTradeStore is not null&&packetClass==1&&opcode==1&&body.Length>=13&&body[0]==1)
                                    {
                                        try
                                        {
                                            await nativeTradeStore.Authenticate(id,BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(5)),lifetime.Token,loginBinding);
                                            peer.AuthenticatedTrade=nativeTradeStore.AllowsOrdinaryAccounts&&loginBinding?.Established==true;
                                        }
                                        catch(Exception e)when(config.AuthenticatedChannel11 is not null&&!lifetime.IsCancellationRequested&&
                                            e is IOException or InvalidDataException or OperationCanceledException)
                                        {
                                            nativeTradeStore.Forget(id);
                                            Record(new{kind="trade-owner-unavailable",id,mid=loginBinding?.Mid,error=e.GetType().Name,utc=DateTimeOffset.UtcNow});
                                        }
                                    }
                                    if(beforeNativeTestFrame is not null)await beforeNativeTestFrame(peer,packetClass,opcode,lifetime.Token);
                                    suppressNative=await mirror!.MergePartyVitals(peer,packetClass,opcode,body)||
                                        mirror.FilterNative(peer,packetClass,opcode,body);decodedNativeBody=body;
                                }
                                else if(raidStartHandoff is not null&&mirror!.FilterNative(peer,packetClass,opcode,body))suppressNative=true;
                                else if(config.EnableRaidLobbyDiagnostics&&packetClass==0&&opcode==24)decodedNativeBody=body;
                                else await mirror!.Server(peer,packetClass,opcode,body);
                            }
                        }
                        if(direction=="s2c"&&packetClass==0&&opcode==23&&body.Length>=13)
                            location=new{actor=BinaryPrimitives.ReadUInt16LittleEndian(body),town=BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(2)),area=body[6],x=BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan(7)),y=BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan(9))};
                        if(direction=="s2c"&&packetClass==0&&opcode==24&&body.Length>=16&&BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan(5))==1)
                            location=new{actor=BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan(7)),town=BinaryPrimitives.ReadUInt32LittleEndian(body),area=body[4],x=BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan(9)),y=BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan(11))};
                    }catch(Exception e){decoded=e.GetBaseException().GetType().Name;if(bindingFrame||config.EnableSharedDungeonDiagnostics||config.EnableRaidLobbyDiagnostics)throw;}
                }
                // Text, login bodies, passwords and key material are never logged.
                Record(new{kind="packet",id,direction,packetClass,opcode,bytes=length,decoded,bodyBytes,location,replacementOpcode,utc=DateTimeOffset.UtcNow});
                // Withdraw the previous actor before SELECT_CHARACTER reaches
                // the backend, so a fast response cannot be cleared afterwards.
                if(direction=="c2s")await Forward();
                else if(config.EnableRaidLobbyDiagnostics||observeBeforeForward){
                    if(!suppressNative){
                        await Forward();
                        // The native room roster resets the scene. Publish remote actors
                        // and recruitment records only after the client receives it.
                        if(peer is not null&&decodedNativeBody is not null)await mirror!.Server(peer,packetClass,opcode,decodedNativeBody);
                    }
                }
                else if(config.EnableSharedDungeonDiagnostics&&!suppressNative){if(peer is not null)await peer.NativeDrain.WaitAsync(lifetime.Token);await Forward();if(peer is not null&&decodedNativeBody is not null)await mirror!.Server(peer,packetClass,opcode,decodedNativeBody);}
            }
        }catch(Exception error){
            if(config.EnableRaidLobbyDiagnostics&&!lifetime.IsCancellationRequested)
                Record(new{kind="pump-end",id,direction,kindOfEnd="fault",lastOpcode,
                    error=error.GetBaseException().GetType().Name,utc=DateTimeOffset.UtcNow});
            lifetime.Cancel();throw;
        }
    }

    private static bool NormalizeLocalMailRecipient(byte[] body,byte serverGroup)
    {
        // The original client writes the selected server group after the name.
        // The local native recipient lookup uses zero for this server.
        if(body.Length<6||serverGroup==0)return false;
        uint nameLength=BinaryPrimitives.ReadUInt32LittleEndian(body);
        if(nameLength is <1 or >19||body.Length<5+nameLength)return false;
        int selector=4+(int)nameLength;
        if(body[selector]!=serverGroup||body.AsSpan(4,(int)nameLength).Contains((byte)0)||
           body.Length-selector>16||body.AsSpan(selector+1).IndexOfAnyExcept((byte)0)>=0)return false;
        body[selector]=0;
        return true;
    }

    public void Dispose(){if(Interlocked.Exchange(ref disposed,1)==0){udpProbe?.Dispose();transport?.Dispose();launcherAuthentication?.Dispose();log.Dispose();capacity.Dispose();}}
}
