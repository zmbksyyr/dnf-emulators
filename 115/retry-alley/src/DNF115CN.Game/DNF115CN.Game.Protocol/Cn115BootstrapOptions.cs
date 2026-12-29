using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace DNF115CN.Game.Protocol;

public sealed class Cn115BootstrapOptions
{
	public ushort DevilContractOpaqueHeader { get; set; }

	public uint[] DevilContractOpaqueRows { get; set; } = new uint[8];

	public int? QuestAssistantBonusPercent { get; set; }

	public bool EnableExperimentalCheckpointQuests { get; set; }

	public bool EnableCloisterMorosAcceptanceRotation { get; set; }

	public long[] BoostUpTrainingStoryRepairCharacterIds { get; set; } = Array.Empty<long>();

	public Dictionary<ushort, byte> TrainingAutoClearQuestionOverrides { get; set; } = new Dictionary<ushort, byte>();

	public string DungeonGateCompletionOpaqueHex { get; set; } = "0000000000";

	public Cn115FatigueOptions Fatigue { get; set; } = new Cn115FatigueOptions();

	/// <summary>2938 PVF has no reward item; null keeps the activity unavailable until an authoritative item is configured.</summary>
	public uint? RoutineDeliveryRewardItem { get; set; }

	/// <summary>Configured 2938 mail quantity. Zero is invalid and does not silently become one.</summary>
	public uint RoutineDeliveryRewardCount { get; set; } = 1;

	public Cn115WisdomOptions Wisdom { get; set; } = new Cn115WisdomOptions();

	public byte OdysseyAccountEntryOpaquePrefix { get; set; } = 2;

	public ushort SkinSlotFailureCode { get; set; } = 1;

	public byte KnightShieldSuccessOpaqueByte { get; init; }

	public bool LocalAutoPickup { get; set; }

	public string OculusAdditionalCountersHex { get; set; } = new string('0', 16);

	public ushort OculusStartFailureCode { get; set; }

	public uint BlackPurgatoryNativeStateValue { get; set; }

	public ushort BlackPurgatoryStartFailureCode { get; set; }

	public int TayberrsDisconnectSeconds { get; set; } = 300;

	public int WatcherDisconnectSeconds { get; set; } = 300;

	public Cn115DazzlementOptions Dazzlement { get; set; } = new Cn115DazzlementOptions();

	public Cn115GraveOptions Grave { get; set; } = new Cn115GraveOptions
	{
		BonusScale = 10000,
		BonusItemScale = 10000,
		Source = "2026-10-04 用户授权的非官方本地测试规则：奖励层及额外物品均以10000为分母；分子、最多遭遇次数、材料配方和物品池取当前PVF。"
	};

	public int GriefDisconnectSeconds { get; set; } = 300;

	public int SpiritHeavenDisconnectSeconds { get; set; } = 300;

	public int OriginDisconnectSeconds { get; set; } = 300;

	public int InflorescenceDisconnectSeconds { get; set; } = 300;

	public Cn115WatcherRandomPolicy WatcherRandom { get; set; } = new Cn115WatcherRandomPolicy
	{
		BreakInScale = 1000000,
		EpicPercent = 10,
		MythicPercent = 0.05m,
		Source = "2026-10-04 用户授权的非官方本地测试规则：裂缝/终末乱入使用1000000分母，怪物及权重取当前PVF；普通史诗10%、神话0.05%互斥，保证地图至少史诗；入场冻结，重启不重抽。"
	};

	public int AssaultDisconnectSeconds { get; set; } = 300;

	public byte AssaultReserved0 { get; set; }

	public byte AssaultReserved1 { get; set; }

	public Cn115AsrahanPreOptions AsrahanPre { get; set; } = new Cn115AsrahanPreOptions();

	public Cn115AsrahanScriptoriumOptions AsrahanScriptorium { get; set; } = new Cn115AsrahanScriptoriumOptions
	{
		EnableLocalRules = true,
		WeeklyEntries = 7,
		Source = "2026-10-03 用户授权的非官方本地测试规则：每角色每周7次、周四06:00重置；稀有百万分母，领主和精英独立且领主优先，梦境独立；按PVF完好率开门，侵蚀数量在PVF范围内等概率。装备材料按当前PVF逐怪掉落表。"
	};

