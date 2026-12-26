#nullable enable
using System;

namespace DNF115CN.Game.Sessions;

// Native 1.1.0 town endpoint validation compares authentication and selection
// stamps as well as account/character (RVA 0x112f720). Stamps contain no secret.
public sealed partial class LogicalSession
{
    private long authenticationGeneration;
    private long selectionGeneration;

    public readonly record struct IdentityStamp(long? Account, long? Character,
        long Authentication, long Selection, SessionState State);

    public IdentityStamp ReadIdentity()
    {
        using (_gate.EnterScope())
            return new(AccountId, SelectedCharacterId, authenticationGeneration, selectionGeneration, _state);
    }

    public bool Owns(IdentityStamp expected)
    {
        using (_gate.EnterScope())
            return _state == SessionState.CharacterSelected &&
                new IdentityStamp(AccountId, SelectedCharacterId, authenticationGeneration, selectionGeneration, _state) == expected;
    }
}
