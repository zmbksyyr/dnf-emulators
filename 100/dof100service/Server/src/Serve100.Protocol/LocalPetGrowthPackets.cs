using System.Buffers.Binary;

namespace Serve100.Protocol;

public static class LocalPetGrowthPackets
{
    // N102 -> 033FDC20. Mode0 has no conditional evolution tail.
    public static byte[] Experience(byte level,byte mode,uint experience)
    {
        if(level is <1 or >20||mode!=0)throw new ProtocolException("Pet growth notification is outside the verified non-evolution mode");
        byte[] body=new byte[6];body[0]=level;body[1]=mode;BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(2),experience);return body;
    }
}
