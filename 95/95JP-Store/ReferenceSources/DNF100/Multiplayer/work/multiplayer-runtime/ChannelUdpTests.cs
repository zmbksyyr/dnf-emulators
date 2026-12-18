using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;

namespace Dnf100.Multiplayer;
internal static class ChannelUdpTests
{
    internal static async Task Run()
    {
        byte[] original=ShadowGatewayTests.Hello();original[8]=173;
        byte[] plain=ChannelUdpHello.Decode(original);
        using var message=new MemoryStream();message.Write(plain,4,plain.Length-4);
        // Unknown fields and channel metadata must survive the transformation.
        ChannelUdpHello.WriteVarint(message,777u<<3);ChannelUdpHello.WriteVarint(message,123456789);
        var unknown=message.ToArray();
        var enriched=ChannelUdpHello.Enrich(ChannelUdpHello.Encode(original,unknown),"82.157.201.19",12311,12312);
        if(enriched[8]!=173||!NativeWire.ReadHelloMaterial(enriched).SequenceEqual(NativeWire.ReadHelloMaterial(original)))throw new Exception("Native hello material or header changed");
        var decoded=ChannelUdpHello.Decode(enriched);
        if(!decoded.AsSpan(4,unknown.Length).SequenceEqual(unknown))throw new Exception("Unknown initial fields changed");
        int at=4+unknown.Length;
        Text(12,"82.157.201.19");Number(13,12311);Number(14,12312);Text(30001,"82.157.201.19");
        if(at!=decoded.Length)throw new Exception("Unexpected hello field");
        // Repeated configuration updates replace prior endpoint fields exactly.
        if(!ChannelUdpHello.Enrich(enriched,"82.157.201.19",12311,12312).SequenceEqual(enriched))throw new Exception("UDP hello is not idempotent");
        var malformed=enriched.ToArray();malformed[3]++;bool rejected=false;try{ChannelUdpHello.Enrich(malformed,"82.157.201.19",12311,12312);}catch(InvalidDataException){rejected=true;}if(!rejected)throw new Exception("Malformed hello accepted");
        using var probe=new PartyUdpProbe("127.0.0.1",0,0,_=>{});
        using var client=new UdpClient(new IPEndPoint(IPAddress.Loopback,0));
        foreach(int port in probe.Ports){
            var endpoint=new IPEndPoint(IPAddress.Loopback,port);
            await client.SendAsync(new byte[]{0},endpoint);await client.SendAsync(new byte[]{1,2},endpoint);await client.SendAsync(new byte[]{1},endpoint);
            var reply=await client.ReceiveAsync().WaitAsync(TimeSpan.FromSeconds(3));
            if(reply.RemoteEndPoint.Port!=port||!reply.Buffer.SequenceEqual(PartyUdpProbe.Response((IPEndPoint)client.Client.LocalEndPoint!)))throw new Exception("Native probe reflected incorrect endpoint");
            using var deadline=new CancellationTokenSource(100);try{await client.ReceiveAsync(deadline.Token);throw new Exception("Heartbeat or malformed probe produced a response");}catch(OperationCanceledException){}
        }
        if(!PartyUdpProbe.Response(new IPEndPoint(IPAddress.Parse("1.2.3.4"),0x1234)).SequenceEqual(new byte[]{2,4,3,2,1,0x34,0x12}))throw new Exception("Native probe byte order differs");
        Console.WriteLine(JsonSerializer.Serialize(new{channelUdpPassed=true,native100Fields=new[]{12,13,14,30001},nativeKeysPreserved=true,unknownFieldsPreserved=true,replacementIdempotent=true,realProbeSockets=2,probeEndpointReflected=true,heartbeatSilent=true}));
        void Number(int field,int value){if(ChannelUdpHello.ReadVarint(decoded,ref at)!=(ulong)(field<<3)||ChannelUdpHello.ReadVarint(decoded,ref at)!=(ulong)value)throw new Exception("UDP numeric field differs");}
        void Text(int field,string value){if(ChannelUdpHello.ReadVarint(decoded,ref at)!=(ulong)((field<<3)|2))throw new Exception("UDP address tag differs");int length=(int)ChannelUdpHello.ReadVarint(decoded,ref at);if(Encoding.ASCII.GetString(decoded,at,length)!=value)throw new Exception("UDP address differs");at+=length;}
    }
}
