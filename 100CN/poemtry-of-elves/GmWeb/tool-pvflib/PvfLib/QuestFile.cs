using System;

using System.Collections.Generic;



namespace PvfLib;



public class QuestFile : PvfModelBase

{

	public string Name { get; set; }



	public string Grade { get; set; }



	public int ScheduleId { get; set; } = -1;



	public bool SynchronizationAccountQuest { get; set; }



	public string Difficulty { get; set; }



	public string Type { get; set; }



	public int SubType { get; set; } = -1;



	public int[] Level { get; set; }



	public string Job { get; set; }



	public int GrowType { get; set; } = -1;



	public int GrowNumber { get; set; } = -1;



	public int AwakeningType { get; set; } = -1;



	public string NonTargetCharacter { get; set; }



	public int NpcIndex { get; set; } = -1;



	public int CompleteNpcIndex { get; set; } = -1;



	public string DependMessage { get; set; }



	public string ConditionMessage { get; set; }



	public string SolveMessage { get; set; }



	public string RewardType { get; set; }



	public string RewardIntData { get; set; }



	public string SubReward { get; set; }



	public string RewardSelectionIntData { get; set; }



	public int GoldMultiple { get; set; } = -1;



	public string IntData { get; set; }



	public string PreRequiredQuest { get; set; }



	public int MultiConditionMinClear { get; set; } = -1;



	public bool MultiConditionDirectCheck { get; set; }



	public List<string> PreRequiredQuestGroups { get; set; }



	public List<string> PreRequiredQuestAnswerGroups { get; set; }



	public string PreRequiredQuestAnswer { get; set; }



	public string Dialog { get; set; }



	public string MonsterRewardItem { get; set; }



	public List<MonsterRewardItemEntry> MonsterRewardItems { get; set; } = new List<MonsterRewardItemEntry>();



	public string EnemyRewardItem { get; set; }



	public List<EnemyRewardItemEntry> EnemyRewardItems { get; set; } = new List<EnemyRewardItemEntry>();



	public string DungeonInfo { get; set; }



	public string SubstitutiveNames { get; set; }



	public int MainQuest { get; set; }



	public bool NotGiveExperience { get; set; }



	public string RelationQuest { get; set; }



	public string ExceptionQuest { get; set; }



	public string CollisionQuest { get; set; }



	public List<string> CollisionQuestGroups { get; set; }



	public string AccountCollisionQuest { get; set; }



	public List<string> AccountCollisionQuestGroups { get; set; }



	public string ExposedByNpc { get; set; }



	public string FirstExposedByNpc { get; set; }



	public string TargetCharacter { get; set; }



	public string DependGiveItem { get; set; }



	public string ClearRewardItem { get; set; }



	public List<ClearRewardItemEntry> ClearRewardItems { get; set; } = new List<ClearRewardItemEntry>();



	public int CantGiveupValue { get; set; }



	public bool CantGiveup

	{

		get

		{

			return CantGiveupValue != 0;

		}

		set

		{

			CantGiveupValue = (value ? 1 : 0);

		}

	}



	public int JobChangeQuestValue { get; set; }



	public bool IsAccountQuest { get; set; }



	public bool IgnoreQuestLevel4Exp { get; set; }



	public bool IsEvent { get; set; }



	public int ShowQuestOnEvent { get; set; } = -1;



	public int CreatureKind { get; set; } = -1;



	public int CreatureLevel { get; set; } = -1;



	public int ExpertJobType { get; set; } = -1;



	public int ExpertJobLevel { get; set; } = -1;



	public static QuestFile Parse(string content)

	{

		if (string.IsNullOrEmpty(content))

		{

			return new QuestFile

			{

				Content = (content ?? ""),

				Root = new ScriptNode

				{

					Tag = "ROOT"

				}

			};

		}

		ScriptNode scriptNode = new ScriptParser().Parse(content);

		QuestFile questFile = new QuestFile

		{

			Root = scriptNode,

			Content = content

		};

		foreach (ScriptNode child in scriptNode.Children)

		{

			string text = ((child.DataItems.Count > 0) ? child.GetFirstDataContent(content).Trim() : "");

			string text2 = child.Tag.ToLowerInvariant();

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

						questFile.Name = PvfModelBase.StripBacktick(text);

					}

					break;

				case 't':

					if (text2 == "type")

					{

						questFile.Type = PvfModelBase.StripBacktick(text);

					}

					break;

				}

				break;

			case 5:

				switch (text2[0])

				{

				case 'g':

					if (text2 == "grade")

					{

						string text3 = text.Trim();

						int num = (text3.StartsWith("`", StringComparison.Ordinal) ? text3.IndexOf('`', 1) : (-1));

						questFile.Grade = ((num > 0) ? text3.Substring(1, num - 1) : PvfModelBase.StripBacktick(text3));

					}

					break;

				case 'l':

					if (text2 == "level")

					{

						questFile.Level = PvfModelBase.ParseIntPair(text);

					}

					break;

				case 'e':

					if (text2 == "event" && PvfModelBase.ParseInt(text) != 0)

					{

						questFile.IsEvent = true;

					}

					break;

				}

