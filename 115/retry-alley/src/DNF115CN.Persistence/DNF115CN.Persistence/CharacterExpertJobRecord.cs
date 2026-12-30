namespace DNF115CN.Persistence;

/// <summary>
/// Persisted expert-job state associated with a character. This is a storage
/// projection only; it does not imply a verified CN115 client wire contract.
/// </summary>
public sealed record CharacterExpertJobRecord(
	long CharacterId,
	byte Job,
	byte Level,
	long Experience,
	long UpdatedAt);
