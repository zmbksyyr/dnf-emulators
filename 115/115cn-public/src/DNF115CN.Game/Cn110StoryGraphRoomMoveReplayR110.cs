using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;

namespace DNF115CN.Game.Protocol;

public sealed partial class Cn115QuestAdventure
{
    private sealed record Cn110StoryGraphRoomMoveReceiptR110(
        int Room,
        byte Layered,
        short[]? Position,
        byte[]? NativePlacement = null);

    private static readonly ConditionalWeakTable<QuestAdventureState, Cn110StoryGraphRoomMoveReceiptR110>
        Cn110StoryGraphRoomMovesR110 = new();

    private static void RememberStoryGraphRoomMoveR110(
        QuestAdventureState run,
        int room,
        byte layered,
        short[]? position,
        byte[]? nativePlacement = null)
    {
        if (run.Profile.Ordinary || !run.Profile.UsesGraph || run.Profile.IsWeiyang ||
            run.Profile.Quest == 0 || run.Legion != null)
        {
            return;
        }

        Cn110StoryGraphRoomMovesR110.Remove(run);
        Cn110StoryGraphRoomMovesR110.Add(
            run,
            new Cn110StoryGraphRoomMoveReceiptR110(room, layered, position?.ToArray(), nativePlacement?.ToArray()));
    }

    private async Task<bool> ReplayStoryGraphRoomMoveR110Async(
        GameConnectionState connection,
        QuestAdventureState run,
        byte[] request,
        CancellationToken ct)
    {
        if (!OwnsStoryPartyDeliveryR343(connection, run) || run.Loaded || run.Clear || run.Settled || request.Length < 11 || request[10] != 0 ||
            !Cn110StoryGraphRoomMovesR110.TryGetValue(run, out Cn110StoryGraphRoomMoveReceiptR110? receipt) ||
            receipt.Room != run.Room || request[0] != run.CurrentRoom.Map.Prefix[0] ||
            request[1] != run.CurrentRoom.Map.Prefix[1])
        {
            return false;
        }

        await InstallRoom(
            connection, run, ct, receipt.Layered, receipt.Position?.ToArray(), forceFull: true, nativePlacement: receipt.NativePlacement);
        ConfirmStoryPartyDeliveryR343(connection, run, StoryPartyWarpR343);
        return true;
    }
}
