using System.Linq;
using DNF115CN.Game.SpecialDungeons;

namespace DNF115CN.Game.Protocol;

public sealed partial class Cn115RaidPreparation
{
    // Native 1.1.0 Advance (D30400) checks both the already-closed and newly-closed
    // snapshots. Release only the directory entry for this run, after everyone expired.
    private bool ReleaseExpiredClosedRaid(ModernRaidRun? run, string id)
    {
        if (run is null || !run.Closed || run.Id.ToString("N") != id
            || !run.Members.All(member => member.Expired))
            return false;

        raids.ReleaseRun(id);
        active.Remove(id);
        return true;
    }
}
