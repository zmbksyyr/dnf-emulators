using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;

namespace DNF115CN.Game.Protocol;

public sealed partial class Cn115QuestAdventure
{
    private sealed record Cn110LayerMoveReceiptR96(
        int Room,
        int Layer,
        byte Layered,
        short[] Position,
        byte[]? NativePlacement = null);

    private static readonly ConditionalWeakTable<QuestAdventureState, Cn110LayerMoveReceiptR96>
        Cn110LayerMovesR96 = new();

    private static void RememberLayerMoveR96(
        QuestAdventureState run,
        int room,
        int layer,
        byte layered,
        short[] position,
        byte[]? nativePlacement = null)
    {
        if (!run.Profile.Ordinary || !run.Profile.UsesGraph || run.Profile.IsWeiyang)
        {
            return;
        }

        Cn110LayerMovesR96.Remove(run);
        Cn110LayerMovesR96.Add(
            run,
            new Cn110LayerMoveReceiptR96(room, layer, layered, position.ToArray(), nativePlacement?.ToArray()));
    }

    private async Task<bool> ReplayLayerMoveR96Async(
        GameConnectionState connection,
        QuestAdventureState run,
        byte[] request,
        CancellationToken ct)
    {
        if (!Cn110LayerMovesR96.TryGetValue(run, out Cn110LayerMoveReceiptR96? receipt) ||
            receipt.Room != run.Room || receipt.Layer != run.Layer || request.Length < 11 ||
            request[10] != 1 || request[0] != run.CurrentRoom.Map.Prefix[0] ||
            request[1] != run.CurrentRoom.Map.Prefix[1])
        {
            return false;
        }

        await InstallRoom(
            connection, run, ct, receipt.Layered, receipt.Position.ToArray(), forceFull: true, nativePlacement: receipt.NativePlacement);
        return true;
    }
}
