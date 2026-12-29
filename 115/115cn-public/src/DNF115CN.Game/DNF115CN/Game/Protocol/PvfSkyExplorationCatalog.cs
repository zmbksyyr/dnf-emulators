using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using DNF115CN.Persistence;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

public sealed class PvfSkyExplorationCatalog
{
	public sealed record Route(byte Index, int DurationSeconds, uint NeedMaterialItemId, uint NeedMaterialCount, uint TicketItemId, uint TicketCount, byte WeeklyFreeCount, uint RewardBoosterItemId, PvfBoosterTable.Group[] RewardGroups, string MailSender);

	public const string CtpPath = "contents/system/skyofthousandseasexploration/skyofthousandseasexploration.ctp";

	public const string DefaultMailSender = "绯焰之艾莉娅";

	public int RequiredFame { get; }

	public uint AccelMaterialItemId { get; }

	public uint AccelMaterialCount { get; }

	public int AccelReduceSeconds { get; }

	public IReadOnlyDictionary<byte, Route> Routes { get; }

	public PvfSkyExplorationCatalog(int requiredFame, uint accelMaterialItemId, uint accelMaterialCount, int accelReduceSeconds, IEnumerable<Route> routes)
	{
		if (accelMaterialItemId == 0 || accelMaterialCount == 0 || accelReduceSeconds <= 0)
		{
			throw new InvalidDataException("Invalid sky exploration acceleration configuration");
		}
		Dictionary<byte, Route> dictionary = new Dictionary<byte, Route>();
		foreach (Route route in routes)
		{
			if (route.Index >= 5 || route.DurationSeconds <= 0 || route.RewardGroups.Length == 0)
			{
				throw new InvalidDataException($"Invalid sky exploration route {route.Index}");
			}
			if (!dictionary.TryAdd(route.Index, route))
			{
				throw new InvalidDataException($"Duplicate sky exploration route index {route.Index}");
			}
		}
		if (dictionary.Count == 0)
		{
			throw new InvalidDataException("Sky exploration catalog has no routes");
		}
		RequiredFame = Math.Max(0, requiredFame);
		AccelMaterialItemId = accelMaterialItemId;
		AccelMaterialCount = accelMaterialCount;
		AccelReduceSeconds = accelReduceSeconds;
		Routes = dictionary;
	}

	public static PvfSkyExplorationCatalog Load(PvfContentSource source, PvfContentStore stackables, Func<string, string>? expandString = null)
	{
		PvfCompiledTable pvfCompiledTable = source.ReadCompiledTable("contents/system/skyofthousandseasexploration/skyofthousandseasexploration.ctp");
		int requiredFame = 0;
		PvfCompiledRecord pvfCompiledRecord = pvfCompiledTable.Named("[required fame value]").FirstOrDefault((PvfCompiledRecord r) => r.Parent == -1);
		checked
		{
			if (pvfCompiledRecord != null && pvfCompiledRecord.Cells.Length >= 1)
			{
				double? number = pvfCompiledRecord.Cells[0].Number;
				if (number.HasValue)
				{
					double valueOrDefault = number.GetValueOrDefault();
					requiredFame = (int)valueOrDefault;
				}
			}
			PvfCompiledRecord pvfCompiledRecord2 = pvfCompiledTable.Named("[time acceleration]").FirstOrDefault((PvfCompiledRecord r) => r.Parent == -1) ?? throw new InvalidDataException("Missing [time acceleration] in skyofthousandseasexploration.ctp");
			(uint ItemId, uint Count) tuple = ReadItemPair(pvfCompiledTable, pvfCompiledRecord2.Index, "[need material]");
			uint item = tuple.ItemId;
			uint item2 = tuple.Count;
			int accelReduceSeconds = ParseDurationSeconds(ReadText(pvfCompiledTable, pvfCompiledRecord2.Index, "[reduce time]"));
			List<Route> list = new List<Route>();
			foreach (PvfCompiledRecord item7 in from r in pvfCompiledTable.Named("[exploration info]")
				where r.Parent == -1
				select r)
			{
				int num = ReadInt(pvfCompiledTable, item7.Index, "[index]");
				if ((num < 0 || num >= 5) ? true : false)
				{
					throw new InvalidDataException($"Sky exploration route index out of range: {num}");
				}
				byte index = unchecked((byte)num);
				int durationSeconds = ParseDurationSeconds(ReadText(pvfCompiledTable, item7.Index, "[duration]"));
				(uint ItemId, uint Count) tuple2 = ReadOptionalItemPair(pvfCompiledTable, item7.Index, "[need material]");
				uint item3 = tuple2.ItemId;
				uint item4 = tuple2.Count;
				(uint ItemId, uint Count) tuple3 = ReadOptionalItemPair(pvfCompiledTable, item7.Index, "[ticket]");
				uint item5 = tuple3.ItemId;
				uint item6 = tuple3.Count;
				byte weeklyFreeCount = (byte)Math.Clamp(ReadOptionalInt(pvfCompiledTable, item7.Index, "[weekly free count]", 0), 0, 255);
				uint num2 = (uint)ReadInt(pvfCompiledTable, item7.Index, "[reward item index]");
				PvfBoosterTable.Group[] rewardGroups = PvfBoosterTable.Read(stackables.FindStackable(num2) ?? throw new InvalidDataException($"Missing sky exploration reward booster item {num2}"), null, allowEmpty: true);
				string mailSender = "绯焰之艾莉娅";
				PvfCompiledCell pvfCompiledCell = ReadOptionalCell(pvfCompiledTable, item7.Index, "[reward mail title]");
				if (pvfCompiledCell != null && !string.IsNullOrWhiteSpace(pvfCompiledCell.Text) && expandString != null)
				{
					string text = pvfCompiledCell.Text;
					string arg;
					if (pvfCompiledCell.Index.HasValue)
					{
						arg = $"<{pvfCompiledCell.Index.Value}::{text}>";
					}
					else if (text.Contains("::", StringComparison.Ordinal))
					{
						arg = "<" + text + ">";
					}
					else
					{
						arg = (text.Contains(':', StringComparison.Ordinal) ? ("<" + text.Replace(":", "::", StringComparison.Ordinal) + ">") : text);
					}
					string text2 = expandString(arg).Trim();
					if (!string.IsNullOrWhiteSpace(text2) && !text2.Contains('<', StringComparison.Ordinal) && !string.Equals(text2, text, StringComparison.Ordinal))
					{
						int byteCount = Encoding.UTF8.GetByteCount(text2);
						if (byteCount >= 1 && byteCount <= 29)
						{
							mailSender = text2;
						}
					}
				}
				list.Add(new Route(index, durationSeconds, item3, item4, item5, item6, weeklyFreeCount, num2, rewardGroups, mailSender));
			}
			return new PvfSkyExplorationCatalog(requiredFame, item, item2, accelReduceSeconds, list);
		}
	}

