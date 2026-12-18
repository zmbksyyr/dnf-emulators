using System.Collections.Generic;

using System.Text.RegularExpressions;



namespace PvfLib;



public class AiConfigFile : PvfModelBase

{

	public string MinimumInfo { get; set; }



	public string AdditionalCharacterStatus { get; set; }



	public string CharacterStatusRate { get; set; }



	public int ThinkTerm { get; set; } = -1;



	public int DestinationChangeTerm { get; set; } = -1;



	public int Warlike { get; set; } = -1;



	public int Vision { get; set; } = -1;



	public int TargetingBonus { get; set; } = -1;



	public int KeepDistanceWithTarget { get; set; } = -1;



	public int KeepRangeDistanceWithTarget { get; set; } = -1;



	public int FarAttackReactionRate { get; set; } = -1;



	public int AttackDamageRate { get; set; } = -1;



	public string Equipment { get; set; }



	public string Skill { get; set; }



	public string QuickSkill { get; set; }



	public string QuickItem { get; set; }



	public string KeyStream { get; set; }



	public string ArmorSubtype { get; set; }



	public string AddEquipmentStatusFromLevel { get; set; }



	public List<string> OnAttacks { get; set; } = new List<string>();



	public List<string> OnDamages { get; set; } = new List<string>();



	public List<string> OnAppears { get; set; } = new List<string>();



	public List<string> OnDies { get; set; } = new List<string>();



	public List<string> OnKeys { get; set; } = new List<string>();



	public List<string> OnStands { get; set; } = new List<string>();



	public int NoCooltime { get; set; } = -1;



	public int Team { get; set; } = -1;



	public int HpRate { get; set; } = -1;



	public int MpRate { get; set; } = -1;



	public int PhysicalAttackRate { get; set; } = -1;



	public int MagicalAttackRate { get; set; } = -1;



	public string AppearancePoint { get; set; }



	public List<AiDeathTowerItem> DeathTowerItems { get; set; } = new List<AiDeathTowerItem>();



	public List<string> PartyMembers { get; set; } = new List<string>();



	public static AiConfigFile Parse(string content)

