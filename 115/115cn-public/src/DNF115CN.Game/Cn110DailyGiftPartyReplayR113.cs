using System;
using System.Globalization;
using System.Security.Cryptography;

namespace DNF115CN.Game.Protocol.Handlers;

internal static class Cn110DailyGiftPartyReplayR113
{
    internal static (string Key, string Fingerprint) Identity(
        string day, long character, ReadOnlySpan<byte> request)
    {
        if (!DateOnly.TryParseExact(day, "yyyy-MM-dd", CultureInfo.InvariantCulture,
                DateTimeStyles.None, out _) || character <= 0 || request.IsEmpty)
            throw new ArgumentException("Invalid party daily gift request identity");
        string fingerprint = Convert.ToHexString(SHA256.HashData(request));
        return ($"party-gift:{day}:{character}:{fingerprint}", fingerprint);
    }

    internal static bool Committed(DNF115CN.Persistence.Cn110DailyGiftR47.PurchaseStatus status) =>
        status is DNF115CN.Persistence.Cn110DailyGiftR47.PurchaseStatus.Applied or
            DNF115CN.Persistence.Cn110DailyGiftR47.PurchaseStatus.Replayed;
}
