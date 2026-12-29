using System.Security.Cryptography;
using System.Text.Json;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

internal static class Cn110PassRewardReplayR66
{
    internal static string Key(int tier, int level) => $"{(tier == 0 ? "free" : "paid")}:{level}";

    internal static string Fingerprint(PvfPassEvent pass, string key, PvfPassEvent.Reward reward) =>
        System.Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
        {
            Event = pass.Event,
            Edition = pass.Edition,
            key,
            reward
        })));

    internal static ActivityClaimStatus Replay(SqliteActivityEventStore store, long account, long character,
        PvfPassEvent pass, string key, PvfPassEvent.Reward reward)
    {
        string fingerprint = Fingerprint(pass, key, reward);
        return store.IsClaimOwnerR118(account, character, pass.Event, pass.Edition, key, fingerprint)
            ? ActivityClaimStatus.Replayed
            : ActivityClaimStatus.Conflict;
    }
}
