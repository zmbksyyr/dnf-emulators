#nullable enable
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

public static class Cn110CreatureWireReplayR137
{
    public static bool IsCreatureEquipmentMove(ItemMoveCn115.Request request)
    {
        static bool CreatureSlot(byte bag, short slot) => bag == 3 && slot is >= 26 and <= 29 or 33;
        return CreatureSlot(request.Bag, request.Slot) || CreatureSlot(request.OtherBag, request.OtherSlot);
    }

    public static string MoveKey(long account, long character, ushort sequence, ItemMoveCn115.Request request) =>
        Cn110EconomicWireReplayR130.Resolve(account, character, "creature-move", sequence, ItemMoveCn115.BuildRequest(request));

    public static string HatchKey(long account, long character, ushort sequence, byte[] request) =>
        Cn110EconomicWireReplayR130.Resolve(account, character, "creature-hatch", sequence, request);

    public static string RenameKey(long account, long character, ushort sequence, byte[] request) =>
        Cn110EconomicWireReplayR130.Resolve(account, character, "creature-rename", sequence, request);
}
