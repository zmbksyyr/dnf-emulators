using System.Buffers.Binary;

namespace Serve100.Protocol;

public static class LocalDuelComboPackets
{
    public static byte Read(ReadOnlySpan<byte> body)
    {
        if(body.Length!=4||BinaryPrimitives.ReadUInt32LittleEndian(body)>=12)
            throw new ProtocolException("C403 requires one ordinary combination position");
        return body[0];
    }
    public static byte[] History(byte growth,ushort mask)
    {
        if(growth>5||mask==0)return [0];
        var indices=Enumerable.Range(0,12).Where(i=>(mask&(1<<i))!=0).Select(i=>(byte)i).ToArray();
        return [1,growth,(byte)indices.Length,..indices];
    }
}
