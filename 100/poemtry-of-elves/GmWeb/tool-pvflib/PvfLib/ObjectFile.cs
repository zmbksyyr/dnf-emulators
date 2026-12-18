using System;

using System.Collections.Generic;

using System.Collections.ObjectModel;

using System.Runtime.CompilerServices;

using System.Text.RegularExpressions;



namespace PvfLib;



public class ObjectFile : PvfModelBase

{

	private static readonly Regex IntegerTokenRegex = new Regex("-?\\d+", RegexOptions.Compiled);



	public string Name { get; set; }



	public string Layer { get; set; }



	public int LayerLevel { get; set; } = -1;



	public string PassType { get; set; }



	public string Type { get; set; }



	public int FloatingHeight { get; set; } = -1;



	public int Width { get; set; } = -1;



	public int PiercingPower { get; set; } = -1;



	public string BasicAction { get; set; }



	public string BasicMotion { get; set; }



	public string EtcAction { get; set; }



	public string EtcMotion { get; set; }



	public string LastAction { get; set; }



	public int HpMax { get; set; } = -1;



	public string HpDestroy { get; set; }



	public string ObjectDestroyCondition { get; set; }



	public string DestroyParticle { get; set; }



	public bool IsHpByDifficulty { get; set; }



	public string AttackInfo { get; set; }



	public string EtcAttackInfo { get; set; }



	public string MatchingAttackInfo { get; set; }



	public int Team { get; set; } = -1;



	public int HomingUse { get; set; } = -1;



	public int HomingFollow { get; set; } = -1;



	public string Homing { get; set; }



	public int HomingVelocity { get; set; } = -1;



	public int HomingCheckGap { get; set; } = -1;



	public int HomingTime { get; set; } = -1;



	public string IntData { get; set; }



	public IReadOnlyList<TimedMonsterSpawnInfo> TimedMonsterSpawns

	{

		get;

		[CompilerGenerated]

		private set

		{

			field = value;

		}

	}



	public string StringData { get; set; }



	public string SoundCategory { get; set; }



	public string Particle { get; set; }



	public int Time { get; set; }



	public string Notice { get; set; }



	public string MovieUnit { get; set; }



	public int VanishOnMoveCollision { get; set; }



	public static ObjectFile Parse(string content)

