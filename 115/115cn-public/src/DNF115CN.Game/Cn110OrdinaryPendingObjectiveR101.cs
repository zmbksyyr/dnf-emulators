using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Protocol.Handlers;

namespace DNF115CN.Game.Protocol;

public sealed partial class Cn115QuestAdventure
{
    private async Task ReplayOrdinaryPendingObjectiveR101Async(
        GameConnectionState connection,
        QuestAdventureState run,
        CancellationToken ct)
    {
        byte[]? request = run.PendingObjectiveRequest;
        if (request == null || !run.Settled || !run.Profile.Ordinary ||
            run.Profile.IsWeiyang)
        {
            return;
        }

        var objectiveOwnerR1480 = Cn110TownReturnOwnershipR780.Capture(
            connection, run, connection.Session.AccountId.Value, connection.Session.SelectedCharacterId.Value);
        if (!Cn110TownReturnOwnershipR780.Current(connection, objectiveOwnerR1480)) return;

        await new Cn115QuestProgressHandler(_progression, _options)
            .HandleAsync(connection, request, ct);
        if (!Cn110TownReturnOwnershipR780.Current(connection, objectiveOwnerR1480)) return;
        run.PendingObjectiveRequest = null;
    }
}
