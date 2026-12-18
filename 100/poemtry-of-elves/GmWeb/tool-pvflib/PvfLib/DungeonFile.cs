using System;

using System.Collections.Generic;

using System.Globalization;

using System.Runtime.CompilerServices;



namespace PvfLib;



public class DungeonFile : PvfModelBase

{

	private static readonly HashSet<string> MazeTags = new HashSet<string>(StringComparer.OrdinalIgnoreCase)

	{

		"size",

		"greed",

		"map specification",

		"start map",

		"boss map",

		"hit count",

		"seal door appear rate",

		"seal door map index",

		"seal door pos",

		"quest connection",

		"season seal door map index",

		"season seal door pos",

		"randomized object creation",

		"clear condition",

		"boss map specification",

		"layered map specification",

		"minimap icon"

	};



	private static readonly Dictionary<string, int> ClearConditionTypeMap = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)

	{

		{

			"destroy object",

			0

		},

		{

			"clear map",

			1

		},

		{

			"seeking",

			1

		},

		{

			"hunt monster",

			2

		},

		{

			"hunt apc",

			3

		},

		{

			"hunt boss",

			4

		}

	};



	public string Name { get; set; }



	public string Explain { get; set; }



	public string CutsceneImage { get; set; }



	public int CutsceneImageParam { get; set; } = -1;



	public string MinimapImage { get; set; }



	public string EnteringTitle { get; set; }



	public int MinimumRequiredLevel { get; set; } = -1;



	public int BasisLevel { get; set; } = -1;



	public float ExperienceIncreasingPoint { get; set; } = -1f;



	public int BackgroundPos { get; set; } = -1;



	public string DungeonType { get; set; }



	public int[] Champion { get; set; }



	public int[] PathgateObject { get; set; }



	public string WorldmapPatternInfo { get; set; }



	public string WorldmapInfo { get; set; }



	public int Difficulty { get; set; } = -1;



	public int[] DifficultyLevel { get; set; }



	public int[] DesignateDungeonDifficulty { get; set; }



	public bool NoFatigue { get; set; }



	public int[] NamedMonster { get; set; }



	public int[] RecommendedLevel { get; set; }



	public int LimitPartyCount { get; set; } = -1;



	public int[] QuestConnection { get; set; }



	public DungeonStoryModeInfo StoryMode { get; set; }



	public int HellDungeon { get; set; } = -1;



	public int EscapeHell { get; set; } = -1;



	public int CoinLimit { get; set; } = -1;



	public int HellCoinLimit { get; set; } = -1;



	public int CharacterCoinLimit { get; set; } = -1;



	public int PartyMemberCoinLimit { get; set; } = -1;



	public int LimitInoutCount { get; set; } = -1;



	public int LimitEscapeCharacter { get; set; } = -1;



	public int GoldCardUse { get; set; } = -1;



	public int JoinCostGold { get; set; } = -1;



	public int GoldDropProb { get; set; } = -1;



	public int Fatigue { get; set; } = -1;



	public int FatigueResult { get; set; } = -1;



	public int ProhibitPractice { get; set; } = -1;



	public int SharedDifficultDungeonIndex { get; set; } = -1;



	public int ImpossibleDungeonClassification { get; set; } = -1;



	public int AiCharacterAppearRate { get; set; } = -1;



	public int DummyAppearCount { get; set; } = -1;



	public int PartyNumCheck { get; set; } = -1;



	public int QuestNpcDungeon { get; set; } = -1;



	public int HerosmodeEnable { get; set; } = -1;



	public int HerosmodeRequiredQuest { get; set; } = -1;



	public int EventDungeonDifficulty { get; set; } = -1;



	public int EventDungeonCof { get; set; } = -1;



	public int AdjustMobExpByLevel { get; set; } = -1;



	public int BloodDungeonType { get; set; } = -1;



	public int BloodMaxRound { get; set; } = -1;



	public int MobLevelCharacLevelReplaceFlag { get; set; } = -1;



	public int TowerOfDespair { get; set; } = -1;



	public int TowerFpCubepiece { get; set; } = -1;



	public int TowerLimitOfStackableItem { get; set; } = -1;



	public int TowerMaxClearItemNum { get; set; } = -1;



	public int TowerItemDrop { get; set; } = -1;



	public int TowerRandomMapIndexes { get; set; } = -1;



	public int WarroomMapIndex { get; set; } = -1;



	public int MaxMonster { get; set; } = -1;



	public int SpawnStepMax { get; set; } = -1;



	public int BattleSpawnTime { get; set; } = -1;



	public int PlayerKc { get; set; } = -1;



	public int TournamentRoundFatigue { get; set; } = -1;



	public float TournamentClearRewardGoldRate { get; set; } = -1f;



	public int MonsterRandomAppearOnly { get; set; } = -1;



	public int RemainMonsterCountVisible { get; set; } = -1;



	public bool DefenseDungeon { get; set; }



	public bool BloodDungeon { get; set; }



	public bool DimensionDungeon { get; set; }



	public bool TournamentDungeon { get; set; }



	public bool PowerwarDungeon { get; set; }



	public bool RiskDungeon { get; set; }



	public bool AncientDungeon { get; set; }



	public bool EventDungeon { get; set; }



	public bool CrackOfDimensionDungeon { get; set; }



	public bool DisableExit { get; set; }



	public bool IndividualMapMovement { get; set; }



	public bool OpenDoorEvenEnemy { get; set; }



	public bool MoveMapEvenEnemy { get; set; }



	public bool EnterWithoutFatigue { get; set; }



	public bool UseFatigueOnlyStartDungeon { get; set; }



	public bool SpecialDungeon { get; set; }



	public bool KronosDungeon { get; set; }



	public bool SaoDungeon { get; set; }



	public bool NoCheckEnterBossRoom { get; set; }



	public bool NoGiveupPanalty { get; set; }



	public bool BossMarkDisable { get; set; }



	public bool EnableApcStackable { get; set; }



	public bool MovableEvenBossDie { get; set; }



	public bool IgnoreClearEffectAndSound { get; set; }



	public bool DontKillMobWhenBossDie { get; set; }



	public bool RemoveDungeonScoreAndRank { get; set; }



	public bool NoRevivalTimerLimit { get; set; }



	public bool MultiStartPoint { get; set; }



	public bool IgnoreDefaultDungeonClear { get; set; }



	public string RevisionTable { get; set; }



	public string MonsterapcDiffTable { get; set; }



	public string EnteringTitleNext { get; set; }



	public string MonsterLevelRivision { get; set; }



	public string DungeonTypeForExtraDrop { get; set; }



	public string MinimapIcon { get; set; }



	public float KillCountConst { get; set; } = -1f;



	public float MoveSpeed { get; set; } = -1f;



	public string RequiredItem { get; set; }



	public string EventRequiredItem { get; set; }



	public string AddedRequiredItem { get; set; }



	public List<DungeonRequiredItem> RequiredItems { get; set; } = new List<DungeonRequiredItem>();



	public List<DungeonRequiredItem> EventRequiredItems { get; set; } = new List<DungeonRequiredItem>();



	public List<DungeonRequiredItem> AddedRequiredItems { get; set; } = new List<DungeonRequiredItem>();



	public string CoinInfo { get; set; }



	public string Schedule { get; set; }



	public string EventMonster { get; set; }



	public string EventMonster2 { get; set; }



	public string EventMonster3 { get; set; }



	public string EventMonsterRandomMap { get; set; }



	public string MonsterDifficultyBonus { get; set; }



	public string TowerDialog { get; set; }



	public string TowerStage { get; set; }



	public string TowerRecovery { get; set; }



	public string TowerHighSkillInitialCoolTime { get; set; }



	public string TowerHighSkillInitialCoolTimeRate { get; set; }



	public string DeathTowerMapIndexes { get; set; }



	public List<DeathTowerStage> DeathTowerStages { get; set; } = new List<DeathTowerStage>();



	public bool DeathTowerMapIndexesMalformed { get; set; }



	public string ResultCard { get; set; }



	public string RewardItemRate { get; set; }



	public List<TournamentResultCard> TournamentResultCards { get; set; } = new List<TournamentResultCard>();



	public List<TournamentRewardItemRate> TournamentRewardItemRates { get; set; } = new List<TournamentRewardItemRate>();



	public bool TournamentResultCardMalformed { get; set; }



	public bool TournamentRewardItemRateMalformed { get; set; }



	public string TournamentClearRewardExp { get; set; }



	public List<TournamentRewardExperience> TournamentClearRewardExperiences { get; set; } = new List<TournamentRewardExperience>();



	public bool TournamentRewardExperienceMalformed { get; set; }



	public string ClearMap { get; set; }



	public string ClearRewardItem { get; set; }



	public string BossRoomEntranceCondition { get; set; }



	public string NamedMonsterMapPos { get; set; }



	public List<NamedMonsterMapPosition> NamedMonsterMapPositions { get; set; } = new List<NamedMonsterMapPosition>();



	public string WarpMapCondition { get; set; }



	public List<WarpMapConditionEntry> WarpMapConditions { get; set; } = new List<WarpMapConditionEntry>();



	public string DungeonMinimapIconSetting { get; set; }



	public string RealdungeonCheckup { get; set; }



	public string CommonPassiveObject { get; set; }



	public string OnClearAddPassiveObject { get; set; }



	public string AppendageDestoryObject { get; set; }



	public string LinkedDungeon { get; set; }



	public string ClearAction { get; set; }



	public string PointByType { get; set; }



	public string DungeonExpBonusMonster { get; set; }



	public string ClearPartyBuffCard { get; set; }



	public string AdvanceAltarType { get; set; }



	public string AdvanceAltarMap { get; set; }



	public string AdvanceAltarClearReward { get; set; }



	public string AdvanceAltarSurvivalMap { get; set; }



	public string AdvanceAltarSurvivalClearReward { get; set; }



	public string RankType { get; set; }



	public string FeverTime { get; set; }



	public string LostLandParameters { get; set; }



	public string LimitTime { get; set; }



	public string NateramTimeAttackInfo { get; set; }



	public string VillageAttackRevengeDungeon { get; set; }



	public string TimeSpiral { get; set; }



	public string SpiciesDungeon { get; set; }



	public string SummonMonster { get; set; }



	public string MonsterTypeSpawnProb { get; set; }



	public string MonsterTypeSpawnCost { get; set; }



	public string MonsterTypeSpawnIntervalRate { get; set; }



	public string MonsterSpawnBaseInterval { get; set; }



	public string MonsterSpawnRandomInterval { get; set; }



	public string SpawnCommonMonsterIndex { get; set; }



	public string SpawnCommonChampionIndex { get; set; }



	public string SpawnSuperChampionIndex { get; set; }



	public string SpawnBossIndex { get; set; }



	public string SpawnStepResourcePool { get; set; }



	public string CommonMonsterItemDropProb { get; set; }



	public string CommonChampionItemDropProb { get; set; }



	public string SuperChampionItemDropProb { get; set; }



	public string BossItemDropProb { get; set; }



	public string CommonMonsterExpConst { get; set; }



	public string CommonChampionExpConst { get; set; }



	public string SuperChampionExpConst { get; set; }



	public string BossExpConst { get; set; }



	public string CommonMonsterItemDropList { get; set; }



	public string CommonChampionItemDropList { get; set; }



	public string SuperChampionItemDropList { get; set; }



	public string BossItemDropList { get; set; }



	public string MonsterExpBonusPerUserDecrease { get; set; }



	public string ResultExpBonusPerUserDecrease { get; set; }



	public string Evil { get; set; }



	public string EvilHighLevel { get; set; }



	public string EvilRate { get; set; }



	public string Easy { get; set; }



	public string Medium { get; set; }



	public string Hard { get; set; }



	public string Round { get; set; }



	public string List { get; set; }



	public string DgnType { get; set; }



	public string ObjectType { get; set; }



	public string HideGrid { get; set; }



	public string OnGuideMovieDungeon { get; set; }



	public string RecommendParty { get; set; }



	public string RecommendEquipment { get; set; }



	public string MinimapBossIcon { get; set; }



	public string SwayEffect { get; set; }



	public string FreeDifficulty { get; set; }



	public string EntryDungeon { get; set; }



	public string AdjustHpGauge { get; set; }



	public string NecessaryParty { get; set; }



	public string UseFatigueOnlyStartDungeonData { get; set; }



	public IReadOnlyList<SpecialPassiveObjectItemGroup> SpecialPassiveObjectItemGroups

	{

		get;

		[CompilerGenerated]

		private set

		{

			field = value;

		}

	}



	public bool SpecialPassiveObjectItemDefinitionPresent

	{

		get;

		[CompilerGenerated]

		private set

		{

			field = value;

		}

	}



	public bool SpecialPassiveObjectItemDefinitionMalformed

	{

		get;

		[CompilerGenerated]

		private set

		{

			field = value;

		}

	}



	public List<MazeInfo> Mazes { get; set; }



	public static DungeonFile Parse(string content)

	{

		if (string.IsNullOrEmpty(content))

		{

			return new DungeonFile

			{

				Content = (content ?? "")

			};

		}

		ScriptNode scriptNode = new ScriptParser().Parse(content);

		DungeonFile dungeonFile = new DungeonFile

		{

			Root = scriptNode,

			Content = content

		};

		List<ScriptNode> list = new List<ScriptNode>();

		List<ScriptNode> list2 = null;

		bool flag = false;

		foreach (ScriptNode child in scriptNode.Children)

		{

			if (child.Tag.Equals("maze info", StringComparison.OrdinalIgnoreCase))

			{

				if (list2 != null && list2.Count > 0)

				{

					dungeonFile.Mazes.Add(A(list2, content));

				}

				list2 = new List<ScriptNode>();

				flag = false;

			}

			else if (((list2 != null) & flag) && child.Tag.Equals("event monster random map", StringComparison.OrdinalIgnoreCase))

			{

				list2.Add(child);

				flag = false;

			}

			else if (list2 != null && MazeTags.Contains(child.Tag))

			{

				list2.Add(child);

				flag = child.Tag.Equals("minimap icon", StringComparison.OrdinalIgnoreCase);

			}

			else

			{

				list.Add(child);

				flag = false;

			}

		}

		if (list2 != null && list2.Count > 0)

		{

			dungeonFile.Mazes.Add(A(list2, content));

		}

		A(dungeonFile, list, content);

		return dungeonFile;

	}



	private static void A(DungeonFile P_0, List<ScriptNode> P_1, string P_2)

	{

		foreach (ScriptNode item in P_1)

		{

			string text = ((item.DataItems.Count > 0) ? item.GetFirstDataContent(P_2).Trim() : "");

			string text2 = item.Tag.ToLowerInvariant();

			if (text2 == null)

			{

				continue;

			}

			switch (text2.Length)

			{

			case 4:

				switch (text2[0])

				{

				case 'n':

					if (text2 == "name")

					{

						P_0.Name = PvfModelBase.StripBacktick(text);

					}

					break;

				case 'e':

					if (!(text2 == "evil"))

					{

						if (text2 == "easy")

						{

							P_0.Easy = text;

						}

					}

					else

					{

						P_0.Evil = text;

					}

					break;

				case 'h':

					if (text2 == "hard")

					{

						P_0.Hard = text;

					}

					break;

				case 'l':

					if (text2 == "list")

					{

						P_0.List = text;

					}

					break;

				case 't':

					if (text2 == "type")

					{

						P_0.DgnType = text;

					}

					break;

				}

				break;

			case 7:

				switch (text2[0])

				{

				case 'e':

					if (text2 == "explain")

					{

						P_0.Explain = PvfModelBase.StripBacktick(text);

					}

					break;

				case 'f':

					if (text2 == "fatigue")

					{

						P_0.Fatigue = PvfModelBase.ParseInt(text);

					}

					break;

				}

				break;

			case 14:

				switch (text2[2])

				{

				case 't':

					if (!(text2 == "cutscene image"))

					{

						if (!(text2 == "entering title"))

						{

							if (text2 == "fatigue result")

							{

								P_0.FatigueResult = PvfModelBase.ParseInt(text);

							}

						}

						else

						{

							P_0.EnteringTitle = PvfModelBase.StripBacktick(text);

						}

					}

					else

					{

						a(text, P_0);

					}

					break;

				case 'c':

					if (text2 == "background pos")

					{

						P_0.BackgroundPos = PvfModelBase.ParseInt(text);

					}

					break;

				case 'i':

					if (text2 == "join cost gold")

					{

						P_0.JoinCostGold = PvfModelBase.ParseInt(text);

					}

					break;

				case 'l':

					if (text2 == "gold drop prob")

					{

						P_0.GoldDropProb = PvfModelBase.ParseInt(text);

					}

					break;

				case 'a':

					if (text2 == "spawn step max")

					{

						P_0.SpawnStepMax = PvfModelBase.ParseInt(text);

					}

					break;

				case 'o':

					if (text2 == "kronos dungeon")

					{

						P_0.KronosDungeon = true;

					}

					break;

				case 'v':

					if (text2 == "revision table")

					{

						P_0.RevisionTable = PvfModelBase.StripBacktick(text);

					}

					break;

				case 'e':

					if (!(text2 == "event monster2"))

					{

						if (text2 == "event monster3")

						{

							P_0.EventMonster3 = text;

						}

					}

					else

					{

						P_0.EventMonster2 = text;

					}

					break;

				case 'w':

					if (text2 == "tower recovery")

					{

						P_0.TowerRecovery = text;

					}

					break;

				case 'n':

					if (text2 == "linked dungeon")

					{

						P_0.LinkedDungeon = A(item, P_2, text);

					}

					break;

				case 'm':

					if (text2 == "summon monster")

					{

						P_0.SummonMonster = text;

					}

					break;

				case 's':

					if (text2 == "boss exp const")

					{

						P_0.BossExpConst = text;

					}

					break;

				}

				break;

			case 13:

				switch (text2[2])

				{

				case 'n':

					if (text2 == "minimap image")

					{

						P_0.MinimapImage = PvfModelBase.StripBacktick(text);

					}

					break;

				case 'r':

					if (text2 == "worldmap info")

					{

						P_0.WorldmapInfo = text;

					}

					break;

				case 'm':

					if (text2 == "named monster")

					{

						P_0.NamedMonster = PvfModelBase.ParseIntArray(text);

					}

					break;

				case 'l':

					if (text2 == "gold card use")

					{

						P_0.GoldCardUse = PvfModelBase.ParseInt(text);

					}

					break;

				case 'o':

					if (text2 == "blood dungeon")

					{

						P_0.BloodDungeon = true;

						P_0.BloodDungeonType = (string.IsNullOrWhiteSpace(text) ? 1 : PvfModelBase.ParseInt(text));

					}

					break;

				case 'e':

					if (!(text2 == "event dungeon"))

					{

						if (text2 == "event monster")

						{

							P_0.EventMonster = text;

						}

					}

					else

					{

						P_0.EventDungeon = true;

					}

					break;

				case 'q':

					if (text2 == "required item")

					{

						P_0.RequiredItem = A(P_0.RequiredItem, P_0.RequiredItems, text);

					}

					break;

				case 'i':

					if (text2 == "point by type")

					{

						P_0.PointByType = text;

					}

					break;

				case 't':

					if (text2 == "entry dungeon")

					{

						P_0.EntryDungeon = text;

					}

					break;

				}

				break;

			case 22:

				switch (text2[5])

				{

				case 'u':

					if (text2 == "minimum required level")

					{

						P_0.MinimumRequiredLevel = PvfModelBase.ParseInt(text);

					}

					break;

				case ' ':

					if (text2 == "limit escape character")

					{

						P_0.LimitEscapeCharacter = PvfModelBase.ParseInt(text);

					}

					break;

				case 'v':

					if (text2 == "no revival timer limit")

					{

						P_0.NoRevivalTimerLimit = true;

					}

					break;

				case 'e':

					if (text2 == "monster level rivision")

					{

						P_0.MonsterLevelRivision = PvfModelBase.StripBacktick(text);

					}

					break;

				case 'i':

					if (text2 == "on guide movie dungeon")

					{

						P_0.OnGuideMovieDungeon = text;

					}

					break;

				}

				break;

			case 11:

				switch (text2[2])

				{

				case 's':

					if (!(text2 == "basis level"))

					{

						if (!(text2 == "result card"))

						{

							break;

						}

						P_0.ResultCard = A(item, P_2);

						if (A(item, P_2, out List<TournamentResultCard> collection4))

						{

							P_0.TournamentResultCards.AddRange(collection4);

						}

						else

						{

							P_0.TournamentResultCardMalformed = true;

						}

						foreach (ScriptNode child in item.GetChildren("reward item rate"))

						{

							P_0.RewardItemRate = A(child, P_2);

							if (A(child, P_2, out List<TournamentRewardItemRate> collection5))

							{

								P_0.TournamentRewardItemRates.AddRange(collection5);

							}

							else

							{

								P_0.TournamentRewardItemRateMalformed = true;

							}

						}

					}

					else

					{

						P_0.BasisLevel = PvfModelBase.ParseInt(text);

					}

					break;

				case 'c':

					if (text2 == "escape hell")

					{

						P_0.EscapeHell = PvfModelBase.ParseInt(text);

					}

					break;

				case 'x':

					if (text2 == "max monster")

					{

						P_0.MaxMonster = PvfModelBase.ParseInt(text);

					}

					break;

				case 'o':

					if (text2 == "sao dungeon")

					{

						P_0.SaoDungeon = true;

					}

					break;

				case 'w':

					if (text2 == "tower stage")

					{

						P_0.TowerStage = text;

					}

					break;

				case 'm':

					if (text2 == "time spiral")

					{

						P_0.TimeSpiral = text;

					}

					break;

				case 'j':

					if (text2 == "object type")

					{

						P_0.ObjectType = text;

					}

					break;

				case 'a':

					if (text2 == "sway effect")

					{

						P_0.SwayEffect = text;

					}

					break;

				}

				break;

			case 27:

				switch (text2[6])

				{

				case 'e':

				{

					if (text2 == "experience increasing point" && float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var result3))

					{

						P_0.ExperienceIncreasingPoint = result3;

					}

					break;

				}

				case 'l':

					if (text2 == "special passive object item")

					{

						A(text, P_0);

					}

					break;

				case 'i':

					if (text2 == "dont kill mob when boss die")

					{

						P_0.DontKillMobWhenBossDie = true;

					}

					break;

				case 'n':

					if (text2 == "dungeon type for extra drop")

					{

						P_0.DungeonTypeForExtraDrop = PvfModelBase.StripBacktick(text);

					}

					break;

				case 'm':

					if (text2 == "tournament clear reward exp")

					{

						P_0.TournamentClearRewardExp = text;

						if (A(text, out List<TournamentRewardExperience> collection3))

						{

							P_0.TournamentClearRewardExperiences.AddRange(collection3);

						}

						else

						{

							P_0.TournamentRewardExperienceMalformed = true;

						}

					}

					break;

				case 'a':

					if (text2 == "on clear add passive object")

					{

						P_0.OnClearAddPassiveObject = text;

					}

					break;

				case 'r':

					if (text2 == "monster spawn base interval")

					{

						P_0.MonsterSpawnBaseInterval = text;

					}

					break;

				case 'c':

					if (text2 == "spawn common champion index")

					{

						P_0.SpawnCommonChampionIndex = text;

					}

					break;

				}

				break;

			case 10:

				switch (text2[0])

				{

				case 's':

					if (text2 == "story mode")

					{

						P_0.StoryMode = C(item, P_2);

					}

					break;

				case 'd':

					if (text2 == "difficulty")

					{

						P_0.Difficulty = PvfModelBase.ParseInt(text);

					}

					break;

				case 'n':

					if (text2 == "no fatigue")

					{

						P_0.NoFatigue = true;

					}

					break;

				case 'c':

					if (text2 == "coin limit")

					{

						P_0.CoinLimit = PvfModelBase.ParseInt(text);

					}

					break;

				case 'm':

				{

					if (text2 == "move speed" && float.TryParse(text?.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var result2))

					{

						P_0.MoveSpeed = result2;

					}

					break;

				}

				case 'f':

					if (text2 == "fever time")

					{

						P_0.FeverTime = text;

					}

					break;

				case 'l':

					if (text2 == "limit time")

					{

						P_0.LimitTime = text;

					}

					break;

				}

				break;

			case 12:

				switch (text2[0])

				{

				case 'd':

					if (!(text2 == "dungeon type"))

					{

						if (text2 == "disable exit")

						{

							P_0.DisableExit = true;

						}

					}

					else

					{

						P_0.DungeonType = PvfModelBase.StripBacktick(text);

					}

					break;

				case 'h':

					if (text2 == "hell dungeon")

					{

						P_0.HellDungeon = PvfModelBase.ParseInt(text);

					}

					break;

				case 'r':

					if (text2 == "risk dungeon")

					{

						P_0.RiskDungeon = true;

					}

					break;

				case 't':

					if (text2 == "tower dialog")

					{

						P_0.TowerDialog = text;

					}

					break;

				case 'c':

					if (text2 == "clear action")

					{

						P_0.ClearAction = text;

					}

					break;

				case 'm':

					if (text2 == "minimap icon")

					{

						P_0.MinimapIcon = text;

					}

					break;

				}

				break;

			case 8:

				switch (text2[0])

				{

				case 'c':

					if (text2 == "champion")

					{

						P_0.Champion = PvfModelBase.ParseIntArray(text);

					}

					break;

				case 's':

					if (text2 == "schedule")

					{

						P_0.Schedule = text;

					}

					break;

				}

				break;

			case 15:

				switch (text2[7])

				{

				case 'e':

					if (text2 == "pathgate object")

					{

						P_0.PathgateObject = PvfModelBase.ParseIntArray(text);

					}

					break;

				case 'i':

					if (text2 == "hell coin limit")

					{

						P_0.HellCoinLimit = PvfModelBase.ParseInt(text);

					}

					break;

				case 'u':

					if (text2 == "party num check")

					{

						P_0.PartyNumCheck = PvfModelBase.ParseInt(text);

					}

					break;

				case 'a':

					if (text2 == "blood max round")

					{

						P_0.BloodMaxRound = PvfModelBase.ParseInt(text);

					}

					break;

				case 't':

					if (text2 == "tower item drop")

					{

						P_0.TowerItemDrop = PvfModelBase.ParseInt(text);

					}

					break;

				case ' ':

					if (!(text2 == "defense dungeon"))

					{

						if (!(text2 == "ancient dungeon"))

						{

							if (!(text2 == "special dungeon"))

							{

								if (text2 == "spicies dungeon")

								{

									P_0.SpiciesDungeon = text;

								}

							}

							else

							{

								P_0.SpecialDungeon = true;

							}

						}

						else

						{

							P_0.AncientDungeon = true;

						}

					}

					else

					{

						P_0.DefenseDungeon = true;

					}

					break;

				case 'g':

					if (text2 == "evil high level")

					{

						P_0.EvilHighLevel = text;

					}

					break;

				case 'n':

					if (text2 == "recommend party")

					{

						P_0.RecommendParty = text;

					}

					break;

				case 'f':

					if (text2 == "free difficulty")

					{

						P_0.FreeDifficulty = text;

					}

					break;

				case 'h':

					if (text2 == "adjust hp gauge")

					{

						P_0.AdjustHpGauge = text;

					}

					break;

				case 'r':

					if (text2 == "necessary party")

					{

						P_0.NecessaryParty = text;

					}

					break;

				}

				break;

			case 21:

				switch (text2[6])

				{

				case 'a':

					if (text2 == "worldmap pattern info")

					{

						P_0.WorldmapPatternInfo = text;

					}

					break;

				case 'w':

					if (text2 == "enter without fatigue")

					{

						P_0.EnterWithoutFatigue = true;

					}

					break;

				case 'e':

					if (text2 == "movable even boss die")

					{

						P_0.MovableEvenBossDie = true;

					}

					break;

				case 'r':

					if (text2 == "monsterapc diff table")

					{

						P_0.MonsterapcDiffTable = PvfModelBase.StripBacktick(text);

					}

					break;

				case 'm':

					if (text2 == "named monster map pos")

					{

						P_0.NamedMonsterMapPos = text;

						P_0.NamedMonsterMapPositions = a(text);

					}

					break;

				case ' ':

					if (text2 == "common passive object")

					{

						P_0.CommonPassiveObject = text;

					}

					break;

				case 'p':

					if (text2 == "clear_party_buff_card")

					{

						P_0.ClearPartyBuffCard = text;

					}

					break;

				}

				break;

			case 16:

				switch (text2[0])

				{

				case 'd':

					if (text2 == "difficulty level")

					{

						P_0.DifficultyLevel = PvfModelBase.ParseIntArray(text);

					}

					break;

				case 'q':

					if (text2 == "quest connection")

					{

						P_0.QuestConnection = PvfModelBase.ParseIntArray(text);

					}

					break;

				case 'h':

					if (text2 == "herosmode enable")

					{

						P_0.HerosmodeEnable = PvfModelBase.ParseInt(text);

					}

					break;

				case 't':

					if (text2 == "tower of despair")

					{

						P_0.TowerOfDespair = (string.IsNullOrWhiteSpace(text) ? 1 : PvfModelBase.ParseInt(text));

					}

					break;

				case 'p':

					if (text2 == "powerwar dungeon")

					{

						P_0.PowerwarDungeon = true;

					}

					break;

				case 'k':

				{

					if (text2 == "kill count const" && float.TryParse(text?.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var result))

					{

						P_0.KillCountConst = result;

					}

					break;

				}

				case 'r':

					if (text2 == "reward item rate")

					{

						P_0.RewardItemRate = A(item, P_2);

						if (A(item, P_2, out List<TournamentRewardItemRate> collection2))

						{

							P_0.TournamentRewardItemRates.AddRange(collection2);

						}

						else

						{

							P_0.TournamentRewardItemRateMalformed = true;

						}

					}

					break;

				case 's':

					if (text2 == "spawn boss index")

					{

						P_0.SpawnBossIndex = text;

					}

					break;

				}

				break;

			case 28:

				switch (text2[3])

				{

				case 'i':

					if (text2 == "designate dungeon difficulty")

					{

						P_0.DesignateDungeonDifficulty = PvfModelBase.ParseIntArray(text);

					}

					break;

				case 'a':

					if (text2 == "remain monster count visible")

					{

						P_0.RemainMonsterCountVisible = PvfModelBase.ParseInt(text);

					}

					break;

				case 'o':

					if (text2 == "ignore default dungeon clear")

					{

						P_0.IgnoreDefaultDungeonClear = true;

					}

					break;

				case 's':

					if (text2 == "boss room entrance condition")

					{

						P_0.BossRoomEntranceCondition = A(item, P_2, text);

					}

					break;

				case 'g':

					if (text2 == "dungeon minimap icon setting")

					{

						P_0.DungeonMinimapIconSetting = A(item, P_2, text);

					}

					break;

				}

				break;

			case 17:

				switch (text2[0])

				{

				case 'r':

					if (text2 == "recommended level")

					{

						P_0.RecommendedLevel = PvfModelBase.ParseIntArray(text);

					}

					break;

				case 'l':

					if (!(text2 == "limit party count"))

					{

						if (text2 == "limit inout count")

						{

							P_0.LimitInoutCount = PvfModelBase.ParseInt(text);

						}

					}

					else

					{

						P_0.LimitPartyCount = PvfModelBase.ParseInt(text);

					}

					break;

				case 'p':

					if (text2 == "prohibit practice")

					{

						P_0.ProhibitPractice = PvfModelBase.ParseInt(text);

					}

					break;

				case 'q':

					if (text2 == "quest npc dungeon")

					{

						P_0.QuestNpcDungeon = PvfModelBase.ParseInt(text);

					}

					break;

				case 'e':

					if (text2 == "event dungeon cof")

					{

						P_0.EventDungeonCof = PvfModelBase.ParseInt(text);

					}

					break;

				case 'w':

					if (text2 == "warroom map index")

					{

						P_0.WarroomMapIndex = PvfModelBase.ParseInt(text);

					}

					break;

				case 'b':

					if (!(text2 == "battle spawn time"))

					{

						if (text2 == "boss mark disable")

						{

							P_0.BossMarkDisable = true;

						}

					}

					else

					{

						P_0.BattleSpawnTime = PvfModelBase.ParseInt(text);

					}

					break;

				case 'd':

					if (text2 == "dimension dungeon")

					{

						P_0.DimensionDungeon = true;

					}

					break;

				case 'n':

					if (text2 == "no giveup panalty")

					{

						P_0.NoGiveupPanalty = true;

					}

					break;

				case 'm':

					if (!(text2 == "multi start point"))

					{

						if (text2 == "minimap boss icon")

						{

							P_0.MinimapBossIcon = text;

						}

					}

					else

					{

						P_0.MultiStartPoint = true;

					}

					break;

				case 'c':

					if (text2 == "clear reward item")

					{

						P_0.ClearRewardItem = text;

					}

					break;

				case 'a':

					if (text2 == "advance altar map")

					{

						P_0.AdvanceAltarMap = text;

					}

					break;

				}

				break;

			case 20:

				switch (text2[0])

				{

				case 'c':

					if (text2 == "character coin limit")

					{

						P_0.CharacterCoinLimit = PvfModelBase.ParseInt(text);

					}

					break;

				case 'o':

					if (text2 == "open door even enemy")

					{

						P_0.OpenDoorEvenEnemy = true;

					}

					break;

				case 'e':

					if (text2 == "enable apc stackable")

					{

						P_0.EnableApcStackable = true;

					}

					break;

				case 'l':

					if (text2 == "lost land parameters")

					{

						P_0.LostLandParameters = text;

					}

					break;

				}

				break;

			case 23:

				switch (text2[20])

				{

				case 'm':

					if (text2 == "party member coin limit")

					{

						P_0.PartyMemberCoinLimit = PvfModelBase.ParseInt(text);

					}

					break;

				case 'v':

					if (text2 == "adjust mob exp by level")

					{

						P_0.AdjustMobExpByLevel = PvfModelBase.ParseInt(text);

					}

					break;

				case 'e':

					if (text2 == "individual map movement")

					{

						P_0.IndividualMapMovement = true;

					}

					break;

				case 'x':

					if (text2 == "death tower map indexes")

					{

						P_0.DeathTowerMapIndexes = A(item, P_2);

						if (A(P_0.DeathTowerMapIndexes, out List<DeathTowerStage> collection))

						{

							P_0.DeathTowerStages.AddRange(collection);

						}

						else

						{

							P_0.DeathTowerMapIndexesMalformed = true;

						}

					}

					break;

				case 'r':

					if (text2 == "monster type spawn prob")

					{

						P_0.MonsterTypeSpawnProb = text;

					}

					break;

				case 'o':

					if (text2 == "monster type spawn cost")

					{

						P_0.MonsterTypeSpawnCost = text;

					}

					break;

				}

				break;

			case 30:

				switch (text2[0])

				{

				case 's':

					if (text2 == "shared difficult dungeon index")

					{

						P_0.SharedDifficultDungeonIndex = PvfModelBase.ParseInt(text);

					}

					break;

				case 'v':

					if (text2 == "village attack revenge dungeon")

					{

						P_0.VillageAttackRevengeDungeon = text;

					}

					break;

				case 'c':

					if (!(text2 == "common champion item drop prob"))

					{

						if (text2 == "common champion item drop list")

						{

							P_0.CommonChampionItemDropList = text;

						}

					}

					else

					{

						P_0.CommonChampionItemDropProb = text;

					}

					break;

				case 'u':

					if (text2 == "use fatigue only start dungeon")

					{

						P_0.UseFatigueOnlyStartDungeon = true;

						P_0.UseFatigueOnlyStartDungeonData = text;

					}

					break;

				}

				break;

			case 33:

				switch (text2[0])

				{

				case 'i':

					if (text2 == "impossible dungeon classification")

					{

						P_0.ImpossibleDungeonClassification = PvfModelBase.ParseInt(text);

					}

					break;

				case 't':

					if (text2 == "tournament clear reward gold rate")

					{

						P_0.TournamentClearRewardGoldRate = A(text);

					}

					break;

				}

				break;

			case 24:

				switch (text2[10])

				{

				case 'e':

					if (!(text2 == "ai character appear rate"))

					{

						if (text2 == "event dungeon difficulty")

						{

							P_0.EventDungeonDifficulty = PvfModelBase.ParseInt(text);

						}

					}

					else

					{

						P_0.AiCharacterAppearRate = PvfModelBase.ParseInt(text);

					}

					break;

				case 'r':

					if (text2 == "herosmode required quest")

					{

						P_0.HerosmodeRequiredQuest = PvfModelBase.ParseInt(text);

					}

					break;

				case 'c':

					if (text2 == "tower max clear item num")

					{

						P_0.TowerMaxClearItemNum = PvfModelBase.ParseInt(text);

					}

					break;

				case ' ':

					if (!(text2 == "tournament round fatigue"))

					{

						if (text2 == "spawn step resource pool")

						{

							P_0.SpawnStepResourcePool = text;

						}

					}

					else

					{

						P_0.TournamentRoundFatigue = PvfModelBase.ParseInt(text);

					}

					break;

				case 'n':

					if (text2 == "no check enter boss room")

					{

						P_0.NoCheckEnterBossRoom = true;

					}

					break;

				case 't':

					if (text2 == "event monster random map")

					{

						P_0.EventMonsterRandomMap = text;

					}

					break;

				case 'f':

					if (text2 == "monster difficulty bonus")

					{

						P_0.MonsterDifficultyBonus = text;

					}

					break;

				case 'o':

					if (text2 == "tower random map indexes")

					{

						P_0.TowerRandomMapIndexes = PvfModelBase.ParseInt(text);

					}

					break;

				case 'd':

					if (text2 == "appendage destory object")

					{

						P_0.AppendageDestoryObject = text;

					}

					break;

				case 'm':

					if (text2 == "nateram time attack info")

					{

						P_0.NateramTimeAttackInfo = text;

					}

					break;

				case 's':

					if (text2 == "common monster exp const")

					{

						P_0.CommonMonsterExpConst = text;

					}

					break;

				case 'p':

					if (text2 == "super champion exp const")

					{

						P_0.SuperChampionExpConst = text;

					}

					break;

				}

				break;

			case 18:

				switch (text2[2])

				{

				case 'm':

					if (text2 == "dummy appear count")

					{

						P_0.DummyAppearCount = PvfModelBase.ParseInt(text);

					}

					break;

				case 'w':

					if (text2 == "tower fp cubepiece")

					{

						P_0.TowerFpCubepiece = PvfModelBase.ParseInt(text);

					}

					break;

				case 'u':

					if (text2 == "tournament dungeon")

					{

						P_0.TournamentDungeon = true;

					}

					break;

				case 'r':

					if (text2 == "warp map condition")

					{

						P_0.WarpMapCondition = item.GetContent(P_2).Trim();

						P_0.WarpMapConditions = a(item, P_2);

					}

					break;

				case 'v':

					if (text2 == "advance altar type")

					{

						P_0.AdvanceAltarType = text;

					}

					break;

				}

				break;

			case 35:

				switch (text2[2])

				{

				case 'b':

					if (text2 == "mob level charac level replace flag")

					{

						P_0.MobLevelCharacLevelReplaceFlag = PvfModelBase.ParseInt(text);

					}

					break;

				case 'v':

					if (text2 == "advance altar survival clear reward")

					{

						P_0.AdvanceAltarSurvivalClearReward = text;

					}

					break;

				case 'n':

					if (text2 == "monster exp bonus per user decrease")

					{

						P_0.MonsterExpBonusPerUserDecrease = text;

					}

					break;

				}

				break;

			case 29:

				switch (text2[0])

				{

				case 't':

					if (text2 == "tower limit of stackable item")

					{

						P_0.TowerLimitOfStackableItem = PvfModelBase.ParseInt(text);

					}

					break;

				case 'i':

					if (text2 == "ignore clear effect and sound")

					{

						P_0.IgnoreClearEffectAndSound = true;

					}

					break;

				case 'r':

					if (text2 == "remove dungeon score and rank")

					{

						P_0.RemoveDungeonScoreAndRank = true;

					}

					break;

				case 'm':

					if (text2 == "monster spawn random interval")

					{

						P_0.MonsterSpawnRandomInterval = text;

					}

					break;

				case 'c':

					if (!(text2 == "common monster item drop prob"))

					{

						if (text2 == "common monster item drop list")

						{

							P_0.CommonMonsterItemDropList = text;

						}

					}

					else

					{

						P_0.CommonMonsterItemDropProb = text;

					}

					break;

				case 's':

					if (!(text2 == "super champion item drop prob"))

					{

						if (text2 == "super champion item drop list")

						{

							P_0.SuperChampionItemDropList = text;

						}

					}

					else

					{

						P_0.SuperChampionItemDropProb = text;

					}

					break;

				}

				break;

			case 9:

				switch (text2[3])

				{

				case 'y':

					if (text2 == "player kc")

					{

						P_0.PlayerKc = PvfModelBase.ParseInt(text);

					}

					break;

				case 'n':

					if (text2 == "coin info")

					{

						P_0.CoinInfo = text;

					}

					break;

				case 'a':

					if (text2 == "clear map")

					{

						P_0.ClearMap = text;

					}

					break;

				case 'k':

					if (text2 == "rank type")

					{

						P_0.RankType = text;

					}

					break;

				case 'l':

					if (text2 == "evil rate")

					{

						P_0.EvilRate = text;

					}

					break;

				case 'e':

					if (text2 == "hide grid")

					{

						P_0.HideGrid = text;

					}

					break;

				}

				break;

			case 26:

				switch (text2[15])

				{

				case 'a':

					if (text2 == "monster random appear only")

					{

						P_0.MonsterRandomAppearOnly = PvfModelBase.ParseInt(text);

					}

					break;

				case 'i':

					if (text2 == "crack of dimension dungeon")

					{

						P_0.CrackOfDimensionDungeon = true;

					}

					break;

				case 'l':

					if (text2 == "advance altar clear reward")

					{

						P_0.AdvanceAltarClearReward = text;

					}

					break;

				case 'u':

					if (text2 == "advance altar survival map")

					{

						P_0.AdvanceAltarSurvivalMap = text;

					}

					break;

				case 'n':

					if (text2 == "spawn common monster index")

					{

						P_0.SpawnCommonMonsterIndex = text;

					}

					break;

				case 'm':

					if (text2 == "spawn super champion index")

					{

						P_0.SpawnSuperChampionIndex = text;

					}

					break;

				}

				break;

			case 19:

				switch (text2[2])

				{

				case 'v':

					if (text2 == "move map even enemy")

					{

						P_0.MoveMapEvenEnemy = true;

					}

					break;

				case 't':

					if (text2 == "entering title next")

					{

						P_0.EnteringTitleNext = PvfModelBase.StripBacktick(text);

					}

					break;

				case 'e':

					if (text2 == "event required item")

					{

						P_0.EventRequiredItem = A(P_0.EventRequiredItem, P_0.EventRequiredItems, text);

					}

					break;

				case 'd':

					if (text2 == "added required item")

					{

						P_0.AddedRequiredItem = A(P_0.AddedRequiredItem, P_0.AddedRequiredItems, text);

					}

					break;

				case 'a':

					if (text2 == "realdungeon checkup")

					{

						P_0.RealdungeonCheckup = text;

					}

					break;

				case 's':

					if (!(text2 == "boss item drop prob"))

					{

						if (text2 == "boss item drop list")

						{

							P_0.BossItemDropList = text;

						}

					}

					else

					{

						P_0.BossItemDropProb = text;

					}

					break;

				case 'c':

					if (text2 == "recommend equipment")

					{

						P_0.RecommendEquipment = text;

					}

					break;

				}

				break;

			case 34:

				switch (text2[0])

				{

				case 't':

					if (text2 == "tower high skill initial cool time")

					{

						P_0.TowerHighSkillInitialCoolTime = text;

					}

					break;

				case 'r':

					if (text2 == "result exp bonus per user decrease")

					{

						P_0.ResultExpBonusPerUserDecrease = text;

					}

					break;

				}

				break;

			case 25:

				switch (text2[0])

				{

				case 'd':

					if (text2 == "dungeon exp bonus monster")

					{

						P_0.DungeonExpBonusMonster = text;

					}

					break;

				case 'c':

					if (text2 == "common champion exp const")

					{

						P_0.CommonChampionExpConst = text;

					}

					break;

				}

				break;

			case 39:

				if (text2 == "tower high skill initial cool time rate")

				{

					P_0.TowerHighSkillInitialCoolTimeRate = text;

				}

				break;

			case 32:

				if (text2 == "monster type spawn interval rate")

				{

					P_0.MonsterTypeSpawnIntervalRate = text;

				}

				break;

			case 6:

				if (text2 == "medium")

				{

					P_0.Medium = text;

				}

				break;

			case 5:

				if (text2 == "round")

				{

					P_0.Round = text;

				}

				break;

			}

		}

	}



	private static void A(string P_0, DungeonFile P_1)

	{

		if (P_1 == null)

		{

			return;

		}

		if (P_1.SpecialPassiveObjectItemDefinitionPresent)

		{

			A(P_1);

			return;

		}

		P_1.SpecialPassiveObjectItemDefinitionPresent = true;

		if (string.IsNullOrWhiteSpace(P_0))

		{

			return;

		}

		List<string> list = ScriptValueTokenizer.Tokenize(P_0);

		int[] array = new int[list.Count];

		for (int i = 0; i < list.Count; i++)

		{

			if (!int.TryParse(list[i], NumberStyles.Integer, CultureInfo.InvariantCulture, out array[i]))

			{

				A(P_1);

				return;

			}

		}

		List<SpecialPassiveObjectItemGroup> list2 = new List<SpecialPassiveObjectItemGroup>();

		int num = 0;

		while (num < array.Length)

		{

			if (array.Length - num < 3)

			{

				A(P_1);

				return;

			}

			int num2 = array[num++];

			int num3 = array[num++];

			int num4 = array[num++];

			if (num2 != list2.Count || num3 < -1 || num4 < 0 || (long)num4 * 2L > array.Length - num)

			{

				A(P_1);

				return;

			}

			SpecialPassiveObjectItem[] array2 = new SpecialPassiveObjectItem[num4];

			for (int j = 0; j < num4; j++)

			{

				int num5 = array[num++];

				int num6 = array[num++];

				if (num5 <= 0 || num6 < 0)

				{

					A(P_1);

					return;

				}

				array2[j] = new SpecialPassiveObjectItem(num5, num6);

			}

			list2.Add(new SpecialPassiveObjectItemGroup(num2, num3, array2));

		}

		P_1.SpecialPassiveObjectItemGroups = list2.ToArray();

	}



	private static void A(DungeonFile P_0)

	{

		P_0.SpecialPassiveObjectItemGroups = Array.Empty<SpecialPassiveObjectItemGroup>();

		P_0.SpecialPassiveObjectItemDefinitionMalformed = true;

	}



	private static string A(string P_0, List<DungeonRequiredItem> P_1, string P_2)

	{

		if (string.IsNullOrWhiteSpace(P_2))

		{

			return P_0;

		}

		P_0 = (string.IsNullOrWhiteSpace(P_0) ? P_2 : (P_0 + " " + P_2));

		int[] array = PvfModelBase.ParseIntArray(P_2);

		for (int i = 0; i + 2 < array.Length; i += 3)

		{

			int itemId = array[i];

			int count = array[i + 1];

			bool consumeOnEntry = array[i + 2] == 1;

			if (itemId > 0 && count > 0 && !P_1.Exists((DungeonRequiredItem dungeonRequiredItem) => dungeonRequiredItem.ItemId == itemId && dungeonRequiredItem.Count == count && dungeonRequiredItem.ConsumeOnEntry == consumeOnEntry))

			{

				P_1.Add(new DungeonRequiredItem

				{

					ItemId = itemId,

					Count = count,

					ConsumeOnEntry = consumeOnEntry

				});

			}

		}

		return P_0;

	}



	private static bool A(string P_0, out List<DeathTowerStage> P_1)

	{

		P_1 = new List<DeathTowerStage>();

		int[] array = PvfModelBase.ParseIntArray(P_0);

		if (array == null || array.Length < 3)

		{

			return false;

		}

		int num = array[0];

		if (num <= 0 || array.Length != 1 + num * 2)

		{

			return false;

		}

		HashSet<int> hashSet = new HashSet<int>();

		for (int i = 1; i < array.Length; i += 2)

		{

			int num2 = array[i];

			int num3 = array[i + 1];

			if (num2 <= 0 || num3 <= 0 || !hashSet.Add(num2))

			{

				return false;

			}

			P_1.Add(new DeathTowerStage

			{

				Stage = num2,

				MapId = num3

			});

		}

		P_1.Sort((DeathTowerStage deathTowerStage, DeathTowerStage deathTowerStage2) => deathTowerStage.Stage.CompareTo(deathTowerStage2.Stage));

		for (int num4 = 0; num4 < P_1.Count; num4++)

		{

			if (P_1[num4].Stage != num4 + 1)

			{

				return false;

			}

		}

		return true;

	}



	private static float A(string P_0)

	{

		if (string.IsNullOrWhiteSpace(P_0))

		{

			return -1f;

		}

		string[] array = P_0.Split(new char[4] { ' ', '\t', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);

		if (array.Length == 0 || !float.TryParse(array[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var result))

		{

			return -1f;

		}

		return result;

	}



	private static string A(ScriptNode P_0, string P_1)

	{

		if (P_0?.DataItems == null || P_0.DataItems.Count == 0)

		{

			return string.Empty;

		}

		List<string> list = new List<string>(P_0.DataItems.Count);

		foreach (ScriptDataItem dataItem in P_0.DataItems)

		{

			string text = dataItem.GetContent(P_1).Trim();

			if (!string.IsNullOrWhiteSpace(text))

			{

				list.Add(text);

			}

		}

		return string.Join(" ", list);

	}



	private static bool A(ScriptNode P_0, string P_1, out List<TournamentResultCard> P_2)

	{

		P_2 = new List<TournamentResultCard>();

		if (!A(P_0, P_1, 4, out var list))

		{

			return false;

		}

		for (int i = 0; i < list.Count; i += 4)

		{

			P_2.Add(new TournamentResultCard

			{

				ResultKey = list[i],

				GoldWeight = list[i + 1],

				ItemWeight = list[i + 2],

				EmptyWeight = list[i + 3]

			});

		}

		return P_2.Count > 0;

	}



	private static bool A(ScriptNode P_0, string P_1, out List<TournamentRewardItemRate> P_2)

	{

		P_2 = new List<TournamentRewardItemRate>();

		if (!A(P_0, P_1, 3, out var list))

		{

			return false;

		}

		for (int i = 0; i < list.Count; i += 3)

		{

			P_2.Add(new TournamentRewardItemRate

			{

				ItemId = list[i],

				Weight = list[i + 1],

				Count = list[i + 2]

			});

		}

		return P_2.Count > 0;

	}



	private static bool A(ScriptNode P_0, string P_1, int P_2, out List<int> P_3)

	{

		P_3 = new List<int>();

		if (P_0?.DataItems == null || P_0.DataItems.Count == 0 || P_2 <= 0)

		{

			return false;

		}

		foreach (ScriptDataItem dataItem in P_0.DataItems)

		{

			string[] array = dataItem.GetContent(P_1).Split(new char[4] { ' ', '\t', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);

			for (int i = 0; i < array.Length; i++)

			{

				if (!int.TryParse(array[i], NumberStyles.Integer, CultureInfo.InvariantCulture, out var result))

				{

					P_3.Clear();

					return false;

				}

				P_3.Add(result);

			}

		}

		if (P_3.Count == 0 || P_3.Count % P_2 != 0)

		{

			P_3.Clear();

			return false;

		}

		return true;

	}



	private static bool A(string P_0, out List<TournamentRewardExperience> P_1)

	{

		P_1 = new List<TournamentRewardExperience>();

		if (string.IsNullOrWhiteSpace(P_0))

		{

			return false;

		}

		string[] array = P_0.Split(new char[4] { ' ', '\t', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);

		if (array.Length == 0 || array.Length % 2 != 0)

		{

			return false;

		}

		HashSet<int> hashSet = new HashSet<int>();

		for (int i = 0; i < array.Length; i += 2)

		{

			if (!int.TryParse(array[i], out var result) || !long.TryParse(array[i + 1], out var result2) || result < 0 || result2 < 0 || !hashSet.Add(result))

			{

				P_1.Clear();

				return false;

			}

			P_1.Add(new TournamentRewardExperience

			{

				CompletedRounds = result,

				Experience = result2

			});

		}

		return P_1.Count > 0;

	}



	private static List<WarpMapConditionEntry> a(ScriptNode P_0, string P_1)

	{

		List<WarpMapConditionEntry> list = new List<WarpMapConditionEntry>();

		int? num = null;

		int? num2 = null;

		for (int i = 0; i < P_0.Children.Count; i++)

		{

			ScriptNode scriptNode = P_0.Children[i];

			string s;

			if (scriptNode.DataItems.Count > 0)

			{

				s = scriptNode.GetFirstDataContent(P_1);

			}

			else

			{

				s = ((i == P_0.Children.Count - 1 && P_0.DataItems.Count > 0) ? P_0.GetFirstDataContent(P_1) : scriptNode.GetContent(P_1));

			}

			int[] array = PvfModelBase.ParseIntArray(s);

			if (array != null && array.Length >= 2)

			{

				if (scriptNode.Tag.Equals("source grid pos", StringComparison.OrdinalIgnoreCase))

				{

					num = array[0];

					num2 = array[1];

				}

				else if (scriptNode.Tag.Equals("dest grid pos", StringComparison.OrdinalIgnoreCase) && num.HasValue && num2.HasValue)

				{

					list.Add(new WarpMapConditionEntry

					{

						SourceX = num.Value,

						SourceY = num2.Value,

						DestinationX = array[0],

						DestinationY = array[1]

					});

					num = null;

					num2 = null;

				}

			}

		}

		return list;

	}



	private static List<NamedMonsterMapPosition> a(string P_0)

	{

		List<NamedMonsterMapPosition> list = new List<NamedMonsterMapPosition>();

		int[] array = PvfModelBase.ParseIntArray(P_0);

		for (int i = 0; i + 1 < array.Length; i += 2)

		{

			list.Add(new NamedMonsterMapPosition

			{

				X = array[i],

				Y = array[i + 1]

			});

		}

		return list;

	}



	private static MazeInfo A(List<ScriptNode> P_0, string P_1)

	{

		MazeInfo mazeInfo = new MazeInfo

		{

			Nodes = P_0

		};

		foreach (ScriptNode item in P_0)

		{

			string text = ((item.DataItems.Count > 0) ? item.GetFirstDataContent(P_1).Trim() : "");

			string text2 = item.Tag.ToLowerInvariant();

			if (text2 == null)

			{

				continue;

			}

			switch (text2.Length)

			{

			case 9:

				switch (text2[0])

				{

				case 's':

					if (text2 == "start map")

					{

						mazeInfo.StartMap = PvfModelBase.ParseIntArray(text);

					}

					break;

				case 'h':

					if (text2 == "hit count")

					{

						mazeInfo.HitCount = PvfModelBase.ParseIntArray(text);

					}

					break;

				}

				break;

			case 26:

				switch (text2[0])

				{

				case 's':

					if (text2 == "season seal door map index")

					{

						mazeInfo.SeasonSealDoorMapIndex = PvfModelBase.ParseInt(text);

					}

					break;

				case 'r':

					if (text2 == "randomized object creation")

					{

						mazeInfo.RidableScript = B(item, P_1);

						mazeInfo.RidableScripts.Add(mazeInfo.RidableScript);

					}

					break;

				}

				break;

			case 4:

				if (text2 == "size")

				{

					int[] array2 = PvfModelBase.ParseIntArray(text);

					if (array2.Length >= 2)

					{

						mazeInfo.Width = array2[0];

						mazeInfo.Height = array2[1];

					}

				}

				break;

			case 5:

				if (text2 == "greed")

				{

					mazeInfo.Greed = PvfModelBase.StripBacktick(D(item, P_1));

				}

				break;

			case 17:

				if (text2 == "map specification")

				{

					mazeInfo.MapSpecification = (string.IsNullOrEmpty(mazeInfo.MapSpecification) ? text : (mazeInfo.MapSpecification + " " + text));

					mazeInfo.MapSpecifications.AddRange(b(text));

				}

				break;

			case 8:

				if (text2 == "boss map")

				{

					mazeInfo.BossMap = PvfModelBase.ParseIntArray(text);

				}

				break;

			case 21:

				if (text2 == "seal door appear rate")

				{

					mazeInfo.SealDoorAppearRate = PvfModelBase.ParseInt(text);

				}

				break;

			case 19:

				if (text2 == "seal door map index")

				{

					mazeInfo.SealDoorMapIndex = PvfModelBase.ParseInt(text);

				}

				break;

			case 13:

				if (text2 == "seal door pos")

				{

					mazeInfo.SealDoorPos = PvfModelBase.ParseIntArray(text);

				}

				break;

			case 20:

				if (text2 == "season seal door pos")

				{

					mazeInfo.SeasonSealDoorPos = PvfModelBase.ParseIntArray(text);

				}

				break;

			case 16:

				if (text2 == "quest connection")

				{

					mazeInfo.QuestConnection = PvfModelBase.ParseIntArray(text);

				}

				break;

			case 15:

				if (text2 == "clear condition")

				{

					mazeInfo.ClearConditions = b(item, P_1);

				}

				break;

			case 22:

				if (text2 == "boss map specification")

				{

					mazeInfo.BossMapSpecification = (string.IsNullOrEmpty(mazeInfo.BossMapSpecification) ? text : (mazeInfo.BossMapSpecification + " " + text));

				}

				break;

			case 25:

				if (text2 == "layered map specification")

				{

					mazeInfo.LayeredMapSpecification = (string.IsNullOrEmpty(mazeInfo.LayeredMapSpecification) ? text : (mazeInfo.LayeredMapSpecification + " " + text));

				}

				break;

			case 12:

				if (text2 == "minimap icon")

				{

					mazeInfo.MinimapIcons.AddRange(B(text));

				}

				break;

			case 24:

				if (text2 == "event monster random map")

				{

					int[] array = PvfModelBase.ParseIntArray(text);

					if (array.Length != 0)

					{

						mazeInfo.EventMonsterRandomMap = array[0];

					}

				}

				break;

			}

		}

		return mazeInfo;

	}



	private static List<MazeMinimapIconInfo> B(string P_0)

	{

		List<MazeMinimapIconInfo> list = new List<MazeMinimapIconInfo>();

		string[] array = C(P_0);

		for (int i = 0; i + 4 < array.Length; i += 5)

		{

			if (int.TryParse(array[i], out var result) && int.TryParse(array[i + 1], out var result2) && int.TryParse(array[i + 3], out var result3) && int.TryParse(array[i + 4], out var result4))

			{

				list.Add(new MazeMinimapIconInfo

				{

					X = result,

					Y = result2,

					Image = PvfModelBase.StripBacktick(array[i + 2]),

					IconIndex = result3,

					Flag = result4

				});

			}

		}

		return list;

	}



	private static RidableObjectScript B(ScriptNode P_0, string P_1)

	{

		RidableObjectScript ridableObjectScript = new RidableObjectScript();

		foreach (ScriptNode child in P_0.Children)

		{

			string text = child.Tag.ToLowerInvariant();

			string s = ((child.DataItems.Count > 0) ? (child.GetFirstDataContent(P_1) ?? "").Trim() : "");

			if (!(text == "select"))

			{

				if (!(text == "regenerate"))

				{

					if (!(text == "minimap icon"))

					{

						if (!(text == "object"))

						{

							continue;

						}

						RidableObject ridableObject = new RidableObject();

						foreach (ScriptNode child2 in child.Children)

						{

							string text2 = child2.Tag.ToLowerInvariant();

							string s2 = ((child2.DataItems.Count > 0) ? (child2.GetFirstDataContent(P_1) ?? "").Trim() : "");

							if (!(text2 == "map"))

							{

								if (!(text2 == "index"))

								{

									if (!(text2 == "pos"))

									{

										if (!(text2 == "monster"))

										{

											if (!(text2 == "neutral"))

											{

												if (text2 == "character")

												{

													ridableObject.Faction = 0;

												}

											}

											else

											{

												ridableObject.Faction = 200;

											}

										}

										else

										{

											ridableObject.Faction = 100;

										}

									}

									else

									{

										int[] array = PvfModelBase.ParseIntArray(s2);

										if (array != null && array.Length >= 2)

										{

											ridableObject.PosX = array[0];

											ridableObject.PosY = array[1];

										}

									}

								}

								else

								{

									ridableObject.ObjectIndex = PvfModelBase.ParseInt(s2);

								}

							}

							else

							{

								int[] array2 = PvfModelBase.ParseIntArray(s2);

								if (array2 != null && array2.Length >= 2)

								{

									ridableObject.MapX = array2[0];

									ridableObject.MapY = array2[1];

								}

							}

						}

						if (ridableObject.PosX == 0 && ridableObject.PosY == 0 && child.DataItems.Count > 0)

						{

							int[] array3 = PvfModelBase.ParseIntArray((child.GetFirstDataContent(P_1) ?? "").Trim());

							if (array3 != null && array3.Length >= 2)

							{

								ridableObject.PosX = array3[0];

								ridableObject.PosY = array3[1];

							}

						}

						if (ridableObject.ObjectIndex > 0)

						{

							ridableObjectScript.Objects.Add(ridableObject);

						}

					}

					else

					{

						ridableObjectScript.MinimapIcon = PvfModelBase.ParseInt(s);

					}

				}

				else

				{

					ridableObjectScript.Regenerate = PvfModelBase.ParseInt(s) != 0;

				}

			}

			else

			{

				ridableObjectScript.SelectCount = PvfModelBase.ParseInt(s);

			}

		}

		return ridableObjectScript;

	}



	private static List<ClearConditionEntry> b(ScriptNode P_0, string P_1)

	{

		List<ClearConditionEntry> list = new List<ClearConditionEntry>();

		int num = 1;

		foreach (ScriptNode child in P_0.Children)

		{

			if (!ClearConditionTypeMap.TryGetValue(child.Tag, out var value))

			{

				continue;

			}

			string text;

			if (child.DataItems.Count > 0)

			{

				text = (child.GetFirstDataContent(P_1) ?? "").Trim();

			}

			else

			{

				text = ((P_0.DataItems.Count > 0) ? (P_0.GetFirstDataContent(P_1) ?? "").Trim() : "");

			}

			if (child.Tag.Equals("clear map", StringComparison.OrdinalIgnoreCase) && A(text, num, list))

			{

				num++;

				continue;

			}

			int[] array = PvfModelBase.ParseIntArray(text);

			if (array != null && array.Length != 0)

			{

				for (int i = 0; i + 1 < array.Length; i += 2)

				{

					list.Add(new ClearConditionEntry

					{

						Type = value,

						TargetId = array[i],

						Count = array[i + 1]

					});

				}

			}

		}

		return list;

	}



	private static bool A(string P_0, int P_1, List<ClearConditionEntry> P_2)

	{

		string[] array = C(P_0);

		if (array.Length == 0 || !PvfModelBase.StripBacktick(array[0]).Equals("list", StringComparison.OrdinalIgnoreCase))

		{

			return false;

		}

		int[] array2 = PvfModelBase.ParseIntArray(P_0);

		if (array2 == null || array2.Length < 3)

		{

			return false;

		}

		int num = array2[0];

		if (num <= 0 || array2.Length < num + 2)

		{

			return false;

		}

		int num2 = array2[num + 1];

		if (num2 <= 0)

		{

			num2 = 1;

		}

		HashSet<int> hashSet = new HashSet<int>();

		for (int i = 0; i < num; i++)

		{

			int num3 = array2[i + 1];

			if (num3 > 0 && hashSet.Add(num3))

			{

				P_2.Add(new ClearConditionEntry

				{

					Type = 1,

					TargetId = num3,

					Count = 1,

					GroupId = P_1,

					GroupRequired = num2

				});

			}

		}

		return hashSet.Count > 0;

	}



	private static List<MapSpecificationItem> b(string P_0)

	{

		List<MapSpecificationItem> list = new List<MapSpecificationItem>();

		string[] array = C(P_0);

		int i = 0;

		while (i < array.Length - 3)

		{

			string text = PvfModelBase.StripBacktick(array[i]);

			int result8;

			int result9;

			int result10;

			if (text == "map" || text == "boss")

			{

				if (int.TryParse(array[i + 1], out var result) && int.TryParse(array[i + 2], out var result2) && int.TryParse(array[i + 3], out var result3))

				{

					MapSpecificationItem mapSpecificationItem = new MapSpecificationItem

					{

						Type = text,

						X = result,

						Y = result2,

						Index = result3

					};

					List<int> list2 = new List<int> { result3 };

					int result4;

					for (i += 4; i < array.Length && int.TryParse(array[i], out result4); i++)

					{

						list2.Add(result4);

					}

					if (list2.Count > 1)

					{

						mapSpecificationItem.MapCandidates = list2.ToArray();

					}

					list.Add(mapSpecificationItem);

					continue;

				}

			}

			else if (text == "layered")

			{

				if (int.TryParse(array[i + 1], out var result5) && int.TryParse(array[i + 2], out var result6))

				{

					i += 3;

					List<int> list3 = new List<int>();

					int result7;

					for (; i < array.Length && int.TryParse(array[i], out result7); i++)

					{

						list3.Add(result7);

					}

					if (list3.Count > 0)

					{

						list.Add(new MapSpecificationItem

						{

							Type = "layered",

							X = result5,

							Y = result6,

							Index = list3[0],

							LayeredMapIds = list3.ToArray()

						});

					}

					continue;

				}

			}

			else if (int.TryParse(array[i + 1], out result8) && int.TryParse(array[i + 2], out result9) && int.TryParse(array[i + 3], out result10))

			{

				MapSpecificationItem mapSpecificationItem2 = new MapSpecificationItem

				{

					Type = text,

					X = result8,

					Y = result9,

					Index = result10

				};

				List<int> list4 = new List<int> { result10 };

				int result11;

				for (i += 4; i < array.Length && int.TryParse(array[i], out result11); i++)

				{

					list4.Add(result11);

				}

				if (list4.Count > 1)

				{

					mapSpecificationItem2.MapCandidates = list4.ToArray();

				}

				list.Add(mapSpecificationItem2);

				continue;

			}

			i++;

		}

		return list;

	}



	private static string[] C(string P_0)

	{

		if (string.IsNullOrWhiteSpace(P_0))

		{

			return Array.Empty<string>();

		}

		return P_0.Split(new char[4] { ' ', '\t', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);

	}



	private static DungeonStoryModeInfo C(ScriptNode P_0, string P_1)

	{

		DungeonStoryModeInfo dungeonStoryModeInfo = new DungeonStoryModeInfo();

		if (P_0?.Children == null)

		{

			return dungeonStoryModeInfo;

		}

		foreach (ScriptNode child in P_0.Children)

		{

			string s = D(child, P_1);

			string text = child.Tag.ToLowerInvariant();

			if (!(text == "difficulty size"))

			{

				if (!(text == "first difficulty rate"))

				{

					if (!(text == "increase difficulty rate"))

					{

						if (!(text == "increase exp rate"))

						{

							if (text == "quest list")

							{

								A(child, P_1, dungeonStoryModeInfo);

							}

						}

						else

						{

							dungeonStoryModeInfo.IncreaseExperienceRates = PvfModelBase.ParseIntArray(s) ?? Array.Empty<int>();

						}

					}

					else

					{

						dungeonStoryModeInfo.IncreaseDifficultyRates = PvfModelBase.ParseIntArray(s) ?? Array.Empty<int>();

					}

				}

				else

				{

					dungeonStoryModeInfo.FirstDifficultyRates = PvfModelBase.ParseIntArray(s) ?? Array.Empty<int>();

				}

			}

			else

			{

				dungeonStoryModeInfo.DifficultySize = PvfModelBase.ParseInt(s);

			}

		}

		return dungeonStoryModeInfo;

	}



	private static void A(ScriptNode P_0, string P_1, DungeonStoryModeInfo P_2)

	{

		A(P_0?.DataItems, P_1, P_2.QuestIds);

		if (P_0?.Children == null)

		{

			return;

		}

		foreach (ScriptNode child in P_0.Children)

		{

			if (!child.Tag.Equals("independent rate", StringComparison.OrdinalIgnoreCase))

			{

				continue;

			}

			int[] array = c(child, P_1);

			if (array.Length != 0)

			{

				int num = array[^1];

				P_2.IndependentRates.Add(new DungeonStoryIndependentRateInfo

				{

					Values = array,

					ReferencedQuestId = ((num > 0) ? num : 0)

				});

				if (num > 0)

				{

					P_2.QuestIds.Add(num);

				}

			}

		}

	}



	private static int[] c(ScriptNode P_0, string P_1)

	{

		List<int> list = new List<int>();

		a(P_0?.DataItems, P_1, list);

		return list.ToArray();

	}



	private static void A(IReadOnlyList<ScriptDataItem> P_0, string P_1, ICollection<int> P_2)

	{

		if (P_0 == null || P_2 == null)

		{

			return;

		}

		foreach (ScriptDataItem item in P_0)

		{

			int[] array = PvfModelBase.ParseIntArray(c(item.GetContent(P_1)?.Trim()));

			if (array == null)

			{

				continue;

			}

			int[] array2 = array;

			foreach (int num in array2)

			{

				if (num > 0)

				{

					P_2.Add(num);

				}

			}

		}

	}



	private static void a(IReadOnlyList<ScriptDataItem> P_0, string P_1, ICollection<int> P_2)

	{

		if (P_0 == null || P_2 == null)

		{

			return;

		}

		foreach (ScriptDataItem item2 in P_0)

		{

			int[] array = PvfModelBase.ParseIntArray(c(item2.GetContent(P_1)?.Trim()));

			if (array != null)

			{

				int[] array2 = array;

				foreach (int item in array2)

				{

					P_2.Add(item);

				}

			}

		}

	}



	private static string c(string P_0)

	{

		if (string.IsNullOrEmpty(P_0))

		{

			return P_0;

		}

		char[] array = P_0.ToCharArray();

		int num = 0;

		for (int i = 0; i < array.Length; i++)

		{

			if (array[i] == '{')

			{

				num++;

				array[i] = ' ';

			}

			else if (array[i] == '}')

			{

				if (num > 0)

				{

					num--;

				}

				array[i] = ' ';

			}

			else if (num > 0)

			{

				array[i] = ' ';

			}

		}

		return new string(array);

	}



	private static string D(ScriptNode P_0, string P_1)

	{

		if (P_0?.DataItems == null || P_0.DataItems.Count == 0)

		{

			return string.Empty;

		}

		List<string> list = new List<string>();

		foreach (ScriptDataItem dataItem in P_0.DataItems)

		{

			string text = dataItem.GetContent(P_1)?.Trim();

			if (!string.IsNullOrWhiteSpace(text))

			{

				list.Add(text);

			}

		}

		return string.Join("\n", list);

	}



	private static string A(ScriptNode P_0, string P_1, string P_2)

	{

		if (!string.IsNullOrWhiteSpace(P_2))

		{

			return P_2;

		}

		if (P_0 == null || P_0.Children == null || P_0.Children.Count == 0)

		{

			return P_2 ?? string.Empty;

		}

		return P_0.GetContent(P_1).Trim();

	}



	private static void a(string P_0, DungeonFile P_1)

	{

		if (!string.IsNullOrEmpty(P_0))

		{

			string[] array = P_0.Split(new char[2] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);

			if (array.Length >= 1)

			{

				P_1.CutsceneImage = PvfModelBase.StripBacktick(array[0]);

			}

			if (array.Length >= 2 && int.TryParse(array[1], out var result))

			{

				P_1.CutsceneImageParam = result;

			}

		}

	}



	public DungeonFile()

	{

		SpecialPassiveObjectItemGroups = Array.Empty<SpecialPassiveObjectItemGroup>();

		Mazes = new List<MazeInfo>();

	}

}

