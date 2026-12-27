#nullable enable
using DNF115CN.Game.Sessions;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

internal static class Cn110ProjectionIdentityR1680
{
    internal static LogicalSession.IdentityStamp Capture(GameConnectionState connection, CharacterRecord character)
        => connection.Session.ReadIdentity();

    internal static bool Owns(GameConnectionState connection, CharacterRecord character,
        LogicalSession.IdentityStamp owner)
        => owner.Account == character.AccountId && owner.Character == character.Id && connection.Session.Owns(owner);
}
