namespace DNF115CN.Game.Protocol;

public sealed record GmMailItem(uint Item, uint Count, byte? AvatarOption = null, byte Reinforce = 0, byte AmplifyType = 0, byte Forging = 0, ushort[]? CustomOptionIds = null);
