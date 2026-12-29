using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;

namespace DNF115CN.Game.Protocol;

public sealed partial class Cn115QuestAdventure
{
    private sealed record Cn110SceneVisitReceiptR105(int Room, short[] Position);

    private static readonly ConditionalWeakTable<QuestAdventureState, Cn110SceneVisitReceiptR105>
        Cn110SceneVisitsR105 = new();

    private static void RememberSceneVisitR105(
        QuestAdventureState run,
        int room,
        short[] position)
    {
        if (!run.Profile.Ordinary || !run.Profile.UsesGraph || run.Profile.IsWeiyang)
        {
            return;
        }

        Cn110SceneVisitsR105.Remove(run);
        Cn110SceneVisitsR105.Add(
            run,
            new Cn110SceneVisitReceiptR105(room, position.ToArray()));
    }

    private async Task<bool> ReplaySceneVisitR105Async(
        GameConnectionState connection,
        QuestAdventureState run,
        byte[] request,
        CancellationToken ct)
    {
        if (run.Loaded || run.Clear || run.Settled || request.Length < 11 || request[10] != 0 ||
            !Cn110SceneVisitsR105.TryGetValue(run, out Cn110SceneVisitReceiptR105? receipt) ||
            receipt.Room != run.Room ||
            request[0] != run.CurrentRoom.Map.Prefix[0] ||
            request[1] != run.CurrentRoom.Map.Prefix[1])
        {
            return false;
        }

        await InstallRoom(connection, run, ct, 0, receipt.Position.ToArray(), forceFull: true);
        return true;
    }
}
