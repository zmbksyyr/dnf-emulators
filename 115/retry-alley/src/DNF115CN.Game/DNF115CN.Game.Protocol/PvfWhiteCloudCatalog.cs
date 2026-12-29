using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

public sealed class PvfWhiteCloudCatalog
{
	public sealed record Environment(int RequiredGauge, IReadOnlyDictionary<int, int> Scores);

	public sealed record ObjectRule(string Event, int Object, int X, int Y);

	public sealed record Intrusion(PvfSeonDungeon.Cell Area, int WaitMilliseconds);

	public sealed record Monster(uint[] Codes, string Grade, PvfSeonDungeon.Cell Cell, short X, short Y, IReadOnlyDictionary<int, Environment> Difficulties, ObjectRule[] Objects, Intrusion? Intrusion);

	public sealed record Stage(int Gauge, string Kind, int X, int Y);

	public sealed record Difficulty(int Id, int MaximumGauge, Stage[] Stages, int[] MissionPool);

	public sealed record Squadron(uint Monster, int Gauge, bool Reinforcement);

	public sealed record MissionReward(string Type, int[] Values);

	public sealed record Mission(int Id, int Target, uint[] Monsters, bool IncludesPriorDeaths, MissionReward[] Rewards);

	public const string Path = "contents/2023/seon/whitecloudvalley/etc/main.cos";

	public const string MonstersPath = "contents/2023/seon/whitecloudvalley/etc/monsters.cos";

	public const string MissionsPath = "contents/2023/seon/whitecloudvalley/etc/missions.cos";

	public PvfSeonDungeon Common { get; }

	public PvfSeonDungeon.Cell Center { get; }

	public IReadOnlyList<Monster> Monsters { get; }

	public IReadOnlyDictionary<int, Difficulty> Difficulties { get; }

	public IReadOnlyDictionary<int, Mission> Missions { get; }

	public IReadOnlyDictionary<int, int[]> PoleGauge { get; }

	public IReadOnlyDictionary<uint, int> BallsPerKill { get; }

	public string PoleBuff { get; }

	public int PoleBuffValue { get; }

	public string Fingerprint { get; }

