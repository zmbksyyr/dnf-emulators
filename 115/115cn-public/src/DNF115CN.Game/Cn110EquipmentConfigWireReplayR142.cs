#nullable enable
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

/// <summary>
/// Stable wire identities for the equipment-configuration operations whose
/// authoritative mutation is already committed by SqliteInventoryStore.
/// The helper deliberately does not infer talisman/rune/medal opcodes which
/// are absent from the recovered handler set.
/// </summary>
public static class Cn110EquipmentConfigWireReplayR142
{
    public static bool IsTitleMove(ItemMoveCn115.Request request) =>
        IsTitleAddress(request.Bag, request.Slot) ||
        IsTitleAddress(request.OtherBag, request.OtherSlot);

    public static string TitleMoveKey(long account, long character, ushort sequence,
        ItemMoveCn115.Request request) =>
        Resolve(account, character, "title-move", sequence, ItemMoveCn115.BuildRequest(request));

    public static string StarEmblemKey(long account, long character, ushort sequence,
        byte[] request) => Resolve(account, character, "star-emblem", sequence, request);

    public static string EmblemDisjointKey(long account, long character, ushort sequence,
        byte[] request) => Resolve(account, character, "emblem-disjoint", sequence, request);

    public static string EmblemUpgradeKey(long account, long character, ushort sequence,
        byte[] request) => Resolve(account, character, "emblem-upgrade", sequence, request);

    private static bool IsTitleAddress(byte bag, short slot) =>
        bag == Cn115EquipmentSlots.EquippedSpace && slot == 13;

    private static string Resolve(long account, long character, string family, ushort sequence,
        byte[] request) => Cn110EconomicWireReplayR130.Resolve(account, character, family, sequence, request);
}
