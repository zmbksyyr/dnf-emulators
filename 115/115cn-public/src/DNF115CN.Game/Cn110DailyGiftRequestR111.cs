using System;
using System.Globalization;
using System.Security.Cryptography;

namespace DNF115CN.Game.Protocol.Handlers;

internal static class Cn110DailyGiftRequestR111
{
    internal static string Key(string day, long character, ReadOnlySpan<byte> requestIdentity)
    {
        if (!DateOnly.TryParseExact(day, "yyyy-MM-dd", CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.None, out _) || character <= 0 || requestIdentity.IsEmpty)
            throw new ArgumentException("Invalid daily gift request identity");
        return $"shop-gift:{day}:{character}:{Convert.ToHexString(SHA256.HashData(requestIdentity))}";
    }
}