	public PvfWhiteCloudCatalog(Func<string, IReadOnlyList<PvfToken>> read, Func<string, int, string> resolve, PvfHigherDungeonAdmission admission)
	{
		Common = new PvfSeonDungeon("contents/2023/seon/whitecloudvalley/etc/main.cos", "white cloud valley", "WHITE CLOUD VALLEY", read, resolve, admission);
		Center = Point(PvfSpecialFields.Integers(Common.Main, "center battle field"));
		Difficulties = PvfSpecialFields.Blocks(Common.Main, "dungeon").Select(delegate(IReadOnlyList<PvfToken> b)
		{
			if (PvfSpecialFields.Integer(b, "index") != Common.Dungeon)
			{
				throw Bad("different dungeon");
			}
			return new Difficulty(DifficultyId(PvfSpecialFields.Text(b, "diff")), Stages: (from r in Rows(b, "progress gauge info", 4)
				select new Stage(Int(r[0]), Text(r[1]), Int(r[2]), Int(r[3]))).ToArray(), MaximumGauge: PvfSpecialFields.Integer(b, "max progress bar gauge"), MissionPool: PvfSpecialFields.Integers(b, "mission list"));
		}).ToDictionary((Difficulty d) => d.Id);
		checked
		{
			Monsters = PvfSpecialFields.Blocks(Common.Read("contents/2023/seon/whitecloudvalley/etc/monsters.cos"), "monster").Select(delegate(IReadOnlyList<PvfToken> b)
			{
				int[] array = PvfSpecialFields.Integers(b, "map");
				if (array.Length != 4)
				{
					throw Bad("monster placement");
				}
				Dictionary<int, Environment> difficulties = PvfSpecialFields.Blocks(b, "env").ToDictionary((IReadOnlyList<PvfToken> e) => DifficultyId(PvfSpecialFields.Text(e, "difficulty")), (IReadOnlyList<PvfToken> e) => new Environment(PvfSpecialFields.OptionalInteger(e, "need progressbar gauge value").GetValueOrDefault(), Rows(e, "kill score", 2).ToDictionary((PvfToken[] r) => Int(r[0]), (PvfToken[] r) => Int(r[1]))));
				ObjectRule[] objects = (from r in Rows(b, "create object", 4, optional: true)
					select new ObjectRule(Text(r[0]), Int(r[1]), Int(r[2]), Int(r[3]))).ToArray();
				Intrusion intrusion = (from i in PvfSpecialFields.Blocks(b, "intrusion")
					select new Intrusion(Point(PvfSpecialFields.Integers(i, "allow area")), PvfSpecialFields.Integer(i, "move map wait time"))).SingleOrDefault();
				return new Monster((from i in PvfSpecialFields.Integers(b, "index")
					select (uint)i).ToArray(), PvfSpecialFields.Text(b, "grade"), new PvfSeonDungeon.Cell(array[0], array[1]), (short)array[2], (short)array[3], difficulties, objects, intrusion);
			}).ToArray();
			Missions = PvfSpecialFields.Blocks(Common.Read("contents/2023/seon/whitecloudvalley/etc/missions.cos"), "mission").Select(delegate(IReadOnlyList<PvfToken> b)
			{
				if (PvfSpecialFields.Text(b, "type") != "kill monster")
				{
					throw Bad("mission type");
				}
				IReadOnlyList<PvfToken> tokens = PvfSpecialFields.Blocks(b, "monster").Single();
				return new Mission(PvfSpecialFields.Integer(b, "no"), PvfSpecialFields.Integer(b, "value"), (from i in PvfSpecialFields.Integers(tokens, "index")
					select (uint)i).ToArray(), PvfSpecialFields.Field(tokens, "check died monster").FirstOrDefault()?.Text == "true", (from r in PvfSpecialFields.Blocks(b, "reward")
					select new MissionReward(PvfSpecialFields.Text(r, "type"), PvfSpecialFields.Integers(r, "values"))).ToArray());
			}).ToDictionary((Mission m) => m.Id);
			PoleGauge = Rows(Common.Main, "nymbus pole gauge max", 11).ToDictionary((PvfToken[] r) => Int(r[0]), (PvfToken[] r) => r.Skip(1).Select(Int).ToArray());
			BallsPerKill = Rows(Common.Main, "add nymbus ball when monster die", 2).ToDictionary((PvfToken[] r) => (uint)Int(r[0]), (PvfToken[] r) => Int(r[1]));
			IReadOnlyList<PvfToken> readOnlyList = PvfSpecialFields.Field(Common.Main, "nymbus pole buff");
			if (readOnlyList.Count != 2)
			{
				throw Bad("pole buff");
			}
			PoleBuff = Text(readOnlyList[0]);
			PoleBuffValue = Int(readOnlyList[1]);
			if (!Common.Difficulties.Order().SequenceEqual(Difficulties.Keys.Order()) || !Common.Maps.Any((PvfSeonDungeon.Map m) => m.Cell == Center) || Monsters.SelectMany((Monster m) => m.Codes).Distinct().Count() != Monsters.Sum((Monster m) => m.Codes.Length) || Monsters.Any(delegate(Monster m)
			{
				bool flag = m.Codes.Length == 0 || m.Codes.Any((uint i) => i == 0);
				if (!flag)
				{
					bool flag2;
					switch (m.Grade)
					{
					case "normal":
					case "named":
					case "boss":
						flag2 = true;
						break;
					default:
						flag2 = false;
						break;
					}
					flag = !flag2;
				}
				return flag || !Common.Maps.Any((PvfSeonDungeon.Map c) => c.Cell == m.Cell) || !m.Difficulties.Keys.Order().SequenceEqual(Common.Difficulties.Order()) || m.Difficulties.Values.Any((Environment e) => e.RequiredGauge < 0 || e.Scores.Count != 4 || Enumerable.Range(1, 4).Any((int n) => !e.Scores.TryGetValue(n, out var value) || value < 0));
			}) || Monsters.Count((Monster m) => m.Grade == "boss" && m.Cell == Common.Boss) != 1 || Monsters.Single((Monster m) => m.Grade == "normal").Cell != Center || Difficulties.Values.Any((Difficulty d) => d.MaximumGauge <= 0 || d.Stages.Length == 0 || d.Stages.Any(delegate(Stage s)
			{
				bool flag = s.Gauge < 0 || s.Gauge > d.MaximumGauge;
				if (!flag)
				{
					bool flag2;
					switch (s.Kind)
					{
					case "default":
					case "unlock":
					case "intrusion":
					case "boss":
						flag2 = true;
						break;
					default:
						flag2 = false;
						break;
					}
					flag = !flag2;
				}
				return flag;
			}) || d.Stages.Count((Stage s) => s.Kind == "boss" && s.Gauge == d.MaximumGauge) != 1 || d.MissionPool.Length == 0 || d.MissionPool.Any((int m) => !Missions.ContainsKey(m))) || Missions.Values.Any((Mission m) => m.Id <= 0 || m.Target <= 0 || m.Monsters.Length == 0 || m.Monsters.Any((uint c) => (object)Find(c) == null)))
			{
				throw Bad("linked rules");
			}
			foreach (int difficulty in Common.Difficulties)
			{
				CreateSquadrons(difficulty, new Random(0));
			}
			Fingerprint = Common.Fingerprint();
		}
	}

