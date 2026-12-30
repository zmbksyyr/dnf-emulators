using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

public sealed class PvfSeonDungeon
{
	public sealed record Cell(int X, int Y);

	public sealed record Area(int Town, int Index, int X, int Y);

	public sealed record Map(Cell Cell, int Doors, int[] Choices);

	private readonly SortedDictionary<string, IReadOnlyList<PvfToken>> sources = new SortedDictionary<string, IReadOnlyList<PvfToken>>(StringComparer.Ordinal);

	private readonly Func<string, IReadOnlyList<PvfToken>> read;

	public IReadOnlyList<PvfToken> Main { get; }

	public IReadOnlyList<PvfToken> DungeonScript { get; }

	public int Dungeon { get; }

	public string DungeonPath { get; }

	public int MinimumLevel { get; }

	public int BasisLevel { get; }

	public IReadOnlyList<int> Difficulties { get; }

	public Area Recruiting { get; }

	public Area Waiting { get; }

	public Cell Start { get; }

	public Cell Boss { get; }

	public IReadOnlyList<Map> Maps { get; }

	public int TimeLimit { get; }

	public int StartSeconds { get; }

	public int MovieSeconds { get; }

	public int DisconnectSeconds { get; }

	public int[] RetrySeconds { get; }

	public int Fatigue { get; }

	public int RequiredQuest { get; }

	public PvfHigherDungeonAdmission Admission { get; }

	public PvfDungeonSpecialRewardCatalog Rewards { get; }

	public string TicketContent { get; }

