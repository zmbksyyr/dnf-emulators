using System.Net;

namespace Dnf100.ClientNetwork;

internal static class LauncherForwardingRoutes
{
    internal const int Channel11Port = 10011;
    internal const int BlackCrowChannelPort = 10073;

    internal static int[] TcpPorts(bool expansion22) =>
        [7001,10006,10011,10015,10020,10023,10024,10039,10045,10050,10053,10054,10056,10063,
         10067,10068,10069,10072,10074,10075,10076,10078,10115,11011,
         ..expansion22 ? new[]{BlackCrowChannelPort} : Array.Empty<int>()];

    internal static bool SupportsAuthenticatedChannel(int channelPort) =>
        channelPort is Channel11Port or NativePilotNetwork.TcpPort or AuthenticatedChannel11Network.TcpPort;

    internal static IEnumerable<int> UdpPorts(int channelPort,bool authenticatedRaidRecruitment=false)
    {
        var legacy = Enumerable.Range(30000, 500).Concat(new[] { 12311, 12312, 12313, 12314 });
        return channelPort switch
        {
            NativePilotNetwork.TcpPort => legacy.Concat(NativePilotNetwork.UdpPorts()),
            AuthenticatedChannel11Network.TcpPort when authenticatedRaidRecruitment => legacy
                .Concat(AuthenticatedChannel11Network.UdpPorts())
                .Concat(AuthenticatedChannel11Network.CombatTransport(10050)!.Ports())
                .Concat(AuthenticatedChannel11Network.CombatTransport(10067)!.Ports())
                .Concat(AuthenticatedChannel11Network.CombatTransport(10076)!.Ports()),
            AuthenticatedChannel11Network.TcpPort => legacy.Concat(AuthenticatedChannel11Network.UdpPorts()),
            _ => legacy
        };
    }

    internal static TcpGameForwarder.Route TcpRoute(IPAddress server, int localPort, int channelPort,
        TcpGameForwarder.LauncherCredential? credential, bool authenticatedRaidRecruitment)
    {
        int? raid = channelPort switch
        {
            NativePilotNetwork.TcpPort => NativePilotNetwork.RaidPort(localPort),
            AuthenticatedChannel11Network.TcpPort when authenticatedRaidRecruitment && credential is not null =>
                AuthenticatedChannel11Network.RaidPort(localPort),
            _ => null
        };
        bool isSelector = localPort == 7001;
        bool isChannel11 = localPort == Channel11Port;
        return new(isSelector ? IPAddress.Loopback : IPAddress.Parse("127.0.0.2"), localPort, server,
            isChannel11 ? channelPort : raid ?? localPort, !isSelector,
            Credential: isChannel11 || raid.HasValue ? credential : null);
    }
}
