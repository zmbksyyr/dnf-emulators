using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;

namespace DNF115CN.Game.Protocol;

public sealed partial class Cn115QuestAdventure
{
    private sealed record Cn110StorySceneVisitReceiptR112(int Room, short[] Position);

    private static readonly ConditionalWeakTable<QuestAdventureState, Cn110StorySceneVisitReceiptR112>
        Cn110StorySceneVisitsR112 = new();

    private static void RememberStorySceneVisitR112(
        QuestAdventureState run,
        int room,
        short[] position)
    {
        if (run.Profile.Ordinary || !run.Profile.UsesGraph || run.Profile.IsWeiyang ||
            run.Profile.Quest == 0 || run.Legion != null)
        {
            return;
        }

        Cn110StorySceneVisitsR112.Remove(run);
        Cn110StorySceneVisitsR112.Add(
            run,
            new Cn110StorySceneVisitReceiptR112(room, position.ToArray()));
    }

    private async Task<bool> ReplayStorySceneVisitR112Async(
        GameConnectionState connection,
        QuestAdventureState run,
        byte[] request,
        CancellationToken ct)
    {
        if (!OwnsStoryPartyDeliveryR343(connection, run) || run.Loaded || run.Clear || run.Settled || request.Length < 11 || request[10] != 0 ||
            !Cn110StorySceneVisitsR112.TryGetValue(run, out Cn110StorySceneVisitReceiptR112? receipt) ||
            receipt.Room != run.Room || request[0] != run.CurrentRoom.Map.Prefix[0] ||
            request[1] != run.CurrentRoom.Map.Prefix[1])
        {
            return false;
        }

        await InstallRoom(connection, run, ct, 0, receipt.Position.ToArray(), forceFull: true);
        ConfirmStoryPartyDeliveryR343(connection, run, StoryPartyWarpR343);
        return true;
    }
}
