using System.Collections.Generic;

using System.Text.RegularExpressions;



namespace PvfLib;



public class EquipmentFile : PvfModelBase

{

	public string Name { get; set; }



	public string Name2 { get; set; }



	public string Explain { get; set; }



	public string BasicExplain { get; set; }



	public string DetailExplain { get; set; }



	public string FlavorText { get; set; }



	public int Grade { get; set; } = -1;



	public int Rarity { get; set; } = -1;



	public int MinimumLevel { get; set; } = -1;



	public int MaximumLevel { get; set; } = -1;



	public string EquipmentType { get; set; }



	public int SubType { get; set; } = -1;



	public string AttachType { get; set; }



	public string ItemGroupName { get; set; }



	public int PhysicalAttack { get; set; }



	public int MagicalAttack { get; set; }



	public int PhysicalDefense { get; set; }



	public int MagicalDefense { get; set; }



	public int[] EquipmentPhysicalDefense { get; set; }



	public int[] EquipmentMagicalDefense { get; set; }



	public int[] EquipmentPhysicalAttack { get; set; }



	public int[] EquipmentMagicalAttack { get; set; }



	public int HpMax { get; set; }



	public int MpMax { get; set; }



	public int AttackSpeed { get; set; }



	public int CastSpeed { get; set; }



	public int MoveSpeed { get; set; }



	public int MpRegenSpeed { get; set; }



	public int HpRegenSpeed { get; set; }



	public int PhysicalCriticalHit { get; set; }



	public int MagicalCriticalHit { get; set; }



	public int HitRecovery { get; set; }



	public int AttackSuccess { get; set; }



	public int CreatureFoodConsumeRate { get; set; }



	public int ExpAdvantage { get; set; }



	public int Price { get; set; } = -1;



	public int RepairPrice { get; set; } = -1;



	public int AddRepairPrice { get; set; } = -1;



	public int Value { get; set; } = -1;



	public int AddPrice { get; set; }



	public int AddValue { get; set; } = -1;



	public int CreationRate { get; set; } = -1;



	public int Durability { get; set; } = -1;



	public int Weight { get; set; } = -1;



	public int CoolTime { get; set; } = -1;



	public int InventoryLimit { get; set; } = -1;



	public string NeedMaterial { get; set; }



	public int UpgradeProbabilityIncrease { get; set; }



	public string Icon { get; set; }



	public string FieldImage { get; set; }



	public string IconMark { get; set; }



	public string MoveWav { get; set; }



	public int PartSetIndex { get; set; } = -1;



	public int OutputIndex { get; set; } = -1;



	public int[] ForceResultItemRule { get; set; }



	public int ClearAvatar { get; set; }



	public List<int> EnableDye { get; set; } = new List<int>();



	public bool IsDyeEnabled

	{

		get

		{

			if (EnableDye.Count > 0)

			{

				return EnableDye[0] == 1;

			}

			return false;

		}

	}



	public string UsableJob { get; set; }



	public string ImpossibleContents { get; set; }



	public List<string> ImpossibleContentItems { get; set; } = new List<string>();



	public string ItemCategory { get; set; }



	public EquipmentEmancipateInfo Emancipate { get; set; }



	public static EquipmentFile Parse(string content)

	{

		if (string.IsNullOrEmpty(content))

		{

			return new EquipmentFile

			{

				Content = (content ?? ""),

				Root = new ScriptNode

				{

					Tag = "ROOT"

				}

			};

		}

		ScriptNode scriptNode = new ScriptParser().Parse(content);

		EquipmentFile equipmentFile = new EquipmentFile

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

						equipmentFile.Name = PvfModelBase.StripBacktick(text);

					}

					break;

				case 'i':

					if (text2 == "icon")

					{

						equipmentFile.Icon = text;

					}