	public static PvfSkyExplorationCatalog? TryLoad(PvfContentSource source, PvfContentStore stackables, Func<string, string>? expandString = null)
	{
		if (!source.Contains("contents/system/skyofthousandseasexploration/skyofthousandseasexploration.ctp"))
		{
			return null;
		}
		return Load(source, stackables, expandString);
	}

	public static List<(uint ItemId, uint Count)> RollRewards(Route route, Func<int, int>? nextRandom = null)
	{
		Func<int, int> func = nextRandom ?? ((Func<int, int>)((int max) => RandomNumberGenerator.GetInt32(max)));
		List<(uint, uint)> list = new List<(uint, uint)>(route.RewardGroups.Length);
		Dictionary<uint, int> dictionary = new Dictionary<uint, int>();
		PvfBoosterTable.Group[] rewardGroups = route.RewardGroups;
		foreach (PvfBoosterTable.Group obj in rewardGroups)
		{
			int num2 = 0;
			PvfBoosterTable.Candidate[] candidates = obj.Candidates;
			foreach (PvfBoosterTable.Candidate candidate in candidates)
			{
				num2 = checked(num2 + candidate.Weight);
			}
			if (num2 <= 0)
			{
				continue;
			}
			for (int num4 = 0; num4 < obj.Draws; num4++)
			{
				int num5 = func(num2);
				int num6 = 0;
				candidates = obj.Candidates;
				foreach (PvfBoosterTable.Candidate candidate2 in candidates)
				{
					num6 += candidate2.Weight;
					if (num5 >= num6)
					{
						continue;
					}
					if (candidate2.Item != 0 && candidate2.Quantity != 0)
					{
						if (dictionary.TryGetValue(candidate2.Item, out var value))
						{
							(uint, uint) tuple = list[value];
							uint item = tuple.Item1;
							uint item2 = tuple.Item2;
							list[value] = (item, checked(item2 + candidate2.Quantity));
						}
						else
						{
							dictionary[candidate2.Item] = list.Count;
							list.Add((candidate2.Item, candidate2.Quantity));
						}
					}
					break;
				}
			}
		}
		return list;
	}

	public static int ParseDurationSeconds(string text)
	{
		string[] array = text.Trim().Split(':');
		if (array.Length == 3 && int.TryParse(array[0], NumberStyles.None, CultureInfo.InvariantCulture, out var result) && int.TryParse(array[1], NumberStyles.None, CultureInfo.InvariantCulture, out var result2) && int.TryParse(array[2], NumberStyles.None, CultureInfo.InvariantCulture, out var result3) && result2 >= 0 && result2 < 60 && result3 >= 0 && result3 < 60)
		{
			int num = checked(result * 3600 + result2 * 60 + result3);
			if (num > 0)
			{
				return num;
			}
		}
		throw new InvalidDataException("Invalid sky exploration duration '" + text + "'");
	}

