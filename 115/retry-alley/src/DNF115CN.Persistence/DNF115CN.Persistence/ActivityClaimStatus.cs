namespace DNF115CN.Persistence;

public enum ActivityClaimStatus
{
	Applied,
	Replayed,
	Conflict,
	Stale,
	MailboxFull,
	NotOwned
}
