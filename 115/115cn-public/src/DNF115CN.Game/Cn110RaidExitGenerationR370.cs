#nullable enable
using System.Linq;

namespace DNF115CN.Game.Protocol;

public sealed partial class Cn115LegacyRaidPreparation
{
    private void CompleteLegacyExitStateR370(string id)
    {
        foreach (var key in deliveries.Keys.Where(key => key.Run == id).ToArray())
            deliveries.Remove(key);
        foreach (var key in results.Keys.Where(key => key.Run == id).ToArray())
            results.Remove(key);
        CompleteLegacyRecoveryR168(id);
    }
}

public sealed partial class Cn115RaidPreparation
{
    private void CompleteModernExitStateR370(string id)
    {
        foreach (var key in delivery.Keys.Where(key => key.Item1 == id).ToArray())
            delivery.Remove(key);
        foreach (var key in roomReturns.Keys.Where(key => key.Run == id).ToArray())
            roomReturns.Remove(key);
        inaePartyRostersR111.Remove(id);
    }
}
