using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

public sealed class PvfMeisterCatalog
{
	public sealed record Cell(int X, int Y);

	public sealed record Area(int Town, int Index, int X, int Y);

	public sealed record Phase(int Dungeon, string Path, int MinimumLevel, int BasisLevel, int[] Difficulties);

	public sealed record Named(Cell Cell, int Monster, int NativeFourth);

	public sealed record Elevator(Cell Cell, int Condition);

	public sealed record Computer(Cell Cell, int NativeThird);

	public const string Path = "contents/2022/meisterlaboratory/etc/meisterlaboratory.etc";

	public const string TicketContent = "MEISTER LABORATORY";

	public IReadOnlyList<Phase> Phases { get; }

	public IReadOnlyList<Named> NamedMonsters { get; }

	public IReadOnlyList<Elevator> Elevators { get; }

	public IReadOnlyList<Computer> Computers { get; }

	public IReadOnlyList<int> Parts { get; }

	public IReadOnlyList<int> RetrySeconds { get; }

	public IReadOnlyList<int> MovieSeconds { get; }

	public PvfHigherDungeonAdmission Admission { get; }

	public PvfDungeonSpecialRewardCatalog Rewards { get; }

	public Area Recruiting { get; }

	public Area Waiting { get; }

	public Area StartArea { get; }

	public int TimeLimit { get; }

	public int StartSeconds { get; }

	public int DisconnectSeconds { get; }

	public int VoteSeconds { get; }

	public int RoleChangeSeconds { get; }

	public int Fatigue { get; }

	public int RequiredQuest { get; }

	public int CounterDungeon { get; }

	public int SecurityAttackRate { get; }

	public int ErrorAttackRate { get; }

	public int ErrorDamageReductionRate { get; }

	public IReadOnlyDictionary<int, IReadOnlyList<int>> ErrorChildren { get; }

	public string Fingerprint { get; }

