using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;

namespace DNF115CN.Game.Protocol;

public sealed partial class Cn115QuestAdventure
{
    private sealed record Cn110StoryLayerMoveReceiptR111(
        int Room,
        int Layer,
        byte Layered,
        short[] Position,
        byte[]? NativePlacement = null);

    private static readonly ConditionalWeakTable<QuestAdventureState, Cn110StoryLayerMoveReceiptR111>
        Cn110StoryLayerMovesR111 = new();

    private static void RememberStoryLayerMoveR111(
        QuestAdventureState run,
        int room,
        int layer,
        byte layered,
        short[] position,
        byte[]? nativePlacement = null)
    {
        if (run.Profile.Ordinary || !run.Profile.UsesGraph || run.Profile.IsWeiyang ||
            run.Profile.Quest == 0 || run.Legion != null)
        {
            return;
        }

        Cn110StoryLayerMovesR111.Remove(run);
        Cn110StoryLayerMovesR111.Add(
            run,
            new Cn110StoryLayerMoveReceiptR111(room, layer, layered, position.ToArray(), nativePlacement?.ToArray()));
    }

    private async Task<bool> ReplayStoryLayerMoveR111Async(
        GameConnectionState connection,
        QuestAdventureState run,
        byte[] request,
        CancellationToken ct)
    {
        if (!OwnsStoryPartyDeliveryR343(connection, run) || run.Loaded || run.Clear || run.Settled || request.Length < 11 || request[10] != 1 ||
            !Cn110StoryLayerMovesR111.TryGetValue(run, out Cn110StoryLayerMoveReceiptR111? receipt) ||
            receipt.Room != run.Room || receipt.Layer != run.Layer ||
            request[0] != run.CurrentRoom.Map.Prefix[0] ||
            request[1] != run.CurrentRoom.Map.Prefix[1])
        {
            return false;
        }

        await InstallRoom(
            connection, run, ct, receipt.Layered, receipt.Position.ToArray(), forceFull: true, nativePlacement: receipt.NativePlacement);
        ConfirmStoryPartyDeliveryR343(connection, run, StoryPartyWarpR343);
        return true;
    }
}
