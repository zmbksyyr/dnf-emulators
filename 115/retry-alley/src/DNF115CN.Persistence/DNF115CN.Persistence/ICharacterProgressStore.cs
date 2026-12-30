using System;
using System.Collections.Generic;

namespace DNF115CN.Persistence;

public interface ICharacterProgressStore
{
	CharacterRecord? AwardTutorialMonster(long account, long character, ushort monster, long experience);

	CharacterRecord? CompleteTutorial(long account, long character, long finalExperience);

	bool AcceptQuest(long account, long character, ushort quest, uint remaining);

	bool AcceptQuest(long account, long character, byte serverGroup, ushort quest, uint remaining);

	bool AbandonQuest(long account, long character, ushort quest);

	IReadOnlyList<QuestRecord> ActiveQuests(long account, long character);

	IReadOnlyList<uint> CompletedQuests(long account, long character);

	bool CompleteQuestObjective(long account, long character, ushort quest);

	QuestFinishResult? FinishQuest(long account, long character, ushort quest, uint experience, byte level, byte[] response, IReadOnlyList<QuestRewardRecord> rewards, bool accountScoped = false);

	bool AcceptGroupQuest(long account, long character, byte serverGroup, ushort quest, uint remaining);

	bool AbandonGroupQuest(long account, long character, byte serverGroup, ushort quest);

	IReadOnlyList<QuestRecord> ActiveGroupQuests(long account, long character, byte serverGroup);

	IReadOnlyList<uint> CompletedGroupQuests(long account, long character, byte serverGroup);

	bool CompleteGroupQuestObjective(long account, long character, byte serverGroup, ushort quest);

	QuestFinishResult? FinishGroupQuest(long account, long character, byte serverGroup, ushort quest, uint experience, byte level, byte[] response, IReadOnlyList<QuestRewardRecord> rewards, IReadOnlyList<QuestItemConsumption>? consumed = null, IReadOnlyList<InventoryStackUpdate>? updates = null, byte equipmentSlots = 0, IReadOnlyDictionary<uint, uint>? sharedCosts = null, int? expertJob = null, CreatureEvolutionChange? evolution = null);

	IReadOnlyDictionary<ushort, byte> GroupQuestAnswers(long account, long character, byte serverGroup);

	bool AnswerGroupQuest(long account, long character, byte serverGroup, ushort quest, byte answer);

	uint? RecordGroupQuestEvent(long account, long character, byte serverGroup, ushort quest, string eventKey, uint required);

	uint? RecordGroupQuestFlagEvent(long account, long character, byte serverGroup, ushort quest, string eventKey, uint allowed, uint flag);

	DungeonSettlementResult? SettleGroupDungeon(long account, long character, byte serverGroup, string run, uint dungeon, Func<CharacterRecord, long, DungeonExperienceGrant> calculate, IReadOnlyList<DungeonQuestProgress> quests, CreatureExperienceGrant? creature = null, AdventureCheckpoint? adventure = null);
}
