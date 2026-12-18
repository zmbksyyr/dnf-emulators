using System;

using System.Collections.Generic;



namespace PvfLib;



public class SkillFile : PvfModelBase

{

	public string Name { get; set; }



	public string Explain { get; set; }



	public string BasicExplain { get; set; }



	public string ExplainEx { get; set; }



	public string BasicExplainEx { get; set; }



	public string Type { get; set; }



	public int SkillClass { get; set; } = -1;



	public string Icon { get; set; }



	public int MaximumLevel { get; set; } = -1;



	public string MaximumLevelValues { get; set; }



	public string GrowtypeMaximumLevel { get; set; }



	public int RequiredLevel { get; set; } = -1;



	public string RequiredLevelRange { get; set; }



	public string PreRequiredSkill { get; set; }



	public string PurchaseCost { get; set; }



	public string SpecialPurchaseCost { get; set; }



	public string SpecialLevelUp { get; set; }



	public string ConsumeMp { get; set; }



	public string ConsumeItem { get; set; }



	public int CoolTime { get; set; } = -1;



	public int StartCoolTime { get; set; } = -1;



	public string CastingTime { get; set; }



	public string Command { get; set; }



	public string CommandKeyExplain { get; set; }



	public string CommandCustomizing { get; set; }



	public string SkillCommandAdvantage { get; set; }



	public List<string> LevelInfos { get; set; } = new List<string>();



	public List<string> StaticDatas { get; set; } = new List<string>();



	public List<string> LevelProperties { get; set; } = new List<string>();



	public string SkillFitnessGrowtype { get; set; }



	public string SkillFitnessSecondGrowtype { get; set; }



	public string SecondGrowtypeMaximumLevel { get; set; }



	public bool IsFixedLevelSkill { get; set; }



	public int FixedLevelBase { get; set; }



	public int FixedLevelInterval { get; set; } = 1;



	public int FixedLevelAddPerInterval { get; set; } = 1;



	public string FeatureSkillType { get; set; }



	public int FeatureSkillIndex { get; set; } = -1;



	public string Pvp { get; set; }



	public string Dungeon { get; set; }



	public string DeathTower { get; set; }



	public string Warroom { get; set; }



	public string ExecutableStates { get; set; }



	public string ExecutableSkills { get; set; }



	public int DurabilityDecreaseRate { get; set; } = -1;



	public string WeaponEffectType { get; set; }



	public string SkillPreloadingImage { get; set; }



	public string ShakeScreen { get; set; }



	public int AutoCooltimeApply { get; set; } = -1;



	public string SkillStyleText { get; set; }



	public static SkillFile Parse(string content)

	{

		if (string.IsNullOrEmpty(content))

		{

			return new SkillFile

			{

				Content = (content ?? ""),

				Root = new ScriptNode

				{

					Tag = "ROOT"

				}

			};

		}

		ScriptNode scriptNode = new ScriptParser().Parse(content);

		SkillFile skillFile = new SkillFile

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

						skillFile.Name = PvfModelBase.StripBacktick(text);

					}

					break;

				case 't':

					if (text2 == "type")

					{

						skillFile.Type = PvfModelBase.StripBacktick(text);

					}

					break;

				case 'i':

					if (text2 == "icon")

					{

						skillFile.Icon = text;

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

						skillFile.Explain = PvfModelBase.StripBacktick(text);

					}

					break;

				case 'c':

					if (text2 == "command")

					{

						skillFile.Command = text;

					}

					break;

				case 'd':

					if (text2 == "dungeon")

					{

						skillFile.Dungeon = text;

					}

					break;

				case 'w':

					if (text2 == "warroom")

					{

						skillFile.Warroom = text;

					}

