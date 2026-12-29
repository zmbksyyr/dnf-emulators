using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;

namespace DNF115CN.Protocol.Game;

/// <summary>
/// Current-client C189 wire geometry and representable row projection.
/// S2C 144F80430 -> 142E4B610 -> manager mode2 / 1414EA9A0.
/// Query ownership remains a server policy, separate from these proven copy ranges.
/// </summary>
public static class AuctionList189Cn115
{
    public const int RowSize = 245;
    public const int CommonRowSize = 258;
    // The dispatcher reads u16, but BOTH UI consumers narrow it to u8.
    // A larger response would silently discard rows in this exact client.
    public const int MaximumRows = byte.MaxValue;

    // Source coordinates exclude the 16-byte std::list node header.
    // 1414EB2C6..1414EB3D3: row237 is common250, NOT common254.
    private static readonly (int Wire, int Common, int Length)[] Ranges =
    {
        (0, 0, 8), (8, 9, 4), (12, 13, 4), (16, 21, 1),
        (17, 22, 186), (203, 208, 30), (233, 238, 4),
        (237, 250, 4), (241, 17, 4)
    };

    /// <summary>Current selector0 sender plus op189's zero-filled block8 suffix.</summary>
    public static bool IsOrdinaryRequest(ReadOnlySpan<byte> body) =>
        (body.Length == 1 || body.Length == 8) && body.IndexOfAnyExcept((byte)0) < 0;

    /// <summary>Encode only bytes whose copy provenance is established.</summary>
    public static byte[] FromCommon(ReadOnlySpan<byte> common)
    {
        if (common.Length != CommonRowSize)
            throw new InvalidDataException("C189 common row must be 258 bytes");
        // No wire source is proven for common8, common242..249, common254..257.
        // Reject nonzero values rather than silently losing metadata or claiming
        // the native client initializes these fields to the local zero policy.
        if (common[8] != 0 || common.Slice(242, 8).IndexOfAnyExcept((byte)0) >= 0
            || common.Slice(254, 4).IndexOfAnyExcept((byte)0) >= 0)
            throw new InvalidDataException("C189 common row has unrepresentable metadata");
        byte[] wire = new byte[RowSize];
        foreach (var range in Ranges)
            common.Slice(range.Common, range.Length).CopyTo(wire.AsSpan(range.Wire));
        return wire;
    }

    /// <summary>Project the verified wire bytes, zeroing only local unknown slots.</summary>
    public static byte[] ToCommon(ReadOnlySpan<byte> wire)
    {
        if (wire.Length != RowSize)
            throw new InvalidDataException("C189 wire row must be 245 bytes");
        byte[] common = new byte[CommonRowSize];
        foreach (var range in Ranges)
            wire.Slice(range.Wire, range.Length).CopyTo(common.AsSpan(range.Common));
        return common;
    }

    /// <summary>Includes the C1 dispatcher success byte, not cipher block padding.</summary>
    public static byte[] BuildSuccess(byte mode, IReadOnlyList<byte[]> rows)
    {
        ArgumentNullException.ThrowIfNull(rows);
        if (mode > 1 || rows.Count > MaximumRows)
            throw new InvalidDataException("C189 mode/count exceeds the exact UI consumer");
        byte[] response = new byte[checked(4 + rows.Count * RowSize)];
        response[0] = 1;
        response[1] = mode;
        BinaryPrimitives.WriteUInt16LittleEndian(response.AsSpan(2), (ushort)rows.Count);
        for (int i = 0; i < rows.Count; i++)
        {
            if (rows[i]?.Length != RowSize)
                throw new InvalidDataException("C189 row must be 245 bytes");
            rows[i].CopyTo(response, 4 + i * RowSize);
        }
        return response;
    }
}
