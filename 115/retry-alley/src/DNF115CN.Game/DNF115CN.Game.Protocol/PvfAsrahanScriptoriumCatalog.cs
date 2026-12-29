using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

public sealed class PvfAsrahanScriptoriumCatalog
{
	public sealed record Spawn(int Monster, int Count);

	public sealed record Range(int Minimum, int Maximum);

	public sealed record Floor(int Map, int DreamyRaw, int NamedRaw, int BossRaw, int FreePassRaw, Range Candidates, Range PlayerBans, Range SystemBans, int BreakCount, Spawn[][] Waves);

	public sealed record Room(int Map, byte X, byte Y, int[] Phases, int[][] SpawnAreas, int[] GatePositions, int[] GateSizes);

	public const string Path = "contents/2024/asrahanscriptorium/etc/asrahanscriptorium.cos";

	public const string DungeonPath = "contents/2024/asrahanscriptorium/dungeon/100003899_asrahanscriptorium.dgn";

	private readonly Dictionary<int, byte> actorRanks = new Dictionary<int, byte>();

	public int Dungeon { get; }

	public int Level { get; }

	public int BasisLevel { get; }

	public int PartyLimit { get; }

	public int Difficulty { get; }

	public int Fame { get; }

	public int Fatigue { get; }

	public int Ticket { get; }

	public int TicketCount { get; }

	public int RequiredItemFlag { get; }

	public int PhaseReviveMaximum { get; }

	public int KeyObject { get; }

	public int RareKeyDelay { get; }

	public int SummonDelay { get; }

	public int SummonBatch { get; }

	public int DreamyBoss { get; }

	public int DreamyWithoutReward { get; }

	public Spawn[] NamedWave { get; }

	public Spawn[] BossWave { get; }

	public Floor[] Floors { get; }

	public Room[] Rooms { get; }

	public int[] RewardWhitelist { get; }

	public int[] Worlds { get; }

	public string[] SourcePaths { get; }

	public string Fingerprint { get; }

	public byte ActorRank(int monster)
	{
		if (!actorRanks.TryGetValue(monster, out var value))
		{
			throw Bad("unknown actor");
		}
		return value;
	}

