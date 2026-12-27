using System;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

public sealed partial class Cn115QuestAdventure
{
    private async Task ReplayCommittedGroundPickupR89Async(
        GameConnectionState connection,
        CharacterRecord character,
        byte[] reply,
        CancellationToken ct)
    {
        QuestAdventureState? run = connection.QuestAdventure;
        if (run == null) return;
        var pickupOwnerR1480 = Cn110TownReturnOwnershipR780.Capture(
            connection, run, character.AccountId, character.Id);
        if (!Cn110TownReturnOwnershipR780.Current(connection, pickupOwnerR1480)) return;
        await Send(connection, 0, 39, reply, ct);
        if (!Cn110TownReturnOwnershipR780.Current(connection, pickupOwnerR1480)) return;
        await Send(connection, 1, 43, Convert.FromHexString("01b2ce8d59400000"), ct);
        if (!Cn110TownReturnOwnershipR780.Current(connection, pickupOwnerR1480)) return;
        await _inventory.SendBagsAsync(connection, character, ct);
        if (!Cn110TownReturnOwnershipR780.Current(connection, pickupOwnerR1480)) return;

        if (_runtime?.RefreshCollections(character) ?? false)
        {
            await _progression.SendProgressAsync(connection, character, ct);
            if (!Cn110TownReturnOwnershipR780.Current(connection, pickupOwnerR1480)) return;
        }
    }
}
