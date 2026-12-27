using System.Threading;
using System.Threading.Tasks;

namespace DNF115CN.Game.Protocol;

public sealed partial class Cn115QuestAdventure
{
    private async Task ReplayPendingOdysseyExitR103Async(
        GameConnectionState connection,
        QuestAdventureState run,
        CancellationToken ct)
    {
        byte[]? request = run.PendingOdysseyExitRequest;
        if (request == null || !run.Settled || !run.Profile.Ordinary ||
            run.Profile.IsWeiyang)
        {
            return;
        }

        var exitOwnerR1480 = connection.Session.ReadIdentity();
        if (exitOwnerR1480.Account != connection.Session.AccountId.Value ||
            exitOwnerR1480.Character != connection.Session.SelectedCharacterId.Value ||
            !connection.Session.Owns(exitOwnerR1480)) return;
        await HandleAsync(connection, 72, request, ct);
        if (!connection.Session.Owns(exitOwnerR1480)) return;
        if (Odyssey != null)
        {
            await Odyssey.ReconcileTownAsync(connection, request, _progression, ct);
            if (!connection.Session.Owns(exitOwnerR1480)) return;
        }
        run.PendingOdysseyExitRequest = null;
    }
}
