using System.Buffers.Binary;
using System.Net.Sockets;
using System.Reflection;
using System.Reflection.Emit;

namespace Dnf100.Multiplayer;

// This adapter reuses the supplied 100-version cipher implementation. It does
// not assume that 90-version message layouts are compatible with version 100.
internal sealed class NativeWire : IDisposable
{
    private readonly object context;
    private readonly Func<object,ushort,byte[],byte[]> decrypt;
    private readonly MethodInfo build;
    private readonly Dictionary<int,IExtraCipher> extra;

    public NativeWire(byte[] material)
    {
        var assembly=Assembly.Load("DfoServer");
        var type=assembly.GetType("DfoServer.Network.Client100GameCipherContext",true)!;
        var mode=assembly.GetType("DfoServer.Network.Client100WireMode",true)!;
        var flags=BindingFlags.NonPublic|BindingFlags.Public|BindingFlags.Instance|BindingFlags.Static;
        var span=typeof(ReadOnlySpan<byte>);
        var spanConstructor=span.GetConstructor([typeof(byte[])])!;
        var constructor=type.GetConstructor(flags,null,[span,mode],null)!;
        var factory=new DynamicMethod("Create100Cipher",typeof(object),[typeof(byte[])],type.Module,true);
        var il=factory.GetILGenerator();
        il.Emit(OpCodes.Ldarg_0);il.Emit(OpCodes.Newobj,spanConstructor);
        il.Emit(OpCodes.Ldc_I4,Convert.ToInt32(Enum.Parse(mode,"Encrypted")));
        il.Emit(OpCodes.Newobj,constructor);il.Emit(OpCodes.Ret);
        context=factory.CreateDelegate<Func<byte[],object>>()(material);
        var decoder=type.GetMethod("Decrypt",flags,null,[typeof(ushort),span],null)!;
        var wrapper=new DynamicMethod("Decode100Body",typeof(byte[]),[typeof(object),typeof(ushort),typeof(byte[])],type.Module,true);
        il=wrapper.GetILGenerator();il.Emit(OpCodes.Ldarg_0);il.Emit(OpCodes.Castclass,type);
        il.Emit(OpCodes.Ldarg_1);il.Emit(OpCodes.Ldarg_2);il.Emit(OpCodes.Newobj,spanConstructor);
        il.Emit(OpCodes.Call,decoder);il.Emit(OpCodes.Ret);
        decrypt=wrapper.CreateDelegate<Func<object,ushort,byte[],byte[]>>();
        var builder=assembly.GetType("DfoServer.Network.Builders.Client100GamePacketBuilder",true)!;
        build=builder.GetMethod("A",flags,null,[type,typeof(byte),typeof(ushort),typeof(byte[])],null)!;
        extra=new(){[6]=new KasumiCipher(material.AsSpan(150,16)),[9]=new AnubisCipher(material.AsSpan(238,16)),[11]=new KhazadCipher(material.AsSpan(262,16)),[13]=new Multi2Cipher(material.AsSpan(294,40))};
    }

    public byte[] Encode(byte packetClass,ushort opcode,byte[] body)
    {
        if(!extra.TryGetValue(opcode%14,out var cipher))return (byte[])build.Invoke(null,[context,packetClass,opcode,body])!;
        var padded=new byte[(body.Length+cipher.BlockSize-1)/cipher.BlockSize*cipher.BlockSize];body.CopyTo(padded,0);
        var encrypted=cipher.Transform(padded,true);var frame=new byte[16+encrypted.Length];frame[0]=packetClass;
        BinaryPrimitives.WriteUInt16LittleEndian(frame.AsSpan(1),opcode);BinaryPrimitives.WriteInt32LittleEndian(frame.AsSpan(3),frame.Length);encrypted.CopyTo(frame,16);return frame;
    }

    public byte[] Decode(ushort opcode,ReadOnlySpan<byte> encrypted)
    {
        // Ordinary typed packets are zero-padded to the cipher block boundary.
        // Their own field schemas determine the meaningful length; stripping
        // trailing zeroes would corrupt legitimate fields.
        return extra.TryGetValue(opcode%14,out var cipher)?cipher.Transform(encrypted,false):decrypt(context,opcode,encrypted.ToArray());
    }

