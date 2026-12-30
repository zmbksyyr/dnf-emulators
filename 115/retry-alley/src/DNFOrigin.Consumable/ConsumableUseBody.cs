using System.Buffers.Binary;

namespace DNFOrigin.Consumable;






public static class ConsumableUseBody
{
    public const int Length = 16;

    /// <summary>Decodes the body; returns false for a layout the client never sends (non-zero tail).</summary>
    public static bool TryParse(ReadOnlySpan<byte> body, out int slot, out byte space, out uint instance, out uint item)
    {
        slot = 0;
        space = 0;
        instance = 0;
        item = 0;
        if (body.Length != Length)
        {
            return false;
        }
        for (var i = 11; i < Length; i++)
        {
            if (body[i] != 0)
            {
                return false;
            }
        }
        slot = BinaryPrimitives.ReadInt16LittleEndian(body);
        space = body[2];
        instance = BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(3));
        item = BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(7));
        return item != 0 && item != uint.MaxValue;
    }

    /// <summary>Builds a request from a decoded body plus the session facts the handler already has.</summary>
    public static bool TryCreateRequest(
        ReadOnlySpan<byte> body,
        string idempotencyKey,
        long accountId,
        long characterId,
        int characterLevel,
        string job,
        string place,
        out ConsumableUseRequest request)
    {
        request = null!;
        if (!TryParse(body, out var slot, out var space, out _, out var item))
        {
            return false;
        }
        request = new ConsumableUseRequest(idempotencyKey, accountId, characterId, item, slot, space, 1, characterLevel, job, place);
        return true;
    }
}
