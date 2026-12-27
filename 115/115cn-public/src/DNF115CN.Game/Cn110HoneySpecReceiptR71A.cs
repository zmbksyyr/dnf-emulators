using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

public sealed partial class Cn115ActivityEvents
{
    private const string HoneySpecContentR71A = "activity313-daily";

    private Task RecordHoneySpecR71AAsync(
        GameConnectionState connection,
        CharacterRecord character,
        string day,
        uint index,
        CancellationToken ct)
    {
        Cn115SpecEvents? specs = SpecEvents;
        if (specs is null || string.IsNullOrWhiteSpace(day))
            return Task.CompletedTask;

        return specs.RecordCompletionAsync(
            connection, character,
            "affected by other event", [313, 1],
            HoneySpecContentR71A, $"{day}:{index}", ct);
    }

    private async Task ReplayHoneySpecsR71AAsync(
        GameConnectionState connection,
        CharacterRecord character,
        string edition,
        HoneyState state,
        int tierCount,
        CancellationToken ct)
    {
        Cn110ActivityProjectionBatchR880 batchR880 =
            store.CaptureProjectionBatchR880(character.AccountId, character.Id, 313, edition);
        int claimed = System.Math.Clamp(state.DailyClaimed, 0, tierCount);
        foreach (string keyR880 in batchR880.ClaimKeys)
        {
            string[] partsR880 = keyR880.Split(':');
            if (partsR880.Length == 3 && partsR880[0] == "daily" &&
                partsR880[1] == state.Day && uint.TryParse(partsR880[2], out uint indexR880) &&
                indexR880 < claimed)
                await RecordHoneySpecR71AAsync(connection, character, state.Day, indexR880, ct);
        }
        store.AdvanceProjectionBatchR880(batchR880, 1, false,
            Clock.GetUtcNow().ToUnixTimeSeconds());
    }

    private static bool HoneySpecCommittedR71A(ActivityClaimStatus status) =>
        status is ActivityClaimStatus.Applied or ActivityClaimStatus.Replayed;
}
