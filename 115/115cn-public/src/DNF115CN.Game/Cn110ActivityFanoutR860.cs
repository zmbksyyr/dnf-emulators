using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

/// <summary>
/// Opens and advances the durable outer completion projection used by the
/// ordinary, story and raid fan-outs.  The actual rewards remain owned by the
/// existing consumer transactions; this lease records only which independently
/// receipted consumer has already converged.
/// </summary>
internal static class Cn110ActivityFanoutR860
{
    internal readonly record struct Lease(
        Cn115ActivityEvents Receipts,
        CharacterRecord Owner,
        string Content,
        string Run,
        int Stage);

    internal static bool TryOpen(
        Cn115ActivityEvents? receipts,
        CharacterRecord owner,
        string content,
        string? run,
        out Lease lease)
    {
        lease = default;
        if (receipts is null || string.IsNullOrWhiteSpace(run))
            return false;

        ActivityClaimStatus status = receipts.ClaimContentCompletion(owner, content, run);
        if (!Cn110ActivityCompletionReplayR67.CanResume(status))
            return false;

        lease = new Lease(receipts, owner, content, run,
            receipts.CompletionProjectionStageR840(owner, content, run));
        return true;
    }

    internal static bool Pending(in Lease lease, int stage) => lease.Stage < stage;

    internal static void Advance(in Lease lease, int stage) =>
        lease.Receipts.AdvanceCompletionProjectionR840(
            lease.Owner, lease.Content, lease.Run, stage);

    internal static bool Complete(in Lease lease, int requiredStage) =>
        lease.Receipts.CompleteCompletionProjectionR840(
            lease.Owner, lease.Content, lease.Run, requiredStage);
}
