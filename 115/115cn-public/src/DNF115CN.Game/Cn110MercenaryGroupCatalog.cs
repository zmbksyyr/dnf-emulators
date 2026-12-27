using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

public sealed class Cn110MercenaryGroupCatalog
{
	public sealed record LevelBonus(int Level, int HigherQuota, int RefillDiscoveryTickets, int RefillSideTickets, int SkillDamagePercent, int RefillMaleficentTickets, int LegionQuota);

	public sealed record RentableChannel(int ChannelId, int RequiredMercenaryLevel, int MinFee, int MaxFee, int RequiredFame);

	public const string MercenaryGroupPath = "contents/2026/mercenarygroup/etc/mercenarygroup.ctp";

	public const string BufferRentalPath = "contents/2026/mercenarygroup/etc/bufferrentalsystem.ctp";

	public const string CsBufferRentalPath = "contents/2026/mercenarygroup/etc/csbufferrentalsystem.ctp";

	public const string LabyrinthParadoxPath = "contents/2026/labyrinthofparadox/etc/labyrinthparadox.ctp";

	public IReadOnlyDictionary<int, int> LevelExpThresholds { get; }

	public IReadOnlyDictionary<int, LevelBonus> LevelBonuses { get; }

	public IReadOnlyDictionary<int, RentableChannel> RentableChannels { get; }

	public IReadOnlyList<(int MinLevel, int RatePercent)> CommissionRates { get; }

	public IReadOnlyList<(int MinLevel, int Count)> RegistableCounts { get; }

	public IReadOnlySet<byte> BufferJobs { get; }

	public int MaxPlayableLevel { get; }

	public int DefaultBasicStat { get; }

	public int DefaultBasicDamage { get; }

	public int MaxBasicStat { get; }

	public int MaxBasicDamage { get; }

	public int MaxAwakeningStat { get; }

	public int MaxAwakeningDamage { get; }

	private Cn110MercenaryGroupCatalog(IReadOnlyDictionary<int, int> levelExpThresholds, IReadOnlyDictionary<int, LevelBonus> levelBonuses, IReadOnlyDictionary<int, RentableChannel> rentableChannels, IReadOnlyList<(int MinLevel, int RatePercent)> commissionRates, IReadOnlyList<(int MinLevel, int Count)> registableCounts, IReadOnlySet<byte> bufferJobs, int maxPlayableLevel, int defaultBasicStat, int defaultBasicDamage, int maxBasicStat, int maxBasicDamage, int maxAwakeningStat, int maxAwakeningDamage)
	{
		LevelExpThresholds = levelExpThresholds;
		LevelBonuses = levelBonuses;
		RentableChannels = rentableChannels;
		CommissionRates = commissionRates;
		RegistableCounts = registableCounts;
		BufferJobs = bufferJobs;
		MaxPlayableLevel = maxPlayableLevel;
		DefaultBasicStat = defaultBasicStat;
		DefaultBasicDamage = defaultBasicDamage;
		MaxBasicStat = maxBasicStat;
		MaxBasicDamage = maxBasicDamage;
		MaxAwakeningStat = maxAwakeningStat;
		MaxAwakeningDamage = maxAwakeningDamage;
	}

	public static Cn110MercenaryGroupCatalog? TryLoad(PvfContentSource source)
	{
		if (!source.Contains("contents/2026/mercenarygroup/etc/mercenarygroup.ctp") || !source.Contains("contents/2026/mercenarygroup/etc/bufferrentalsystem.ctp") || !source.Contains("contents/2026/mercenarygroup/etc/csbufferrentalsystem.ctp") || !source.Contains("contents/2026/labyrinthofparadox/etc/labyrinthparadox.ctp"))
		{
			return null;
		}
		return Load(source);
	}