					break;

				}

				break;

			case 13:

				switch (text2[0])

				{

				case 'b':

					if (text2 == "basic explain")

					{

						skillFile.BasicExplain = PvfModelBase.StripBacktick(text);

					}

					break;

				case 'm':

					if (text2 == "maximum level")

					{

						skillFile.MaximumLevel = PvfModelBase.ParseInt(text);

						skillFile.MaximumLevelValues = text;

					}

					break;

				case 'p':

					if (text2 == "purchase cost")

					{

						skillFile.PurchaseCost = text;

					}

					break;

				}

				break;

			case 10:

				switch (text2[0])

				{

				case 'e':

					if (text2 == "explain ex")

					{

						skillFile.ExplainEx = PvfModelBase.StripBacktick(text);

					}

					break;

				case 'c':

					if (text2 == "consume mp")

					{

						skillFile.ConsumeMp = text;

					}

					break;

				case 'l':

					if (text2 == "level info")

					{

						skillFile.LevelInfos.Add(text);

					}

					break;

				}

				break;

			case 16:

				switch (text2[0])

				{

				case 'b':

					if (text2 == "basic explain ex")

					{

						skillFile.BasicExplainEx = PvfModelBase.StripBacktick(text);

					}

					break;

				case 's':

					if (text2 == "special level up")

					{

						skillFile.SpecialLevelUp = text;

					}

					break;

				}

				break;

			case 11:

				switch (text2[1])

				{

				case 'k':

					if (text2 == "skill class")

					{

						skillFile.SkillClass = PvfModelBase.ParseInt(text);

					}

					break;

				case 't':

					if (text2 == "static data")

					{

						skillFile.StaticDatas.Add(text);

					}

					break;

				case 'e':

					if (text2 == "death tower")

					{

						skillFile.DeathTower = text;

					}

					break;

				}

				break;

			case 22:

				switch (text2[8])

				{

				case ' ':

					if (text2 == "growtype maximum level")

					{

						skillFile.GrowtypeMaximumLevel = text;

					}

					break;

				case 't':

					if (text2 == "skill fitness growtype")

					{

						skillFile.SkillFitnessGrowtype = text;

					}

					break;

				case 'l':

					if (text2 == "add level per interval")

					{

						skillFile.FixedLevelAddPerInterval = Math.Max(1, PvfModelBase.ParseInt(text));

					}

					break;

				case 'e':

					if (text2 == "skill preloading image")

					{

						skillFile.SkillPreloadingImage = text;

					}

					break;

				}

				break;

			case 14:

				switch (text2[0])

				{

				case 'r':

					if (text2 == "required level")

					{

						skillFile.RequiredLevel = PvfModelBase.ParseInt(text);

					}

					break;

				case 'l':

					if (text2 == "level property")

					{

						skillFile.LevelProperties.Add(text);

					}

					break;

				case 'i':

					if (text2 == "interval level")

					{

						skillFile.FixedLevelInterval = Math.Max(1, PvfModelBase.ParseInt(text));

					}

					break;

				case 's':

					if (text2 == "skillstyletext")

					{

						skillFile.SkillStyleText = text;

					}

					break;

				}

				break;

			case 18:

				switch (text2[0])

				{

				case 'p':

					if (text2 == "pre required skill")

					{

						skillFile.PreRequiredSkill = text;

					}

					break;

				case 'f':

					if (text2 == "feature skill type")

					{

						skillFile.FeatureSkillType = text;

					}

					break;

				case 'w':

					if (text2 == "weapon effect type")

					{

						skillFile.WeaponEffectType = text;

					}

					break;

				}

				break;

			case 12:

				switch (text2[1])

				{

				case 'o':

					if (text2 == "consume item")

					{

						skillFile.ConsumeItem = text;

					}

					break;

				case 'a':

					if (text2 == "casting time")

					{

						skillFile.CastingTime = text;

					}

					break;

				case 'h':

					if (text2 == "shake screen")

					{

						skillFile.ShakeScreen = text;

					}

					break;

				}

				break;

			case 19:

				switch (text2[8])

				{

				case 'k':

					if (text2 == "command key explain")

					{

						skillFile.CommandKeyExplain = PvfModelBase.StripBacktick(text);

					}

					break;

				case 'c':

					if (text2 == "command customizing")

					{

						skillFile.CommandCustomizing = text;

					}

					break;

				case 's':

					if (text2 == "feature skill index")

					{

						skillFile.FeatureSkillIndex = PvfModelBase.ParseInt(text);

					}

					break;

				case 'l':

					if (text2 == "auto cooltime apply")

					{

						skillFile.AutoCooltimeApply = PvfModelBase.ParseInt(text);

					}

					break;

				}

				break;

			case 29:

				switch (text2[1])

				{

				case 'k':

					if (text2 == "skill fitness second growtype")

					{

						skillFile.SkillFitnessSecondGrowtype = text;

					}

					break;

				case 'e':

					if (text2 == "second growtype maximum level")

					{

						skillFile.SecondGrowtypeMaximumLevel = text;

					}

					break;

				}

				break;

			case 17:

				switch (text2[12])

				{

				case 's':

					if (!(text2 == "fixed level skill"))

					{

						break;

					}

					skillFile.IsFixedLevelSkill = true;

					skillFile.FixedLevelBase = PvfModelBase.ParseInt(text);

					foreach (ScriptNode child2 in child.Children)

					{

						string s = ((child2.DataItems.Count > 0) ? child2.GetFirstDataContent(content).Trim() : "");

						string text3 = child2.Tag.ToLowerInvariant();

						if (!(text3 == "interval level"))

						{

							if (text3 == "add level per interval")

							{

								skillFile.FixedLevelAddPerInterval = Math.Max(1, PvfModelBase.ParseInt(s));

							}

						}

						else

						{

							skillFile.FixedLevelInterval = Math.Max(1, PvfModelBase.ParseInt(s));

						}

					}

					break;

				case 't':

					if (text2 == "executable states")

					{

						skillFile.ExecutableStates = text;

					}

					break;

				case 'k':

					if (text2 == "executable skills")

					{

						skillFile.ExecutableSkills = text;

					}

					break;

				}

				break;

			case 20:

				if (text2 == "required level range")

				{

					skillFile.RequiredLevelRange = text;

				}

				break;

			case 21:

				if (text2 == "special purchase cost")

				{

					skillFile.SpecialPurchaseCost = text;

				}

				break;

			case 9:

				if (text2 == "cool time")

				{

					skillFile.CoolTime = PvfModelBase.ParseInt(text);

				}

				break;

			case 15:

				if (text2 == "start cool time")

				{

					skillFile.StartCoolTime = PvfModelBase.ParseInt(text);

				}

				break;

			case 23:

				if (text2 == "skill command advantage")

				{

					skillFile.SkillCommandAdvantage = text;

				}

				break;

			case 3:

				if (text2 == "pvp")

				{

					skillFile.Pvp = text;

				}

				break;

			case 24:

				if (text2 == "durability decrease rate")

				{

					skillFile.DurabilityDecreaseRate = PvfModelBase.ParseInt(text);

				}

				break;

			}

		}

		return skillFile;

	}

}

