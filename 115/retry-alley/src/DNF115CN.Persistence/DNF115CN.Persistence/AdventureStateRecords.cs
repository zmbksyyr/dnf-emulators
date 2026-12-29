namespace DNF115CN.Persistence;

public sealed record CrimsonMineRecord(long AccountId, string Period, long Revision, byte[] Payload);

public sealed record ParadoxStateRecord(long AccountId, long Revision, string RulesHash, byte Region, byte[] Payload);

public sealed record CharacterProficiencyRecord(long CharacterId, int Level, long Experience);