	public static Cn110MercenaryGroupCatalog Load(PvfContentSource source)
	{
		PvfCompiledTable pvfCompiledTable = source.ReadCompiledTable("contents/2026/mercenarygroup/etc/mercenarygroup.ctp");
		PvfCompiledTable pvfCompiledTable2 = source.ReadCompiledTable("contents/2026/mercenarygroup/etc/bufferrentalsystem.ctp");
		PvfCompiledTable pvfCompiledTable3 = source.ReadCompiledTable("contents/2026/mercenarygroup/etc/csbufferrentalsystem.ctp");
		PvfCompiledTable pvfCompiledTable4 = source.ReadCompiledTable("contents/2026/labyrinthofparadox/etc/labyrinthparadox.ctp");
		SortedDictionary<int, int> sortedDictionary = new SortedDictionary<int, int>();
		PvfCompiledCell[] cells = pvfCompiledTable.Named("[level exp table]").Single().Cells;
		if (cells.Length == 0 || cells.Length % 2 != 0)
		{
			throw new InvalidDataException("Invalid mercenarygroup [level exp table]");
		}
		for (int i = 0; i < cells.Length; i += 2)
		{
			int key = Int(cells[i]);
			int value = Int(cells[i + 1]);
			sortedDictionary[key] = value;
		}
		int num = (from kv in sortedDictionary
			where kv.Key >= 1 && kv.Value < 9000000
			select kv.Key).DefaultIfEmpty(11).Max();
		if (num > 11)
		{
			num = 11;
		}
		Dictionary<int, LevelBonus> dictionary = new Dictionary<int, LevelBonus>();
		PvfCompiledCell[] cells2 = pvfCompiledTable4.Named("[labyrinth mercenary level data]").Single().Cells;
		if (cells2.Length == 0 || cells2.Length % 13 != 0)
		{
			throw new InvalidDataException("Invalid labyrinthparadox [labyrinth mercenary level data]");
		}
		foreach (PvfCompiledCell[] item in cells2.Chunk(13))
		{
			int num2 = Int(item[0]);
			int higherQuota = 0;
			int refillDiscoveryTickets = 0;
			int refillSideTickets = 0;
			int skillDamagePercent = 0;
			int refillMaleficentTickets = 0;
			int legionQuota = 0;
			for (int num3 = 1; num3 < 13; num3 += 2)
			{
				string text = item[num3].Text;
				int num4 = Int(item[num3 + 1]);
				switch (text)
				{
				case "higher":
					higherQuota = num4;
					break;
				case "refill discovery ticket":
					refillDiscoveryTickets = num4;
					break;
				case "refill side stage ticket":
					refillSideTickets = num4;
					break;
				case "labyrinth add skill damage":
					skillDamagePercent = num4;
					break;
				case "refill maleficents ticket":
					refillMaleficentTickets = num4;
					break;
				case "legion":
					legionQuota = num4;
					break;
				}
			}
			dictionary[num2] = new LevelBonus(num2, higherQuota, refillDiscoveryTickets, refillSideTickets, skillDamagePercent, refillMaleficentTickets, legionQuota);
		}
		Dictionary<int, RentableChannel> dictionary2 = new Dictionary<int, RentableChannel>();
		PvfCompiledRecord parent = pvfCompiledTable3.Named("[rentable channel]").Single();
		PvfCompiledRecord[] array = Children(pvfCompiledTable3, parent, "[channel]");
		foreach (PvfCompiledRecord parent2 in array)
		{
			int num6 = Int(Children(pvfCompiledTable3, parent2, "[index]").Single().Cells.Single());
			int requiredMercenaryLevel = Int(Children(pvfCompiledTable3, parent2, "[mercenary level]").Single().Cells.Single());
			PvfCompiledCell[] cells3 = Children(pvfCompiledTable3, parent2, "[rental fee]").Single().Cells;
			int minFee = Int(cells3[0]);
			int maxFee = Int(cells3[1]);
			int requiredFame = Int(Children(pvfCompiledTable3, parent2, "[fame]").Single().Cells.Single());
			dictionary2[num6] = new RentableChannel(num6, requiredMercenaryLevel, minFee, maxFee, requiredFame);
		}
		List<(int, int)> commissionRates = ReadPairs(pvfCompiledTable3.Named("[commission rate]").Single().Cells);
		List<(int, int)> registableCounts = ReadPairs(pvfCompiledTable3.Named("[registable count]").Single().Cells);
		int maxBasicStat = 999996;
		int maxBasicDamage = 999997;
		int maxAwakeningStat = 999998;
		int maxAwakeningDamage = 999999;
		PvfCompiledRecord pvfCompiledRecord = pvfCompiledTable3.Named("[stat cap]").FirstOrDefault();
		if (pvfCompiledRecord != null)
		{
			array = Children(pvfCompiledTable3, pvfCompiledRecord, "[cap info]");
			foreach (PvfCompiledRecord pvfCompiledRecord2 in array)
			{
				if (pvfCompiledRecord2.Cells.Length >= 3 && pvfCompiledRecord2.Cells[0].Text == "basic")
				{
					maxBasicStat = Int(pvfCompiledRecord2.Cells[1]);
					maxBasicDamage = Int(pvfCompiledRecord2.Cells[2]);
				}
				else if (pvfCompiledRecord2.Cells.Length >= 3 && pvfCompiledRecord2.Cells[0].Text == "awakening")
				{
					maxAwakeningStat = Int(pvfCompiledRecord2.Cells[1]);
					maxAwakeningDamage = Int(pvfCompiledRecord2.Cells[2]);
				}
			}
		}
		int defaultBasicStat = 5000;
		int defaultBasicDamage = 3000;
		PvfCompiledRecord pvfCompiledRecord3 = pvfCompiledTable2.Named("[buff target stat]").FirstOrDefault();
		if (pvfCompiledRecord3 != null)
		{
			PvfCompiledRecord pvfCompiledRecord4 = Children(pvfCompiledTable2, pvfCompiledRecord3, "[stat]").FirstOrDefault();
			PvfCompiledRecord pvfCompiledRecord5 = Children(pvfCompiledTable2, pvfCompiledRecord3, "[damage]").FirstOrDefault();
			if ((object)pvfCompiledRecord4 != null)
			{
				PvfCompiledCell[] cells4 = pvfCompiledRecord4.Cells;
				if (cells4 != null && cells4.Length > 0)
				{
					defaultBasicStat = Int(pvfCompiledRecord4.Cells[0]);
				}
			}
			if ((object)pvfCompiledRecord5 != null)
			{
				PvfCompiledCell[] cells4 = pvfCompiledRecord5.Cells;
				if (cells4 != null && cells4.Length > 0)
				{
					defaultBasicDamage = Int(pvfCompiledRecord5.Cells[0]);
				}
			}
		}
		HashSet<byte> hashSet = new HashSet<byte>();
		PvfCompiledRecord parent3 = pvfCompiledTable2.Named("[buff skill list]").Single();
		array = Children(pvfCompiledTable2, parent3, "[data]");
		foreach (PvfCompiledRecord parent4 in array)
		{
			PvfCompiledRecord pvfCompiledRecord6 = Children(pvfCompiledTable2, parent4, "[job]").FirstOrDefault();
			if ((object)pvfCompiledRecord6 != null)
			{
				PvfCompiledCell[] cells4 = pvfCompiledRecord6.Cells;
				if (cells4 != null && cells4.Length > 0)
				{
					hashSet.Add(checked((byte)Int(pvfCompiledRecord6.Cells[0])));
				}
			}
		}
		return new Cn110MercenaryGroupCatalog(sortedDictionary, dictionary, dictionary2, commissionRates, registableCounts, hashSet, num, defaultBasicStat, defaultBasicDamage, maxBasicStat, maxBasicDamage, maxAwakeningStat, maxAwakeningDamage);
	}

