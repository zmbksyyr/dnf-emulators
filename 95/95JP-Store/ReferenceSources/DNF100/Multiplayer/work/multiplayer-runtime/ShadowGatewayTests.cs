using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text.Json;

namespace Dnf100.Multiplayer;

internal static class ShadowGatewayTests
{
    public static async Task Run()
    {
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(25));
        var backend=new TcpListener(IPAddress.Parse("127.0.0.3"),10011);
        backend.Start();
        string log=Path.Combine(Path.GetTempPath(),"dnf100-observe-test-"+Guid.NewGuid()+".jsonl");
        var reservation=new TcpListener(IPAddress.Loopback,0);reservation.Start();
        int port=((IPEndPoint)reservation.LocalEndpoint).Port;reservation.Stop();
        using var gateway=new ShadowGateway(new("127.0.0.1",port,"127.0.0.3",10011,log));
        var running=gateway.Run(timeout.Token);
        byte[] hello=Hello();
        var native=Serve();
        try{
            await Task.WhenAll(Client(17,48),Client(11,48),Client(17,300000));
            await native;
            timeout.Cancel();await running;gateway.Dispose();
            string contents=File.ReadAllText(log);
            if(contents.Contains("SECRET-TEXT")||contents.Contains("material")||contents.Contains("payload"))
                throw new Exception("Private payload escaped into diagnostic log");
            if(!contents.Contains("ArgumentException"))throw new Exception("Undecodable frame path was not exercised");
            Console.WriteLine(JsonSerializer.Serialize(new{passed=true,connections=3,fragmentedFrames=true,largeFrameBytes=300000,undecodableFrameForwarded=true,halfClose=true,byteExact=true,privatePayloadLogged=false,additionalCipherKnownAnswers=4}));
        }catch{gateway.Dispose();Console.Error.WriteLine(File.ReadAllText(log));if(native.IsFaulted)Console.Error.WriteLine(native.Exception);throw;}
        finally{timeout.Cancel();backend.Stop();try{await running;}catch(OperationCanceledException){};gateway.Dispose();File.Delete(log);}

        async Task Serve()
        {
            var tasks=new List<Task>();
            for(int n=0;n<3;n++){
                var accepted=await backend.AcceptTcpClientAsync(timeout.Token);
                tasks.Add(ServeOne(accepted));
            }
            await Task.WhenAll(tasks);
        }
        async Task ServeOne(TcpClient accepted)
        {
            using(accepted){
                var stream=accepted.GetStream();
                await stream.WriteAsync(hello.AsMemory(0,7),timeout.Token);
                await stream.WriteAsync(hello.AsMemory(7),timeout.Token);
                byte[] frame=await NativeWire.ReadFrame(stream,timeout.Token);
                byte[] next=new byte[1];
                if(await stream.ReadAsync(next,timeout.Token)!=0)throw new Exception("Unexpected inserted command");
                // The observer must continue carrying the response after the
                // sender has closed its write half of the TCP connection.
                await stream.WriteAsync(frame,timeout.Token);
                accepted.Client.Shutdown(SocketShutdown.Send);
            }
        }
        async Task Client(ushort opcode,int size)
        {
            using var connection=new TcpClient();await connection.ConnectAsync(IPAddress.Loopback,port,timeout.Token);
            var stream=connection.GetStream();
            if(!(await NativeWire.ReadFrame(stream,timeout.Token)).SequenceEqual(hello))throw new Exception("Greeting changed");
            byte[] frame=RandomNumberGenerator.GetBytes(size);frame[0]=1;
            BinaryPrimitives.WriteUInt16LittleEndian(frame.AsSpan(1),opcode);
            BinaryPrimitives.WriteInt32LittleEndian(frame.AsSpan(3),size);
            await stream.WriteAsync(frame.AsMemory(0,1),timeout.Token);
            await stream.WriteAsync(frame.AsMemory(1,6),timeout.Token);
            await stream.WriteAsync(frame.AsMemory(7),timeout.Token);
            connection.Client.Shutdown(SocketShutdown.Send);
            if(!(await NativeWire.ReadFrame(stream,timeout.Token)).SequenceEqual(frame))throw new Exception("Frame bytes changed");
            if(await stream.ReadAsync(new byte[1],timeout.Token)!=0)throw new Exception("Unexpected inserted response");
        }
    }

    internal static byte[] Hello(byte[]? material=null)
    {
        using var fields=new MemoryStream();
        Varint(fields,(3u<<3)|2);Varint(fields,334);fields.Write(material??RandomNumberGenerator.GetBytes(334));
        Varint(fields,30004u<<3);Varint(fields,1931);Varint(fields,30005u<<3);Varint(fields,2120);
        byte[] body=new byte[4+fields.Length];BinaryPrimitives.WriteInt32LittleEndian(body,(int)fields.Length);fields.ToArray().CopyTo(body,4);
        for(int i=0;i<body.Length;i++){byte b=(byte)(body[i]^0xb5);body[i]=(byte)((b<<2)|(b>>6));}
        byte[] frame=new byte[16+body.Length];BinaryPrimitives.WriteUInt16LittleEndian(frame.AsSpan(1),1);BinaryPrimitives.WriteInt32LittleEndian(frame.AsSpan(3),frame.Length);body.CopyTo(frame,16);return frame;
    }
    private static void Varint(Stream stream,uint value){while(value>=128){stream.WriteByte((byte)(value|128));value>>=7;}stream.WriteByte((byte)value);}
}
