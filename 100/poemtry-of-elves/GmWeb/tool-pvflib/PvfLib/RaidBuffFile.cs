using System;

using System.Collections.Generic;



namespace PvfLib;



public sealed class RaidBuffFile : PvfModelBase

{

	public List<RaidBuffDefinition> Buffs { get; } = new List<RaidBuffDefinition>();



	public List<RaidMonsterDefinition> Monsters { get; } = new List<RaidMonsterDefinition>();



	public static RaidBuffFile Parse(string content)

	{

		string text = content ?? string.Empty;

		RaidBuffFile raidBuffFile = new RaidBuffFile

		{

			Root = (string.IsNullOrEmpty(text) ? new ScriptNode

			{

				Tag = "ROOT"

			} : new ScriptParser().Parse(text)),

			Content = text

		};

		RaidBuffDefinition raidBuffDefinition = null;

		RaidMonsterDefinition raidMonsterDefinition = null;

		string text2 = string.Empty;

		string text3 = string.Empty;

		string[] array = text.Split(new string[3]

		{

			"\r\n",

			"\n",

			"\r"

		}, StringSplitOptions.None);

		for (int i = 0; i < array.Length; i++)

		{

			string text4 = array[i].Trim();

			if (text4.Length == 0 || text4[0] == '#')

			{

				continue;

			}

			if (text4[0] == '[' && text4[text4.Length - 1] == ']')

			{

				string text5 = text4.Substring(1, text4.Length - 2).Trim();

				bool flag = text5.StartsWith("/", StringComparison.Ordinal);

				if (flag)

				{

					text5 = text5.Substring(1).Trim();

				}

				if (A(text5, "raid buff list"))

				{

					text2 = (flag ? string.Empty : "buff");

				}

				else if (A(text5, "raid monster list"))

				{

					A(raidBuffFile, ref raidMonsterDefinition);

					text2 = (flag ? string.Empty : "monster");

				}

				else if (text2 == "buff")

				{

					if (A(text5, "buff"))

					{

						if (flag)

						{

							A(raidBuffFile, ref raidBuffDefinition);

						}

						else

						{

							A(raidBuffFile, ref raidBuffDefinition);

							raidBuffDefinition = new RaidBuffDefinition();

						}

						text3 = string.Empty;

					}

					else if (!flag && raidBuffDefinition != null)

					{

						if (A(text5, "raid") || A(text5, "party"))

						{

							text3 = text5.ToUpperInvariant();

							continue;

						}

						raidBuffDefinition = new RaidBuffDefinition

						{

							TypeName = text5

						};

						text3 = string.Empty;

					}

				}

				else

				{

					if (!(text2 == "monster"))

					{

						continue;

					}

					if (A(text5, "dungeon"))

					{

						if (flag)

						{

							A(raidBuffFile, ref raidMonsterDefinition);

						}

						else

						{

							A(raidBuffFile, ref raidMonsterDefinition);

							raidMonsterDefinition = new RaidMonsterDefinition();

						}

						text3 = string.Empty;

					}

					else if (!flag && raidMonsterDefinition != null)

					{

						text3 = text5.ToLowerInvariant();

					}

				}

				continue;

			}

			int[] array2 = PvfModelBase.ParseIntArray(text4);

			if (array2 == null || array2.Length == 0)

			{

				continue;

			}

			if (text2 == "buff" && raidBuffDefinition != null && (text3 == "RAID" || text3 == "PARTY") && array2.Length >= 3)

			{

				raidBuffDefinition.Entries.Add(new RaidBuffEntry

				{

					Target = text3,

					CooldownSeconds = array2[0],

					DurationSeconds = array2[1],

					EffectValue = array2[2]

				});

				text3 = string.Empty;

			}

			else if (text2 == "monster" && raidMonsterDefinition != null)

			{

				if (string.IsNullOrEmpty(text3) && raidMonsterDefinition.DungeonId == 0)

				{

					raidMonsterDefinition = A(raidMonsterDefinition, array2[0]);

				}

				else if (text3 == "named")

				{

					raidMonsterDefinition.NamedMonsterIds.Add(array2[0]);

				}

				else if (text3 == "boss")

				{

					raidMonsterDefinition.BossMonsterId = array2[0];

				}

				else if (text3 == "infect")

				{

					raidMonsterDefinition.InfectMonsterIds.Add(array2[0]);

				}

				text3 = string.Empty;

			}

		}

		A(raidBuffFile, ref raidBuffDefinition);

		A(raidBuffFile, ref raidMonsterDefinition);

		return raidBuffFile;

	}



	private static RaidMonsterDefinition A(RaidMonsterDefinition P_0, int P_1)

	{

		RaidMonsterDefinition raidMonsterDefinition = new RaidMonsterDefinition

		{

			DungeonId = P_1,

			BossMonsterId = P_0.BossMonsterId

		};

		raidMonsterDefinition.NamedMonsterIds.AddRange(P_0.NamedMonsterIds);

		raidMonsterDefinition.InfectMonsterIds.AddRange(P_0.InfectMonsterIds);

		return raidMonsterDefinition;

	}



	private static void A(RaidBuffFile P_0, ref RaidBuffDefinition P_1)

	{

		if (P_1 != null && P_1.TypeName.Length > 0 && P_1.Entries.Count > 0)

		{

			P_0.Buffs.Add(P_1);

		}

		P_1 = null;

	}



	private static void A(RaidBuffFile P_0, ref RaidMonsterDefinition P_1)

	{

		if (P_1 != null && P_1.DungeonId > 0)

		{

			P_0.Monsters.Add(P_1);

		}

		P_1 = null;

	}



	private static bool A(string P_0, string P_1)

	{

		return string.Equals(P_0, P_1, StringComparison.OrdinalIgnoreCase);

	}

}

