using System.Buffers.Binary;

namespace Serve100.Protocol.Native;

// All 21 captured bootstrap pairs share the same second. The second N2035
// following ACK1873 has its own send time. Counters are independent of the clock.
public static class NativeEventClock
{
    public static byte[] Project(ushort opcode,ReadOnlySpan<byte> template,uint now)
    {
        int offset=(opcode,template.Length) switch
        {
            (2035,376)=>105,
            (1981,952)=>4,
            _=>throw new ProtocolException("Unknown native event clock layout")
        };
        var body=template.ToArray();
        if(opcode==1981)
        {
            uint captured=BinaryPrimitives.ReadUInt32LittleEndian(template[offset..]);
            uint due=BinaryPrimitives.ReadUInt32LittleEndian(template[25..]);
            // Preserve the initial template interval. A completed timer has no deadline.
            if(due>captured)
                BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(25),checked(now+(due-captured)));
        }
        BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(offset),now);
        return body;
    }
}