	public PvfMeisterCatalog(Func<string, IReadOnlyList<PvfToken>> read, Func<string, int, string> resolve, PvfHigherDungeonAdmission admission)
	{
		PvfMeisterCatalog pvfMeisterCatalog = this;
		Admission = admission;
		SortedDictionary<string, IReadOnlyList<PvfToken>> sources = new SortedDictionary<string, IReadOnlyList<PvfToken>>(StringComparer.Ordinal);
		IReadOnlyList<PvfToken> script = Read("contents/2022/meisterlaboratory/etc/meisterlaboratory.etc");
		Recruiting = Position("recruiting area");
		Waiting = Position("party waiting area");
		StartArea = Position("start contents area");
		TimeLimit = Number("dungeon clear limit time");
		StartSeconds = Number("start time");
		DisconnectSeconds = Number("disconn member wait time");
		VoteSeconds = Number("dungeon vote time");
		RoleChangeSeconds = Number("role change cool time");
		Fatigue = Number("need fatigue");
		RequiredQuest = Number("cleared quest index");
		CounterDungeon = Number("title dungeon index for dungeon incount");
		RetrySeconds = Values("retry dungeon time");
		MovieSeconds = Values("phase clear movie time");
		Parts = Values("gaebolg parts index");
		Elevators = (from r in Rows("elevator active condition", 3)
			select new Elevator(new Cell(r[0], r[1]), r[2])).ToArray();
		NamedMonsters = (from r in Rows("named monster", 4)
			select new Named(new Cell(r[0], r[1]), r[2], r[3])).ToArray();
		Computers = (from r in Rows("computer map", 3)
			select new Computer(new Cell(r[0], r[1]), r[2])).ToArray();
		SecurityAttackRate = Number("security step monster attack rate");
		ErrorAttackRate = Number("error step monster attack rate");
		ErrorDamageReductionRate = Number("error step monster reduce damage rate");
		ErrorChildren = (from r in Rows("error monster child list", 2)
			group r by r[0]).ToDictionary((Func<IGrouping<int, int[]>, int>)((IGrouping<int, int[]> g) => g.Key), (Func<IGrouping<int, int[]>, IReadOnlyList<int>>)((IGrouping<int, int[]> g) => g.Select((int[] r) => r[1]).ToArray()));
		Phases = Values("dungeon index").Select(delegate(int id)
		{
			string path = resolve("dungeon", id);
			IReadOnlyList<PvfToken> tokens = Read(path);
			int[] array = PvfSpecialFields.Integers(tokens, "difficulty level");
			if (PvfSpecialFields.Text(tokens, "dungeon type") != "meister laboratory" || array.Length == 0 || array.Any((int n) => (n < 0 || n > 1) ? true : false))
			{
				throw Bad("phase difficulty/type");
			}
			int[] array2 = (from p in array.Select((int n, int i) => (n: n, i: i))
				where p.n != 0
				select p.i).ToArray();
			int[] array3 = array2;
			foreach (int difficulty in array3)
			{
				admission.Tickets("MEISTER LABORATORY", difficulty);
				admission.MinimumFame(id, difficulty);
			}
			return new Phase(id, path, PvfSpecialFields.Integer(tokens, "minimum required level"), PvfSpecialFields.Integer(tokens, "basis level"), array2);
		}).ToArray();
		Rewards = new PvfDungeonSpecialRewardCatalog(Read("etc/dungeonspecialreward.etc"));
		if (Phases.Count != 2 || !Rewards.Dungeons.TryGetValue(CounterDungeon, out PvfDungeonSpecialRewardCatalog.Dungeon reward) || Phases[1].Difficulties.Any((int d) => reward.Roots.Where((PvfDungeonSpecialRewardCatalog.Root r) => r.Kind == 0 && r.Difficulty == d && r.Subselector == 0).Sum((Func<PvfDungeonSpecialRewardCatalog.Root, long>)((PvfDungeonSpecialRewardCatalog.Root r) => r.Weight)) <= 0))
		{
			throw Bad("missing authored normal reward pool");
		}
		if (Phases.Count != 2 || Phases.Select((Phase p) => p.Dungeon).Distinct().Count() != Phases.Count || Phases.Any(delegate(Phase p)
		{
			bool flag = p.Dungeon <= 0;
			if (!flag)
			{
				int minimumLevel = p.MinimumLevel;
				bool flag2 = ((minimumLevel < 1 || minimumLevel > 255) ? true : false);
				flag = flag2;
			}
			bool flag3 = flag;
			if (!flag3)
			{
				int minimumLevel = p.BasisLevel;
				bool flag2 = ((minimumLevel < 1 || minimumLevel > 255) ? true : false);
				flag3 = flag2;
			}
			return flag3 || p.Difficulties.Length == 0;
		}) || CounterDungeon != Phases[1].Dungeon || TimeLimit <= 0 || MovieSeconds.Count != Phases.Count || MovieSeconds.Any((int n) => n < 0) || RetrySeconds.Count == 0 || RetrySeconds.Any((int n) => n < 0) || Parts.Count == 0 || Parts.Any((int n) => n <= 0) || Parts.Distinct().Count() != Parts.Count || NamedMonsters.Any((Named n) => n.Monster <= 0 || n.Cell.X < 0 || n.Cell.Y < 0) || NamedMonsters.Select((Named n) => n.Monster).Distinct().Count() != NamedMonsters.Count || Elevators.Any((Elevator e) => e.Cell.X < 0 || e.Cell.Y < 0 || e.Condition <= 0) || ErrorChildren.Any<KeyValuePair<int, IReadOnlyList<int>>>((KeyValuePair<int, IReadOnlyList<int>> p) => !pvfMeisterCatalog.NamedMonsters.Any((Named n) => n.Monster == p.Key) || p.Value.Any((int n) => n <= 0)))
		{
			throw Bad("linked phases/mechanics");
		}
		Fingerprint = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(admission.Fingerprint + "\n" + string.Join("\n", sources.SelectMany<KeyValuePair<string, IReadOnlyList<PvfToken>>, string>((KeyValuePair<string, IReadOnlyList<PvfToken>> s) => new string[1] { s.Key }.Concat(s.Value.Select((PvfToken t) => $"{t.Kind}|{t.Bits}|{t.Text}"))))))).ToLowerInvariant();
		int Number(string name)
		{
			int num = PvfSpecialFields.Integer(script, name);
			if (num < 0)
			{
				throw Bad(name);
			}
			return num;
		}
		Area Position(string name)
		{
			int[] array = Values(name);
			if (array == null || array.Length != 4 || array[0] <= 0 || array[1] < 0 || array[2] < 0 || array[3] < 0)
			{
				throw Bad(name);
			}
			return new Area(array[0], array[1], array[2], array[3]);
		}
		IReadOnlyList<PvfToken> Read(string path)
		{
			if (!sources.TryGetValue(path, out IReadOnlyList<PvfToken> value))
			{
				return sources[path] = read(path);
			}
			return value;
		}
		int[][] Rows(string name, int width)
		{
			int[] array = Values(name);
			if (array.Length == 0 || array.Length % width != 0)
			{
				throw Bad(name);
			}
			return array.Chunk(width).ToArray();
		}
		int[] Values(string name)
		{
			return PvfSpecialFields.Integers(script, name);
		}
	}

	private static InvalidDataException Bad(string field)
	{
		return new InvalidDataException("Invalid CN Meister " + field);
	}
}
