using System;
using System.Threading;
using System.Threading.Tasks;

namespace DNF115CN.Game.Protocol;

public sealed partial class Cn115QuestAdventure
{
    private async Task ReplayStoryClearR113Async(
        GameConnectionState connection,
        QuestAdventureState run,
        bool first,
        CancellationToken ct)
    {
        if (first || !run.Clear || run.Settled || run.Profile.Ordinary ||
            run.Profile.IsWeiyang || run.Profile.Quest == 0 || run.Legion != null)
        {
            return;
        }

        await Send(connection, 0, 31, Convert.FromHexString(run.Profile.ClearHex), ct);
    }
}
