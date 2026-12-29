using System;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

/// <summary>Bind native auction mutations to the selected persisted owner in the real town lifecycle.</summary>
public static class Cn115NativeAuctionTown
{
    public static bool IsOwner(GameConnectionState connection, ICharacterStore characters,
        long account, long character)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(characters);
        // Town packets keep CharacterSelected. The established gameplay predicate
        // also excludes menus, active adventures, unfinished scenes and disconnects.
        // TutorialDungeonId survives a successful tutorial return; it is not a town gate.
        return account > 0 && character > 0
            && connection.Session.AccountId == account
            && connection.Session.SelectedCharacterId == character
            && Cn115ArtifactAvatars.InTown(connection)
            && characters.Find(account, character) is not null;
    }
}
