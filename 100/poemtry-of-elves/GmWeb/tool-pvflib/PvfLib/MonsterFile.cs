using System;

using System.Collections.Generic;

using System.Text.RegularExpressions;



namespace PvfLib;



public class MonsterFile : PvfModelBase

{

	public string Name { get; set; }



	public string FaceImage { get; set; }



	public string Category { get; set; }



	public List<string> Categories { get; set; } = new List<string>();



	public string AbilityCategory { get; set; }



	public int[] Level { get; set; }



	public int[] MoveSpeed { get; set; }



	public int[] AttackSpeed { get; set; }



	public int[] CastSpeed { get; set; }



	public int[] HitRecovery { get; set; }



	public int[] Weight { get; set; }



	public int Intelligence { get; set; } = -1;



	public int FloatingHeight { get; set; } = -1;



	public int Width { get; set; } = -1;



	public int[] FireResistance { get; set; }



	public int[] WaterResistance { get; set; }



	public int[] LightResistance { get; set; }



	public int[] DarkResistance { get; set; }



	public int[] LightningResistance { get; set; }



	public int[] StunResistance { get; set; }



	public int[] CurseResistance { get; set; }



	public int[] BlindResistance { get; set; }



	public int[] PoisonResistance { get; set; }



	public int[] FreezeResistance { get; set; }



	public int[] HoldResistance { get; set; }



	public int[] SleepResistance { get; set; }



	public int[] ConfuseResistance { get; set; }



	public int[] StoneResistance { get; set; }



	public int[] SlowResistance { get; set; }



	public int[] BleedingResistance { get; set; }



	public string WaitingAction { get; set; }



	public string MoveAction { get; set; }



	public string SitAction { get; set; }



	public string DamageAction1 { get; set; }



	public string DamageAction2 { get; set; }



	public string DownAction { get; set; }



	public string OverturnAction { get; set; }



	public string AttackAction { get; set; }



	public List<string> EtcActions { get; set; } = new List<string>();



	public string AiPattern { get; set; }



	public int Warlike { get; set; } = -1;



	public int Cooltime { get; set; } = -1;



	public int Vision { get; set; } = -1;



	public int ThinkTerm { get; set; } = -1;



	public int DestinationChangeTerm { get; set; } = -1;



	public int KeepDistanceWithTarget { get; set; } = -1;



	public int KeepRangeDistanceWithTarget { get; set; } = -1;



	public int LieFrame { get; set; } = -1;



	public string StuckbonusOnDamage { get; set; }



	public string AmbientSound { get; set; }



	public string AttackSound { get; set; }



	public string AppearSound { get; set; }



	public string DamageSound { get; set; }



	public string DieSound { get; set; }



	public string Normal { get; set; }



	public string Master { get; set; }



	public string Expert { get; set; }



	public string King { get; set; }



	public string Slayer { get; set; }



	public string DieEffect { get; set; }



	public string AttackInfo { get; set; }



	public string Item { get; set; }



	public List<MonsterCatchItemInfo> CatchItems { get; set; } = new List<MonsterCatchItemInfo>();



	public bool NoChampion { get; set; }



	public static MonsterFile Parse(string content)

	{

		if (string.IsNullOrEmpty(content))

		{

			return new MonsterFile

			{

				Content = (content ?? ""),

				Root = new ScriptNode

				{

					Tag = "ROOT"

				}

			};

		}

		ScriptNode scriptNode = new ScriptParser().Parse(content);

		MonsterFile monsterFile = new MonsterFile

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

						monsterFile.Name = PvfModelBase.StripBacktick(text);

					}

					break;

				case 'k':

					if (text2 == "king")

					{

						monsterFile.King = text;

					}

					break;

				case 'i':

					if (text2 == "item")

					{

						monsterFile.Item = text;

					}

