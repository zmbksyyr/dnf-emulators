#nullable enable
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

public static class Cn110ArmoryWireReplayR322
{
    public static string Create(long account, long character, ushort sequence, byte[] request) =>
        Resolve(account, character, "armory-create", sequence, request);
    public static string Transform(long account, long character, ushort sequence, byte[] request) =>
        Resolve(account, character, "armory-transform", sequence, request);
    public static string Extract(long account, long character, ushort opcode, ushort sequence, byte[] request) =>
        Resolve(account, character, $"armory-extract-{opcode}", sequence, request);
    public static string Upgrade(long account, long character, ushort sequence, byte[] request) =>
        Resolve(account, character, "equipment-upgrade", sequence, request);
    public static string Primer(long account, long character, ushort sequence, byte[] request) =>
        Resolve(account, character, "primer-transform", sequence, request);
    public static string ExpertExtract(long account, long character, ushort sequence, byte[] request) =>
        Resolve(account, character, "expert-extract", sequence, request);

    private static string Resolve(long account, long character, string family, ushort sequence, byte[] request) =>
        Cn110EconomicWireReplayR130.Resolve(account, character, family, sequence, request);
}
