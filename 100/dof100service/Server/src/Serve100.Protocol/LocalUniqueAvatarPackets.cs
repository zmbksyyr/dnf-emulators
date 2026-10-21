namespace Serve100.Protocol;

public sealed record LocalUniqueAvatarRequest(int Mode,int Material,int First,int Second,int Target,uint Product,int Ability,int Season);
public static class LocalUniqueAvatarPackets
{
    // C1B772 F55A81..F55B93: opaque13B prefix followed by eight initialized I32 fields.
    public static LocalUniqueAvatarRequest Read(ReadOnlySpan<byte> body)
    {
        if(body.Length!=45)throw new ProtocolException("Unique avatar requires the matched45B request");
        var r=new PacketReader(body[13..]);
        var result=new LocalUniqueAvatarRequest(unchecked((int)r.U32()),unchecked((int)r.U32()),unchecked((int)r.U32()),
            unchecked((int)r.U32()),unchecked((int)r.U32()),r.U32(),unchecked((int)r.U32()),unchecked((int)r.U32()));
        if(result.Mode is <0 or >2||result.Material is <-1 or >479||result.First is <-1 or >479||result.Second is <-1 or >479
            ||result.Target is <-1 or >479||result.Product is 0 or uint.MaxValue||result.Ability is <0 or >=255||result.Season is <1 or >100)
            throw new ProtocolException("Unique avatar fields are outside native bounds");
        return result;
    }
    // ACK1787/33B16E0: common success + bool + result template I32 + result count I32.
    public static byte[] Accepted(bool upgraded,uint product,uint count)=>new PacketWriter(10).U8(1).U8(upgraded?(byte)1:(byte)0).U32(product).U32(count).Bytes();
    // Local UAV1 extension, consumed only by the matched launcher adapter.
    // The native10B prefix remains unchanged; this is not an original protocol field.
    public static byte[] AcceptedAvatar(uint product,ushort ability)=>ability>=255
        ?throw new ProtocolException("Invalid unique avatar preview ability")
        :new PacketWriter(16).U8(1).U8(1).U32(product).U32(1).U32(0x31564155).U16(ability).Bytes();
    public static byte[] Rejected()=>[0,0,0];
    // N1929/3433780 reads exactly one I32 and updates the native account energy bar.
    public static byte[] Gauge(int value)=>value is <0 or >1000?throw new ProtocolException("Invalid unique avatar gauge"):new PacketWriter(4).U32((uint)value).Bytes();
}
