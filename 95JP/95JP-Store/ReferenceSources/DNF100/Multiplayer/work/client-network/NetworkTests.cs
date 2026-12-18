using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text.Json;
using Dnf100.Multiplayer;

namespace Dnf100.ClientNetwork;

internal static class NetworkTests
{
    internal static async Task Run()
    {
        await PassivePeerReceivesFirst();
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(12));
        using var first=new UdpClient(new IPEndPoint(IPAddress.Loopback,0));using var second=new UdpClient(new IPEndPoint(IPAddress.Loopback,0));
        int a=((IPEndPoint)first.Client.LocalEndPoint!).Port,b=((IPEndPoint)second.Client.LocalEndPoint!).Port;
        await using var bridge=new UdpLoopbackBridge(IPAddress.Loopback,allowedRemotePorts:[a,b]);var localA=bridge.Map(a);var localB=bridge.Map(b);
        using var game=new UdpClient(new IPEndPoint(IPAddress.Loopback,0));
        var bytes=Enumerable.Range(0,5000).Select(i=>(byte)(i*13)).ToArray();
        await game.SendAsync(bytes,localA,deadline.Token);var incomingA=await first.ReceiveAsync(deadline.Token);Check(incomingA.Buffer.SequenceEqual(bytes),"UDP outbound payload changed");await first.SendAsync(incomingA.Buffer,incomingA.RemoteEndPoint,deadline.Token);var reply=await game.ReceiveAsync(deadline.Token);Check(reply.RemoteEndPoint.Equals(localA)&&reply.Buffer.SequenceEqual(bytes),"UDP reply source or payload differs");
        await game.SendAsync(new byte[]{1},localB,deadline.Token);var incomingB=await second.ReceiveAsync(deadline.Token);Check(incomingB.RemoteEndPoint.Equals(incomingA.RemoteEndPoint),"Two NAT destinations saw different source endpoints");await second.SendAsync(new byte[]{2},incomingB.RemoteEndPoint,deadline.Token);var replyB=await game.ReceiveAsync(deadline.Token);Check(replyB.RemoteEndPoint.Equals(localB)&&replyB.Buffer.SequenceEqual(new byte[]{2}),"Second probe reply routed to the wrong local endpoint");
        using var rebound=new UdpClient(new IPEndPoint(IPAddress.Loopback,0));await rebound.SendAsync(bytes,localA,deadline.Token);var current=await first.ReceiveAsync(deadline.Token);await first.SendAsync(current.Buffer,current.RemoteEndPoint,deadline.Token);Check((await rebound.ReceiveAsync(deadline.Token)).Buffer.SequenceEqual(bytes),"A new game UDP socket did not rebind its loopback leg");
        bool rejected=false;try{bridge.Map(a==1?2:1);}catch(InvalidDataException){rejected=true;}Check(rejected,"Unconfigured remote UDP port was accepted");
        var material=RandomNumberGenerator.GetBytes(334);var hello=Hello(material);using var codec=new NativeWire(material);using var rewrite=new ClientFrameRewriter(ChannelUdpHello.Enrich(hello,"82.157.201.19",a,b),bridge);CryptographicOperations.ZeroMemory(material);
        Check(NativeWire.ReadHelloMaterial(rewrite.Hello).SequenceEqual(NativeWire.ReadHelloMaterial(hello)),"Client rewrite changed native cipher material");
        var body=new byte[23];body[0]=1;BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(1),5);IPAddress.Loopback.GetAddressBytes().CopyTo(body,3);IPAddress.Loopback.GetAddressBytes().CopyTo(body,7);BinaryPrimitives.WriteUInt16BigEndian(body.AsSpan(11),(ushort)a);BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(13),1906110602);body[17]=1;BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(18),1472);body[22]=88;
        var frame=codec.Encode(0,11,body);for(int i=7;i<16;i++)frame[i]=(byte)(i*7);var translated=rewrite.Server(frame);var decoded=codec.Decode(11,translated.AsSpan(16));
        Check(translated.AsSpan(0,16).SequenceEqual(frame.AsSpan(0,16))&&decoded.AsSpan(3,4).SequenceEqual(localA.Address.GetAddressBytes())&&decoded.AsSpan(7,4).SequenceEqual(localA.Address.GetAddressBytes())&&BinaryPrimitives.ReadUInt16BigEndian(decoded.AsSpan(11))==localA.Port&&decoded.AsSpan(13).SequenceEqual(codec.Decode(11,frame.AsSpan(16)).AsSpan(13)),"Native peer address translation changed ownership, MTU, percentage or frame metadata");
        var untouched=codec.Encode(0,118,bytes);Check(ReferenceEquals(rewrite.Server(untouched),untouched),"Unrelated native packet was changed");
        var foreign=body.ToArray();IPAddress.Parse("192.0.2.8").GetAddressBytes().CopyTo(foreign,7);var direct=codec.Encode(0,11,foreign);Check(ReferenceEquals(rewrite.Server(direct),direct),"A direct peer outside this server's relay pool was redirected");
        Console.WriteLine(JsonSerializer.Serialize(new{clientUdpBridgePassed=true,loopbackGameSocket=true,opaqueDatagramBytes=bytes.Length,singleExternalNatEndpoint=true,correctReplySocket=true,rebindSupported=true,unknownDestinationRejected=true,nativeCipherKeysPreserved=true,nativePeerEndpointRewritten=true,nativeOwnershipAndEnvelopePreserved=true,unrelatedPacketsUnchanged=true,nativeExeNoPackHandshakeVerified=false}));
        static void Check(bool condition,string message){if(!condition)throw new Exception(message);}
    }
    private static async Task PassivePeerReceivesFirst()
    {
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(5));
        using var probe=new UdpClient(new IPEndPoint(IPAddress.Loopback,0));
        using var relay=new UdpClient(new IPEndPoint(IPAddress.Loopback,0));
        using var game=new UdpClient(new IPEndPoint(IPAddress.Loopback,0));
        using var reliable=new UdpClient(new IPEndPoint(IPAddress.Loopback,0));
        int probePort=((IPEndPoint)probe.Client.LocalEndPoint!).Port,relayPort=((IPEndPoint)relay.Client.LocalEndPoint!).Port;
        await using var bridge=new UdpLoopbackBridge(IPAddress.Loopback,allowedRemotePorts:[probePort,relayPort]);
        var probeMap=bridge.MapProbe(probePort);
        await game.SendAsync(new byte[]{1},probeMap,deadline.Token);
        var observation=await probe.ReceiveAsync(deadline.Token);
        await probe.SendAsync(new byte[]{2,1,0,0,127,42,1},observation.RemoteEndPoint,deadline.Token);
        if(!(await game.ReceiveAsync(deadline.Token)).RemoteEndPoint.Equals(probeMap))throw new Exception("Wrong probe reply source");
        var relayMap=bridge.MapRelay(relayPort);
        var opening=await relay.ReceiveAsync(deadline.Token);
        if(opening.Buffer.Length!=0||!opening.RemoteEndPoint.Equals(observation.RemoteEndPoint))throw new Exception("Relay path was not opened from the common NAT socket");
        await relay.SendAsync(new byte[]{42},observation.RemoteEndPoint,deadline.Token);
        var first=await game.ReceiveAsync(deadline.Token);
        if(!first.RemoteEndPoint.Equals(relayMap)||first.Buffer is not [42])throw new Exception("A passive peer did not receive its first datagram from the mapped relay");
        await reliable.SendAsync(new byte[]{43},relayMap,deadline.Token);
        var learned=await relay.ReceiveAsync(deadline.Token);
        await relay.SendAsync(new byte[]{44},learned.RemoteEndPoint,deadline.Token);
        var migrated=await reliable.ReceiveAsync(deadline.Token);
        if(!migrated.RemoteEndPoint.Equals(relayMap)||migrated.Buffer is not [44])throw new Exception("A live reliable socket did not supersede the probe socket");
        Console.WriteLine(JsonSerializer.Serialize(new{clientUdpPassivePeerPassed=true,relayFilterOpenedWithoutGamePayload=true,activeReliablePortPreferred=true}));
    }

    internal static async Task NegotiatedRelayRegistration()
    {
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(5));
        using var probe=new UdpClient(new IPEndPoint(IPAddress.Loopback,0));
        using var relay=new UdpClient(new IPEndPoint(IPAddress.Loopback,0));
        int probePort=((IPEndPoint)probe.Client.LocalEndPoint!).Port,relayPort=((IPEndPoint)relay.Client.LocalEndPoint!).Port;
        await using var bridge=new UdpLoopbackBridge(IPAddress.Loopback,allowedRemotePorts:[probePort,relayPort]);
        var key=RandomNumberGenerator.GetBytes(PartyUdpRegistration.KeySize);
        var material=RandomNumberGenerator.GetBytes(334);
        var hello=ChannelUdpHello.Enrich(Hello(material),"127.0.0.1",probePort,probePort,key);
        using var codec=new NativeWire(material);
        using var rewrite=new ClientFrameRewriter(hello,bridge,authenticated:true);
        if(ChannelUdpHello.Decode(rewrite.Hello).AsSpan().IndexOf(key)>=0)
            throw new Exception("Relay registration key reached the original game");
        var body=new byte[23];body[0]=1;body[1]=5;
        IPAddress.Loopback.GetAddressBytes().CopyTo(body,3);
        IPAddress.Loopback.GetAddressBytes().CopyTo(body,7);
        BinaryPrimitives.WriteUInt16BigEndian(body.AsSpan(11),(ushort)relayPort);
        BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(13),100008);
        body[17]=1;BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(18),1472);
        var original=codec.Encode(0,11,body);
        if(ReferenceEquals(original,rewrite.Server(original)))throw new Exception("Negotiated relay endpoint was not mapped");
        var datagram=await relay.ReceiveAsync(timeout.Token);
        if(!PartyUdpRegistration.Matches(datagram.Buffer,key,relayPort))
            throw new Exception("Bridge omitted the negotiated registration datagram");
        Console.WriteLine(JsonSerializer.Serialize(new{clientRelayRegistrationPassed=true,authenticatedHello=true,credentialRemovedBeforeGame=true,relayPortBound=true}));
    }
    internal static byte[] Hello(byte[] material)
    {
        using var fields=new MemoryStream();ChannelUdpHello.WriteVarint(fields,(3u<<3)|2);ChannelUdpHello.WriteVarint(fields,334);fields.Write(material);ChannelUdpHello.WriteVarint(fields,30004u<<3);ChannelUdpHello.WriteVarint(fields,1931);ChannelUdpHello.WriteVarint(fields,30005u<<3);ChannelUdpHello.WriteVarint(fields,2120);
        var header=new byte[16];BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(1),1);return ChannelUdpHello.Encode(header,fields.ToArray());
    }
    internal static async Task PublicProbe(string output)
    {
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(12));await using var bridge=new UdpLoopbackBridge(IPAddress.Parse("82.157.201.19"),allowedRemotePorts:[12311,12312]);using var game=new UdpClient(new IPEndPoint(IPAddress.Loopback,0));var rows=new List<object>();byte[]? first=null;
        foreach(int port in new[]{12311,12312}){var destination=bridge.Map(port);await game.SendAsync(new byte[]{1},destination,deadline.Token);var received=await game.ReceiveAsync(deadline.Token);if(!received.RemoteEndPoint.Equals(destination)||received.Buffer.Length!=7||received.Buffer[0]!=2||first is not null&&!first.SequenceEqual(received.Buffer))throw new InvalidDataException("Mapped native NAT reflection differs");first=received.Buffer;rows.Add(new{remotePort=port,gameSentFromLoopback=true,replyFromExpectedLocalProxy=true,bytes=received.Buffer.Length});}
        var result=new{passed=true,rows,sameReflectedExternalEndpoint=true,nativeExeNoPackHandshakeVerified=false,scope="a UDP socket bound to IPv4 loopback reaches both real public native NAT probes through one routable socket; no game login or native EXE handshake",utc=DateTimeOffset.UtcNow};File.WriteAllText(output,JsonSerializer.Serialize(result,new JsonSerializerOptions{WriteIndented=true}));Console.WriteLine(JsonSerializer.Serialize(result));
    }
}
