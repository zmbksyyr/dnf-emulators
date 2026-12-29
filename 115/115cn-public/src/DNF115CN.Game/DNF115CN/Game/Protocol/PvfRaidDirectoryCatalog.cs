using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DNF115CN.Game.SpecialDungeons;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

public sealed class PvfRaidDirectoryCatalog
{
	public enum Family
	{
		Anton,
		Luke,
		FiendWar,
		Prey,
		Dnfaos,
		Siroco,
		Ozma,
		Bakal,
		MonsterFighters,
		Asrahan,
		ArtificialGod,
		InaeDuskWar,
		Unknown,
		Michaela,
		Delezie
	}

	public sealed record Entry(int Id, string Path, Family Kind, int? ResetDay, int? RewardId)
	{
		public bool IsLegacyInterpreter
		{
			get
			{
				Family kind = Kind;
				if ((uint)(kind - 2) <= 1u || (uint)(kind - 5) <= 1u)
				{
					return true;
				}
				return false;
			}
		}

		public bool IsModernWorldRaid
		{
			get
			{
				Family kind = Kind;
				if (kind == Family.Bakal || (uint)(kind - 9) <= 2u)
				{
					return true;
				}
				return false;
			}
		}
	}

	public const string IndexPath = "etc/raid/raid.lst";

	public const string ResetPath = "etc/raid/chn_raidresetday.etc";

	public IReadOnlyDictionary<int, Entry> Entries { get; }

	public IReadOnlyDictionary<int, int> ResetDays { get; }

	public Entry this[int id]
	{
		get
		{
			if (!Entries.TryGetValue(id, out Entry value))
			{
				throw new KeyNotFoundException($"Unknown raid id {id}");
			}
			return value;
		}
	}

	public PvfRaidDirectoryCatalog(Func<string, IReadOnlyList<PvfToken>> read)
	{
		Dictionary<int, string> dictionary = ParseIndex(read("etc/raid/raid.lst"));
		int[] array = PvfSpecialFields.Integers(read("etc/raid/chn_raidresetday.etc"), "reset info list");
		if (array.Length % 2 != 0 || array.Chunk(2).Any((int[] r) =>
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
		ResetDays = array.Chunk(2).ToDictionary((int[] r) => r[0], (int[] r) => r[1]);
		Dictionary<int, Entry> dictionary2 = new Dictionary<int, Entry>();
		foreach (var (num2, path) in dictionary)
		{
			Family kind = Classify(path);
			dictionary2.Add(num2, new Entry(num2, path, kind, ResetDays.TryGetValue(num2, out var value) ? new int?(value) : ((int?)null), null));
		}
		Entries = dictionary2;
	}

	public Entry For(PvfRaidKind kind)
	{
		return Entries.Values.Single((Entry e) => e.Path == PvfRaidCatalog.PathFor(kind));
	}

	private static Dictionary<int, string> ParseIndex(IReadOnlyList<PvfToken> tokens)
	{
		if (tokens.Count % 2 != 0)
		{
			throw new InvalidDataException("Truncated raid index");
		}
		Dictionary<int, string> dictionary = new Dictionary<int, string>();
		int num = 0;
		while (num < tokens.Count)
		{
			if (tokens[num].IsInteger)
			{
				string text = tokens[num + 1].Text;
				if (text != null && text.Length > 0 && dictionary.TryAdd(tokens[num].Bits, text.Replace('\\', '/').ToLowerInvariant()))
				{
					num += 2;
					continue;
				}
			}
			throw new InvalidDataException("Invalid raid index row");
		}
		return dictionary;
	}

	private static Family Classify(string path)
	{
		string text = path.ToLowerInvariant();
		if (text.Contains("anton"))
		{
			return Family.Anton;
		}
		if (text.Contains("luke"))
		{
			return Family.Luke;
		}
		if (text.Contains("fiendwar"))
		{
			return Family.FiendWar;
		}
		if (text.Contains("prey"))
		{
			return Family.Prey;
		}
		if (text.Contains("siroco"))
		{
			return Family.Siroco;
		}
		if (text.Contains("ozma"))
		{
			return Family.Ozma;
		}
		if (text.Contains("bakal"))
		{
			return Family.Bakal;
		}
		if (text.Contains("monsterfighters"))
		{
			return Family.MonsterFighters;
		}
		if (text.Contains("asrahan"))
		{
			return Family.Asrahan;
		}
		if (text.Contains("artificialgod"))
		{
			return Family.ArtificialGod;
		}
		if (text.Contains("inaeduskwar"))
		{
			return Family.InaeDuskWar;
		}
		if (text.Contains("dnfaos"))
		{
			return Family.Dnfaos;
		}
		return Family.Unknown;
	}
}