	public byte LevelForPoints(int totalPoints)
	{
		int num = Math.Max(0, totalPoints);
		int num2 = 1;
		for (int i = 1; i <= MaxPlayableLevel; i++)
		{
			if (LevelExpThresholds.TryGetValue(i, out var value) && num >= value)
			{
				num2 = i;
			}
		}
		return checked((byte)num2);
	}

	public int NextLevelThreshold(int level)
	{
		int key = Math.Clamp(level + 1, 1, MaxPlayableLevel);
		if (!LevelExpThresholds.TryGetValue(key, out var value))
		{
			return 50000;
		}
		return value;
	}

	public LevelBonus BonusForLevel(int level)
	{
		int num = Math.Clamp(level, 1, MaxPlayableLevel);
		if (LevelBonuses.TryGetValue(num, out LevelBonus value))
		{
			return value;
		}
		return new LevelBonus(num, 1, 0, 0, 0, 0, 0);
	}

	public int CommissionRate(int mercenaryLevel)
	{
		int result = 30;
		foreach (var (num, num2) in CommissionRates)
		{
			if (mercenaryLevel >= num)
			{
				result = num2;
			}
		}
		return result;
	}

	public int RegistableCount(int mercenaryLevel)
	{
		int result = 1;
		foreach (var (num, num2) in RegistableCounts)
		{
			if (mercenaryLevel >= num)
			{
				result = num2;
			}
		}
		return result;
	}

	private static List<(int MinLevel, int Value)> ReadPairs(PvfCompiledCell[] cells)
	{
		if (cells.Length == 0 || cells.Length % 2 != 0)
		{
			throw new InvalidDataException("Invalid mercenary/buffer rental pair table");
		}
		List<(int, int)> list = new List<(int, int)>(cells.Length / 2);
		for (int i = 0; i < cells.Length; i += 2)
		{
			list.Add((Int(cells[i]), Int(cells[i + 1])));
		}
		list.Sort(((int, int) a, (int, int) b) => a.Item1.CompareTo(b.Item1));
		return list;
	}

	private static PvfCompiledRecord[] Children(PvfCompiledTable table, PvfCompiledRecord parent, string tag)
	{
		return (from i in parent.References.Where((PvfCompiledReference r) => r.Name == tag).SelectMany((PvfCompiledReference r) => r.Records)
			select table.Records[checked((int)i)] into r
			where r.Parent == parent.Index && r.Name == tag
			select r).ToArray();
	}

	private static int Int(PvfCompiledCell cell)
	{
		double? number = cell.Number;
		if (number.HasValue)
		{
			double valueOrDefault = number.GetValueOrDefault();
			if (valueOrDefault >= -2147483648.0 && valueOrDefault <= 2147483647.0 && valueOrDefault == Math.Truncate(valueOrDefault))
			{
				return checked((int)valueOrDefault);
			}
		}
		throw new InvalidDataException("Invalid mercenary/buffer rental integer cell");
	}
}
