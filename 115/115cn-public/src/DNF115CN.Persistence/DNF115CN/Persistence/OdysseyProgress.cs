namespace DNF115CN.Persistence;

public sealed record OdysseyProgress(CharacterRecord Character, uint[] Completed, OdysseyRewardDebt[] Pending, bool LegacyCreationReward = false);
