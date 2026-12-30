namespace DNF115CN.Persistence;

/// <summary>Result of the idempotent ordinary/story room charge.</summary>
public sealed record OrdinaryRoomFatigueCharge(bool Success, bool AlreadyCharged, ushort Charged)
{
	public static OrdinaryRoomFatigueCharge Replayed(ushort charged) => new(true, true, charged);
	public static OrdinaryRoomFatigueCharge Applied(ushort charged) => new(true, false, charged);
	public static OrdinaryRoomFatigueCharge Rejected => new(false, false, 0);
}
