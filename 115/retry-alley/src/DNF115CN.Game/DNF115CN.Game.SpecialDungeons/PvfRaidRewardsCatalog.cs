using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DNF115CN.Game.Protocol;
using DNF115CN.Pvf;

namespace DNF115CN.Game.SpecialDungeons;

public sealed class PvfRaidRewardsCatalog
{
	public sealed record Definition(int Raid, int RepresentativeDungeon, IReadOnlyDictionary<RaidRules.Mode, RaidRules.Reward[][]> Modes)
	{
		public IReadOnlyDictionary<string, RaidRules.Reward[]> Difficulties { get; init; } = new Dictionary<string, RaidRules.Reward[]>();

		public IReadOnlyDictionary<RaidRules.Mode, RaidRules.Reward[][]> TingModes { get; init; } = new Dictionary<RaidRules.Mode, RaidRules.Reward[][]>();

		public IReadOnlyDictionary<string, RaidRules.Reward[]> TingDifficulties { get; init; } = new Dictionary<string, RaidRules.Reward[]>();
	}

	public const string Path = "contents/system/raidsystem/raidreward.etc";

	public const string IndexPath = "etc/raid/raid.lst";

	public const string ResetPath = "etc/raid/chn_raidresetday.etc";

	public IReadOnlyDictionary<int, Definition> Definitions { get; }

	public IReadOnlyDictionary<int, string> Paths { get; }

	public IReadOnlyDictionary<int, int> ResetDays { get; }

	public string Fingerprint { get; }

	public PvfRaidRewardsCatalog(Func<string, PvfToken[]> read)
	{
		PvfToken[] array = read("etc/raid/raid.lst");
		Dictionary<int, string> dictionary = new Dictionary<int, string>();
		if (array.Length % 2 != 0)
		{
			throw new InvalidDataException("Truncated raid index");
		}
		int num = 0;
		while (num < array.Length)
		{
			if (array[num].IsInteger)
			{
				string text = array[num + 1].Text;
				if (text != null && text.Length > 0 && dictionary.TryAdd(array[num].Bits, text.Replace('\\', '/').ToLowerInvariant()))
				{
					num += 2;
					continue;
				}
			}
			throw new InvalidDataException("Invalid raid index");
		}
		Paths = dictionary;
		int[] array2 = PvfSpecialFields.Integers(read("etc/raid/chn_raidresetday.etc"), "reset info list");
		if (array2.Length % 2 != 0 || array2.Chunk(2).Any(delegate(int[] r)
		{
			bool flag = r[0] < 0;
			if (!flag)
			{
				int num3 = r[1];
				bool flag2 = ((num3 < 0 || num3 > 6) ? true : false);
				flag = flag2;
			}
			return flag;
		}))
		{
			throw new InvalidDataException("Invalid CN raid reset rows");
		}
		ResetDays = array2.Chunk(2).ToDictionary((int[] r) => r[0], (int[] r) => r[1]);
		Dictionary<int, Definition> dictionary2 = new Dictionary<int, Definition>();
		PvfToken[] tokens = read("contents/system/raidsystem/raidreward.etc");
		Fingerprint = PvfModernRaidCatalog.Fingerprint(tokens);
		foreach (IReadOnlyList<PvfToken> item3 in PvfSpecialFields.Blocks(tokens, "raid"))
		{
			if (item3.Count < 1 || !item3[0].IsInteger)
			{
				throw new InvalidDataException("Missing common reward raid id");
			}
			int bits = item3[0].Bits;
			Dictionary<RaidRules.Mode, RaidRules.Reward[][]> dictionary3 = new Dictionary<RaidRules.Mode, RaidRules.Reward[][]>();
			Dictionary<RaidRules.Mode, RaidRules.Reward[][]> dictionary4 = new Dictionary<RaidRules.Mode, RaidRules.Reward[][]>();
			(RaidRules.Mode, string)[] array3 = new(RaidRules.Mode, string)[4]
			{
				(RaidRules.Mode.Normal, "phase"),
				(RaidRules.Mode.Hard, "raid phase of hardmode"),
				(RaidRules.Mode.Guide, "single raid phase"),
				(RaidRules.Mode.Squad, "single apc raid phase")
			};
			for (int num2 = 0; num2 < array3.Length; num2++)
			{
				(RaidRules.Mode, string) tuple = array3[num2];
				RaidRules.Mode item = tuple.Item1;
				string item2 = tuple.Item2;
				IReadOnlyList<PvfToken>[] source = PvfSpecialFields.Blocks(item3, item2).ToArray();
				RaidRules.Reward[][] array4 = source.Select((IReadOnlyList<PvfToken> p) => PvfRaidProgram.Rewards(p, 0)).ToArray();
				if (array4.Length != 0)
				{
					dictionary3.Add(item, array4);
				}
				if (array4.Length != 0)
				{
					dictionary4.Add(item, source.Select((IReadOnlyList<PvfToken> p) => PvfRaidProgram.Rewards(p, 0, "ting reward")).ToArray());
				}
			}
			Dictionary<string, RaidRules.Reward[]> dictionary5 = new Dictionary<string, RaidRules.Reward[]>(StringComparer.Ordinal);
			Dictionary<string, RaidRules.Reward[]> dictionary6 = new Dictionary<string, RaidRules.Reward[]>(StringComparer.Ordinal);
			foreach (IReadOnlyList<PvfToken> item4 in PvfSpecialFields.Blocks(item3, "phase difficulty"))
			{
				if (item4.Count != 0)
				{
					string text2 = item4[0].Text;
					if (text2 != null && text2.Length > 0 && dictionary5.TryAdd(text2, PvfRaidProgram.Rewards(item4, 0)))
					{
						dictionary6.Add(text2, PvfRaidProgram.Rewards(item4, 0, "ting reward"));
						continue;
					}
				}
				throw new InvalidDataException("Invalid difficulty-specific raid rewards");
			}
			if (dictionary3.Count + dictionary5.Count == 0 || !dictionary2.TryAdd(bits, new Definition(bits, PvfSpecialFields.Integer(item3, "representative dungeon index"), dictionary3)
			{
				Difficulties = dictionary5,
				TingModes = dictionary4,
				TingDifficulties = dictionary6
			}))
			{
				throw new InvalidDataException("Missing or duplicate common raid reward");
			}
		}
		Definitions = dictionary2;
	}

