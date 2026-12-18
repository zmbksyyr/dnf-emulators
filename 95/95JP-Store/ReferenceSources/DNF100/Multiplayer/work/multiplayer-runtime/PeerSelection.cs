using System.Buffers.Binary;
namespace Dnf100.Multiplayer;
internal readonly record struct PeerSelection(ushort Target,byte Mode,uint Value0,ushort Value1,uint Value2)
{
    internal static bool TryRead(byte[] body,out PeerSelection value)
    {
        value=default;if(body.Length<7)return false;
        byte mode=body[2];int logical=mode is 0 or 10 or 12 or 15?13:mode is 1 or 4 or 13?11:7;
        if(body.Length<logical||body.AsSpan(logical).IndexOfAnyExcept((byte)0)>=0)return false;
        value=new(BinaryPrimitives.ReadUInt16LittleEndian(body),mode,BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(3)),logical==13?BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan(7)):(ushort)0,logical==13?BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(9)):logical==11?BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(7)):0);return true;
    }
    internal byte[] MenuNotice(bool partyPresent=false){var body=new byte[9];BinaryPrimitives.WriteUInt16LittleEndian(body,Target);body[2]=15;BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(3),Value0);BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(7),partyPresent?(ushort)0:ushort.MaxValue);return body;}
}
