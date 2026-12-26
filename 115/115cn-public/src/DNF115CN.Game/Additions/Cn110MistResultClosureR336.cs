#nullable enable
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.SpecialDungeons;

namespace DNF115CN.Game.Protocol;

public sealed partial class Cn115RaidPreparation
{
    /// <summary>
    /// Returns a no-auction Mist run only after the existing R118 per-member
    /// acknowledgements have advanced its durable state to Complete.
    /// Auction runs remain owned by the existing auction departure path.
    /// </summary>
    private async Task<bool> CompleteMistResultR336Async(
        ModernRaidRun run, string id, CancellationToken ct)
    {
        if (run.RaidId != 11 || run.HasAuction || !run.Closed ||
            run.State != ModernRaidRun.RunState.Complete ||
            run.Participants.Any(character =>
                !run.Acknowledgements.Contains(character) &&
                !run.Members.Single(member => member.Character == character).Expired))
            return false;

        Cn115RaidDirectory.Snapshot? recruitment = raids.ReturnToRecruitment(run);
        active.Remove(id);
        CompleteModernExitStateR370(id);
        if (recruitment != null)
            await DeliverRecruitmentRosterR88(recruitment, ct);
        return true;
    }
}
