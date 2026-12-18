using System.Text.Json;
using Dnf100.ClientNetwork;
using static Dnf100.ClientNetwork.AuthenticatedChannel11Network;

namespace Dnf100.Multiplayer;

internal static class OrdinaryChannelGroup
{
    private static readonly int[] raidPorts=[10045,10050,10067,10076];

    internal static ChannelRoute[] Routes()=>
        [new(10011,TcpPort,new(RelayPortBase,ProbeFirstPort,ProbeSecondPort)),
        ..raidPorts.Select(port=>new ChannelRoute(port,RaidPort(port)!.Value,CombatTransport(port)??FiendwarPartyTransport)),
        ..AdditionalChannels];

    internal static async Task Run(string directory,CancellationToken stopping)
    {
        string[] names=["Party","Fiendwar","Prey","Sirocco","Ozma"];
        int[] ports=[10011,..raidPorts];
        var paths=names.Select(n=>Path.Combine(directory,n+".json")).ToArray();
        var configs=paths.Select(path=>JsonSerializer.Deserialize<ShadowConfig>(File.ReadAllText(path),JsonSerializerOptions.Web)
            ??throw new InvalidDataException("Missing channel configuration: "+path)).ToArray();
        if(!configs.Select(c=>c.BackendPort).SequenceEqual(ports))throw new InvalidDataException("Unexpected native channels");
        var ordinary=AuthenticatedChannel11Runtime.Validate(configs[0]);
        if(ordinary.PartyOnly||configs.Any(c=>c.LauncherAuthentication!=configs[0].LauncherAuthentication||c.ListenHost!=configs[0].ListenHost))
            throw new InvalidDataException("The channels must share a launcher and the ordinary native store");
        foreach(var c in configs.Skip(2)){
            var combat=c.AuthenticatedRaidCombat??throw new InvalidDataException("Missing combat configuration");
            if(!Same(combat.PvfDirectory,ordinary.PvfDirectory!)||!Same(combat.HostStackConfigPath,ordinary.HostStackConfigPath!))
                throw new InvalidDataException("The channels must use the same PVF and native database");
        }
        for(int i=1;i<configs.Length;i++){
            var raid=configs[i];
            var transport=CombatTransport(raid.BackendPort)??FiendwarPartyTransport;
            configs[i]=raid with{
                EnableInvitations=true,EnableParties=true,EnablePartyTransport=true,EnableUdpProbe=true,
                RelayBindHost=raid.ListenHost,RelayAdvertisedHost=configs[0].RelayAdvertisedHost,
                RelayPortBase=transport.RelayBase,RelayPortCount=RelayPortCount,
                ProbeFirstPort=transport.ProbeFirst,ProbeSecondPort=transport.ProbeSecond
            };
        }
        configs=[..configs,..AdditionalChannels.Select(route=>AuthenticatedChannel11Runtime.ConfigureAdditional(configs[0],route,directory))];
        using var stop=CancellationTokenSource.CreateLinkedTokenSource(stopping);
        using var catalog=new NativeTradeItemCatalog(ordinary.PvfDirectory!);
        var database=new NativePostgres(ordinary.HostStackConfigPath!);
        var trade=new NativeGoldTradeStore(database.Execute,allowAuthenticatedOrdinaryAccounts:true);
        var market=new NativeTownAuction(new NativeAuctionEscrow(database.Execute,trade,catalog,pilotMarket:false),trade,database,catalog,
            (uint)ordinary.AuctionDeposit,ordinary.AuctionFeePercent,TimeSpan.FromMinutes(1));
        var townDirectory=new NativeTownDirectory();
        var roleFriends=new NativeRoleFriends(database,townDirectory);
        await roleFriends.Adventure.Initialize(stop.Token);
        var running=new List<Task>();
        var stopFile=Path.Combine(directory,"stop.request");
        async Task Watch(){
            while(!File.Exists(stopFile))await Task.Delay(500,stop.Token);
            await stop.CancelAsync();
        }
        var watcher=Watch();
        try{
            for(int i=0;i<configs.Length;i++){
                var c=configs[i];
                var ready=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                var task=i switch{
                    0=>RunOrdinary(c,ready.SetResult,stop.Token,ownsAuctionWorker:true),
                    1=>Recruit(c,paths[i],ready.SetResult,stop.Token),
                    <5=>AuthenticatedRaidCombatRuntime.Run(c,stop.Token,catalog,ready.SetResult,
                        Path.Combine(directory,"raid-test-admin",(c.BackendPort-10000).ToString()),townDirectory,roleFriends.NamedChat),
                    _=>RunOrdinary(c,ready.SetResult,stop.Token,ownsAuctionWorker:false)
                };
                running.Add(task);
                var completed=await Task.WhenAny(running.Append(ready.Task));
                await completed;
                if(completed!=ready.Task){stop.Token.ThrowIfCancellationRequested();throw new IOException("Channel exited during startup");}
            }
            Console.WriteLine(JsonSerializer.Serialize(new{ordinaryChannelsReady=configs.Select(c=>c.BackendPort),sharedPvf=catalog.PvfSha256}));
            await await Task.WhenAny(running);
            if(!stop.IsCancellationRequested)throw new IOException("A game channel exited unexpectedly");
        }finally{
            await stop.CancelAsync();
            try{await Task.WhenAll(running.Append(watcher));}catch(OperationCanceledException)when(stop.IsCancellationRequested){}
        }
        async Task RunOrdinary(ShadowConfig config,Action ready,CancellationToken token,bool ownsAuctionWorker)
        {
            using var gateway=new ShadowGateway(config,nativeTradeStore:trade,nativeItemCatalog:catalog,
                allowAuthenticatedSharedDungeon:true,auction:market,townDirectory:townDirectory,roleFriends:roleFriends);
            await gateway.Run(token,ready,ownsAuctionWorker);
        }
        static bool Same(string a,string b)=>Path.GetFullPath(a).Equals(Path.GetFullPath(b),StringComparison.OrdinalIgnoreCase);
        static async Task Recruit(ShadowConfig c,string path,Action ready,CancellationToken token){
            if(!c.EnableAuthenticatedRaidRecruitment||c.AuthenticatedRaidCombat is not null)throw new InvalidDataException("Missing recruitment configuration");
            using var gateway=new ShadowGateway(c,path);
            await gateway.Run(token,ready);
        }
    }
}