				break;

			case 8:

				switch (text2[1])

				{

				case 'c':

					if (text2 == "schedule")

					{

						questFile.ScheduleId = PvfModelBase.ParseInt(text);

					}

					break;

				case 'u':

					if (text2 == "sub type")

					{

						questFile.SubType = PvfModelBase.ParseInt(text);

					}

					break;

				case 'n':

					if (text2 == "int data")

					{

						questFile.IntData = text;

					}

					break;

				}

				break;

			case 19:

				switch (text2[0])

				{

				case 's':

					if (text2 == "show quest on event")

					{

						questFile.ShowQuestOnEvent = PvfModelBase.ParseInt(text);

					}

					break;

				case 'm':

					if (text2 == "monster reward item")

					{

						questFile.MonsterRewardItem = text;

						questFile.MonsterRewardItems = MonsterRewardItemEntry.ParseList(text);

					}

					break;

				}

				break;

			case 10:

				switch (text2[0])

				{

				case 'd':

					if (text2 == "difficulty")

					{

						questFile.Difficulty = PvfModelBase.StripBacktick(text);

					}

					break;

				case 's':

					if (text2 == "sub reward")

					{

						questFile.SubReward = text;

					}

					break;

				case 'm':

					if (text2 == "main quest")

					{

						questFile.MainQuest = PvfModelBase.ParseInt(text);

					}

					break;

				}

				break;

			case 9:

				switch (text2[0])

				{

				case 'g':

					if (text2 == "grow type")

					{

						questFile.GrowType = PvfModelBase.ParseInt(text);

					}

					break;

				case 'n':

					if (text2 == "npc index")

					{

						questFile.NpcIndex = PvfModelBase.ParseInt(text);

					}

					break;

				case 'a':

				{

					if (!(text2 == "attribute"))

					{

						break;

					}

					string[] array = text.Split('`', StringSplitOptions.RemoveEmptyEntries);

					for (int i = 0; i < array.Length; i++)

					{

						if (PvfModelBase.StripBacktick(array[i].Trim()).Equals("not give exp quest", StringComparison.OrdinalIgnoreCase))

						{

							questFile.NotGiveExperience = true;

						}

					}

					break;

				}

				}

				break;

			case 11:

				switch (text2[0])

				{

				case 'g':

					if (text2 == "grow number")

					{

						questFile.GrowNumber = PvfModelBase.ParseInt(text);

					}

					break;

				case 'r':

					if (text2 == "reward type")

					{

						questFile.RewardType = PvfModelBase.StripBacktick(text);

					}

					break;

				case 'c':

					if (text2 == "cant giveup")

					{

						questFile.CantGiveupValue = PvfModelBase.ParseInt(text);

					}

					break;

				}

				break;

			case 14:

				switch (text2[0])

				{

				case 'a':

					if (text2 == "awakening type")

					{

						questFile.AwakeningType = PvfModelBase.ParseInt(text);

					}

					break;

				case 'd':

					if (text2 == "depend message")

					{

						questFile.DependMessage = PvfModelBase.StripBacktick(text);

					}

					break;

				case 'r':

					if (text2 == "relation quest")

					{

						questFile.RelationQuest = text;

					}

					break;

				case 'e':

					if (text2 == "exposed by npc")

					{

						questFile.ExposedByNpc = text;

					}

					break;

				case 'c':

					if (text2 == "creature level")

					{

						questFile.CreatureLevel = PvfModelBase.ParseInt(text);

					}

					break;

				}

				break;

			case 20:

				switch (text2[0])

				{

				case 'n':

					if (text2 == "non target character")

					{

						questFile.NonTargetCharacter = text;

					}

					break;

				case 'f':

					if (text2 == "first exposed by npc")

					{

						questFile.FirstExposedByNpc = text;

					}

					break;

				}

				break;

			case 18:

				switch (text2[0])

				{

				case 'c':

					if (text2 == "complete npc index")

					{

						questFile.CompleteNpcIndex = PvfModelBase.ParseInt(text);

					}

					break;

				case 'p':

					if (text2 == "pre required quest")

					{

						if (questFile.PreRequiredQuestGroups == null)

						{

							questFile.PreRequiredQuestGroups = new List<string>();

						}

						questFile.PreRequiredQuestGroups.Add(text);

						questFile.PreRequiredQuest = (string.IsNullOrEmpty(questFile.PreRequiredQuest) ? text : (questFile.PreRequiredQuest + " " + text));

					}

					break;

				case 's':

					if (text2 == "substitutive names")

					{

						questFile.SubstitutiveNames = text;

					}

					break;

				}

				break;

			case 17:

				switch (text2[1])