	private static IEnumerable<PvfCompiledRecord> Children(PvfCompiledTable table, int parentIndex, string name)
	{
		return table.Records.Where((PvfCompiledRecord r) => r.Parent == parentIndex && r.Name == name);
	}

	private static int ReadInt(PvfCompiledTable table, int parentIndex, string name)
	{
		PvfCompiledRecord pvfCompiledRecord = Children(table, parentIndex, name).FirstOrDefault() ?? throw new InvalidDataException($"Missing {name} under record {parentIndex}");
		if (pvfCompiledRecord.Cells.Length >= 1)
		{
			double? number = pvfCompiledRecord.Cells[0].Number;
			if (number.HasValue)
			{
				double valueOrDefault = number.GetValueOrDefault();
				return checked((int)valueOrDefault);
			}
		}
		throw new InvalidDataException($"Non-numeric {name} under record {parentIndex}");
	}

	private static int ReadOptionalInt(PvfCompiledTable table, int parentIndex, string name, int fallback)
	{
		PvfCompiledRecord pvfCompiledRecord = Children(table, parentIndex, name).FirstOrDefault();
		if (!(pvfCompiledRecord == null) && pvfCompiledRecord.Cells.Length >= 1)
		{
			double? number = pvfCompiledRecord.Cells[0].Number;
			if (number.HasValue)
			{
				double valueOrDefault = number.GetValueOrDefault();
				return checked((int)valueOrDefault);
			}
		}
		return fallback;
	}

	private static string ReadText(PvfCompiledTable table, int parentIndex, string name)
	{
		return ReadOptionalText(table, parentIndex, name) ?? throw new InvalidDataException($"Missing text {name} under record {parentIndex}");
	}

	private static PvfCompiledCell? ReadOptionalCell(PvfCompiledTable table, int parentIndex, string name)
	{
		PvfCompiledRecord pvfCompiledRecord = Children(table, parentIndex, name).FirstOrDefault();
		if ((object)pvfCompiledRecord != null)
		{
			PvfCompiledCell[] cells = pvfCompiledRecord.Cells;
			if (cells != null && cells.Length >= 1)
			{
				return pvfCompiledRecord.Cells[0];
			}
		}
		return null;
	}

	private static string? ReadOptionalText(PvfCompiledTable table, int parentIndex, string name)
	{
		return ReadOptionalCell(table, parentIndex, name)?.Text;
	}

	private static (uint ItemId, uint Count) ReadItemPair(PvfCompiledTable table, int parentIndex, string name)
	{
		PvfCompiledRecord pvfCompiledRecord = Children(table, parentIndex, name).FirstOrDefault() ?? throw new InvalidDataException($"Missing {name} under record {parentIndex}");
		if (pvfCompiledRecord.Cells.Length >= 2)
		{
			double? number = pvfCompiledRecord.Cells[0].Number;
			if (number.HasValue)
			{
				double valueOrDefault = number.GetValueOrDefault();
				number = pvfCompiledRecord.Cells[1].Number;
				if (number.HasValue)
				{
					double valueOrDefault2 = number.GetValueOrDefault();
					if (!(valueOrDefault <= 0.0) && !(valueOrDefault2 <= 0.0))
					{
						return checked((ItemId: (uint)valueOrDefault, Count: (uint)valueOrDefault2));
					}
				}
			}
		}
		throw new InvalidDataException($"Invalid item pair {name} under record {parentIndex}");
	}

	private static (uint ItemId, uint Count) ReadOptionalItemPair(PvfCompiledTable table, int parentIndex, string name)
	{
		PvfCompiledRecord pvfCompiledRecord = Children(table, parentIndex, name).FirstOrDefault();
		if (!(pvfCompiledRecord == null) && pvfCompiledRecord.Cells.Length >= 2)
		{
			double? number = pvfCompiledRecord.Cells[0].Number;
			if (number.HasValue)
			{
				double valueOrDefault = number.GetValueOrDefault();
				number = pvfCompiledRecord.Cells[1].Number;
				if (number.HasValue)
				{
					double valueOrDefault2 = number.GetValueOrDefault();
					if (!(valueOrDefault <= 0.0) && !(valueOrDefault2 <= 0.0))
					{
						return checked((ItemId: (uint)valueOrDefault, Count: (uint)valueOrDefault2));
					}
				}
			}
		}
		return (ItemId: 0u, Count: 0u);
	}
}
