using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace Dnf100.Multiplayer;

// Fields verified against the 100 client's CHANNELINFO parser and its two
// NoPack probe-address lists. Other fields, including cipher keys, stay intact.
internal static class ChannelUdpHello
{
    internal const int RelayRegistrationField = 30120;

    internal static byte[] Enrich(byte[] frame,string address,int firstPort,int secondPort,byte[]? registrationKey=null)
    {
        if(!IPAddress.TryParse(address,out var ip)||ip.AddressFamily!=AddressFamily.InterNetwork||ip.Equals(IPAddress.Any)||firstPort is <1 or >65535||secondPort is <1 or >65535)
            throw new ArgumentException("Concrete IPv4 probe endpoints required");
        var material=NativeWire.ReadHelloMaterial(frame);
        System.Security.Cryptography.CryptographicOperations.ZeroMemory(material);
        byte[] plain=Decode(frame);int cursor=4;
        using var message=new MemoryStream();
        while(cursor<plain.Length){
            int start=cursor;ulong tag=ReadVarint(plain,ref cursor);int field=checked((int)(tag>>3));
            if(field==0)throw new InvalidDataException("Invalid protobuf field");
            switch(tag&7){
                case 0:ReadVarint(plain,ref cursor);break;
                case 1:Skip(8);break;
                case 2:Skip(checked((int)ReadVarint(plain,ref cursor)));break;
                case 5:Skip(4);break;
                default:throw new InvalidDataException("Unsupported protobuf wire type");
            }
            if(field is not (12 or 13 or 14 or 30001 or RelayRegistrationField))message.Write(plain,start,cursor-start);
        }
        var text=Encoding.ASCII.GetBytes(ip.ToString());
        String(12);Number(13,firstPort);Number(14,secondPort);String(30001);
        if(registrationKey is not null){
            if(registrationKey.Length!=PartyUdpRegistration.KeySize)throw new ArgumentException("Invalid UDP registration key size");
            WriteVarint(message,(RelayRegistrationField<<3)|2);
            WriteVarint(message,(ulong)registrationKey.Length);
            message.Write(registrationKey);
        }
        return Encode(frame,message.ToArray());

        void Skip(int length){if(length<0||length>plain.Length-cursor)throw new InvalidDataException("Truncated protobuf field");cursor+=length;}
        void String(int field){WriteVarint(message,(ulong)((field<<3)|2));WriteVarint(message,(ulong)text.Length);message.Write(text);}
        void Number(int field,int value){WriteVarint(message,(ulong)(field<<3));WriteVarint(message,(ulong)value);}
    }
    internal static byte[] Decode(byte[] frame)
    {
        if(frame.Length<20||BinaryPrimitives.ReadInt32LittleEndian(frame.AsSpan(3))!=frame.Length)throw new InvalidDataException("Invalid hello frame");
        var plain=frame.AsSpan(16).ToArray();
        for(int i=0;i<plain.Length;i++)plain[i]=(byte)(((plain[i]>>2)|(plain[i]<<6))^0xb5);
        if(BinaryPrimitives.ReadInt32LittleEndian(plain)!=plain.Length-4)throw new InvalidDataException("Invalid hello protobuf length");
        return plain;
    }
    internal static byte[] Encode(byte[] original,byte[] message)
    {
        var result=new byte[20+message.Length];original.AsSpan(0,16).CopyTo(result);
        BinaryPrimitives.WriteInt32LittleEndian(result.AsSpan(3),result.Length);
        BinaryPrimitives.WriteInt32LittleEndian(result.AsSpan(16),message.Length);message.CopyTo(result,20);
        for(int i=16;i<result.Length;i++){int n=result[i]^0xb5;result[i]=(byte)((n<<2)|(n>>6));}
        return result;
    }
    internal static ulong ReadVarint(byte[] bytes,ref int cursor)
    {
        ulong value=0;
        for(int shift=0;shift<64;shift+=7){
            if(cursor>=bytes.Length)throw new InvalidDataException("Truncated varint");
            byte b=bytes[cursor++];if(shift==63&&b>1)throw new InvalidDataException("Varint overflow");
            value|=(ulong)(b&127)<<shift;if(b<128)return value;
        }
        throw new InvalidDataException("Oversized varint");
    }
    internal static void WriteVarint(Stream stream,ulong value){while(value>=128){stream.WriteByte((byte)(value|128));value>>=7;}stream.WriteByte((byte)value);}
}