				{

				case 'o':

					if (text2 == "condition message")

					{

						questFile.ConditionMessage = PvfModelBase.StripBacktick(text);

					}

					break;

				case 'n':

					if (text2 == "enemy reward item")

					{

						questFile.EnemyRewardItem = text;

						questFile.EnemyRewardItems = EnemyRewardItemEntry.ParseList(text);

					}

					break;

				case 'l':

					if (text2 == "clear reward item")

					{

						questFile.ClearRewardItem = text;

						questFile.ClearRewardItems = ClearRewardItemEntry.ParseList(text);

					}

					break;

				}

				break;

			case 13:

				switch (text2[0])

				{

				case 's':

					if (text2 == "solve message")

					{

						questFile.SolveMessage = PvfModelBase.StripBacktick(text);

					}

					break;

				case 'g':

					if (text2 == "gold multiple")

					{

						questFile.GoldMultiple = PvfModelBase.ParseInt(text);

					}

					break;

				case 'a':

					if (text2 == "account quest")

					{

						questFile.IsAccountQuest = PvfModelBase.ParseInt(text) != 0;

					}

					break;

				case 'c':

					if (text2 == "creature kind")

					{

						questFile.CreatureKind = PvfModelBase.ParseInt(text);

					}

					break;

				}

				break;

			case 15:

				switch (text2[2])

				{

				case 'w':

					if (text2 == "reward int data")

					{

						questFile.RewardIntData = text;

					}

					break;

				case 'c':

					if (text2 == "exception quest")

					{

						questFile.ExceptionQuest = text;

					}

					break;

				case 'l':

					if (text2 == "collision quest")

					{

						if (questFile.CollisionQuestGroups == null)

						{

							questFile.CollisionQuestGroups = new List<string>();

						}

						questFile.CollisionQuestGroups.Add(text);

						questFile.CollisionQuest = (string.IsNullOrEmpty(questFile.CollisionQuest) ? text : (questFile.CollisionQuest + " " + text));

					}

					break;

				case 'p':

					if (text2 == "expertjob level")

					{

						string[] array2 = text.Split(new char[2] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);

						if (array2.Length >= 1 && int.TryParse(array2[0], out var result))

						{

							questFile.ExpertJobType = result;

						}

						if (array2.Length >= 2 && int.TryParse(array2[1], out var result2))

						{

							questFile.ExpertJobLevel = result2;

						}

					}

					break;

				}

				break;

			case 25:

				switch (text2[0])

				{

				case 'r':

					if (text2 == "reward selection int data")

					{

						questFile.RewardSelectionIntData = text;

					}

					break;

				case 'm':

					if (text2 == "multi condition min clear")

					{

						questFile.MultiConditionMinClear = PvfModelBase.ParseInt(text);

					}

					break;

				case 'p':

					if (text2 == "pre required quest answer")

					{

						if (questFile.PreRequiredQuestAnswerGroups == null)

						{

							questFile.PreRequiredQuestAnswerGroups = new List<string>();

						}

						questFile.PreRequiredQuestAnswerGroups.Add(text);

						questFile.PreRequiredQuestAnswer = (string.IsNullOrEmpty(questFile.PreRequiredQuestAnswer) ? text : (questFile.PreRequiredQuestAnswer + " " + text));

					}

					break;

				}

				break;

			case 16:

				switch (text2[0])

				{

				case 't':

					if (text2 == "target character")

					{

						questFile.TargetCharacter = text;

					}

					break;

				case 'd':

					if (text2 == "depend give item")

					{

						questFile.DependGiveItem = text;

					}

					break;

				case 'j':

					if (text2 == "job change quest")

					{

						questFile.JobChangeQuestValue = PvfModelBase.ParseInt(text);

					}

					break;

				}

				break;

			case 29:

				if (text2 == "synchronization account quest")

				{

					questFile.SynchronizationAccountQuest = PvfModelBase.ParseInt(text) != 0;

				}

				break;

			case 3:

				if (text2 == "job")

				{

					questFile.Job = PvfModelBase.StripBacktick(text);

				}

				break;

			case 28:

				if (text2 == "multi condition direct check")

				{

					questFile.MultiConditionDirectCheck = true;

				}

				break;

			case 6:

				if (text2 == "dialog")

				{

					questFile.Dialog = text;

				}

				break;

			case 12:

				if (text2 == "dungeon info")

				{

					questFile.DungeonInfo = text;

				}

				break;

			case 23:

				if (text2 == "account collision quest")

				{

					if (questFile.AccountCollisionQuestGroups == null)

					{

						questFile.AccountCollisionQuestGroups = new List<string>();

					}

					questFile.AccountCollisionQuestGroups.Add(text);

					questFile.AccountCollisionQuest = (string.IsNullOrEmpty(questFile.AccountCollisionQuest) ? text : (questFile.AccountCollisionQuest + " " + text));

				}

				break;

			case 24:

				if (text2 == "ignore quest level 4 exp")

				{

					questFile.IgnoreQuestLevel4Exp = PvfModelBase.ParseInt(text) != 0;

				}

				break;

			}

		}

		return questFile;

	}

}

