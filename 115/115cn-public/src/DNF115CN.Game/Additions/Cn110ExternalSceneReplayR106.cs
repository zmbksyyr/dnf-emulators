using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;

namespace DNF115CN.Game.Protocol;

public sealed partial class Cn115QuestAdventure
{
    private sealed record Cn110ExternalSceneReceiptR106(
        int Room,
        byte SourceX,
        byte SourceY,
        short[] Position);

    private static readonly ConditionalWeakTable<QuestAdventureState, Cn110ExternalSceneReceiptR106>
        Cn110ExternalScenesR106 = new();

    private static void RememberExternalSceneR106(
        QuestAdventureState run,
        int room,
        byte sourceX,
        byte sourceY,
        short[] position)
    {
        Cn110ExternalScenesR106.Remove(run);
        Cn110ExternalScenesR106.Add(
            run,
            new Cn110ExternalSceneReceiptR106(room, sourceX, sourceY, position.ToArray()));
    }

    private async Task<bool> ReplayExternalSceneR106Async(
        GameConnectionState connection,
        QuestAdventureState run,
        byte[] request,
        CancellationToken ct)
    {
        if (run.Loaded || run.Clear || run.Settled || request.Length != 128 || request[10] != 1 ||
            !Cn110ExternalScenesR106.TryGetValue(run, out Cn110ExternalSceneReceiptR106? receipt) ||
            receipt.Room != run.Room || request[0] != receipt.SourceX || request[1] != receipt.SourceY)
        {
            return false;
        }

        await InstallRoom(connection, run, ct, 0, receipt.Position.ToArray(), forceFull: true);
        return true;
    }
}
