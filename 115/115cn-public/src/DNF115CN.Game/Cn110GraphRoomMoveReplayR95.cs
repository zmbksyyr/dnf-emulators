using System;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;

namespace DNF115CN.Game.Protocol;

public sealed partial class Cn115QuestAdventure
{
    private sealed record Cn110GraphRoomMoveReceiptR95(int Room, byte Layered, short[]? Position, byte[]? NativePlacement = null);

    private static readonly ConditionalWeakTable<QuestAdventureState, Cn110GraphRoomMoveReceiptR95>
        Cn110GraphRoomMovesR95 = new();

    private static void RememberGraphRoomMoveR95(
        QuestAdventureState run,
        int room,
        byte layered,
        short[]? position,
        byte[]? nativePlacement = null)
    {
        if (!run.Profile.Ordinary || !run.Profile.UsesGraph || run.Profile.IsWeiyang)
        {
            return;
        }

        Cn110GraphRoomMovesR95.Remove(run);
        Cn110GraphRoomMovesR95.Add(
            run,
            new Cn110GraphRoomMoveReceiptR95(room, layered, position?.ToArray(), nativePlacement?.ToArray()));
    }

    private async Task<bool> ReplayGraphRoomMoveR95Async(
        GameConnectionState connection,
        QuestAdventureState run,
        byte[] request,
        CancellationToken ct)
    {
        if (!Cn110GraphRoomMovesR95.TryGetValue(run, out Cn110GraphRoomMoveReceiptR95? receipt) ||
            receipt.Room != run.Room || request.Length < 2 ||
            request[0] != run.CurrentRoom.Map.Prefix[0] ||
            request[1] != run.CurrentRoom.Map.Prefix[1])
        {
            return false;
        }

        await InstallRoom(
            connection, run, ct, receipt.Layered, receipt.Position?.ToArray(), forceFull: true, nativePlacement: receipt.NativePlacement);
        return true;
    }
}
