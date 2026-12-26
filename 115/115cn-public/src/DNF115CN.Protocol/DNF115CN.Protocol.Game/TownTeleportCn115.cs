using System;
using System.Buffers.Binary;

namespace DNF115CN.Protocol.Game;

public static class TownTeleportCn115
{
    public readonly record struct Request(uint Town, uint Area, ushort X, ushort Y, byte Direction);

    public enum ParseFailure
    {
        None,
        Length,
        Marker,
        Mode,
        Reserved,
        Area,
        Town,
        Position
    }

    public static bool TryParseRequest(ReadOnlySpan<byte> body, out Request request)
        => TryParseRequest(body, out request, out _);

    public static bool TryParseRequest(ReadOnlySpan<byte> body, out Request request, out ParseFailure failure)
    {
        request = default;
        failure = ParseFailure.None;
        if (body.Length != 32) { failure = ParseFailure.Length; return false; }
        if (BinaryPrimitives.ReadInt32LittleEndian(body) != -1) { failure = ParseFailure.Marker; return false; }
        if (body[17] != 5) { failure = ParseFailure.Mode; return false; }
        if (body.Slice(18).IndexOfAnyExcept((byte)0) >= 0) { failure = ParseFailure.Reserved; return false; }
        int area = BinaryPrimitives.ReadInt32LittleEndian(body.Slice(4));
        uint town = BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(8));
        // C462 carries its two town coordinates in network byte order.  The
        // surrounding selector fields are little-endian, which previously hid
        // this mixed-endian layout: 05 65 / 01 0F became 25861 / 3841 instead
        // of the plausible town position 1381 / 271.
        ushort x = BinaryPrimitives.ReadUInt16BigEndian(body.Slice(12));
        ushort y = BinaryPrimitives.ReadUInt16BigEndian(body.Slice(14));
        if (area < -1) { failure = ParseFailure.Area; return false; }
        if (town == 0) { failure = ParseFailure.Town; return false; }
        // Town coordinates are unsigned native fields.  The old 0x7ffe cap was
        // inferred from one successful capture and rejected legitimate world-map
        // destinations in the upper half of the UInt16 range.
        if (x == ushort.MaxValue || y == ushort.MaxValue) { failure = ParseFailure.Position; return false; }
        request = new Request(town, area < 0 ? 0u : checked((uint)area), x, y, body[16]);
        return true;
    }

    public static byte[] BuildTownArrival(Request request)
    {
        byte[] body = new byte[32];
        BinaryPrimitives.WriteUInt32LittleEndian(body, request.Town);
        BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(4), request.Area);
        BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(8), request.X);
        BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(10), request.Y);
        body[12] = request.Direction;
        return body;
    }

    public static byte[] Cooldown(uint seconds)
    {
        byte[] body = new byte[8] { 1, 3, 0, 0, 0, 0, 0, 0 };
        BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(2), seconds);
        return body;
    }

    public static byte[] Depart(ushort actor, uint cosmetic) => Effect(4, actor, cosmetic);
    public static byte[] Arrive(ushort actor, uint cosmetic) => Effect(5, actor, cosmetic);
    public static byte[] Accepted() => new byte[8] { 1, 0, 0, 0, 0, 0, 0, 0 };
    public static byte[] Rejected() => new byte[8];

    private static byte[] Effect(byte action, ushort actor, uint cosmetic)
    {
        byte[] body = new byte[16];
        body[0] = action;
        body[1] = 1;
        BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(2), actor);
        BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(4), cosmetic);
        return body;
    }
}