	public int IdFor(PvfRaidKind kind)
	{
		return Paths.Single<KeyValuePair<int, string>>((KeyValuePair<int, string> p) => p.Value == PvfRaidCatalog.PathFor(kind)).Key;
	}

	public RaidRules.Reward[] ModernPhase(int id, string difficulty, int phase)
	{
		if (!Definitions.TryGetValue(id, out Definition value))
		{
			throw new InvalidDataException("Missing modern raid reward table");
		}
		if (value.Difficulties.TryGetValue(difficulty, out RaidRules.Reward[] value2))
		{
			if (phase != 0)
			{
				throw new InvalidDataException("Difficulty reward has no phase mapping");
			}
			return value2;
		}
		if ((!(difficulty == "normal") && !(difficulty == "hard")) || 1 == 0)
		{
			throw new InvalidDataException("Unauthored modern raid difficulty rewards");
		}
		RaidRules.Mode key = ((difficulty == "hard") ? RaidRules.Mode.Hard : RaidRules.Mode.Normal);
		if (!value.Modes.TryGetValue(key, out RaidRules.Reward[][] value3) || phase < 0 || phase >= value3.Length)
		{
			throw new InvalidDataException("Missing modern raid reward phase");
		}
		return value3[phase];
	}

	public static RaidRules.Reward[] RollCards(IReadOnlyList<RaidRules.Reward> rows, Random random)
	{
		List<RaidRules.Reward> list = new List<RaidRules.Reward>();
		string[] array = new string[2] { "party_card", "squad_item" };
		foreach (string kind in array)
		{
			RaidRules.Reward[] array2 = rows.Where((RaidRules.Reward r) => r.Kind == kind).ToArray();
			if (array2.Length != 0)
			{
				if (array2.Any((RaidRules.Reward r) => r.Weight < 0 || r.Recipe <= 0) || ((IEnumerable<RaidRules.Reward>)array2).Sum((Func<RaidRules.Reward, long>)((RaidRules.Reward r) => r.Weight)) <= 0)
				{
					throw new InvalidDataException("Invalid ordinary raid card pool");
				}
				long ticket = random.NextInt64(((IEnumerable<RaidRules.Reward>)array2).Sum((Func<RaidRules.Reward, long>)((RaidRules.Reward r) => r.Weight)));
				list.Add(array2.First((RaidRules.Reward r) => (ticket -= r.Weight) < 0));
			}
		}
		return list.ToArray();
	}

	public RaidRules.Reward[] Resolve(int id, RaidRules.Mode mode, int phase, int phaseCount, RaidRules.Reward[] legacy)
	{
		if (!Definitions.TryGetValue(id, out Definition value))
		{
			return legacy;
		}
		if (!value.Modes.TryGetValue(mode, out RaidRules.Reward[][] value2) || value2.Length != phaseCount)
		{
			throw new InvalidDataException($"Common reward phase mismatch {id}/{mode}");
		}
		return value2[phase];
	}
}