					break;

				}

				break;

			case 5:

				switch (text2[0])

				{

				case 'n':

					if (text2 == "name2")

					{

						equipmentFile.Name2 = PvfModelBase.StripBacktick(text);

					}

					break;

				case 'g':

					if (text2 == "grade")

					{

						equipmentFile.Grade = PvfModelBase.ParseInt(text);

					}

					break;

				case 'p':

					if (text2 == "price")

					{

						equipmentFile.Price = PvfModelBase.ParseInt(text);

					}

					break;

				case 'v':

					if (text2 == "value")

					{

						equipmentFile.Value = PvfModelBase.ParseInt(text);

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

						equipmentFile.BasicExplain = PvfModelBase.StripBacktick(text);

					}

					break;

				case 'm':

					if (!(text2 == "minimum level"))

					{

						if (text2 == "maximum level")

						{

							equipmentFile.MaximumLevel = PvfModelBase.ParseInt(text);

						}

					}

					else

					{

						equipmentFile.MinimumLevel = PvfModelBase.ParseInt(text);

					}

					break;

				case 'e':

					if (text2 == "exp advantage")

					{

						equipmentFile.ExpAdvantage = PvfModelBase.ParseInt(text);

					}

					break;

				case 'c':

					if (text2 == "creation rate")

					{

						equipmentFile.CreationRate = PvfModelBase.ParseInt(text);

					}

					break;

				case 'n':

					if (text2 == "need material")

					{

						equipmentFile.NeedMaterial = text;

					}

					break;

				case 'i':

					if (text2 == "item category")

					{

						equipmentFile.ItemCategory = PvfModelBase.StripBacktick(text);

					}

					break;

				}

				break;

			case 14:

				switch (text2[0])

				{

				case 'd':

					if (text2 == "detail explain")

					{

						equipmentFile.DetailExplain = PvfModelBase.StripBacktick(text);

					}

					break;

				case 'e':

					if (text2 == "equipment type")

					{

						equipmentFile.EquipmentType = text;

					}

					break;

				case 'm':

					if (!(text2 == "magical attack"))

					{

						if (text2 == "mp regen speed")

						{

							equipmentFile.MpRegenSpeed = PvfModelBase.ParseInt(text);

						}

					}

					else

					{

						equipmentFile.MagicalAttack = PvfModelBase.ParseInt(text);

					}

					break;

				case 'h':

					if (text2 == "hp regen speed")

					{

						equipmentFile.HpRegenSpeed = PvfModelBase.ParseInt(text);

					}

					break;

				case 'a':

					if (text2 == "attack success")

					{

						equipmentFile.AttackSuccess = PvfModelBase.ParseInt(text);

					}

					break;

				case 'p':

					if (text2 == "part set index")

					{

						equipmentFile.PartSetIndex = PvfModelBase.ParseInt(text);

					}

					break;

				}

				break;

			case 11:

				switch (text2[1])

				{

				case 'l':

					if (text2 == "flavor text")

					{

						equipmentFile.FlavorText = PvfModelBase.StripBacktick(text);

					}

					break;

				case 't':

					if (text2 == "attach type")

					{

						equipmentFile.AttachType = PvfModelBase.StripBacktick(text);

					}

					break;

				case 'i':

					if (text2 == "field image")

					{

						equipmentFile.FieldImage = text;

					}

					break;

				}

				break;

			case 6:

				switch (text2[0])

				{

				case 'r':

					if (text2 == "rarity")

					{

						equipmentFile.Rarity = PvfModelBase.ParseInt(text);

					}

					break;

				case 'h':

					if (text2 == "hp max")

					{

						equipmentFile.HpMax = PvfModelBase.ParseInt(text);

					}

					break;

				case 'm':

					if (text2 == "mp max")

					{

						equipmentFile.MpMax = PvfModelBase.ParseInt(text);

					}

					break;

				case 'w':

					if (text2 == "weight")

					{

						equipmentFile.Weight = PvfModelBase.ParseInt(text);

					}

					break;

				}

				break;

			case 8:

				switch (text2[0])

				{

				case 's':

					if (text2 == "sub type")

					{

						equipmentFile.SubType = PvfModelBase.ParseInt(text);

					}

					break;

				case 'm':

					if (text2 == "move wav")

					{

						equipmentFile.MoveWav = PvfModelBase.StripBacktick(text);

					}

					break;

				}

				break;

			case 15:

				switch (text2[1])

				{

				case 't':

					if (text2 == "item group name")

					{

						equipmentFile.ItemGroupName = PvfModelBase.StripBacktick(text);

					}

					break;

				case 'h':

					if (text2 == "physical attack")

					{

						equipmentFile.PhysicalAttack = PvfModelBase.ParseInt(text);

					}

					break;

				case 'a':

					if (text2 == "magical defense")

					{

						equipmentFile.MagicalDefense = PvfModelBase.ParseInt(text);

					}

					break;

				case 'n':

					if (text2 == "inventory limit")

					{

						equipmentFile.InventoryLimit = PvfModelBase.ParseInt(text);

					}

					break;

				}

				break;

			case 16:

				switch (text2[0])

				{

				case 'p':

					if (text2 == "physical defense")

					{

						equipmentFile.PhysicalDefense = PvfModelBase.ParseInt(text);

					}

					break;

				case 'a':

					if (text2 == "add repair price")

					{

						equipmentFile.AddRepairPrice = PvfModelBase.ParseInt(text);

					}

					break;

				}

				break;

			case 26:

				switch (text2[0])

				{

				case 'e':

					if (text2 == "equipment physical defense")

					{

						equipmentFile.EquipmentPhysicalDefense = PvfModelBase.ParseIntArray(text);

					}

					break;

				case 'c':

					if (text2 == "creature food consume rate")

					{

						equipmentFile.CreatureFoodConsumeRate = PvfModelBase.ParseInt(text);

					}

					break;

				}

				break;

			case 25:

				switch (text2[10])

				{

				case 'm':

					if (text2 == "equipment magical defense")

					{

						equipmentFile.EquipmentMagicalDefense = PvfModelBase.ParseIntArray(text);

					}

					break;

				case 'p':

					if (text2 == "equipment physical attack")

					{

						equipmentFile.EquipmentPhysicalAttack = PvfModelBase.ParseIntArray(text);

					}

					break;

				}

				break;

			case 12:

				switch (text2[0])

				{

				case 'a':

					if (text2 == "attack speed")

					{

						equipmentFile.AttackSpeed = PvfModelBase.ParseInt(text);

					}

					break;

				case 'h':

					if (text2 == "hit recovery")

					{

						equipmentFile.HitRecovery = PvfModelBase.ParseInt(text);

					}

					break;

				case 'r':

					if (text2 == "repair price")

					{

						equipmentFile.RepairPrice = PvfModelBase.ParseInt(text);

					}

					break;

				case 'o':

					if (text2 == "output index")

					{

						equipmentFile.OutputIndex = PvfModelBase.ParseInt(text);

					}

					break;

				case 'c':

					if (text2 == "clear avatar")

					{

						equipmentFile.ClearAvatar = PvfModelBase.ParseInt(text);

					}

					break;

				}

				break;

			case 10:

				switch (text2[1])

				{

				case 'a':

					if (text2 == "cast speed")

					{

						equipmentFile.CastSpeed = PvfModelBase.ParseInt(text);

					}

					break;

				case 'o':

					if (text2 == "move speed")

					{

						equipmentFile.MoveSpeed = PvfModelBase.ParseInt(text);

					}

					break;

				case 'u':

					if (text2 == "durability")

					{

						equipmentFile.Durability = PvfModelBase.ParseInt(text);

					}

					break;

				case 'm':

					if (text2 == "emancipate")

					{

						equipmentFile.Emancipate = B(child, content);

					}

					break;

				case 'n':

					if (text2 == "enable dye")

					{

						equipmentFile.EnableDye = a(child, content);

					}

					break;

				case 's':

					if (text2 == "usable job")

					{

						equipmentFile.UsableJob = PvfModelBase.StripBacktick(text);

					}

					break;

				}

				break;

			case 21:

				switch (text2[0])

				{

				case 'p':

					if (text2 == "physical critical hit")

					{

						equipmentFile.PhysicalCriticalHit = PvfModelBase.ParseInt(text);

					}

					break;

				case 'u':

					if (text2 == "upgrade prob increase")

					{

						equipmentFile.UpgradeProbabilityIncrease = PvfModelBase.ParseInt(text);

					}

					break;

				}

				break;

			case 9:

				switch (text2[5])

				{

				case 'r':

					if (text2 == "add price")

					{

						equipmentFile.AddPrice = PvfModelBase.ParseInt(text);

					}

					break;

				case 'a':

					if (text2 == "add value")

					{

						equipmentFile.AddValue = PvfModelBase.ParseInt(text);

					}

					break;

				case 't':

					if (text2 == "cool time")

					{

						equipmentFile.CoolTime = PvfModelBase.ParseInt(text);

					}

					break;

				case 'm':

					if (text2 == "icon mark")

					{

						equipmentFile.IconMark = text;

					}

					break;

				}

				break;

			case 7:

				if (text2 == "explain")

				{

					equipmentFile.Explain = PvfModelBase.StripBacktick(text);

				}

				break;

			case 24:

				if (text2 == "equipment magical attack")

				{

					equipmentFile.EquipmentMagicalAttack = PvfModelBase.ParseIntArray(text);

				}

				break;

			case 20:

				if (text2 == "magical critical hit")

				{

					equipmentFile.MagicalCriticalHit = PvfModelBase.ParseInt(text);

				}

				break;

			case 22:

				if (text2 == "force result item rule")

				{

					equipmentFile.ForceResultItemRule = PvfModelBase.ParseIntArray(text);

				}

				break;

			case 19:

				if (text2 == "impossible contents")

				{

					equipmentFile.ImpossibleContents = text;

					equipmentFile.ImpossibleContentItems = A(child, content);

				}

				break;

			}

		}

		if (equipmentFile.EnableDye.Count == 0)

		{

			equipmentFile.EnableDye = A(content, "enable dye");

		}

		return equipmentFile;

	}



	private static List<string> A(ScriptNode P_0, string P_1)

	{

		List<string> list = new List<string>();

		if (P_0 == null || P_0.DataItems == null)

		{

			return list;

		}

		foreach (ScriptDataItem dataItem in P_0.DataItems)

		{

			string text = PvfModelBase.StripBacktick(dataItem.GetContent(P_1).Trim());

			if (!string.IsNullOrWhiteSpace(text))

			{

				list.Add(text.Trim());

			}

		}

		return list;

	}



	private static List<int> a(ScriptNode P_0, string P_1)

	{

		return PvfScriptValueReader.a(P_0, P_1);

	}



	private static List<int> A(string P_0, string P_1)

	{

		if (string.IsNullOrWhiteSpace(P_0) || string.IsNullOrWhiteSpace(P_1))

		{

			return new List<int>();

		}

		string pattern = "\\[" + Regex.Escape(P_1) + "\\](?<body>.*?)\\[/" + Regex.Escape(P_1) + "\\]";

		Match match = Regex.Match(P_0, pattern, RegexOptions.IgnoreCase | RegexOptions.Singleline);

		if (!match.Success)

		{

			return new List<int>();

		}

		int[] array = PvfModelBase.ParseIntArray(match.Groups["body"].Value);

		if (array == null)

		{

			return new List<int>();

		}

		return new List<int>(array);

	}



	private static EquipmentEmancipateInfo B(ScriptNode P_0, string P_1)

	{

		EquipmentEmancipateInfo equipmentEmancipateInfo = new EquipmentEmancipateInfo();

		if (P_0 == null)

		{

			return equipmentEmancipateInfo;

		}

		foreach (ScriptNode child in P_0.Children)

		{

			string text = child.Tag.ToLowerInvariant();

			if (!(text == "emancipate type"))

			{

				if (!(text == "input"))

				{

					if (text == "output")

					{

						A(child, P_1, equipmentEmancipateInfo.Outputs);

					}

				}

				else

				{

					A(child, P_1, equipmentEmancipateInfo.Inputs);

				}

			}

			else

			{

				equipmentEmancipateInfo.Type = PvfModelBase.ParseInt(child.GetFirstDataContent(P_1));

			}

		}

		return equipmentEmancipateInfo;

	}



	private static void A(ScriptNode P_0, string P_1, List<EquipmentEmancipateEntry> P_2)

	{

		if (P_0 == null || P_2 == null)

		{

			return;

		}

		foreach (ScriptDataItem dataItem in P_0.DataItems)

		{

			int[] array = PvfModelBase.ParseIntArray(dataItem.GetContent(P_1));

			for (int i = 0; i + 1 < array.Length; i += 2)

			{

				if (array[i] > 0 && array[i + 1] > 0)

				{

					P_2.Add(new EquipmentEmancipateEntry

					{

						ItemId = array[i],

						Count = array[i + 1]

					});

				}

			}

		}

	}

}

