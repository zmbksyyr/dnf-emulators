using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

public sealed record PvfLotteryTable(PvfContentRewardRecipe.Candidate[] Candidates, uint GoldCost, IReadOnlyList<(uint Item, uint Count)> Materials, PvfContentRewardRecipe.EquipmentContext? Equipment, uint MinimumFame)
{
	public const string Type = "[upgradable legacy]";

	public const string TarotType = "[monster tarot card]";

	public static bool Supports(string type) => type is Type or TarotType;

	public static readonly IReadOnlySet<string> Presentation = new HashSet<string>(StringComparer.Ordinal)
	{
		"[int data]", "[use reform ui]", "[need material]", "[broadcast type]", "[icon marks]", "[fix upgrade]", "[lottery use cost]", "[lottery use material]", "[action type]", "[effective random option booster]",
		"[minimum fame value]", "[action usable place]", "[item category]", "[prob control log item]", "[usable period]", "[purchase limit]", "[hide booster info]", "[detail explain for stackable]", "[item drop effect]", "[bidding start price]",
		"[weekly delete item]", "[invisible stackable type]", "[instantly open]", "[impossible contents]", "[set trade limit]", "[name2]", "[ban tradable soul by disjoint]", "[add price]", "[do not parsing for route usage file db]", "[custom item drop effect]",
		"[add item drop fly force]", "[drop epic bim effect]", "[ani path]", "[index]", "[confirm to use]", "[mist gear lottery open event confirm]", "[mist gear lottery open confirm]", "[mist gear lottery open confirm no parts]", "[common lottery open confirm]", "[chat notice gold]",
		"[medal]", "[deal character enchant mark]", "[set disjoint instance type]", "[set epic exchange instance type]", "[able expire by em]", "[refund purchase item]"
	};

	public static PvfLotteryTable Read(PvfContentRecord source)
	{
		if (!Supports(PvfStackableInventoryRules.Read(source).Type))
		{
			throw new InvalidDataException("Not a supported lottery item");
		}
		JsonElement sections = source.Sections;
		int[] array = Row("[int data]");
		if (array.Length == 0 || array.Length % 3 != 0)
		{
			throw new InvalidDataException("Malformed lottery triples");
		}
		PvfContentRewardRecipe.Candidate[] array2 = (from r in array.Chunk(3)
			where r[1] != 0
			select r).Select(delegate(int[] r)
		{
			if (r[0] >= 0 && r[1] >= 0 && r[2] > 0)
			{
				return new PvfContentRewardRecipe.Candidate(r[0], r[1], checked((uint)r[2]));
			}
			throw new InvalidDataException("Invalid lottery candidate");
		}).ToArray();
		if (array2.Length == 0 || ((IEnumerable<PvfContentRewardRecipe.Candidate>)array2).Sum((Func<PvfContentRewardRecipe.Candidate, long>)((PvfContentRewardRecipe.Candidate c) => c.Weight)) > int.MaxValue)
		{
			throw new InvalidDataException("Empty lottery pool");
		}
		int[] array3 = Row("[fix upgrade]");
		if (array3 != null && array3.Length > 0 && array3.Any((int v) => v != 0))
		{
			throw new InvalidDataException("Fixed lottery upgrade is not modelled");
		}
		int[] array4 = Row("[lottery use cost]");
		if (array4.Length > 1 || array4.Any((int v) => v < 0))
		{
			throw new InvalidDataException("Invalid lottery gold cost");
		}
		int[] array5 = Row("[lottery use material]");
		if (array5.Length % 2 != 0 || array5.Chunk(2).Any((int[] r) => r[0] <= 0 || r[1] <= 0) || array5.Chunk(2).Any((int[] r) => r[0] == source.Id))
		{
			throw new InvalidDataException("Invalid lottery material cost");
		}
		PvfContentRewardRecipe.EquipmentContext equipmentContext = null;
		JsonElement value2;
		if (sections.TryGetProperty("[action type]", out var value))
		{
			if (value.GetArrayLength() != 1 || value[0].GetArrayLength() != 4 || value[0][0].GetString() != "[create random option level]")
			{
				throw new InvalidDataException("Unsupported lottery action");
			}
			int[] array6 = Row("[effective random option booster]");
			int num = array6.Length;
			bool flag = ((num == 0 || num == 2) ? true : false);
			bool flag2 = !flag;
			if (!flag2)
			{
				bool flag3 = array6.Length == 2;
				if (flag3)
				{
					int num2 = array6[0];
					bool flag4 = ((num2 < 0 || num2 > 4) ? true : false);
					flag3 = flag4 || array6[1] < 0;
				}
				flag2 = flag3;
			}
			if (flag2)
			{
				throw new InvalidDataException("Invalid effective lottery options");
			}
			equipmentContext = new PvfContentRewardRecipe.EquipmentContext(value[0][1].GetInt32(), value[0][2].GetInt32(), value[0][3].GetInt32(), Array.Empty<int>(), (array6.Length == 2) ? array6[0] : 0, (array6.Length == 2) ? array6[1] : 0);
			if (((object)equipmentContext != null && (equipmentContext.GrowthGroup < 0 || equipmentContext.Rarity < 0 || equipmentContext.GrowthColumn < 0)) ? true : false)
			{
				throw new InvalidDataException("Invalid lottery growth context");
			}
		}
		else if (sections.TryGetProperty("[effective random option booster]", out value2))
		{
			throw new InvalidDataException("Effective lottery options need a growth context");
		}
		int[] array7 = Row("[minimum fame value]");
		if (array7.Length > 1 || array7.Any((int v) => v < 0))
		{
			throw new InvalidDataException("Invalid lottery fame requirement");
		}
		return new PvfLotteryTable(array2, (array4.Length == 1) ? ((uint)array4[0]) : 0u, (from r in array5.Chunk(2)
			select ((uint)r[0], (uint)r[1])).ToArray(), equipmentContext, (array7.Length == 1) ? ((uint)array7[0]) : 0u);
		int[] Row(string tag)
		{
			if (!sections.TryGetProperty(tag, out var value3))
			{
				return Array.Empty<int>();
			}
			if (value3.GetArrayLength() != 1 || value3[0].EnumerateArray().Any((JsonElement v) => v.ValueKind != JsonValueKind.Number))
			{
				throw new InvalidDataException("Ambiguous lottery field " + tag);
			}
			return (from v in value3[0].EnumerateArray()
				select v.GetInt32()).ToArray();
		}
	}

	public PvfContentRewardRecipe.Candidate Pick(int ticket)
	{
		int num = Candidates.Sum((PvfContentRewardRecipe.Candidate c) => c.Weight);
		if (ticket < 0 || ticket >= num)
		{
			throw new ArgumentOutOfRangeException("ticket");
		}
		PvfContentRewardRecipe.Candidate[] candidates = Candidates;
		foreach (PvfContentRewardRecipe.Candidate candidate in candidates)
		{
			if ((ticket -= candidate.Weight) < 0)
			{
				return candidate;
			}
		}
		throw new InvalidOperationException("Unreachable lottery ticket");
	}
}
