using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

internal static class Cn110ActivityCompletionReplayR67
{
    internal static bool CanResume(ActivityClaimStatus status) =>
        status is ActivityClaimStatus.Applied or ActivityClaimStatus.Replayed;

    // Spec progress has no per-run receipt of its own.  It may run only while the
    // outer completion receipt is being committed for the first time.  The weekly
    // clock, pass and play-task consumers each own a second durable receipt and are
    // therefore safe to revisit after the outer receipt is replayed.
    internal static bool AdvanceUnreceiptedProgress(ActivityClaimStatus status) =>
        status == ActivityClaimStatus.Applied;
}
