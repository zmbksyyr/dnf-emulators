#nullable enable
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

public static class Cn110AppearanceWireReplayR138
{
    public static bool IsAppearanceMove(ItemMoveCn115.Request request)
    {
        static bool AppearanceAddress(byte bag, short slot) =>
            bag == 1 || bag == 3 && slot is >= 0 and <= 11;

        return AppearanceAddress(request.Bag, request.Slot) ||
            AppearanceAddress(request.OtherBag, request.OtherSlot);
    }

    public static string MoveKey(long account, long character, ushort sequence, ItemMoveCn115.Request request) =>
        Resolve(account, character, "appearance-move", sequence, ItemMoveCn115.BuildRequest(request));

    public static string DyeKey(long account, long character, ushort sequence, byte[] request) =>
        Resolve(account, character, "avatar-dye", sequence, request);

    public static string OptionKey(long account, long character, ushort sequence, Cn110AvatarOptionBox.Request request) =>
        Resolve(account, character, "avatar-option", sequence, Cn110AvatarOptionBox.Identity(request));

    public static string PresetKey(long account, long character, ushort operation, ushort sequence, byte[] request) =>
        Resolve(account, character, $"avatar-preset-{operation}", sequence, request);

    public static string PresetWearKey(long account, long character, ushort sequence, byte page, bool reset) =>
        Resolve(account, character, "avatar-preset-1586", sequence, [page, reset ? (byte)1 : (byte)0]);

    private static string Resolve(long account, long character, string family, ushort sequence, byte[] request) =>
        Cn110EconomicWireReplayR130.Resolve(account, character, family, sequence, request);
}
