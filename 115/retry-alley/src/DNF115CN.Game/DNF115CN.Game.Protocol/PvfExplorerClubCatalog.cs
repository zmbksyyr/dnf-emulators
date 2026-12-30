using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

public sealed class PvfExplorerClubCatalog
{
	public const string ScriptPath = "etc/adventurersystem/adventurersystem2018.etc";

	public int MaximumLevel { get; }

	public decimal ExperienceRate { get; }

	public IReadOnlyList<ulong> LevelCosts { get; }

	public IReadOnlyDictionary<byte, ExplorerClubShop> Shops { get; }

	public PvfExplorerBenefits Benefits { get; }

    public IReadOnlySet<byte> WeeklyDungeonTypes { get; }

    // Current shared IDB sub_147CCE800 string-to-enum table. Only entries
    // present in the current PVF [weekly dungeon config]/[child] are enabled.
    private static readonly IReadOnlyDictionary<string, byte> WeeklyTypeIds = new Dictionary<string, byte>(StringComparer.Ordinal)
    {
        ["[michaela]"] = 77,
        ["[delezie]"] = 73,
        ["[inae dusk war]"] = 72,
        ["[artificial god]"] = 66,
        ["[legion integration reward]"] = 81,
        ["[apocalypse legion]"] = 74,
        ["[venus legion]"] = 56,
        ["[higher dungeon shared reward count]"] = 62,
        ["[the final trial]"] = 83,
        ["[castle of the apostate]"] = 80,
        ["[constellation turtle library]"] = 75,
        ["[u_nightmare]"] = 67,
        ["[temple of death]"] = 59,
        ["[azure main]"] = 58,
        ["[moon lake]"] = 57,
        ["[defiance of afterglow]"] = 86,
        ["[labyrinth of paradox]"] = 78,
        ["[tower of origin]"] = 84,
        ["[worldboss contagion normal]"] = 70,
        ["[bleeding mine]"] = 69,
        ["[memory of feat]"] = 63,
        ["[daily mission malefic dungeon]"] = 64,
        ["[daily mission]"] = 55,
        ["[fatigue]"] = 53,
        ["[level]"] = 50,
        ["[character name]"] = 51,
        ["[fame]"] = 52,
        ["[job]"] = 54
    };

