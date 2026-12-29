namespace DNF115CN.Game.Protocol;

public sealed class Cn115TotalWarWireOptions
{
	public byte NativeFc { get; set; }

	public byte NativeFd { get; set; }

	public byte NativeFe { get; set; }

	public byte NativeFf { get; set; }

	public ushort StartFailureCode { get; set; } = 19;

	public int StartFailureReason { get; set; }

	public int[] StartMemberReasons { get; set; } = new int[4];
}
