namespace DNF115CN.Persistence;

public sealed record GmCharacterSummary(long CharacterId, long AccountId, string AccountName, int Slot, string Name, byte Job, byte Growth, byte Level, long Experience, bool TutorialCompleted, long Gold, int Expansion, int Items, int PendingMail, int ActiveQuests, int FinishedQuests);