	public Monster? Find(uint monster)
	{
		return Monsters.SingleOrDefault((Monster m) => m.Codes.Contains(monster));
	}

	public Squadron[] CreateSquadrons(int difficulty, Random random)
	{
		Stage[] array = Difficulties[difficulty].Stages.Where(delegate(Stage s)
		{
			string kind = s.Kind;
			return (kind == "default" || kind == "unlock") ? true : false;
		}).ToArray();
		uint[] pool = Monsters.Where((Monster m) => m.Grade == "named" && (object)m.Intrusion == null).SelectMany((Monster m) => m.Codes).ToArray();
		int num = array.Length;
		bool flag = ((num < 1 || num > 4) ? true : false);
		if (flag || array.Length > pool.Length || !array.Any((Stage s) => s.Kind == "unlock"))
		{
			throw Bad("squadron slots");
		}
		random.Shuffle(pool);
		return array.Select((Stage s, int i) => new Squadron(pool[i], s.Gauge, s.Kind == "unlock")).ToArray();
	}

	internal static int DifficultyId(string name)
	{
		return name switch
		{
			"normal" => 0, 
			"expert" => 1, 
			"master" => 2, 
			_ => throw Bad("difficulty"), 
		};
	}

	internal static PvfToken[][] Rows(IReadOnlyList<PvfToken> script, string name, int width, bool optional = false)
	{
		IReadOnlyList<PvfToken> readOnlyList = PvfSpecialFields.Field(script, name);
		if (readOnlyList.Count % width != 0 || (!optional && readOnlyList.Count <= 0))
		{
			throw Bad(name);
		}
		return readOnlyList.Chunk(width).ToArray();
	}

	internal static int Int(PvfToken token)
	{
		if (!token.IsInteger)
		{
			throw Bad("integer");
		}
		return token.Bits;
	}

	internal static string Text(PvfToken token)
	{
		if (token.Kind != 3)
		{
			string text = token.Text;
			if (text != null && text.Length > 0)
			{
				return text;
			}
		}
		throw Bad("text");
	}

	internal static PvfSeonDungeon.Cell Point(int[] values)
	{
		if (values != null && values.Length == 2)
		{
			int num = values[0];
			if (num >= 0)
			{
				int num2 = values[1];
				if (num2 >= 0)
				{
					return new PvfSeonDungeon.Cell(num, num2);
				}
			}
		}
		throw Bad("coordinate");
	}

	private static InvalidDataException Bad(string name)
	{
		return new InvalidDataException("Invalid White Cloud: " + name);
	}
}
