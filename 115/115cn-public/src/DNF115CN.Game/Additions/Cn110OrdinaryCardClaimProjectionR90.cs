using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

public sealed partial class Cn115QuestAdventure
{
    private async Task PublishOrdinaryCardClaimR90Async(
        GameConnectionState connection,
        CharacterRecord character,
        CancellationToken ct)
    {
        if (_inventory != null)
        {
            await _inventory.SendBagsAsync(connection, character, ct);
        }

        if (_runtime != null)
        {
            _runtime.RefreshCollections(character);
            await _progression.SendProgressAsync(connection, character, ct);
        }
    }
}
