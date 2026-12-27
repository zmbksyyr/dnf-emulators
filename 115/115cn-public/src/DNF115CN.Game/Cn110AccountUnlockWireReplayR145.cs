#nullable enable
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

/// <summary>Stable cross-connection identities for recovered account unlock mutations.</summary>
public static class Cn110AccountUnlockWireReplayR145
{
    public static string RosterBackgroundSelection(long account, ushort sequence, byte[] request) =>
        Resolve(account, 0, "roster-background-select", sequence, request);

    public static string RosterBackgroundTicket(long account, long character, ushort sequence, byte[] request) =>
        Resolve(account, character, "roster-background-ticket", sequence, request);

    public static string SkinSlot(long account, long character, ushort opcode, ushort sequence, byte[] request) =>
        Resolve(account, character, $"skin-slot-{opcode}", sequence, request);

    public static string AccountItem(long account, long character, ushort sequence, byte[] request) =>
        Resolve(account, character, "account-item", sequence, request);

    public static string Toy(long account, long character, ushort sequence, byte[] request) =>
        Resolve(account, character, "account-toy", sequence, request);

    public static string GoldCarry(long account, long character, ushort sequence, byte[] request) =>
        Resolve(account, character, "gold-carry", sequence, request);

    private static string Resolve(long account, long character, string family, ushort sequence, byte[] request) =>
        Cn110EconomicWireReplayR130.Resolve(account, character, family, sequence, request);
}
