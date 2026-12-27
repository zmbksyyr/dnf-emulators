using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;

namespace DNF115CN.Game.Protocol;

public sealed partial class Cn115QuestAdventure
{
    private sealed record Cn110StoryMovieWarpReceiptR107(
        int Room,
        short[] Position,
        int? Movie,
        byte? MoveX,
        byte? MoveY,
        byte? TargetX = null,
        byte? TargetY = null,
        byte[]? NativePlacement = null,
        bool UseClientPlacement = false);

    private static readonly ConditionalWeakTable<QuestAdventureState, Cn110StoryMovieWarpReceiptR107>
        Cn110StoryMovieWarpsR107 = new();

    private static void RememberStoryMovieWarpR107(
        QuestAdventureState run,
        int room,
        short[] position,
        int? movie,
        byte[]? move,
        byte? targetX = null,
        byte? targetY = null,
        byte[]? nativePlacement = null,
        bool useClientPlacement = false)
    {
        Cn110StoryMovieWarpsR107.Remove(run);
        Cn110StoryMovieWarpsR107.Add(
            run,
            new Cn110StoryMovieWarpReceiptR107(
                room,
                position.ToArray(),
                movie,
                move?[0],
                move?[1],
                targetX,
                targetY,
                nativePlacement?.ToArray(),
                useClientPlacement));
    }

    private async Task<bool> ReplayStoryMovieWarpR107Async(
        GameConnectionState connection,
        QuestAdventureState run,
        int? movie,
        byte[]? move,
        CancellationToken ct)
    {
        if (!OwnsStoryPartyDeliveryR343(connection, run) || run.Loaded || run.Clear || run.Settled ||
            !Cn110StoryMovieWarpsR107.TryGetValue(run, out Cn110StoryMovieWarpReceiptR107? receipt) ||
            receipt.Room != run.Room)
        {
            return false;
        }

        bool sameMovie = movie.HasValue && receipt.Movie == movie &&
            receipt.MoveX == null && receipt.MoveY == null;
        bool sameMove = move is { Length: 128 } && move[10] == 0 && receipt.Movie == null &&
            receipt.MoveX == move[0] && receipt.MoveY == move[1];
        if (!sameMovie && !sameMove)
        {
            return false;
        }

        await InstallRoom(connection, run, ct, 0, receipt.Position.ToArray(), forceFull: true);
        ConfirmStoryPartyDeliveryR343(connection, run, StoryPartyWarpR343);
        return true;
    }
}
