using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using Dnf100.ClientNetwork;

namespace Dnf100.Multiplayer;

internal sealed record NativePilotConfig(string HostStackConfigPath,string PvfDirectory,uint[] AllowedMids,int AuctionDeposit,int AuctionFeePercent);
internal sealed record AuthenticatedChannel11Config(string? HostStackConfigPath=null,string? PvfDirectory=null,
    int AuctionDeposit=0,int AuctionFeePercent=0,bool PartyOnly=false);

internal static class NativePilotRuntime
{
    internal static NativePilotConfig Validate(ShadowConfig config)
    {
        var pilot=config.NativePilot??throw new ArgumentException("Native pilot configuration is missing");
        if(!IPAddress.TryParse(config.ListenHost,out var listen)||listen.AddressFamily!=AddressFamily.InterNetwork||
           config.ListenPort is <1 or >65535 or 10011||config.AuthenticatedChannel11 is not null||config.EnableAuthenticatedRaidRecruitment||
           config.LauncherAuthentication is null||config.BackendHost!="127.0.0.2"||config.BackendPort!=10011||
           !config.EnableNativeCarrier||!config.EnableTownMirror||!config.EnableParties||!config.EnableInvitations||
           !config.EnableSharedDungeonDiagnostics||!config.EnablePartyTransport||config.EnableRaidLobbyDiagnostics||
           pilot.AllowedMids is not {Length:>=1 and <=4}||pilot.AllowedMids.Contains(0u)||pilot.AllowedMids.Distinct().Count()!=pilot.AllowedMids.Length||
           pilot.AuctionDeposit<0||pilot.AuctionFeePercent is not (3 or 5))
            throw new ArgumentException("Native pilot requires a separate authenticated, allowlisted channel-11 listener");

        if(!IPAddress.IsLoopback(listen))
        {
            if(!IsAssignedListener(listen)||config.ListenPort!=NativePilotNetwork.TcpPort||
               !IPAddress.TryParse(config.RelayBindHost,out var relayBind)||!listen.Equals(relayBind)||
               !IPAddress.TryParse(config.RelayAdvertisedHost,out var relayAdvertise)||!IsRoutableUnicast(relayAdvertise)||
               !config.EnableUdpProbe||config.ProbeFirstPort!=NativePilotNetwork.ProbeFirstPort||
               config.ProbeSecondPort!=NativePilotNetwork.ProbeSecondPort||config.RelayPortBase!=NativePilotNetwork.RelayPortBase||
               config.RelayPortCount!=NativePilotNetwork.RelayPortCount)
                throw new ArgumentException("Network native pilot requires its dedicated TCP port, a local IPv4 address and separate UDP endpoints");
        }
        return pilot;
    }

    internal static bool IsRoutableUnicast(IPAddress address)=>address.AddressFamily==AddressFamily.InterNetwork&&
        !IPAddress.IsLoopback(address)&&address.GetAddressBytes()[0] is >0 and <224;

    internal static bool IsAssignedListener(IPAddress listen)=>IsRoutableUnicast(listen)&&
        NetworkInterface.GetAllNetworkInterfaces().Any(network=>network.OperationalStatus==OperationalStatus.Up&&
            network.GetIPProperties().UnicastAddresses.Any(address=>address.Address.Equals(listen)));

    internal static async Task Run(ShadowConfig config,CancellationToken token)
    {
        var pilot=Validate(config);
        await RunServices(config,pilot.HostStackConfigPath,pilot.PvfDirectory,pilot.AuctionDeposit,pilot.AuctionFeePercent,true,token);
    }

    internal static async Task RunServices(ShadowConfig config,string hostStackConfig,string pvfDirectory,int deposit,int feePercent,
        bool pilotMarket,CancellationToken token,NativeTradeItemCatalog? sharedCatalog=null,Action? ready=null)
    {
        var database=new NativePostgres(hostStackConfig);
        using var ownedCatalog=sharedCatalog is null?new NativeTradeItemCatalog(pvfDirectory):null;
        var catalog=sharedCatalog??ownedCatalog!;
        var owners=new NativeGoldTradeStore(database.Execute,allowAuthenticatedOrdinaryAccounts:true);
        var escrow=new NativeAuctionEscrow(database.Execute,owners,catalog,pilotMarket:pilotMarket);
        var auction=new NativeTownAuction(escrow,owners,database,catalog,(uint)deposit,feePercent,TimeSpan.FromMinutes(1));
        using var gateway=new ShadowGateway(config,nativeTradeStore:owners,nativeItemCatalog:catalog,
            allowAuthenticatedSharedDungeon:true,auction:auction);
        await gateway.Run(token,ready);
    }
}