	public PvfSeonDungeon(string path, string type, string ticketContent, Func<string, IReadOnlyList<PvfToken>> read, Func<string, int, string> resolve, PvfHigherDungeonAdmission admission, string? clientPath = null)
	{
		this.read = read;
		TicketContent = ticketContent;
		Admission = admission;
		Main = Read(path);
		Dungeon = Number("dungeon index");
		DungeonPath = resolve("dungeon", Dungeon);
		DungeonScript = Read(DungeonPath);
		if (PvfSpecialFields.Text(DungeonScript, "dungeon type") != type)
		{
			throw Bad("dungeon type");
		}
		MinimumLevel = PvfSpecialFields.Integer(DungeonScript, "minimum required level");
		BasisLevel = PvfSpecialFields.Integer(DungeonScript, "basis level");
		TimeLimit = Number("dungeon clear limit time");
		StartSeconds = Number("start time");
		MovieSeconds = Number("success movie time");
		DisconnectSeconds = Number("disconn member wait time");
		RetrySeconds = PvfSpecialFields.Integers(Main, "retry dungeon time");
		Fatigue = Number("need fatigue");
		RequiredQuest = Number("cleared quest index");
		IReadOnlyList<PvfToken> client = ((clientPath == null) ? Main : Read(clientPath));
		Recruiting = Position("recruiting area");
		Waiting = Position("party waiting area");
		PvfToken[][] difficulties = (from s in PvfTokens.Sections(DungeonScript, quotedLabels: false)
			where s.Name == "difficulty level"
			select s.Values.ToArray()).ToArray();
		if (difficulties.Length == 0 || difficulties.Any((PvfToken[] r) => r.Length != 5 || r.Any(delegate(PvfToken t)
		{
			bool flag = !t.IsInteger;
			if (!flag)
			{
				int bits = t.Bits;
				bool flag2 = ((bits < 0 || bits > 1) ? true : false);
				flag = flag2;
			}
			return flag;
		}) || !r.SequenceEqual(difficulties[0])))
		{
			throw Bad("difficulty rows");
		}
		Difficulties = (from p in difficulties[0].Select((PvfToken t, int i) => (Bits: t.Bits, i: i))
			where p.Bits == 1
			select p.i).ToArray();
		int[] size = PvfSpecialFields.Integers(DungeonScript, "size");
		if (size != null && size.Length == 2)
		{
			int num = size[0];
			if (num > 0 && num <= 255)
			{
				int num2 = size[1];
				if (num2 > 0 && num2 <= 255)
				{
					Start = Point("start map");
					Boss = Point("boss map");
					string[] array = (from l in PvfSpecialFields.Text(DungeonScript, "greed").Split('\n')
						where !string.IsNullOrWhiteSpace(l)
						select new string(l.Where((char c) => !char.IsWhiteSpace(c)).ToArray())).ToArray();
					if (array.Length != size[1] || array.Any((string l) => l.Length != size[0] * 2 || Enumerable.Range(0, size[0]).Any(delegate(int x)
					{
						bool flag = l[2 * x] != l[2 * x + 1];
						if (!flag)
						{
							char c = l[2 * x];
							bool flag2 = ((c < 'A' || c > 'P') ? true : false);
							flag = flag2;
						}
						return flag;
					})))
					{
						throw Bad("door grid");
					}
					IReadOnlyList<PvfToken> readOnlyList = PvfSpecialFields.Field(DungeonScript, "map specification");
					List<Map> list = new List<Map>();
					int num3 = 0;
					while (num3 < readOnlyList.Count)
					{
						string text = readOnlyList[num3++].Text;
						if ((!(text == "map") && !(text == "boss")) || 1 == 0)
						{
							throw Bad("map kind");
						}
						List<int> list2 = new List<int>();
						while (num3 < readOnlyList.Count && readOnlyList[num3].IsInteger)
						{
							list2.Add(readOnlyList[num3++].Bits);
						}
						if (list2.Count < 3 || list2[0] < 0 || list2[0] >= size[0] || list2[1] < 0 || list2[1] >= size[1] || list2.Skip(2).Any((int v) => v <= 0))
						{
							throw Bad("map choices");
						}
						list.Add(new Map(new Cell(list2[0], list2[1]), array[list2[1]][2 * list2[0]] - 65, list2.Skip(2).ToArray()));
					}
					if (list.Select((Map m) => m.Cell).Distinct().Count() != list.Count || !list.Any((Map m) => m.Cell == Start) || !list.Any((Map m) => m.Cell == Boss) || MinimumLevel <= 0 || BasisLevel <= 0 || TimeLimit <= 0 || RetrySeconds.Length == 0 || RetrySeconds.Any((int v) => v < 0))
					{
						throw Bad("map/admission links");
					}
					Maps = list.AsReadOnly();
					Rewards = new PvfDungeonSpecialRewardCatalog(Read("etc/dungeonspecialreward.etc"));
					{
						foreach (int difficulty in Difficulties)
						{
							Admission.MinimumFame(Dungeon, difficulty);
							Admission.Tickets(ticketContent, difficulty);
							if (!Rewards.Dungeons.TryGetValue(Dungeon, out PvfDungeonSpecialRewardCatalog.Dungeon value) || !value.Roots.Any((PvfDungeonSpecialRewardCatalog.Root r) => r.Kind == 0 && r.Difficulty == difficulty && r.Subselector == 0 && r.Weight > 0))
							{
								throw Bad("normal reward pool");
							}
						}
						return;
					}
				}
			}
		}
		throw Bad("grid size");
		Cell Point(string name)
		{
			int[] array2 = PvfSpecialFields.Integers(DungeonScript, name);
			if (array2 != null && array2.Length == 2)
			{
				int num4 = array2[0];
				int num5 = array2[1];
				if (num4 >= 0 && num4 < size[0] && num5 >= 0 && num5 < size[1])
				{
					return new Cell(num4, num5);
				}
			}
			throw Bad(name);
		}
		Area Position(string name)
		{
			int[] array2 = PvfSpecialFields.Integers((name == "recruiting area") ? client : Main, name);
			if (array2 == null || array2.Length != 4 || array2[0] <= 0 || array2[1] < 0 || array2[2] < 0 || array2[3] < 0)
			{
				throw Bad(name);
			}
			return new Area(array2[0], array2[1], array2[2], array2[3]);
		}
	}

	public int Number(string name)
	{
		int num = PvfSpecialFields.Integer(Main, name);
		if (num < 0)
		{
			throw Bad(name);
		}
		return num;
	}

	internal IReadOnlyList<PvfToken> Read(string path)
	{
		if (!sources.TryGetValue(path, out IReadOnlyList<PvfToken> value))
		{
			return sources[path] = read(path).ToArray();
		}
		return value;
	}

	internal string Fingerprint()
	{
		return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Admission.Fingerprint + "\n" + string.Join("\n", sources.SelectMany<KeyValuePair<string, IReadOnlyList<PvfToken>>, string>((KeyValuePair<string, IReadOnlyList<PvfToken>> s) => new string[1] { s.Key }.Concat(s.Value.Select((PvfToken t) => $"{t.Kind}|{t.Bits}|{t.Text}"))))))).ToLowerInvariant();
	}

	internal static InvalidDataException Bad(string name)
	{
		return new InvalidDataException("Invalid Seon dungeon: " + name);
	}
}
