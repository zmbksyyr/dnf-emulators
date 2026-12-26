#nullable enable
using System;
using System.Security.Cryptography;
using System.Text.Json;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

public static class Cn110ActivityProjectionR150
{
    public static bool Committed(ActivityClaimStatus status) => (uint)status <= 1u;

    public static string TownFingerprint(int eventId, string edition, string key, object target) =>
        Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
        {
            Event = eventId,
            Edition = edition,
            key,
            target
        })));
}
