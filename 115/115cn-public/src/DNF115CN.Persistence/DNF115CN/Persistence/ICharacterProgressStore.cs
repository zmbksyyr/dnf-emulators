using System.Collections.Generic;

namespace DNF115CN.Persistence;

public interface ICharacterProgressStore
{
	CharacterRecord? AwardTutorialMonster(long account, long character, ushort monster, long experience);

	CharacterRecord? CompleteTutorial(long account, long character, long finalExperience);

	bool AcceptQuest(long account, long character, ushort quest, uint remaining);

	bool AbandonQuest(long account, long character, ushort quest);

	IReadOnlyList<QuestRecord> ActiveQuests(long account, long character);

	IReadOnlyList<uint> CompletedQuests(long account, long character);

	bool CompleteQuestObjective(long account, long character, ushort quest);

	QuestFinishResult? FinishQuest(long account, long character, ushort quest, uint experience, byte level, byte[] response, IReadOnlyList<QuestRewardRecord> rewards);
}