	{

		if (string.IsNullOrEmpty(content))

		{

			return new ObjectFile

			{

				Content = (content ?? ""),

				Root = new ScriptNode

				{

					Tag = "ROOT"

				}

			};

		}

		ScriptNode scriptNode = new ScriptParser().Parse(content);

		ObjectFile objectFile = new ObjectFile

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

				switch (text2[1])

				{

				case 'a':

					if (text2 == "name")

					{

						objectFile.Name = PvfModelBase.StripBacktick(text);

					}

					break;

				case 'y':

					if (text2 == "type")

					{

						objectFile.Type = PvfModelBase.StripBacktick(text);

					}

					break;

				case 'e':

					if (text2 == "team")

					{

						objectFile.Team = PvfModelBase.ParseInt(text);

					}

					break;

				case 'i':

					if (text2 == "time")

					{

						objectFile.Time = PvfModelBase.ParseInt(text);

					}

					break;

				}

				break;

			case 5:

				switch (text2[0])

				{

				case 'l':

					if (text2 == "layer")

					{

						objectFile.Layer = PvfModelBase.StripBacktick(text);

					}

					break;

				case 'w':

					if (text2 == "width")

					{

						objectFile.Width = PvfModelBase.ParseInt(text);

					}

					break;

				}

				break;

			case 11:

				switch (text2[2])

				{

				case 'y':

					if (text2 == "layer level")

					{

						objectFile.LayerLevel = PvfModelBase.ParseInt(text);

					}

					break;

				case 's':

					if (text2 == "last action")

					{

						objectFile.LastAction = PvfModelBase.StripBacktick(text);

					}

					break;

				case 't':

					if (text2 == "attack info")

					{

						objectFile.AttackInfo = text;

					}

					break;

				case 'm':

					if (text2 == "homing time")

					{

						objectFile.HomingTime = PvfModelBase.ParseInt(text);

					}

					break;

				case 'r':

					if (text2 == "string data")

					{

						objectFile.StringData = text;

					}

					break;

				}

				break;

			case 15:

				switch (text2[0])

				{

				case 'f':

					if (text2 == "floating height")

					{

						objectFile.FloatingHeight = PvfModelBase.ParseInt(text);

					}

					break;

				case 'e':

					if (text2 == "etc attack info")

					{

						objectFile.EtcAttackInfo = text;

					}

					break;

				case 'h':

					if (text2 == "homing velocity")

					{

						objectFile.HomingVelocity = PvfModelBase.ParseInt(text);

					}

					break;

				}

				break;

			case 14:

				switch (text2[0])

				{

				case 'p':

					if (text2 == "piercing power")

					{

						objectFile.PiercingPower = PvfModelBase.ParseInt(text);

					}

					break;

				case 's':

					if (text2 == "sound category")

					{

						objectFile.SoundCategory = text;

					}

					break;

				}

				break;

			case 12:

				switch (text2[6])

				{

				case 'a':

					if (text2 == "basic action")

					{

						objectFile.BasicAction = PvfModelBase.StripBacktick(text);

					}

					break;

				case 'm':

					if (text2 == "basic motion")

					{

						objectFile.BasicMotion = PvfModelBase.StripBacktick(text);

					}

					break;

				}

				break;

			case 10:

				switch (text2[5])

				{

				case 'c':

					if (text2 == "etc action")

					{

						objectFile.EtcAction = text;

					}

					break;

				case 'o':

					if (text2 == "etc motion")

					{

						objectFile.EtcMotion = text;

					}

					break;

				case 's':

					if (text2 == "hp destroy")

					{

						objectFile.HpDestroy = text;

					}

					break;

				case 'g':

					if (text2 == "homing use")

					{

						objectFile.HomingUse = PvfModelBase.ParseInt(text);

					}

					break;

				case ' ':

					if (text2 == "movie unit")

					{

						objectFile.MovieUnit = text;

					}

					break;

				}

				break;

			case 6:

				switch (text2[2])

				{

				case ' ':

					if (text2 == "hp max")

					{

						objectFile.HpMax = PvfModelBase.ParseInt(text);

					}

					break;

				case 'm':

					if (text2 == "homing")

					{

						objectFile.Homing = text;

					}

					break;

				case 't':

					if (text2 == "notice")

					{

						objectFile.Notice = text;

					}

					break;

				}

				break;

			case 24:

				switch (text2[0])

				{

				case 'o':

					if (text2 == "object destroy condition")

					{

						objectFile.ObjectDestroyCondition = text;

					}

					break;

				case 'v':

					if (text2 == "vanish on move collision")

					{

						objectFile.VanishOnMoveCollision = PvfModelBase.ParseInt(text);

					}

					break;

				}

				break;

			case 16:

				switch (text2[0])

				{

				case 'd':

					if (text2 == "destroy particle")

					{

						objectFile.DestroyParticle = text;

					}

					break;

				case 'h':

					if (text2 == "homing check gap")

					{

						objectFile.HomingCheckGap = PvfModelBase.ParseInt(text);

					}

					break;

				}

				break;

			case 8:

				switch (text2[0])

				{

				case 'i':

					if (text2 == "int data")

					{

						objectFile.IntData = text;

					}

					break;

				case 'p':

					if (text2 == "particle")

					{

						objectFile.Particle = text;

					}

					break;

				}

				break;

			case 9:

				if (text2 == "pass type")

				{

					objectFile.PassType = PvfModelBase.StripBacktick(text);

				}

				break;

			case 19:

				if (text2 == "is hp by difficulty")

				{

					objectFile.IsHpByDifficulty = PvfModelBase.ParseInt(text) != 0;

				}

				break;

			case 20:

				if (text2 == "matching attack info")

				{

					objectFile.MatchingAttackInfo = text;

				}

				break;

			case 13:

				if (text2 == "homing follow")

				{

					objectFile.HomingFollow = PvfModelBase.ParseInt(text);

				}

				break;

			}

		}

		objectFile.TimedMonsterSpawns = A(objectFile.IntData);

		return objectFile;

	}



	private static IReadOnlyList<TimedMonsterSpawnInfo> A(string P_0)

	{

		if (string.IsNullOrWhiteSpace(P_0))

		{

			return Array.Empty<TimedMonsterSpawnInfo>();

		}

		MatchCollection matchCollection = IntegerTokenRegex.Matches(P_0);

		if (matchCollection.Count == 0 || !int.TryParse(matchCollection[0].Value, out var result) || result <= 0 || matchCollection.Count != 1 + result * 7)

		{

			return Array.Empty<TimedMonsterSpawnInfo>();

		}

		List<TimedMonsterSpawnInfo> list = new List<TimedMonsterSpawnInfo>(result);

		for (int i = 0; i < result; i++)

		{

			int num = 1 + i * 7;

			int[] array = new int[7];

			for (int j = 0; j < array.Length; j++)

			{

				if (!int.TryParse(matchCollection[num + j].Value, out array[j]))

				{

					return Array.Empty<TimedMonsterSpawnInfo>();

				}

			}

			if (array[0] < 0 || array[1] <= 0 || array[2] <= 0)

			{

				return Array.Empty<TimedMonsterSpawnInfo>();

			}

			list.Add(new TimedMonsterSpawnInfo

			{

				DelayMilliseconds = array[0],

				Level = array[1],

				MonsterId = array[2],

				X = array[3],

				Y = array[4],

				Z = array[5],

				Flags = array[6]

			});

		}

		return new ReadOnlyCollection<TimedMonsterSpawnInfo>(list);

	}



	public ObjectFile()

	{

		TimedMonsterSpawns = Array.Empty<TimedMonsterSpawnInfo>();

		Time = -1;

		VanishOnMoveCollision = -1;

	}

}

