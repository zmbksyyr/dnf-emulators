using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text.Json;
using Dnf100.Multiplayer;

namespace Dnf100.ClientNetwork;

internal static class TcpForwarderTests
{
    internal static async Task Run()
    {
        VerifyLauncherRoutes();
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(12));var backend=new TcpListener(IPAddress.Loopback,0);backend.Start();int backendPort=((IPEndPoint)backend.LocalEndpoint).Port;
        using var probe1=new UdpClient(new IPEndPoint(IPAddress.Loopback,0));using var probe2=new UdpClient(new IPEndPoint(IPAddress.Loopback,0));int a=((IPEndPoint)probe1.Client.LocalEndPoint!).Port,b=((IPEndPoint)probe2.Client.LocalEndPoint!).Port;
        var trace=new ConcurrentQueue<JsonElement>();
        await using var udp=new UdpLoopbackBridge(IPAddress.Loopback,allowedRemotePorts:[a,b]);
        await using var tcp=new TcpGameForwarder(udp,[new(IPAddress.Parse("127.0.0.2"),0,IPAddress.Loopback,backendPort,true,TraceNativeHeaders:true)],
            entry=>trace.Enqueue(JsonSerializer.SerializeToElement(entry)));tcp.Start();
        var material=RandomNumberGenerator.GetBytes(334);using var codec=new NativeWire(material);byte[] hello=ChannelUdpHello.Enrich(NetworkTests.Hello(material),"127.0.0.1",a,b);CryptographicOperations.ZeroMemory(material);
        try{
            using var client=new TcpClient();await client.ConnectAsync(tcp.Endpoints[0].Local,deadline.Token);using var server=await backend.AcceptTcpClientAsync(deadline.Token);var source=server.GetStream();var game=client.GetStream();
            await source.WriteAsync(hello.AsMemory(0,2),deadline.Token);await source.WriteAsync(hello.AsMemory(2),deadline.Token);var translatedHello=await NativeWire.ReadFrame(game,deadline.Token);if(!NativeWire.ReadHelloMaterial(translatedHello).SequenceEqual(NativeWire.ReadHelloMaterial(hello)))throw new Exception("TCP helper changed native key material");
            var request=codec.EncodeRequest(8,1,[255,255,2]);await game.WriteAsync(request,deadline.Token);var actual=new byte[request.Length];await source.ReadExactlyAsync(actual,deadline.Token);if(!request.SequenceEqual(actual))throw new Exception("TCP helper changed client sequence/checksum bytes");
            var leaveRaid=codec.EncodeRequest(666,2,[]);
            byte[] twoRequests=[..leaveRaid,..codec.EncodeRequest(8,3,[255,255,2])];
            await game.WriteAsync(twoRequests.AsMemory(0,2),deadline.Token);
            await game.WriteAsync(twoRequests.AsMemory(2),deadline.Token);
            var forwardedRequests=new byte[twoRequests.Length];
            await source.ReadExactlyAsync(forwardedRequests,deadline.Token);
            if(!twoRequests.AsSpan().SequenceEqual(forwardedRequests))throw new Exception("Trace altered coalesced native requests");
            var large=codec.Encode(0,118,new byte[300000]);await source.WriteAsync(large,deadline.Token);if(!(await NativeWire.ReadFrame(game,deadline.Token)).SequenceEqual(large))throw new Exception("TCP helper changed a large unrelated frame");
            var endpoint=new byte[23];endpoint[0]=1;BinaryPrimitives.WriteUInt16LittleEndian(endpoint.AsSpan(1),5);IPAddress.Loopback.GetAddressBytes().CopyTo(endpoint,3);IPAddress.Loopback.GetAddressBytes().CopyTo(endpoint,7);BinaryPrimitives.WriteUInt16BigEndian(endpoint.AsSpan(11),(ushort)a);BinaryPrimitives.WriteUInt32LittleEndian(endpoint.AsSpan(13),1906110602);endpoint[17]=1;BinaryPrimitives.WriteUInt32LittleEndian(endpoint.AsSpan(18),1472);var notification=codec.Encode(0,11,endpoint);await source.WriteAsync(notification,deadline.Token);var mapped=codec.Decode(11,(await NativeWire.ReadFrame(game,deadline.Token)).AsSpan(16));if(!new IPAddress(mapped.AsSpan(7,4)).Equals(IPAddress.Parse("127.0.0.2"))||BinaryPrimitives.ReadUInt16BigEndian(mapped.AsSpan(11))==a)throw new Exception("Encrypted endpoint table was not translated");
            client.Client.Shutdown(SocketShutdown.Send);if(await source.ReadAsync(new byte[1],deadline.Token)!=0)throw new Exception("Client TCP half-close was lost");server.Client.Shutdown(SocketShutdown.Send);if(await game.ReadAsync(new byte[1],deadline.Token)!=0)throw new Exception("Server TCP half-close was lost");
            var headers=trace.Where(e=>e.GetProperty("kind").GetString()=="network-native-header").ToArray();
            int[] Opcodes(string direction)=>headers.Where(e=>e.GetProperty("direction").GetString()==direction).Select(e=>e.GetProperty("opcode").GetInt32()).ToArray();
            int helloOpcode=BinaryPrimitives.ReadUInt16LittleEndian(hello.AsSpan(1));
            if(!Opcodes("upload").SequenceEqual(new[]{8,666,8}) || !Opcodes("download").SequenceEqual(new[]{helloOpcode,118,11}) ||
                headers.Any(e=>e.EnumerateObject().Count()!=9) || headers.Select(e=>e.GetProperty("connection").GetGuid()).Distinct().Count()!=1)
                throw new Exception("Trace lost framing, connection identity or metadata-only scope");
            Console.WriteLine(JsonSerializer.Serialize(new{clientTcpBridgePassed=true,fragmentedHello=true,nativeCipherMaterialPreserved=true,clientSequenceAndChecksumByteExact=true,largeNativeFrameBytes=large.Length,encryptedPeerTableTranslated=true,tcpHalfClose=true,nativeHeaderTrace=true}));
        }finally{backend.Stop();}
    }

    private static void VerifyLauncherRoutes()
    {
        const int channel11 = LauncherForwardingRoutes.Channel11Port;
        const int authenticated = AuthenticatedChannel11Network.TcpPort;
        const int pilot = NativePilotNetwork.TcpPort;
        const int blackCrow = LauncherForwardingRoutes.BlackCrowChannelPort;
        var server = IPAddress.Loopback;
        var oldPorts=LauncherForwardingRoutes.TcpPorts(false);
        if(oldPorts.Contains(blackCrow)||!LauncherForwardingRoutes.TcpPorts(true).SequenceEqual(oldPorts.Append(blackCrow)))
            throw new Exception("The 2.2 client must add only the Black Crow socket");
        var credential = new TcpGameForwarder.LauncherCredential(new byte[32], new byte[LauncherChannelTls.SecretLength]);

        (int Channel, TcpGameForwarder.LauncherCredential? Credential, bool Recruitment)[] scenarios =
            [(channel11, null, false), (channel11, credential, false), (authenticated, credential, false),
             (authenticated, credential, true), (pilot, credential, false)];
        foreach (var (channel, auth, recruitment) in scenarios)
        {
            var ordinary = LauncherForwardingRoutes.TcpRoute(server, channel11, channel, auth, recruitment);
            if (!LauncherForwardingRoutes.SupportsAuthenticatedChannel(channel) || !ordinary.NativeChannel || ordinary.ServerPort != channel || ordinary.Credential != auth)
                throw new Exception("Channel 1011 forwarding changed");

            var selector = LauncherForwardingRoutes.TcpRoute(server, 7001, channel, auth, recruitment);
            if (selector.NativeChannel || selector.ServerPort != 7001 || selector.Credential is not null)
                throw new Exception("The unencrypted selector route changed");

            foreach (var (localPort, reservedPort, recruitmentPort) in new[] {
                (10045, 27123, 27128), (10050, 27124, 27129), (10067, 27125, 27130), (10076, 27126, 27131) })
            {
                var raid = LauncherForwardingRoutes.TcpRoute(server, localPort, channel, auth, recruitment);
                int expectedPort = channel == pilot ? reservedPort : recruitment ? recruitmentPort : localPort;
                if (!raid.NativeChannel || raid.ServerPort != expectedPort || raid.Credential != (channel == pilot || recruitment ? auth : null))
                    throw new Exception("The authenticated raid routes were not isolated from the legacy route");
            }

            var squad = LauncherForwardingRoutes.TcpRoute(server, 10078, channel, auth, recruitment);
            if (!squad.NativeChannel || squad.ServerPort != 10078 || squad.Credential is not null)
                throw new Exception("The raw 10078 squad channel route changed");
            var blackCrowRoute=LauncherForwardingRoutes.TcpRoute(server,blackCrow,channel,auth,recruitment);
            if(!blackCrowRoute.NativeChannel||blackCrowRoute.ServerPort!=blackCrow||blackCrowRoute.Credential is not null)
                throw new Exception("Black Crow must retain its original 2.2 channel route");
        }

        var legacyUdp = Enumerable.Range(30000, 500).Concat(new[] { 12311, 12312, 12313, 12314 }).ToHashSet();
        var authenticatedUdp = Enumerable.Range(30600, 192).Concat(new[] { 12317, 12318 });
        if (LauncherForwardingRoutes.SupportsAuthenticatedChannel(27128) ||
            !legacyUdp.SetEquals(LauncherForwardingRoutes.UdpPorts(channel11)) ||
            !LauncherForwardingRoutes.UdpPorts(authenticated).ToHashSet().SetEquals(legacyUdp.Concat(authenticatedUdp)) ||
            !LauncherForwardingRoutes.UdpPorts(pilot).ToHashSet().SetEquals(legacyUdp.Concat(NativePilotNetwork.UdpPorts())))
            throw new Exception("Launcher choices did not isolate their UDP probe and relay ranges");
        var withRaids=LauncherForwardingRoutes.UdpPorts(authenticated,true).ToArray();
        foreach(var nativePort in new[]{10067,10076})
        {
            var route=AuthenticatedChannel11Network.CombatTransport(nativePort)!;
            if(route.Ports().Any(port=>!withRaids.Contains(port)||LauncherForwardingRoutes.UdpPorts(authenticated).Contains(port)))
                throw new Exception("An authenticated raid transport endpoint was omitted or leaked into a town-only route");
        }
        if(withRaids.Distinct().Count()!=withRaids.Length)
            throw new Exception("The two raid transports overlap another channel");
    }
}
