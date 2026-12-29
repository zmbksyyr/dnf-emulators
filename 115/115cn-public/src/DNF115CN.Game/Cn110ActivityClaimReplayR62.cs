using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

public sealed partial class Cn115ActivityEvents
{
    private ActivityClaimStatus ReplayStatus(long account, long character, int eventId, string edition,
        string claimKey, string fingerprint)
    {
        return store.IsClaimOwnerR118(account, character, eventId, edition, claimKey, fingerprint)
            ? ActivityClaimStatus.Replayed
            : ActivityClaimStatus.Conflict;
    }
}
