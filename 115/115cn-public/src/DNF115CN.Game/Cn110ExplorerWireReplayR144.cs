#nullable enable
using System;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

/// <summary>Stable wire identities for the recovered explorer/collection mutations.</summary>
public static class Cn110ExplorerWireReplayR144
{
    public static bool BindCharacterRegistration(long account, ushort opcode, ushort sequence,
        byte[] request)
    {
        try
        {
            _ = Resolve(account, 0, $"explorer-character-{opcode}", sequence, request);
            return true;
        }
        catch (InvalidOperationException)
        {
            return false;
        }
    }

    public static string BookRegistration(long account, long character, ushort sequence,
        byte[] request) => Resolve(account, character, "explorer-book", sequence, request);

    public static string Purchase(long account, long character, ushort sequence,
        byte[] request) => Resolve(account, character, "explorer-purchase", sequence, request);

    private static string Resolve(long account, long character, string family, ushort sequence,
        byte[] request) => Cn110EconomicWireReplayR130.Resolve(account, character, family, sequence, request);
}
