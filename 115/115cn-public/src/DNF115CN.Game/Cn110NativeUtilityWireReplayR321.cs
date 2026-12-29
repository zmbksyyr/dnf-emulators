#nullable enable
using System;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

// Stable wire identities for authoritative utility transactions which already
// persist their response in character_item_use or storage_operation.
public static class Cn110NativeUtilityWireReplayR321
{
    public static string BuffSwap(long account, long character, ushort sequence, byte[] request) =>
        Resolve(account, character, "buff-swap", sequence, request);

    public static string Storage(long account, long character, ushort opcode, ushort sequence, byte[] request) =>
        Resolve(account, character, $"storage-{opcode}", sequence, request);

    public static string StorageMove(long account, long character, ushort sequence, ItemMoveCn115.Request request) =>
        Resolve(account, character, "storage-move", sequence, ItemMoveCn115.BuildRequest(request));

    public static string ShieldMove(long account, long character, ushort sequence, ItemMoveCn115.Request request) =>
        Resolve(account, character, "shield-move", sequence, ItemMoveCn115.BuildRequest(request));

    public static string ShieldFavorites(long account, long character, ushort sequence, byte[] request) =>
        Resolve(account, character, "shield-favorites", sequence, request);

    private static string Resolve(long account, long character, string family, ushort sequence, byte[] request) =>
        Cn110EconomicWireReplayR130.Resolve(account, character, family, sequence,
            request.Length == 0 ? [0] : request);
}
