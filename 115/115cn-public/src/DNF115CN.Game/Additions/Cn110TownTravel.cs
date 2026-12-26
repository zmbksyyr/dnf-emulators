using System;
using System.Buffers.Binary;

namespace DNF115CN.Game.Protocol;

public static class Cn110TownTravel
{
    public static bool HasPortalArrivalMarker(byte[] trailer) =>
        trailer is { Length: Cn115TownMovementRequests.SetUserAreaTrailerLength } && trailer[^1] == 5;

    public static bool MatchesSource(ReadOnlySpan<byte> trailer, uint town, uint area) =>
        trailer.Length >= 8 && BinaryPrimitives.ReadUInt32LittleEndian(trailer) == town &&
        BinaryPrimitives.ReadUInt16LittleEndian(trailer.Slice(4)) == area;
}
