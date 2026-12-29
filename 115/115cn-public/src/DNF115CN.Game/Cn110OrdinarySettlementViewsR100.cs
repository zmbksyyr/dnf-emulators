using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

public sealed partial class Cn115QuestAdventure
{
    private async Task ReplayOrdinarySettlementViewsR100Async(
        GameConnectionState connection,
        CharacterRecord character,
        CancellationToken ct)
    {
        QuestAdventureState? run = connection.QuestAdventure;
        if (run == null) return;
        var viewOwnerR1480 = Cn110TownReturnOwnershipR780.Capture(
            connection, run, character.AccountId, character.Id);
        if (!Cn110TownReturnOwnershipR780.Current(connection, viewOwnerR1480)) return;
        if (Odyssey != null && character.IsOdyssey)
        {
            await Odyssey.SendProgressAsync(connection, character, ct);
            if (!Cn110TownReturnOwnershipR780.Current(connection, viewOwnerR1480)) return;
            if (_inventory != null)
            {
                await _inventory.SendBagsAsync(connection, character, ct);
                if (!Cn110TownReturnOwnershipR780.Current(connection, viewOwnerR1480)) return;
            }
        }

        Cn115Creatures? creatures = Settlement?.Creatures;
        if (creatures != null)
        {
            await creatures.SendListAsync(connection, character, ct);
            if (!Cn110TownReturnOwnershipR780.Current(connection, viewOwnerR1480)) return;
            await creatures.SendGrowthAsync(connection, character, ct);
            if (!Cn110TownReturnOwnershipR780.Current(connection, viewOwnerR1480)) return;
        }

        if (Settlement != null && ExplorerClub != null)
        {
            await ExplorerClub.SendSnapshotAsync(
                connection, character.AccountId, character.Id, ct);
            if (!Cn110TownReturnOwnershipR780.Current(connection, viewOwnerR1480)) return;
        }

        QuestRecord[] active = _progression.VisibleActive(character.AccountId, character.Id)
            .OrderBy(quest => quest.Id)
            .ToArray();
        if (active.Length != 0)
        {
            await Send(
                connection,
                0,
                291,
                QuestCompletionCn115.BuildProgress(
                    active.Select(quest => (quest.Id, quest.Remaining)).ToArray()),
                ct);
            if (!Cn110TownReturnOwnershipR780.Current(connection, viewOwnerR1480)) return;
        }
    }
}