	public Cn115AsrahanLibraryOptions AsrahanLibrary { get; set; } = new Cn115AsrahanLibraryOptions
	{
		EpicPercent = 20m,
		FusionPercent = 5m,
		PrimevalPercent = 0.05m,
		MaterialPercent = 10m,
		UniformRecordsGain = true,
		RecordsEpicFusion = true,
		Source = "2026-10-03 用户授权的非官方本地测试规则：普通史诗20%、非太初融合石5%、太初融合石0.05%互斥；额外材料独立10%；记录按PVF系数等概率取整，满100后下次通关另给1件PVF史诗融合石。太初保底沿用当前客户端规则。"
	};

	public Cn115StormOptions Storm { get; set; } = new Cn115StormOptions();

	public Cn115ArbitratorOptions Arbitrator { get; set; } = new Cn115ArbitratorOptions
	{
		EquipmentPercent = 10,
		EnergyEquipmentCount = 1,
		UniformProgressGain = true,
		MaterialPercent = 10,
		UseMaterialPreviewPool = true,
		SafetyWeights = new decimal[3] { 80m, 15m, 5m },
		Source = "2026-10-04 用户授权的非官方概率与本地测试规则：普通装备10%；满能量1件当前PVF史诗；PVF能量系数与保底增量等概率。额外材料独立10%，无执行材料表时使用当前PVF材料预览池，抽1件；完全均衡满后下次通关按80%/15%/5%兑换当前2/3/4有效词条配方。"
	};

	public Cn115RubyCurseOptions RubyCurse { get; set; } = new Cn115RubyCurseOptions
	{
		LocalRandom = new Cn115RubyCurseRandomPolicy
		{
			Enabled = true,
			HiddenScale = 100000,
			HiddenTypeScale = 10000,
			HonorScale = 100000,
			AccumulateHiddenMisses = true,
			Source = "2026-10-04 用户授权的非官方本地测试规则：隐藏遭遇/荣誉分母100000、隐藏类型分母10000；未遇隐藏累加PVF增量。分子、最低层与间隔取当前PVF，分母及累加算法为本地设定。"
		}
	};

	public ushort MeisterStartFailureCode { get; set; } = 1;

	public ushort SeonStartFailureCode { get; set; } = 1;

	public ushort CastleStartFailureCode { get; set; } = 1;

	public Cn115CastleRewardOptions CastleRewards { get; set; } = new Cn115CastleRewardOptions
	{
		ChestUsesNamedDrops = true,
		Source = "2026-10-04 用户授权的非官方本地测试规则：贝琪宝箱按当前寂静城同难度精英掉落槽抽取一次；物品与概率使用当前PVF，不额外固定赠送材料。"
	};

	public Cn115PartyWireOptions PartyWire { get; set; } = new Cn115PartyWireOptions();

	public Cn115RaidWireOptions RaidWire { get; set; } = new Cn115RaidWireOptions();

	public bool FiendWarSinglePlayerEnabled { get; set; }

	public bool SirocoSinglePlayerEnabled { get; set; }

	public bool OzmaSinglePlayerEnabled { get; set; }

	public Cn115TotalWarWireOptions TotalWarWire { get; set; } = new Cn115TotalWarWireOptions();

	public Dictionary<string, int> LegionClearDelaysMilliseconds { get; set; } = new Dictionary<string, int>();

	public string? DefaultSkinCatalogPath { get; set; }

	public string DefaultSkinTrailerHex { get; set; } = "0000000000";

	public bool ItemRuntimeEnabled { get; set; }

	public uint[] RandomBoxEventItems { get; set; } = Array.Empty<uint>();

	public ushort[] ActivityEventIds { get; set; } = new ushort[6] { 510, 662, 2833, 388, 2966, 387 };

	public string? DanjinCatalogPath { get; set; }

	public uint RandomBoxEventColor { get; set; }

	public uint DanjinResultTail { get; set; }

	public string UpgradeTicketStateExtension { get; set; } = "000000000000000000000000";

	public string UpgradeTicketResultTrailer { get; set; } = "0000000000";

	public ushort UpgradeTicketFailureCode { get; set; } = 1;

