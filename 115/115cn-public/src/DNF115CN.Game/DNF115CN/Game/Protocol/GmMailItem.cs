namespace DNF115CN.Game.Protocol;

public sealed record GmMailItem(uint Item, uint Count, byte? AvatarOption = null, byte Reinforce = 0, byte AmplifyType = 0, byte Forging = 0, ushort[]? CustomOptionIds = null, uint? Quality = null)
{
	/// <summary>
	/// Client-verified 100% Superior (最上级 100%) equipment quality seed (0x3B9AC9FE, state[6] = 254).
	/// </summary>
	public const uint MaxSuperiorQuality = 999999998u;
}
