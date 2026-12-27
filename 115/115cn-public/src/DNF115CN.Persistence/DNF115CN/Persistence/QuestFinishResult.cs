namespace DNF115CN.Persistence;

public sealed record QuestFinishResult(CharacterRecord Character, byte[] Response, bool FirstDelivery);
