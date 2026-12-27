namespace DNF115CN.Persistence;

public sealed record BoostUpTrainingState(string Fingerprint, string Run, byte Branch, byte Step, byte Guide, long Revision, MailAttachment[]? FrozenRewards = null)
{
	public bool Completed => Step == 12;
}
