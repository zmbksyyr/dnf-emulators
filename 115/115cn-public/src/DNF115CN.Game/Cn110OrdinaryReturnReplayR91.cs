using System;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

public sealed partial class Cn115QuestAdventure
{
    private async Task ReplayOrdinaryReturnR91Async(
        GameConnectionState connection,
        CharacterRecord character,
        byte[] acknowledgement,
        CancellationToken ct)
    {
        QuestAdventureProfile profile = connection.PreviousQuestSettlement
            ?? throw new InvalidOperationException("Missing ordinary settlement return profile");
        if (!profile.Ordinary || profile.Rooms.Length == 0)
        {
            throw new InvalidOperationException("Invalid ordinary settlement return profile");
        }

        var ownerR704 = connection.Session.ReadIdentity();
        bool CurrentR704() => ownerR704.Account == character.AccountId && ownerR704.Character == character.Id &&
            connection.Session.Owns(ownerR704) && !connection.Disconnected.IsCancellationRequested;
        if (!CurrentR704()) return;
        await Send(connection, 1, 72, acknowledgement, ct);
        if (!CurrentR704()) return;
        RestoreTownPlacement(connection, character);
        await Cn115TownQuestRefresh.SendAsync(connection, character.Id, character.TownState, _options, ct);
        if (!CurrentR704()) return;
        await Send(connection, 0, 36, Convert.FromHexString(profile.Rooms[^1].StatusHex), ct);
        if (!CurrentR704()) return;
        await Cn115TownQuestRefresh.RestoreUserStateAsync(connection, character.Id, ct);
        if (!CurrentR704()) return;
    }
}
