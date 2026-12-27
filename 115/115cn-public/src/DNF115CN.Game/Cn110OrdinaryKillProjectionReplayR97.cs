using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

public sealed partial class Cn115QuestAdventure
{
    private async Task ReplayOrdinaryKillProjectionR97Async(
        GameConnectionState connection,
        CharacterRecord character,
        QuestAdventureState run,
        bool first,
        CancellationToken ct)
    {
        if (first || !run.Profile.Ordinary || run.Profile.IsWeiyang ||
            run.Legion != null || _inventory == null)
        {
            return;
        }

        // The kill transaction is already committed when SendGroundDeath runs.
        // A repeated death frame must only republish the resulting views.
        await _inventory.SendBagsAsync(connection, character, ct);
        if (run.Abyss == null && !run.Profile.DisableExperience && _ordinaryRewards != null)
        {
            await _progression.SendExperienceAsync(connection, character, ct);
        }
        _runtime?.RefreshCollections(character);
        await _progression.SendProgressAsync(connection, character, ct);
    }
}