	public ushort ForgingFailureCode { get; set; } = 1;

	public string? AvatarChangeCatalogPath { get; set; }

	public ushort AvatarChangeFailureCode { get; set; } = 1;

	public byte NotebookResultFlag { get; set; }

	public ushort NotebookBatchTail { get; set; }

	public ushort RandomBoxFailureCode { get; set; } = 1;

	public bool ShopPurchaseEnabled { get; set; }

	public string ShopCatalogPath { get; set; } = "shop-pvf.json";

	public string? NpcShopCatalogPath { get; set; }

	public string? FameCatalogPath { get; set; }

	public string? DisjointCatalogPath { get; set; }

	public string DisjointNpcCatalogPath { get; set; } = "../data/disjoint-npc-pvf.json";

	public bool DisjointHighGroupAt115 { get; set; } = true;

	public string ArmorySnapshotExtensionHex { get; set; } = new string('0', 168);

	public ushort ArmoryCreationFailureCode { get; set; } = 1;

	public ushort InheritanceFailureCode { get; set; } = 1;

	public bool ArmoryUseAccountVaultGold { get; set; } = true;

	public ushort SoleEquipmentFailureCode { get; set; } = 1;

	public ushort EmblemDisjointFailureCode { get; set; } = 105;

	public ushort EmblemUpgradeFailureCode { get; set; } = 105;

	public byte NpcFavorOpaqueByte { get; set; }

	public ushort NpcFavorFailureCode { get; set; } = 1;

	public string OathSelectionUnresolvedHex { get; set; } = new string('0', 22);

	public ushort OathSelectionFailureCode { get; set; } = 1;

	public byte CubeContractSnapshotOpaqueByte { get; set; }

	public byte CreatureListOpaqueTail { get; set; }

	public ushort CubeContractFailureCode { get; set; } = 19;

	public byte OptionLevelTransferResultFlag { get; set; }

	public byte OptionGrowthResultFlag { get; set; }

	public ushort OptionSystemFailureCode { get; set; } = 19;

	public Dictionary<uint, uint> OptionFusionCosts { get; set; } = new Dictionary<uint, uint>();

	public Dictionary<uint, uint> OptionSeparationCosts { get; set; } = new Dictionary<uint, uint>();

	public uint ArmoryTransformResultValue { get; set; }

	public uint NpcSellPermille { get; set; } = 200u;

	public string ShopStackablePath { get; set; } = "../data/stackable-content.db";

	public string AmplificationCatalogPath { get; set; } = "../data/amplification-catalog.json";

	public string MagicSealCatalogPath { get; set; } = "../data/magic-seal-catalog.json";

	public string? StringTablePath { get; set; }

	public string? ItemIndexPath { get; set; }

	public string? IconPackPath { get; set; }

	public Cn115UpgradeFameOptions UpgradeFame { get; set; } = new Cn115UpgradeFameOptions();

	public uint ShopEquipmentQuality { get; set; } = 999999995u;

	public uint ShopDefaultStackLimit { get; set; } = 1000000u;

	public short ShopConsumableFirstSlot { get; set; } = 65;

	public short ShopConsumableLastSlot { get; set; } = 120;

	public short ShopMaterialFirstSlot { get; set; } = 121;

	public short ShopMaterialLastSlot { get; set; } = 176;

	public short ShopEmblemLastSlot { get; set; } = 360;

	public bool Enabled { get; set; }

	public bool CashBalanceEnabled { get; set; }

	public int CashBalanceField { get; set; } = 1;

	public string CashBalanceTemplateHex { get; set; } = string.Empty;

	public string PrefixHex { get; set; } = string.Empty;

	public string RelayAddress { get; set; } = string.Empty;

	public uint RelayPort { get; set; }

	public string AvatarEndpoint { get; set; } = string.Empty;

	public string MiddleHex { get; set; } = string.Empty;

	public string TailHex { get; set; } = string.Empty;

	public string RosterHeaderHex { get; set; } = string.Empty;

	public string RosterFooterHex { get; set; } = string.Empty;

	public byte RosterBackgroundFlag { get; set; }

	public bool CreationEnabled { get; set; }

	public List<byte> SupportedCreationJobs { get; set; }

	public ushort CreationFailureStatus { get; set; }

