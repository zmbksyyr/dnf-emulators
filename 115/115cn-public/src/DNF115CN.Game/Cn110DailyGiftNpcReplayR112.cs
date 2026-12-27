using System;
using System.Globalization;
using System.Security.Cryptography;

namespace DNF115CN.Game.Protocol.Handlers;

internal static class Cn110DailyGiftNpcReplayR112
{
    internal static (string Key, string Fingerprint) Identity(
        string day, long character, string wireKey, ReadOnlySpan<byte> request)
    {
        if (!DateOnly.TryParseExact(day, "yyyy-MM-dd", CultureInfo.InvariantCulture,
                DateTimeStyles.None, out _) || character <= 0 || string.IsNullOrWhiteSpace(wireKey) || request.IsEmpty)
            throw new ArgumentException("Invalid NPC daily gift request identity");
        string fingerprint = Convert.ToHexString(SHA256.HashData(request));
        return ($"npc-gift:{day}:{character}:{wireKey}", fingerprint);
    }
}