	public PvfAsrahanScriptoriumCatalog(Func<string, IReadOnlyList<PvfToken>> read, Func<string, int, string> resolve, IReadOnlyDictionary<int, string> worlds, string pvfFingerprint)
	{
		PvfAsrahanScriptoriumCatalog pvfAsrahanScriptoriumCatalog = this;
		if (pvfFingerprint.Length != 64 || !pvfFingerprint.All(Uri.IsHexDigit))
		{
			throw Bad("PVF fingerprint");
		}
		Dictionary<string, IReadOnlyList<PvfToken>> sources = new Dictionary<string, IReadOnlyList<PvfToken>>(StringComparer.OrdinalIgnoreCase);
		IReadOnlyList<PvfToken> readOnlyList = Read("contents/2024/asrahanscriptorium/etc/asrahanscriptorium.cos");
		Dungeon = Positive(readOnlyList, "dungeon index");
		IReadOnlyList<PvfToken> readOnlyList2 = Read(resolve("dungeon", Dungeon));
		if (!resolve("dungeon", Dungeon).Equals("contents/2024/asrahanscriptorium/dungeon/100003899_asrahanscriptorium.dgn", StringComparison.OrdinalIgnoreCase) || PvfSpecialFields.Text(readOnlyList2, "dungeon type") != "asrahan scriptorium")
		{
			throw Bad("dungeon identity");
		}
		Level = Positive(readOnlyList2, "minimum required level");
		BasisLevel = Positive(readOnlyList2, "basis level");
		PartyLimit = Positive(readOnlyList2, "limit party count");
		Difficulty = PvfSpecialFields.Integer(readOnlyList2, "designate dungeon difficulty");
		Fatigue = Positive(readOnlyList2, "use fatigue only start dungeon");
		int[] array = PvfSpecialFields.Integers(readOnlyList2, "required item");
		if (array.Length != 3 || array[0] <= 0 || array[1] <= 0 || array[2] < 0)
		{
			throw Bad("entry cost");
		}
		Ticket = array[0];
		TicketCount = array[1];
		RequiredItemFlag = array[2];
		Read(resolve("stackable", Ticket));
		if (PvfSpecialFields.Field(readOnlyList2, "minimum enter fatigue").Count != 0 || PartyLimit != 1 || Difficulty != 0 || PvfSpecialFields.Integer(readOnlyList2, "reward card") != 0 || PvfSpecialFields.Integer(readOnlyList2, "result board") != 0 || !readOnlyList2.Any((PvfToken t) => t.Kind == 3 && t.Label == "disable clear reward"))
		{
			throw Bad("entry/clear policy");
		}
		PhaseReviveMaximum = Positive(readOnlyList2, "player revive when phase change tag max count");
		IReadOnlyList<PvfToken> readOnlyList3 = PvfSpecialFields.Field(PvfSpecialFields.Blocks(Read("etc/dungeonetc/antievilinfo.etc"), "specific info").Single((IReadOnlyList<PvfToken> b) => PvfSpecialFields.OptionalInteger(b, "dungeon index") == pvfAsrahanScriptoriumCatalog.Dungeon), "difficult");
		bool flag = readOnlyList3.Count != 2;
		if (!flag)
		{
			string text = readOnlyList3[0].Text;
			flag = (!(text == "all") && !(text == "normal")) || 1 == 0;
		}
		if (flag || !readOnlyList3[1].IsInteger || readOnlyList3[1].Bits < 0)
		{
			throw Bad("fame");
		}
		Fame = readOnlyList3[1].Bits;
		KeyObject = Positive(readOnlyList, "key object index");
		RareKeyDelay = Positive(readOnlyList, "sssr key summon delay");
		SummonDelay = Positive(readOnlyList, "summon delay");
		SummonBatch = Positive(readOnlyList, "summon once count");
		DreamyBoss = Positive(readOnlyList, "dreamy phenomenon boss index");
		DreamyWithoutReward = Positive(readOnlyList, "dreamy phenomenon boss index no reward");
		NamedWave = Wave(PvfSpecialFields.Field(readOnlyList, "ssr wave"));
		BossWave = Wave(PvfSpecialFields.Field(readOnlyList, "sssr wave"));
		Floors = (from row in PvfSpecialFields.Blocks(readOnlyList, "scriptorium info")
			select new Floor(Positive(row, "map index"), Nonnegative(row, "dreamy phenomenon prob"), Nonnegative(row, "named monster prob"), Nonnegative(row, "boss monster prob"), Nonnegative(row, "free pass prob"), Bounds(row, "ban candidate count"), Bounds(row, "ban select count"), Bounds(row, "ban system count"), Positive(row, "break count"), PvfSpecialFields.Blocks(row, "wave").Select(Wave).ToArray())).ToArray();
		if (Floors.Length == 0 || Floors.Select((Floor f) => f.Map).Distinct().Count() != Floors.Length || Floors.Any((Floor f) => f.Waves.Length == 0 || f.Candidates.Maximum > 50 || f.PlayerBans.Maximum > 5 || f.SystemBans.Maximum > 5 || f.PlayerBans.Maximum + f.SystemBans.Maximum > f.Candidates.Minimum))
		{
			throw Bad("floor bounds");
		}
		RewardWhitelist = PvfSpecialFields.Integers(readOnlyList, "white list reward");
		if (RewardWhitelist.Length == 0 || RewardWhitelist.Any((int i) => i <= 0) || RewardWhitelist.Distinct().Count() != RewardWhitelist.Length)
		{
			throw Bad("whitelist");
		}
		int[] rewardWhitelist = RewardWhitelist;
		foreach (int arg in rewardWhitelist)
		{
			Read(resolve("stackable", arg));
		}
		foreach (int item in (from s in Floors.SelectMany((Floor f) => f.Waves).SelectMany((Spawn[] w) => w).Concat(NamedWave)
				.Concat(BossWave)
			select s.Monster).Append(DreamyBoss).Append(DreamyWithoutReward).Distinct())
		{
			IReadOnlyList<PvfToken> readOnlyList4 = Read(resolve("monster", item));
			actorRanks[item] = (byte)((PvfSpecialFields.OptionalInteger(readOnlyList4, "is named monster") == 1) ? 2 : (readOnlyList4.Any((PvfToken t) => t.Kind == 3 && t.Label == "pseudo boss") ? 3 : 0));
		}
		Read(resolve("passiveobject", KeyObject));
		IReadOnlyList<PvfToken> readOnlyList5 = PvfSpecialFields.Field(readOnlyList2, "map specification");
		if (readOnlyList5.Count == 0 || readOnlyList5.Count % 4 != 0)
		{
			throw Bad("map cells");
		}
		Rooms = readOnlyList5.Chunk(4).Select(delegate(PvfToken[] row)
		{
			string text2 = row[0].Text;
			bool flag2 = ((text2 == "map" || text2 == "boss") ? true : false);
			if (!flag2 || row.Skip(1).Any((PvfToken t) => !t.IsInteger) || (uint)row[1].Bits > 255u || (uint)row[2].Bits > 255u || row[3].Bits <= 0)
			{
				throw Bad("map cell");
			}
			int bits = row[3].Bits;
			IReadOnlyList<PvfToken> tokens = Read(resolve("map", bits));
			if (!PvfSpecialFields.Integers(tokens, "dungeon").Contains(pvfAsrahanScriptoriumCatalog.Dungeon))
			{
				throw Bad("map owner");
			}
			int[] array3 = (from p in PvfSpecialFields.Blocks(PvfSpecialFields.Blocks(tokens, "phase shift map").Single(), "phase")
				select Positive(p, "map index")).ToArray();
			int[][] array4 = PvfSpecialFields.Blocks(tokens, "dungeon trigger area").SelectMany((IReadOnlyList<PvfToken> b) => from s in PvfTokens.Sections(b, quotedLabels: false)
				where s.Name == "area"
				select s.Values.ToArray()).Select(delegate(PvfToken[] a)
			{
				if (a.Length != 4 || !a.All((PvfToken t) => t.IsInteger) || a[2].Bits <= 0 || a[3].Bits <= 0)
				{
					throw Bad("spawn region");
				}
				return a.Select((PvfToken t) => t.Bits).ToArray();
			})
				.ToArray();
			int[] array5 = PvfSpecialFields.Integers(tokens, "pathgate pos");
			int[] array6 = PvfSpecialFields.Integers(tokens, "pathgate recognize range");
			if (array5.Length != 8 || array6.Length != 8 || array4.Length == 0 || array3.Length == 0)
			{
				throw Bad("room geometry");
			}
			return new Room(bits, (byte)row[1].Bits, (byte)row[2].Bits, array3, array4, array5, array6);
		}).ToArray();
		if (Rooms.Select((Room r) => r.Map).Distinct().Count() != Rooms.Length || Rooms.Select((Room r) => (X: r.X, Y: r.Y)).Distinct().Count() != Rooms.Length || Floors.Any((Floor f) => !pvfAsrahanScriptoriumCatalog.Rooms.Any((Room r) => r.Map == f.Map)) || Rooms.SelectMany((Room r) => r.Phases).Any((int id) => !pvfAsrahanScriptoriumCatalog.Rooms.Any((Room r) => r.Map == id)))
		{
			throw Bad("phase membership");
		}
		int[] array2 = PvfSpecialFields.Integers(readOnlyList2, "clear map");
		if (array2.Length != 2 || array2[0] != Floors[^1].Map || array2[1] != 1)
		{
			throw Bad("final floor");
		}
		Worlds = (from p in worlds
			where PvfSpecialFields.Blocks(read(p.Value), "dungeon").Any((IReadOnlyList<PvfToken> b) => b.Any((PvfToken t) => t.IsInteger && t.Bits == pvfAsrahanScriptoriumCatalog.Dungeon))
			select p.Key).Order().ToArray();
		if (Worlds.Length == 0)
		{
			throw Bad("world directory");
		}
		rewardWhitelist = Worlds;
		foreach (int key in rewardWhitelist)
		{
			Read(worlds[key]);
		}
		SourcePaths = sources.Keys.Order<string>(StringComparer.Ordinal).ToArray();
		Fingerprint = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
		{
			pvfFingerprint = pvfFingerprint,
			scripts = SourcePaths.Select((string p) => new
			{
				path = p,
				tokens = sources[p].Select((PvfToken t) => new
				{
					Kind = t.Kind,
					Bits = ((t.Text == null) ? t.Bits : 0),
					Text = t.Text
				})
			})
		}))).ToLowerInvariant();
		IReadOnlyList<PvfToken> Read(string path)
		{
			if (!sources.TryGetValue(path, out IReadOnlyList<PvfToken> value))
			{
				value = (sources[path] = read(path));
			}
			return value;
		}
	}

	private static int Positive(IReadOnlyList<PvfToken> row, string name)
	{
		int num = PvfSpecialFields.Integer(row, name);
		if (num <= 0)
		{
			throw Bad(name);
		}
		return num;
	}

	private static int Nonnegative(IReadOnlyList<PvfToken> row, string name)
	{
		int num = PvfSpecialFields.Integer(row, name);
		if (num < 0)
		{
			throw Bad(name);
		}
		return num;
	}

	private static Range Bounds(IReadOnlyList<PvfToken> row, string name)
	{
		int[] array = PvfSpecialFields.Integers(row, name);
		if (array.Length != 2 || array[0] < 0 || array[1] < array[0])
		{
			throw Bad(name);
		}
		return new Range(array[0], array[1]);
	}

	private static Spawn[] Wave(IReadOnlyList<PvfToken> row)
	{
		if (row.Count == 0 || row.Count % 2 != 0 || row.Any((PvfToken t) => !t.IsInteger || t.Bits <= 0))
		{
			throw Bad("wave");
		}
		Spawn[] array = (from r in row.Chunk(2)
			select new Spawn(r[0].Bits, r[1].Bits)).ToArray();
		if (array.Select((Spawn r) => r.Monster).Distinct().Count() != array.Length)
		{
			throw Bad("duplicate wave actor");
		}
		return array;
	}

	private static InvalidDataException Bad(string field)
	{
		return new InvalidDataException("Invalid CN Scriptorium " + field);
	}
}
