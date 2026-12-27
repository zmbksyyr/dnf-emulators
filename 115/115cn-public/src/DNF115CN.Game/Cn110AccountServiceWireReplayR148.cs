#nullable enable
using System;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

/// <summary>
/// Stable request identities for account-service operations whose authoritative
/// mutation and response receipt are already committed by the existing SQLite
/// stores.  This deliberately covers only recovered wire handlers.
/// </summary>
public static class Cn110AccountServiceWireReplayR148
{
    public static string CashShop(long account, long character, ushort sequence, int index,
        byte[] request) => Resolve(account, character, $"cash-shop:{index}", sequence, request);

    public static string BlackDiamondVending(long account, long character, ushort sequence,
        byte[] request) => Resolve(account, character, "black-diamond-vending", sequence, request);

    public static string CubeContract(long account, long character, ushort sequence,
        byte opaque, byte selection) => Resolve(account, character, "cube-contract", sequence,
            new[] { opaque, selection });

    private static string Resolve(long account, long character, string family, ushort sequence,
        ReadOnlySpan<byte> request) =>
        Cn110EconomicWireReplayR130.Resolve(account, character, family, sequence, request);
}
