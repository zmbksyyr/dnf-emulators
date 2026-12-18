using System.Buffers.Binary;
using System.Net;
using Dnf100.Multiplayer;

namespace Dnf100.ClientNetwork;

internal sealed class ClientFrameRewriter : IDisposable
{
    private readonly NativeWire wire;
    private readonly UdpLoopbackBridge udp;
    private readonly byte[]? registrationKey;
    internal byte[] Hello {get;}
    internal ClientFrameRewriter(byte[] hello,UdpLoopbackBridge udp,bool authenticated=false)
    {
        this.udp=udp;var material=NativeWire.ReadHelloMaterial(hello);try{wire=new NativeWire(material);}finally{System.Security.Cryptography.CryptographicOperations.ZeroMemory(material);}
        try{var (first,second,key)=ProbePorts(hello,authenticated);registrationKey=key;var localFirst=udp.MapProbe(first);var localSecond=udp.MapProbe(second);Hello=ChannelUdpHello.Enrich(hello,localFirst.Address.ToString(),localFirst.Port,localSecond.Port);}catch{Dispose();throw;}
    }
    internal byte[] Server(byte[] frame)
    {
        if(frame.Length<16||frame[0]!=0||BinaryPrimitives.ReadUInt16LittleEndian(frame.AsSpan(1))!=11)return frame;
        var body=wire.Decode(11,frame.AsSpan(16));if(body.Length==0)return frame;int count=body[0],logical=1+22*count;
        if(count>7||body.Length<logical||body.Length-logical>=16||body.AsSpan(logical).IndexOfAnyExcept((byte)0)>=0)return frame;
        if(count==0)return frame;
        for(int i=0;i<count;i++){int at=1+22*i;int port=BinaryPrimitives.ReadUInt16BigEndian(body.AsSpan(at+10));if(!udp.Allows(port)||!new IPAddress(body.AsSpan(at+6,4)).Equals(udp.ServerAddress)||BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan(at)) is 0 or ushort.MaxValue||BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(at+12))==0)return frame;}
        // Map validates every destination before the modified frame is returned.
        for(int i=0;i<count;i++){
            int at=1+22*i;
            int port=BinaryPrimitives.ReadUInt16BigEndian(body.AsSpan(at+10));var local=udp.MapRelay(port,registrationKey);local.Address.GetAddressBytes().CopyTo(body,at+2);local.Address.GetAddressBytes().CopyTo(body,at+6);BinaryPrimitives.WriteUInt16BigEndian(body.AsSpan(at+10),(ushort)local.Port);
        }
        var encoded=wire.Encode(0,11,body);if(encoded.Length!=frame.Length)throw new InvalidDataException("Native endpoint translation changed the frame envelope");frame.AsSpan(0,16).CopyTo(encoded);return encoded;
    }
    private static (int,int,byte[]?) ProbePorts(byte[] frame,bool authenticated)
    {
        var bytes=ChannelUdpHello.Decode(frame);int at=4,first=12311,second=12312,keyOffset=-1;
        while(at<bytes.Length){
            ulong tag=ChannelUdpHello.ReadVarint(bytes,ref at);int field=checked((int)(tag>>3));
            switch(tag&7){
                case 0:ulong value=ChannelUdpHello.ReadVarint(bytes,ref at);if(field==13)first=checked((int)value);if(field==14)second=checked((int)value);break;
                case 2:
                    int size=checked((int)ChannelUdpHello.ReadVarint(bytes,ref at));
                    if(size<0||at>bytes.Length-size)throw new InvalidDataException("Truncated hello field");
                    if(authenticated&&field==ChannelUdpHello.RelayRegistrationField){
                        if(size!=PartyUdpRegistration.KeySize||keyOffset>=0)throw new InvalidDataException("Invalid relay registration field");
                        keyOffset=at;
                    }
                    at+=size;
                    break;
                case 1:at=checked(at+8);break;
                case 5:at=checked(at+4);break;
                default:throw new InvalidDataException("Unsupported hello field encoding");
            }
            if(at>bytes.Length)throw new InvalidDataException("Truncated hello field");
        }
        return(first,second,keyOffset<0?null:bytes.AsSpan(keyOffset,PartyUdpRegistration.KeySize).ToArray());
    }
    public void Dispose(){
        if(registrationKey is not null)System.Security.Cryptography.CryptographicOperations.ZeroMemory(registrationKey);
        wire.Dispose();
    }
}