	{

		if (string.IsNullOrEmpty(content))

		{

			return new AiConfigFile

			{

				Content = (content ?? ""),

				Root = new ScriptNode

				{

					Tag = "ROOT"

				}

			};

		}

		ScriptNode scriptNode = new ScriptParser().Parse(content);

		AiConfigFile aiConfigFile = new AiConfigFile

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

			case 12:

				switch (text2[0])

				{

				case 'm':

					if (text2 == "minimum info")

					{

						aiConfigFile.MinimumInfo = text;

					}

					break;

				case 'p':

					if (text2 == "party member")

					{

						aiConfigFile.PartyMembers.Add(text);

					}

					break;

				}

				break;

			case 10:

				switch (text2[0])

				{

				case 't':

					if (text2 == "think term")

					{

						aiConfigFile.ThinkTerm = PvfModelBase.ParseInt(text);

					}

					break;

				case 'q':

					if (text2 == "quick item")

					{

						aiConfigFile.QuickItem = text;

					}

					break;

				case 'k':

					if (text2 == "key stream")

					{

						aiConfigFile.KeyStream = text;

					}

					break;

				}

				break;

			case 7:

				switch (text2[0])

				{

				case 'w':

					if (text2 == "warlike")

					{

						aiConfigFile.Warlike = PvfModelBase.ParseInt(text);

					}

					break;

				case 'h':

					if (text2 == "hp rate")

					{

						aiConfigFile.HpRate = PvfModelBase.ParseInt(text);

					}

					break;

				case 'm':

					if (text2 == "mp rate")

					{

						aiConfigFile.MpRate = PvfModelBase.ParseInt(text);

					}

					break;

				}

				break;

			case 6:

				switch (text2[3])

				{

				case 'i':

					if (text2 == "vision")

					{

						aiConfigFile.Vision = PvfModelBase.ParseInt(text);

					}

					break;

				case 'd':

					if (text2 == "on die")

					{

						aiConfigFile.OnDies.Add(text);

					}

					break;

				case 'k':

					if (text2 == "on key")

					{

						aiConfigFile.OnKeys.Add(text);

					}

					break;

				}

				break;

			case 31:

				switch (text2[0])

				{

				case 'k':

					if (text2 == "keep range distance with target")

					{

						aiConfigFile.KeepRangeDistanceWithTarget = PvfModelBase.ParseInt(text);

					}

					break;

				case 'a':

					if (text2 == "add equipment status from level")

					{

						aiConfigFile.AddEquipmentStatusFromLevel = text;

					}

					break;

				}

				break;

			case 9:

				switch (text2[7])

				{

				case 'n':

					if (text2 == "equipment")

					{

						aiConfigFile.Equipment = text;

					}

					break;

				case 'c':

					if (text2 == "on attack")

					{

						aiConfigFile.OnAttacks.Add(text);

					}

					break;

				case 'g':

					if (text2 == "on damage")

					{

						aiConfigFile.OnDamages.Add(text);

					}

					break;

				case 'a':

					if (text2 == "on appear")

					{

						aiConfigFile.OnAppears.Add(text);

					}

					break;

				}

				break;

			case 11:

				switch (text2[0])

				{

				case 'q':

					if (text2 == "quick skill")

					{

						aiConfigFile.QuickSkill = text;

					}

					break;

				case 'n':

					if (text2 == "no cooltime")

					{

						aiConfigFile.NoCooltime = PvfModelBase.ParseInt(text);

					}

					break;

				}

				break;

			case 16:

				switch (text2[0])

				{

				case 'a':

					if (text2 == "appearance point")

					{

						aiConfigFile.AppearancePoint = text;

					}

					break;

				case 'd':

					if (text2 == "death tower item")

					{

						A(child, content, aiConfigFile.DeathTowerItems);

					}

					break;

				}

				break;

			case 27:

				if (text2 == "additional character status")

				{

					aiConfigFile.AdditionalCharacterStatus = text;

				}

				break;

			case 21:

				if (text2 == "character status rate")

				{

					aiConfigFile.CharacterStatusRate = text;

				}

				break;

			case 23:

				if (text2 == "destination change term")

				{

					aiConfigFile.DestinationChangeTerm = PvfModelBase.ParseInt(text);

				}

				break;

			case 15:

				if (text2 == "targeting bonus")

				{

					aiConfigFile.TargetingBonus = PvfModelBase.ParseInt(text);

				}

				break;

			case 25:

				if (text2 == "keep distance with target")

				{

					aiConfigFile.KeepDistanceWithTarget = PvfModelBase.ParseInt(text);

				}

				break;

			case 24:

				if (text2 == "far attack reaction rate")

				{

					aiConfigFile.FarAttackReactionRate = PvfModelBase.ParseInt(text);

				}

				break;

			case 18:

				if (text2 == "attack damage rate")

				{

					aiConfigFile.AttackDamageRate = PvfModelBase.ParseInt(text);

				}

				break;

			case 5:

				if (text2 == "skill")

				{

					aiConfigFile.Skill = text;

				}

				break;

			case 13:

				if (text2 == "armor subtype")

				{

					aiConfigFile.ArmorSubtype = text;

				}

				break;

			case 8:

				if (text2 == "on stand")

				{

					aiConfigFile.OnStands.Add(text);

				}

				break;

			case 4:

				if (text2 == "team")

				{

					aiConfigFile.Team = PvfModelBase.ParseInt(text);

				}

				break;

			case 20:

				if (text2 == "physical attack rate")

				{

					aiConfigFile.PhysicalAttackRate = PvfModelBase.ParseInt(text);

				}

				break;

			case 19:

				if (text2 == "magical attack rate")

				{

					aiConfigFile.MagicalAttackRate = PvfModelBase.ParseInt(text);

				}

				break;

			}

		}

		return aiConfigFile;

	}



	private static void A(ScriptNode P_0, string P_1, ICollection<AiDeathTowerItem> P_2)

	{

		List<int> list = new List<int>();

		foreach (ScriptDataItem dataItem in P_0.DataItems)

		{

			foreach (Match item in Regex.Matches(dataItem.GetContent(P_1) ?? string.Empty, "-?\\d+"))

			{

				if (int.TryParse(item.Value, out var result))

				{

					list.Add(result);

				}

			}

		}

		for (int i = 0; i + 1 < list.Count; i += 2)

		{

			P_2.Add(new AiDeathTowerItem

			{

				ItemId = list[i],

				DropRate = list[i + 1]

			});

		}

	}

}

