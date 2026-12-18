using System.Buffers.Binary;

namespace Dnf100.Multiplayer;

internal static class NativeRevisitProjection
{
    internal static byte[] Build(NativeDungeonRoom original,uint commonSeed,byte slot)
    {
        var cached=new byte[16];
        original.CopyLogical().AsSpan(0,13).CopyTo(cached);
        return Project(cached,original,commonSeed,slot);
    }

    // Actual dungeon-3 cached-room N29: 14-byte header, empty tail-group list,
    // native solo slot. It omits map, actors and passive objects entirely.
    internal static byte[] Project(byte[] body,NativeDungeonRoom original,uint commonSeed,byte slot)
    {
        var before=original.CopyLogical();
        if(body.Length!=16||body[13]!=0||body[14]!=0||slot is >3 and not NativeDungeonRoom.AllPartyMembers||!body.AsSpan(0,13).SequenceEqual(before.AsSpan(0,13)))throw new InvalidDataException("Native cached-room header differs from its admitted original room");
        var result=body.ToArray();BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(3),commonSeed);result[15]=slot;return result;
    }
}