	public string RosterEntryPrefixHex { get; set; }

	public uint ExitGameReplyValue { get; set; }

	public string ExitSummaryStatisticsHex { get; set; }

	public string ReturnSelectionReplyHex { get; set; }

	public bool ReturnTownWaitForClientReady { get; set; }

	public bool SelectionStorageInitializationEnabled { get; set; }

	public ushort SelectionStorageCapacity { get; set; }

	public string RosterEntryTailPrefixHex { get; set; }

	public string RosterEntryTailSuffixHex { get; set; }

	public bool SelectionEnabled { get; set; }

	public string SelectionPrefixHex { get; set; }

	public string SelectionContextHex { get; set; }

	public string TutorialFlagsHex { get; set; }

	public string UiGuideTrailerHex { get; set; }

	public bool TownEntityEnabled { get; set; }

	public string TownEntityStateHex { get; set; }

	public string TownEntityTailHex { get; set; }

	public bool TownStatsEnabled { get; set; }

	public string TownStatsStateHex { get; set; }

	public string TownCombatHex { get; set; }

	public string TownSkillsHex { get; set; }

	public bool TownSkillInfoEnabled { get; set; }

	public uint TownSkillInfoHeader { get; set; }

	public List<byte> TownSkillSlots { get; set; }

	public string[] TownSkillCommandsHex { get; set; }

	public Dictionary<byte, TownSkillPagesOptions> TownSkillPagesByJob { get; set; }

	public List<ushort> TownSkillPassiveIds { get; set; }

	public string? SkillCatalogPath { get; set; }

	public List<byte> SkillAwakeningLevels { get; set; }

	public byte SkillCustomizationLevel { get; set; }

	public byte SkillCustomizationPoints { get; set; }

	public string SkillLearningTrailerHex { get; set; }

	public string SkillResetTrailerHex { get; set; }

	public string SkillBatchTrailerHex { get; set; }

	/// <summary>56.2.17 C1/op433 self-check ACK trailer; override only with captured five-byte evidence.</summary>
	public string AbilityReportTrailerHex { get; set; }

	public byte SkillSlotMaximum { get; set; }

	public string SkillSlotTrailerHex { get; set; }

	public string TownStatsFooterHex { get; set; }

	public bool TownCompleteEnabled { get; set; }

	public bool DungeonSelectionEnabled { get; set; }

	public bool DungeonGateStateEnabled { get; set; }

	public string DungeonGateAreaHex { get; set; }

	public string DungeonGateNoticeHex { get; set; }

	public bool SceneEntryEnabled { get; set; }

	public bool LoadingReplyEnabled { get; set; }

	public bool MonsterDeathEnabled { get; set; }

	public bool TutorialAssistedDeathsEnabled { get; set; }

	public ushort TutorialUnattributedSourceId { get; set; }

	public bool TutorialRoomsEnabled { get; set; }

	public bool TutorialSettlementEnabled { get; set; }

	public bool ProgressionEnabled { get; set; }

	public bool EquipmentEnabled { get; set; }

	public bool QuestAdventureEnabled { get; set; }

	public bool StoryExperienceHandoffEnabled { get; set; }

	public bool LocalPermanentItems { get; set; }

	public string SettlementReadyHex { get; set; }

	public string SettlementLayoutHex { get; set; }

	public string SettlementFreeSelectionHex { get; set; }

	public string SettlementExitHex { get; set; }

	public string SettlementNextHex { get; set; }

	public string SettlementNoticeHex { get; set; }

	public string QuestAdventurePath { get; set; }

	public string? QuestAdventureCatalogPath { get; set; }

	public string TownCatalogPath { get; set; }

	public string TownQuestContextPath { get; set; }

	public string? OrdinaryAdventurePath { get; set; }

	public string? OrdinaryRewardsPath { get; set; }

	public string? AbyssRewardsPath { get; set; }

	public string AbyssPartyStateHex { get; set; }

	public string AbyssCounterStateHex { get; set; }

	public string QuestProgressTrailerHex { get; set; }

	public int ImageCommunicationReserved { get; set; }

	public string QuestFinishTrailerHex { get; set; }

	public byte QuestFinishType { get; set; }

	public uint QuestEquipmentQuality { get; set; }