    // N13 uses Multi2; N14 uses the native 16-byte block cipher.
    internal static bool HasInventoryPadding(ushort opcode,ReadOnlySpan<byte> body,int logical)
    {
        int paddingMask=opcode==14?15:7;
        return body.Length==((logical+paddingMask)&~paddingMask)&&body[logical..].IndexOfAnyExcept((byte)0)<0;
    }

    public byte[] EncodeRequest(ushort opcode,ushort sequence,byte[] logicalBody)
    {
        var notification=Encode(1,opcode,logicalBody);
        var padded=new byte[notification.Length-16];logicalBody.CopyTo(padded,0);
        var request=new byte[13+padded.Length];request[0]=1;
        BinaryPrimitives.WriteUInt16LittleEndian(request.AsSpan(1),opcode);
        BinaryPrimitives.WriteInt32LittleEndian(request.AsSpan(3),request.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(request.AsSpan(7),RequestChecksum(sequence,padded));
        BinaryPrimitives.WriteUInt16LittleEndian(request.AsSpan(11),sequence);
        notification.AsSpan(16).CopyTo(request.AsSpan(13));return request;
    }

    public static uint RequestChecksum(ushort sequence,ReadOnlySpan<byte> body)
    {
        uint crc=uint.MaxValue;
        Add((byte)sequence);Add((byte)(sequence>>8));foreach(byte b in body)Add(b);
        return ~crc;
        void Add(byte b){crc^=b;for(int i=0;i<8;i++)crc=(crc>>1)^((crc&1)!=0?1303941417u:0);}
    }

    public static async Task<byte[]> ReadFrame(Stream stream,CancellationToken token)
    {
        var prefix=new byte[7];await stream.ReadExactlyAsync(prefix,token);
        int length=BinaryPrimitives.ReadInt32LittleEndian(prefix.AsSpan(3));
        if(length<16||length>4*1024*1024)throw new InvalidDataException("Invalid game frame length");
        var frame=new byte[length];prefix.CopyTo(frame,0);
        await stream.ReadExactlyAsync(frame.AsMemory(7),token);return frame;
    }

    public static byte[] ReadHelloMaterial(byte[] packet)
    {
        if(packet.Length<20||packet[0]!=0||BinaryPrimitives.ReadUInt16LittleEndian(packet.AsSpan(1))!=1)
            throw new InvalidDataException("Not the 100-version initial notification");
        var plain=packet.AsSpan(16).ToArray();
        for(int i=0;i<plain.Length;i++)plain[i]=(byte)((((plain[i]>>2)|(plain[i]<<6))&255)^0xb5);
        int length=BinaryPrimitives.ReadInt32LittleEndian(plain);
        if(length!=plain.Length-4)throw new InvalidDataException("Initial protobuf length differs");
        int cursor=4;byte[]? material=null;ulong commands=0,notifications=0;
        while(cursor<plain.Length)
        {
            ulong tag=Varint(plain,ref cursor);int field=checked((int)(tag>>3));
            switch(tag&7)
            {
                case 0:
                    ulong value=Varint(plain,ref cursor);
                    if(field==30004)commands=value;if(field==30005)notifications=value;break;
                case 2:
                    int size=checked((int)Varint(plain,ref cursor));
                    if(size<0||size>plain.Length-cursor)throw new InvalidDataException("Invalid initial field length");
                    if(field==3)material=plain.AsSpan(cursor,size).ToArray();cursor+=size;break;
                default:throw new InvalidDataException("Unrecognized initial protobuf field");
            }
        }
        if(material?.Length!=334||commands!=1931||notifications!=2120)
            throw new InvalidDataException("Unverified 100-version wire contract");
        return material;
    }

    private static ulong Varint(byte[] bytes,ref int cursor)
    {
        ulong value=0;
        for(int shift=0;shift<64;shift+=7){
            if(cursor>=bytes.Length)throw new InvalidDataException("Truncated protobuf");
            byte part=bytes[cursor++];value|=(ulong)(part&127)<<shift;if(part<128)return value;
        }
        throw new InvalidDataException("Oversized protobuf varint");
    }

    public void Dispose(){foreach(var cipher in extra.Values)cipher.Dispose();((IDisposable)context).Dispose();}
}