					break;

				}

				break;

			case 10:

				switch (text2[0])

				{

				case 'f':

					if (text2 == "face image")

					{

						monsterFile.FaceImage = text;

					}

					break;

				case 'm':

					if (text2 == "move speed")

					{

						monsterFile.MoveSpeed = PvfModelBase.ParseIntPair(text);

					}

					break;

				case 'c':

					if (!(text2 == "cast speed"))

					{

						if (text2 == "catch item")

						{

							A(child, content, monsterFile.CatchItems);

						}

					}

					else

					{

						monsterFile.CastSpeed = PvfModelBase.ParseIntPair(text);

					}

					break;

				case 's':

					if (text2 == "sit action")

					{

						monsterFile.SitAction = PvfModelBase.StripBacktick(text);

					}

					break;

				case 'e':

					if (text2 == "etc action")

					{

						A(child, content, monsterFile.EtcActions);

					}

					break;

				case 'a':

					if (text2 == "ai pattern")

					{

						monsterFile.AiPattern = PvfModelBase.StripBacktick(text);

					}

					break;

				case 't':

					if (text2 == "think term")

					{

						monsterFile.ThinkTerm = PvfModelBase.ParseInt(text);

					}

					break;

				case 'd':

					if (text2 == "die effect")

					{

						monsterFile.DieEffect = text;

					}

					break;

				}

				break;

			case 8:

				switch (text2[1])

				{

				case 'a':

					if (text2 == "category")

					{

						monsterFile.Category = PvfModelBase.StripBacktick(text);

						A(child, content, monsterFile.Categories);

					}

					break;

				case 'o':

					if (text2 == "cooltime")

					{

						monsterFile.Cooltime = PvfModelBase.ParseInt(text);

					}

					break;

				}

				break;

			case 16:

				switch (text2[0])

				{

				case 'a':

					if (text2 == "ability category")

					{

						monsterFile.AbilityCategory = text;

					}

					break;

				case 'w':

					if (text2 == "water resistance")

					{

						monsterFile.WaterResistance = PvfModelBase.ParseIntPair(text);

					}

					break;

				case 'l':

					if (text2 == "light resistance")

					{

						monsterFile.LightResistance = PvfModelBase.ParseIntPair(text);

					}

					break;

				case 'c':

					if (text2 == "curse resistance")

					{

						monsterFile.CurseResistance = PvfModelBase.ParseIntPair(text);

					}

					break;

				case 'b':

					if (text2 == "blind resistance")

					{

						monsterFile.BlindResistance = PvfModelBase.ParseIntPair(text);

					}

					break;

				case 's':

					if (!(text2 == "sleep resistance"))

					{

						if (text2 == "stone resistance")

						{

							monsterFile.StoneResistance = PvfModelBase.ParseIntPair(text);

						}

					}

					else

					{

						monsterFile.SleepResistance = PvfModelBase.ParseIntPair(text);

					}

					break;

				}

				break;

			case 5:

				switch (text2[0])

				{

				case 'l':

					if (text2 == "level")

					{

						monsterFile.Level = PvfModelBase.ParseIntPair(text);

					}

					break;

				case 'w':

					if (text2 == "width")

					{

						monsterFile.Width = PvfModelBase.ParseInt(text);

					}

					break;

				}

				break;

			case 12:

				switch (text2[1])

				{

				case 't':

					if (!(text2 == "attack speed"))

					{

						if (text2 == "attack sound")

						{

							monsterFile.AttackSound = PvfModelBase.StripBacktick(text);

						}

					}

					else

					{

						monsterFile.AttackSpeed = PvfModelBase.ParseIntPair(text);

					}

					break;

				case 'i':

					if (text2 == "hit recovery")

					{

						monsterFile.HitRecovery = PvfModelBase.ParseIntPair(text);

					}

					break;

				case 'n':

					if (text2 == "intelligence")

					{

						monsterFile.Intelligence = PvfModelBase.ParseInt(text);

					}

					break;

				case 'p':

					if (text2 == "appear sound")

					{

						monsterFile.AppearSound = PvfModelBase.StripBacktick(text);

					}

					break;

				case 'a':

					if (text2 == "damage sound")

					{

						monsterFile.DamageSound = PvfModelBase.StripBacktick(text);

					}

					break;

				}

				break;

			case 6:

				switch (text2[0])

				{

				case 'w':

					if (text2 == "weight")

					{

						monsterFile.Weight = PvfModelBase.ParseIntPair(text);

					}

					break;

				case 'v':

					if (text2 == "vision")

					{

						monsterFile.Vision = PvfModelBase.ParseInt(text);

					}

					break;

				case 'n':

					if (text2 == "normal")

					{

						monsterFile.Normal = text;

					}

					break;

				case 'm':

					if (text2 == "master")

					{

						monsterFile.Master = text;

					}

					break;

				case 'e':

					if (text2 == "expert")

					{

						monsterFile.Expert = text;

					}

					break;

				case 's':

					if (text2 == "slayer")

					{

						monsterFile.Slayer = text;

					}

					break;

				}

				break;

			case 15:

				switch (text2[3])

				{

				case 'a':

					if (!(text2 == "floating height"))

					{

						if (!(text2 == "damage action 1"))

						{

							if (text2 == "damage action 2")

							{

								monsterFile.DamageAction2 = PvfModelBase.StripBacktick(text);

							}

						}

						else

						{

							monsterFile.DamageAction1 = PvfModelBase.StripBacktick(text);

						}

					}

					else

					{

						monsterFile.FloatingHeight = PvfModelBase.ParseInt(text);

					}

					break;

				case 'e':

					if (text2 == "fire resistance")

					{

						monsterFile.FireResistance = PvfModelBase.ParseIntPair(text);

					}

					break;

				case 'k':

					if (text2 == "dark resistance")

					{

						monsterFile.DarkResistance = PvfModelBase.ParseIntPair(text);

					}

					break;

				case 'n':

					if (text2 == "stun resistance")

					{

						monsterFile.StunResistance = PvfModelBase.ParseIntPair(text);

					}

					break;

				case 'd':

					if (text2 == "hold resistance")

					{

						monsterFile.HoldResistance = PvfModelBase.ParseIntPair(text);

					}

					break;

				case 'w':

					if (text2 == "slow resistance")

					{

						monsterFile.SlowResistance = PvfModelBase.ParseIntPair(text);

					}

					break;

				case 'r':

					if (text2 == "overturn action")

					{

						monsterFile.OverturnAction = PvfModelBase.StripBacktick(text);

					}

					break;

				}

				break;

			case 20:

				switch (text2[0])

				{

				case 'l':

					if (text2 == "lightning resistance")

					{

						monsterFile.LightningResistance = PvfModelBase.ParseIntPair(text);

					}

					break;

				case 's':

					if (text2 == "stuckbonus on damage")

					{

						monsterFile.StuckbonusOnDamage = text;

					}

					break;

				}

				break;

			case 17:

				switch (text2[0])

				{

				case 'p':

					if (text2 == "poison resistance")

					{

						monsterFile.PoisonResistance = PvfModelBase.ParseIntPair(text);

					}

					break;

				case 'f':

					if (text2 == "freeze resistance")

					{

						monsterFile.FreezeResistance = PvfModelBase.ParseIntPair(text);

					}

					break;

				}

				break;

			case 11:

				switch (text2[0])

				{

				case 'm':

					if (text2 == "move action")

					{

						monsterFile.MoveAction = PvfModelBase.StripBacktick(text);

					}

					break;

				case 'd':

					if (text2 == "down action")

					{

						monsterFile.DownAction = PvfModelBase.StripBacktick(text);

					}

					break;

				case 'a':

					if (text2 == "attack info")

					{

						monsterFile.AttackInfo = text;

					}

					break;

				case 'n':

					if (text2 == "no champion")

					{

						monsterFile.NoChampion = true;

					}

					break;

				}

				break;

			case 13:

				switch (text2[1])

				{

				case 't':

					if (text2 == "attack action")

					{

						monsterFile.AttackAction = text;

					}

					break;

				case 'm':

					if (text2 == "ambient sound")

					{

						monsterFile.AmbientSound = PvfModelBase.StripBacktick(text);

					}

					break;

				}

				break;

			case 9:

				switch (text2[0])

				{

				case 'l':

					if (text2 == "lie frame")

					{

						monsterFile.LieFrame = PvfModelBase.ParseInt(text);

					}

					break;

				case 'd':

					if (text2 == "die sound")

					{

						monsterFile.DieSound = PvfModelBase.StripBacktick(text);

					}

					break;

				}

				break;

			case 18:

				if (text2 == "confuse resistance")

				{

					monsterFile.ConfuseResistance = PvfModelBase.ParseIntPair(text);

				}

				break;

			case 19:

				if (text2 == "bleeding resistance")

				{

					monsterFile.BleedingResistance = PvfModelBase.ParseIntPair(text);

				}

				break;

			case 14:

				if (text2 == "waiting action")

				{

					monsterFile.WaitingAction = PvfModelBase.StripBacktick(text);

				}

				break;

			case 7:

				if (text2 == "warlike")

				{

					monsterFile.Warlike = PvfModelBase.ParseInt(text);

				}

				break;

			case 23:

				if (text2 == "destination change term")

				{

					monsterFile.DestinationChangeTerm = PvfModelBase.ParseInt(text);

				}

				break;

			case 25:

				if (text2 == "keep distance with target")

				{

					monsterFile.KeepDistanceWithTarget = PvfModelBase.ParseInt(text);

				}

				break;

			case 31:

				if (text2 == "keep range distance with target")

				{

					monsterFile.KeepRangeDistanceWithTarget = PvfModelBase.ParseInt(text);

				}

				break;

			}

		}

		return monsterFile;

	}



	private static void A(ScriptNode P_0, string P_1, ICollection<MonsterCatchItemInfo> P_2)

	{

		if (P_0 == null || P_2 == null)

		{

			return;

		}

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

		for (int i = 0; i + 2 < list.Count; i += 3)

		{

			P_2.Add(new MonsterCatchItemInfo

			{

				ItemId = list[i],

				Count = list[i + 1],

				DropRate = list[i + 2]

			});

		}

	}



	private static void A(ScriptNode P_0, string P_1, ICollection<string> P_2)

	{

		if (P_0 == null || P_2 == null)

		{

			return;

		}

		foreach (ScriptDataItem dataItem in P_0.DataItems)

		{

			string text = dataItem.GetContent(P_1) ?? string.Empty;

			MatchCollection matchCollection = Regex.Matches(text, "`([^`]*)`");

			if (matchCollection.Count > 0)

			{

				foreach (Match item in matchCollection)

				{

					string text2 = item.Groups[1].Value.Trim();

					if (!string.IsNullOrWhiteSpace(text2))

					{

						P_2.Add(text2);

					}

				}

				continue;

			}

			string[] array = text.Split(new char[4] { ' ', '\t', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);

			foreach (string text3 in array)

			{

				P_2.Add(text3.Trim());

			}

		}

	}

}

