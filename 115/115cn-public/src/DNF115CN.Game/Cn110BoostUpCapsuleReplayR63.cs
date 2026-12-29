using System.Security.Cryptography;
using System.Text.Json;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

internal static class Cn110BoostUpCapsuleReplayR63
{
    internal static string Fingerprint(string edition, string key, ActivityRewardItem reward) =>
        System.Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
        {
            Event = Cn115BoostUpCapsules.Event,
            Edition = edition,
            key,
            reward
        })));

    internal static ActivityClaimStatus Replay(SqliteActivityEventStore store, long account, long character,
        string edition, string key, string fingerprint)
    {
        return store.IsClaimOwnerR118(account, character, Cn115BoostUpCapsules.Event, edition, key, fingerprint)
            ? ActivityClaimStatus.Replayed
            : ActivityClaimStatus.Conflict;
    }
}
