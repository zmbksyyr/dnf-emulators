using System.Buffers.Binary;
using System.Security.Cryptography;

namespace Dnf100.Multiplayer;

// The supplied Client100ChannelInfoPacketBuilder writes UTC Unix seconds in
// CHANNELINFO protobuf field 11. The unchanged hello is also sent to DNF.exe.
// Use that clock plus elapsed monotonic time, never the gateway's wall clock.
internal sealed class NativeChannelClock
{
    private readonly TimeProvider time;
    private readonly long received;
    internal uint HelloSeconds {get;}
    private NativeChannelClock(uint seconds,TimeProvider time)
    {HelloSeconds=seconds;this.time=time;received=time.GetTimestamp();}
    internal DateTimeOffset UtcNow
    {
        get
        {
            var elapsed=time.GetElapsedTime(received);
            if(elapsed<TimeSpan.Zero)throw new InvalidOperationException("Native connection clock moved backwards");
            return DateTimeOffset.FromUnixTimeSeconds(HelloSeconds)+elapsed;
        }
    }
    internal static uint ToWire(DateTimeOffset instant)
    {long seconds=instant.ToUnixTimeSeconds();if(seconds is <=0 or >uint.MaxValue)throw new InvalidDataException("Raid deadline is outside the client clock");return (uint)seconds;}
    internal static NativeChannelClock Read(byte[] hello,TimeProvider? time=null)
    {
        if(hello.Length<20||hello[0]!=0||BinaryPrimitives.ReadUInt16LittleEndian(hello.AsSpan(1))!=1)
            throw new InvalidDataException("Native clock requires CHANNELINFO");
        byte[] plain=ChannelUdpHello.Decode(hello);
        try
        {
            int at=4;ulong? seconds=null;
            while(at<plain.Length)
            {
                ulong tag=ChannelUdpHello.ReadVarint(plain,ref at);ulong field=tag>>3;
                if(field==0)throw new InvalidDataException("Invalid native clock field");
                if((tag&7)==0)
                {
                    ulong value=ChannelUdpHello.ReadVarint(plain,ref at);
                    if(field==11){if(seconds is not null)throw new InvalidDataException("Repeated native time");seconds=value;}
                }
                else
                {
                    if(field==11)throw new InvalidDataException("Native time field has wrong wire type");
                    int size=(tag&7) switch{1=>8,2=>checked((int)ChannelUdpHello.ReadVarint(plain,ref at)),5=>4,
                        _=>throw new InvalidDataException("Unknown native time field wire type")};
                    if(size<0||size>plain.Length-at)throw new InvalidDataException("Truncated native clock field");at+=size;
                }
            }
            if(seconds is not (>=1 and <=uint.MaxValue))throw new InvalidDataException("Native time is absent or out of range");
            return new((uint)seconds.Value,time??TimeProvider.System);
        }
        finally{CryptographicOperations.ZeroMemory(plain);}
    }
}