	public long OrdinaryMissingCreationWeight { get; set; }

	public string OrdinaryItemPickupTrailerHex { get; set; }

	public string OrdinaryGoldPickupTrailerHex { get; set; }

	public int QuestNpcInteractionDistance { get; set; }

	public byte SupportedTownMaximumLevel { get; set; }

	public string EquipmentContentPath { get; set; }

	public string EquipmentMoveTrailerHex { get; set; }

	public string StarEmblemTrailerHex { get; set; }

	public string EquipmentStateSuffixHex { get; set; }

	public int EquipmentBagLastSlot { get; set; }

	public int AvatarBagLastSlot { get; set; }

	public int CreatureBagLastSlot { get; set; }

	public long TutorialMonsterExperience { get; set; }

	public long TutorialFinalExperience { get; set; }

	public ushort TutorialFollowupQuest { get; set; }

	public string QuestListTrailerHex { get; set; }

	public string QuestAcceptTrailerHex { get; set; }

	public string ExperienceLevel1Hex { get; set; }

	public string ExperienceLevel2Hex { get; set; }

	public string CompletedTutorialFlagsHex { get; set; }

	public string TutorialResultHex { get; set; }

	public string TutorialRewardsHex { get; set; }

	public string TutorialReturnHex { get; set; }

	public string TutorialAreaHex { get; set; }

	public string TutorialAreaUsersHex { get; set; }

	public List<Cn115TutorialRoomOptions> TutorialRooms { get; set; }

	public string StoryEchoTrailerHex { get; set; }

	public string TutorialClearBodyHex { get; set; }

	public string MonsterDeathTrailerHex { get; set; }

	public string ClientSettingsTrailerHex { get; set; }

	public string LoadingAckHex { get; set; }

	public string LoadingResultHex { get; set; }

	public string SceneInfoHex { get; set; }

	public string SceneFirstMapHex { get; set; }

	public string SceneStatusHex { get; set; }

	public string SceneUserStateHex { get; set; }

	public uint DungeonSelectionId { get; set; }

	public string? TutorialCatalogPath { get; set; }

	public ushort TutorialFirstEntityId { get; set; }

	public byte TutorialLastRoomIndex { get; set; }

	public string DungeonSelectionFieldsHex { get; set; }

	public string DungeonSelectionTrailerHex { get; set; }

	public string TownCompleteBodyHex { get; set; }