internal static class AuthenticatedChannel11Runtime
{
    internal static ShadowConfig ConfigureAdditional(ShadowConfig primary,AuthenticatedChannel11Network.ChannelRoute route,string directory)=>
        primary with{
            ListenPort=route.TcpPort,BackendPort=route.NativePort,LogPath=Path.Combine(directory,$"Channel-{route.NativePort}.jsonl"),
            RelayPortBase=route.Udp.RelayBase,ProbeFirstPort=route.Udp.ProbeFirst,ProbeSecondPort=route.Udp.ProbeSecond
        };

    internal static AuthenticatedChannel11Config Validate(ShadowConfig config)
    {
        var channel=config.AuthenticatedChannel11??throw new ArgumentException("Authenticated party channel configuration is missing");
        var route=AuthenticatedChannel11Network.AdditionalChannels.FirstOrDefault(r=>r.NativePort==config.BackendPort);
        int? tcpPort=route?.TcpPort??(config.BackendPort==10011?(int?)AuthenticatedChannel11Network.TcpPort:null);
        if(!IPAddress.TryParse(config.ListenHost,out var listen)||!(listen.Equals(IPAddress.Loopback)||NativePilotRuntime.IsAssignedListener(listen))||
           config.ListenPort!=tcpPort||config.BackendHost!="127.0.0.2"||
           config.NativePilot is not null||config.EnableRaidLobbyDiagnostics||config.EnableAuthenticatedRaidPilot||config.EnableAuthenticatedRaidRecruitment||
           config.LauncherAuthentication is null||!config.EnableNativeCarrier||!config.EnableTownMirror||!config.EnableParties||
           !config.EnableInvitations||!config.EnableSharedDungeonDiagnostics||!config.EnablePartyTransport||!config.EnableUdpProbe||
           !IPAddress.TryParse(config.RelayBindHost,out var bind)||!bind.Equals(listen)||
           !IPAddress.TryParse(config.RelayAdvertisedHost,out var advertised)||advertised.AddressFamily!=AddressFamily.InterNetwork||
           (listen.Equals(IPAddress.Loopback)?!advertised.Equals(listen):!NativePilotRuntime.IsRoutableUnicast(advertised))||
           config.ProbeFirstPort!=(route?.Udp.ProbeFirst??AuthenticatedChannel11Network.ProbeFirstPort)||
           config.ProbeSecondPort!=(route?.Udp.ProbeSecond??AuthenticatedChannel11Network.ProbeSecondPort)||
           config.RelayPortBase!=(route?.Udp.RelayBase??AuthenticatedChannel11Network.RelayPortBase)||config.RelayPortCount!=AuthenticatedChannel11Network.RelayPortCount)
            throw new ArgumentException("The authenticated party channel requires its dedicated TCP and UDP listeners, pinned launcher and local native host");
        if(channel.PartyOnly)
        {
            if(channel.HostStackConfigPath is not null||channel.PvfDirectory is not null||channel.AuctionDeposit!=0||channel.AuctionFeePercent!=0)
                throw new ArgumentException("Party-only channel 11 cannot configure trade or auction services");
        }
        else if(string.IsNullOrWhiteSpace(channel.HostStackConfigPath)||string.IsNullOrWhiteSpace(channel.PvfDirectory)||
            channel.AuctionDeposit<0||channel.AuctionFeePercent is not (3 or 5))
            throw new ArgumentException("Ordinary authenticated trade and auction require the native host stack and PVF directory");
        return channel;
    }

    internal static async Task Run(ShadowConfig config,CancellationToken token,Action? ready=null)
    {
        var channel=Validate(config);
        if(channel.PartyOnly)
        {
            using var gateway=new ShadowGateway(config,allowAuthenticatedSharedDungeon:true);
            await gateway.Run(token,ready);
            return;
        }
        await NativePilotRuntime.RunServices(config,channel.HostStackConfigPath!,channel.PvfDirectory!,
            channel.AuctionDeposit,channel.AuctionFeePercent,false,token,ready:ready);
    }
}