	public PvfExplorerClubCatalog(IReadOnlyList<PvfToken> tokens)
	{
		IReadOnlyList<PvfSection> readOnlyList = PvfTokens.Sections(tokens, quotedLabels: false);
		IReadOnlyList<PvfToken> values = readOnlyList.Single((PvfSection s) => s.Name == "max adventure level").Values;
		MaximumLevel = Integer(values, 0);
		IReadOnlyList<PvfToken> values2 = readOnlyList.Single((PvfSection s) => s.Name == "adventure exp rate").Values;
		bool flag = values.Count != 1;
		if (!flag)
		{
			int maximumLevel = MaximumLevel;
			flag = ((maximumLevel < 1 || maximumLevel > 65535) ? true : false);
		}
		if (flag || values2.Count != 1 || values2[0].Kind != 2 || !float.IsFinite(values2[0].Single) || values2[0].Single <= 0f)
		{
			throw new InvalidDataException("Invalid explorer progression parameters");
		}
		ExperienceRate = (decimal)values2[0].Single;
		IReadOnlyList<PvfToken> values3 = readOnlyList.Single((PvfSection s) => s.Name == "adventure exp table").Values;
		List<ulong> list = new List<ulong>();
		if (values3.Count % 2 != 0 || values3.Count / 2 < MaximumLevel)
		{
			throw new InvalidDataException("Incomplete explorer experience table");
		}
		int num = 0;
		while (num < values3.Count)
		{
			if (Integer(values3, num) == num / 2 + 1 && values3[num + 1].Kind == 6 && ulong.TryParse(values3[num + 1].Text, NumberStyles.None, CultureInfo.InvariantCulture, out var result))
			{
				bool num2;
				if (num != 0)
				{
					num2 = result <= list[list.Count - 1];
				}
				else
				{
					num2 = result != 0;
				}
				if (!num2)
				{
					list.Add(result);
					num += 2;
					continue;
				}
			}
			throw new InvalidDataException("Invalid explorer experience row");
		}
		LevelCosts = list.AsReadOnly();
		Dictionary<byte, ExplorerClubShop> dictionary = new Dictionary<byte, ExplorerClubShop>();
		List<PvfSection> list2 = null;
		foreach (PvfSection item in readOnlyList)
		{
			if (item.Name == "shop")
			{
				if (list2 != null)
				{
					throw new InvalidDataException("Nested explorer shop");
				}
				list2 = new List<PvfSection>();
			}
			else if (item.Name == "/shop")
			{
				if (list2 == null)
				{
					throw new InvalidDataException("Unbalanced explorer shop");
				}
				int num3 = Scalar(list2, "index");
				int num4 = Scalar(list2, "max shop point");
				IReadOnlyList<PvfToken> readOnlyList2 = list2.SingleOrDefault((PvfSection s) => s.Name == "exp to get shop point")?.Values;
				flag = ((num3 < 0 || num3 > 4) ? true : false);
				if (flag || num4 < 0 || (readOnlyList2 != null && (readOnlyList2.Count != 2 || Integer(readOnlyList2, 0) <= 0 || Integer(readOnlyList2, 1) <= 0)))
				{
					throw new InvalidDataException("Invalid explorer shop parameters");
				}
				Dictionary<uint, ExplorerClubOffer> dictionary2 = new Dictionary<uint, ExplorerClubOffer>();
				IReadOnlyList<PvfToken> values4 = list2.Single((PvfSection s) => s.Name == "adventurer shop purchase info").Values;
				if (values4.Count % 5 != 0)
				{
					throw new InvalidDataException("Incomplete explorer shop offer");
				}
				for (int num5 = 0; num5 < values4.Count; num5 += 5)
				{
					int num6 = Integer(values4, num5);
					int num7 = Integer(values4, num5 + 1);
					int num8 = Integer(values4, num5 + 2);
					int num9 = Integer(values4, num5 + 3);
					int num10 = Integer(values4, num5 + 4);
					if (num6 <= 0 || num7 < 1 || num7 > MaximumLevel || num8 < 0 || num9 < 1 || num10 != 3 || !dictionary2.TryAdd((uint)num6, new ExplorerClubOffer((uint)num6, num7, num8, num9, num10)))
					{
						throw new InvalidDataException("Invalid/unsupported explorer shop offer");
					}
				}
				ExplorerClubShop explorerClubShop = new ExplorerClubShop((byte)num3, (uint)num4, (readOnlyList2 != null) ? ((uint)Integer(readOnlyList2, 0)) : 0u, (readOnlyList2 != null) ? ((uint)Integer(readOnlyList2, 1)) : 0u, list2.Any((PvfSection s) => s.Name == "reset point"), dictionary2);
				if (!dictionary.TryAdd(explorerClubShop.Index, explorerClubShop))
				{
					throw new InvalidDataException("Duplicate explorer shop index");
				}
				list2 = null;
			}
			else
			{
				list2?.Add(item);
			}
		}
		if (list2 != null || dictionary.Count == 0)
		{
			throw new InvalidDataException("Incomplete explorer shop list");
		}
		Shops = dictionary;
		Benefits = new PvfExplorerBenefits(tokens, MaximumLevel);
        bool hasWeeklyConfig = readOnlyList.Any(section => section.Name == "weekly dungeon config");
        if (hasWeeklyConfig)
        {
            readOnlyList.Single(section => section.Name == "weekly dungeon config");
            readOnlyList.Single(section => section.Name == "/weekly dungeon config");
        }
        var weeklyTypes = new HashSet<byte>();
        foreach (var token in readOnlyList.SkipWhile(section => section.Name != "weekly dungeon config").Skip(1)
            .TakeWhile(section => section.Name != "/weekly dungeon config")
            .Where(section => section.Name == "child").SelectMany(section => section.Values))
        {
            if (token.Kind != 6 || token.Text == null || !WeeklyTypeIds.TryGetValue(token.Text, out byte type)
                || !weeklyTypes.Add(type))
                throw new InvalidDataException("Unknown/duplicate weekly dungeon config child");
        }
        if (hasWeeklyConfig && weeklyTypes.Count == 0)
            throw new InvalidDataException("Empty weekly dungeon config");
        WeeklyDungeonTypes = weeklyTypes;
	}

	public (uint Level, ulong Experience) Project(long characterExperience)
	{
		ulong num = (ulong)decimal.Truncate((decimal)Math.Max(0L, characterExperience) * ExperienceRate);
		int num2 = 1;
		while (num2 < MaximumLevel && num >= LevelCosts[num2])
		{
			num -= LevelCosts[num2++];
		}
		return (Level: (uint)num2, Experience: (num2 == MaximumLevel) ? 0 : num);
	}

	public long RequiredCharacterExperience(int level)
	{
		if (level < 1 || level > MaximumLevel)
		{
			throw new ArgumentOutOfRangeException("level");
		}
		decimal num = 0m;
		for (int i = 1; i < level; i++)
		{
			num += (decimal)LevelCosts[i];
		}
		return (long)decimal.Ceiling(num / ExperienceRate);
	}

	private static int Scalar(IReadOnlyList<PvfSection> sections, string label)
	{
		IReadOnlyList<PvfToken> values = sections.Single((PvfSection s) => s.Name == label).Values;
		if (values.Count != 1)
		{
			throw new InvalidDataException("Invalid explorer scalar");
		}
		return Integer(values, 0);
	}

	private static int Integer(IReadOnlyList<PvfToken> values, int index)
	{
		if (index >= values.Count || !values[index].IsInteger)
		{
			throw new InvalidDataException("Expected explorer integer");
		}
		return values[index].Bits;
	}
}