	public Cn115BootstrapOptions()
	{
		int num = 1;
		List<byte> list = new List<byte>(num);
		CollectionsMarshal.SetCount(list, num);
		CollectionsMarshal.AsSpan(list)[0] = 0;
		SupportedCreationJobs = list;
		CreationFailureStatus = 105;
		RosterEntryPrefixHex = "00000000010000";
		ExitSummaryStatisticsHex = new string('0', 256);
		ReturnSelectionReplyHex = "01000000000000000000000000000000";
		SelectionStorageInitializationEnabled = true;
		SelectionStorageCapacity = 24;
		RosterEntryTailPrefixHex = new string('0', 16);
		RosterEntryTailSuffixHex = new string('0', 186);
		SelectionPrefixHex = "010000000000000000000000009c000000";
		SelectionContextHex = "000000000000000000000000000000000000000026000000";
		TutorialFlagsHex = string.Empty;
		UiGuideTrailerHex = "0000000000";
		TownEntityStateHex = new string('0', 328);
		TownEntityTailHex = string.Empty;
		TownStatsStateHex = new string('0', 504);
		TownCombatHex = string.Empty;
		TownSkillsHex = string.Empty;
		TownSkillInfoHeader = 1u;
		TownSkillSlots = new List<byte>();
		TownSkillCommandsHex = Array.Empty<string>();
		TownSkillPagesByJob = new Dictionary<byte, TownSkillPagesOptions>();
		num = 6;
		List<ushort> list2 = new List<ushort>(num);
		CollectionsMarshal.SetCount(list2, num);
		Span<ushort> span = CollectionsMarshal.AsSpan(list2);
		span[0] = 179;
		span[1] = 174;
		span[2] = 511;
		span[3] = 501;
		span[4] = 63;
		span[5] = 493;
		TownSkillPassiveIds = list2;
		num = 3;
		List<byte> list3 = new List<byte>(num);
		CollectionsMarshal.SetCount(list3, num);
		Span<byte> span2 = CollectionsMarshal.AsSpan(list3);
		span2[0] = 50;
		span2[1] = 75;
		span2[2] = 100;
		SkillAwakeningLevels = list3;
		SkillCustomizationLevel = 115;
		SkillCustomizationPoints = 5;
		SkillLearningTrailerHex = "eabe87213e";
		SkillResetTrailerHex = "9ee081243e";
		SkillBatchTrailerHex = "b90ed3c533";
		AbilityReportTrailerHex = "36e8bed23c";
		SkillSlotMaximum = 203;
		SkillSlotTrailerHex = "6976b41e3f";
		TownStatsFooterHex = new string('0', 38);
		DungeonGateAreaHex = string.Empty;
		DungeonGateNoticeHex = string.Empty;
		TutorialUnattributedSourceId = ushort.MaxValue;
		SettlementReadyHex = "01b2ce8d59400000";
		SettlementLayoutHex = "010100ffffffffffffffffffffffffffffd991e65d4100000000000000000000";
		SettlementFreeSelectionHex = "0100ff0000ffff0000ffff0000ffff0000ffff0000ffff0000ffff0000ffff00009ba436623d0000";
		SettlementExitHex = "010102c52024763f0000000000000000";
		SettlementNextHex = "";
		SettlementNoticeHex = "";
		QuestAdventurePath = "config/quest-adventure.json";
		TownCatalogPath = "config/town-areas.json";
		TownQuestContextPath = "config/town-quest-context.json";
		AbyssPartyStateHex = new string('0', 32) + "04" + new string('0', 104);
		AbyssCounterStateHex = new string('0', 32) + "0A000000";
		QuestProgressTrailerHex = "000000000000000000";
		QuestFinishTrailerHex = "0000000000";
		QuestFinishType = 3;
		QuestEquipmentQuality = 46242u;
		OrdinaryMissingCreationWeight = 1L;
		OrdinaryItemPickupTrailerHex = "ba49c8e33c";
		OrdinaryGoldPickupTrailerHex = "147d0b5a42";
		QuestNpcInteractionDistance = 450;
		SupportedTownMaximumLevel = 2;
		EquipmentContentPath = string.Empty;
		EquipmentMoveTrailerHex = "5ad421e838";
		StarEmblemTrailerHex = "0000000000";
		EquipmentStateSuffixHex = string.Empty;
		EquipmentBagLastSlot = 64;
		AvatarBagLastSlot = 209;
		CreatureBagLastSlot = 511;
		TutorialMonsterExperience = 19L;
		TutorialFinalExperience = 1000L;
		TutorialFollowupQuest = 3145;
		QuestListTrailerHex = string.Empty;
		QuestAcceptTrailerHex = string.Empty;
		ExperienceLevel1Hex = string.Empty;
		ExperienceLevel2Hex = string.Empty;
		CompletedTutorialFlagsHex = string.Empty;
		TutorialResultHex = string.Empty;
		TutorialRewardsHex = string.Empty;
		TutorialReturnHex = string.Empty;
		TutorialAreaHex = string.Empty;
		TutorialAreaUsersHex = string.Empty;
		TutorialRooms = new List<Cn115TutorialRoomOptions>();
		StoryEchoTrailerHex = "0000000000";
		TutorialClearBodyHex = "1be40000000000000000000000000000";
		MonsterDeathTrailerHex = "0000000000";
		ClientSettingsTrailerHex = "0000000000";
		LoadingAckHex = "01000000000000000000000000000000";
		LoadingResultHex = "00000000020000000000000000000000";
		SceneInfoHex = string.Empty;
		SceneFirstMapHex = string.Empty;
		SceneStatusHex = "04009c00040000000000ee8089f63a00";
		SceneUserStateHex = "010000015741c09b3500000000000000";
		DungeonSelectionId = 7115u;
		TutorialFirstEntityId = 1086;
		TutorialLastRoomIndex = 3;
		DungeonSelectionFieldsHex = string.Empty;
		DungeonSelectionTrailerHex = "0000000000";
		TownCompleteBodyHex = new string('0', 32);
	}
}
