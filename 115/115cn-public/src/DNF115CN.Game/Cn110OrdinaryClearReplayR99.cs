using System;
using System.Threading;
using System.Threading.Tasks;

namespace DNF115CN.Game.Protocol;

public sealed partial class Cn115QuestAdventure
{
    private async Task ReplayOrdinaryClearR99Async(
        GameConnectionState connection,
        QuestAdventureState run,
        bool first,
        CancellationToken ct)
    {
        if (first || !run.Clear || run.Settled || !run.Profile.Ordinary ||
            run.Profile.IsWeiyang || run.Legion != null)
        {
            return;
        }

        if (run.Abyss != null)
        {
            byte[] complete = new byte[69];
            complete[68] = 1;
            await Send(connection, 0, AbyssNotiOpCodes(run.Profile.Id).State, complete, ct);
        }

        await Send(connection, 0, 31, Convert.FromHexString(run.Profile.ClearHex), ct);
    }
}
