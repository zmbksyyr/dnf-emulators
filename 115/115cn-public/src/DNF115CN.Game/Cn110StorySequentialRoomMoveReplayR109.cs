using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

public sealed partial class Cn115QuestAdventure
{
    private async Task<bool> ReplayStorySequentialRoomMoveR109Async(
        GameConnectionState connection,
        QuestAdventureState run,
        byte[] request,
        CancellationToken ct)
    {
        if (run.Profile.Ordinary || run.Profile.UsesGraph || run.Profile.IsWeiyang ||
            run.Profile.Quest == 0 || run.Loaded || run.Clear || run.Settled || request.Length < 2)
        {
            return false;
        }

        StartMapCn115.Body current = run.CurrentRoom.Map;
        if (request[0] != current.Prefix[0] || request[1] != current.Prefix[1])
        {
            return false;
        }

        await InstallRoom(connection, run, ct, 0, null, forceFull: true);
        return true;
    }
}
