using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using DNF115CN.Persistence;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

public sealed class PvfContentRewardPools(Func<uint, PvfContentRecord?> stackable, Func<string, IReadOnlyList<PvfToken>> read)
{
	public const string Path = "etc/dungeondroptablebygroup.etc";

	private readonly Dictionary<(int Group, bool Equipment), PvfBoosterTable.Group> pools = new Dictionary<(int, bool), PvfBoosterTable.Group>();

	private IReadOnlyList<PvfToken>[]? tables;

	public PvfContentRewardRecipe.Selection[] Expand(PvfContentRewardRecipe.Selection selected, Random random)
	{
		PvfBoosterTable.Group pool = Pool(selected);
		if ((object)pool == null)
		{
			return new PvfContentRewardRecipe.Selection[1] { selected };
		}
		uint count = selected.Count;
		if ((count > 1024 || count == 0) ? true : false)
		{
			throw new InvalidDataException("Excessive virtual reward quantity");
		}
		return Enumerable.Range(0, checked((int)selected.Count)).Select((Func<int, PvfContentRewardRecipe.Selection>)delegate
		{
			PvfBoosterTable.Candidate candidate = PvfBoosterTable.Pick(pool, random.Next(pool.Candidates.Sum((PvfBoosterTable.Candidate c) => c.Weight)));
			return new PvfContentRewardRecipe.Selection(candidate.Item, candidate.Quantity, selected.Equipment);
		}).ToArray();
	}

	public PvfContentRewardRecipe.Selection[] Candidates(PvfContentRewardRecipe.Selection selected)
	{
		return Pool(selected)?.Candidates.Select((PvfBoosterTable.Candidate c) => new PvfContentRewardRecipe.Selection(c.Item, c.Quantity, selected.Equipment)).ToArray() ?? new PvfContentRewardRecipe.Selection[1] { selected };
	}

	public (PvfContentRewardRecipe.Selection Item, decimal Chance, uint Rolls)[] Preview(PvfContentRewardRecipe.Selection selected)
	{
		PvfBoosterTable.Group obj = Pool(selected);
		if ((object)obj == null)
		{
			return new(PvfContentRewardRecipe.Selection, decimal, uint)[1] { (selected, 1m, 1u) };
		}
		decimal total = ((IEnumerable<PvfBoosterTable.Candidate>)obj.Candidates).Sum((Func<PvfBoosterTable.Candidate, decimal>)((PvfBoosterTable.Candidate c) => c.Weight));
		return obj.Candidates.Select((PvfBoosterTable.Candidate c) => (new PvfContentRewardRecipe.Selection(c.Item, c.Quantity, selected.Equipment), (decimal)c.Weight / total, Count: selected.Count)).ToArray();
	}

	public PvfContentRewardRecipe.Selection[] ExpandConfigured(PvfContentRewardRecipe.Selection selected, Random random, DungeonDropProfile profile, bool cards, Func<uint, int> rarity)
	{
		PvfBoosterTable.Group obj = Pool(selected);
		if ((object)obj == null)
		{
			return new PvfContentRewardRecipe.Selection[1] { selected };
		}
		uint count = selected.Count;
		if ((count > 1024 || count == 0) ? true : false)
		{
			throw new InvalidDataException("Excessive virtual reward quantity");
		}
		DropPercentages dropPercentages = (cards ? profile.Cards : profile.Ground);
		Dictionary<int, decimal> items = (cards ? profile.CardEquipmentItems : profile.GroundEquipmentItems);
		if (obj.Candidates.All((PvfBoosterTable.Candidate c) => rarity(c.Item) < 0))
		{
			return Expand(selected, random);
		}
		List<PvfContentRewardRecipe.Selection> list = new List<PvfContentRewardRecipe.Selection>();
		for (uint num = 0u; num < selected.Count; num++)
		{
			uint chosen = Cn115GmDropRules.Choose(obj.Candidates.Select((PvfBoosterTable.Candidate c) => new long[2] { c.Item, c.Weight }).ToArray(), rarity, dropPercentages.Quality, items, random);
			if (chosen != 0)
			{
				PvfBoosterTable.Candidate[] array = obj.Candidates.Where((PvfBoosterTable.Candidate c) => c.Item == chosen).ToArray();
				PvfBoosterTable.Candidate candidate = PvfBoosterTable.Pick(new PvfBoosterTable.Group(1, array), random.Next(array.Sum((PvfBoosterTable.Candidate c) => c.Weight)));
				list.Add(new PvfContentRewardRecipe.Selection(candidate.Item, candidate.Quantity, selected.Equipment));
			}
		}
		return list.ToArray();
	}

	private PvfBoosterTable.Group? Pool(PvfContentRewardRecipe.Selection selected)
	{
		PvfContentRecord pvfContentRecord = stackable(selected.Item);
		if ((object)pvfContentRecord == null || PvfStackableInventoryRules.Read(pvfContentRecord).Type != "[virtual]")
		{
			return null;
		}
		PvfToken[] tokens = (from t in pvfContentRecord.Tokens.EnumerateArray()
			select new PvfToken(t[0].GetByte(), (t[0].GetByte() == 0) ? t[1].GetInt32() : 0, (t[1].ValueKind == JsonValueKind.String) ? t[1].GetString() : null)).ToArray();
		int group = PvfSpecialFields.Integer(tokens, "smart drop group id");
		bool equipment = (object)selected.Equipment != null;
		if (!pools.TryGetValue((group, equipment), out PvfBoosterTable.Group value))
		{
			if (tables == null)
			{
				tables = PvfSpecialFields.Blocks(read("etc/dungeondroptablebygroup.etc"), "table").ToArray();
			}
			PvfSection[] array = (from s in PvfTokens.Sections(tables.Where((IReadOnlyList<PvfToken> t) => PvfSpecialFields.Integer(t, "group") == @group).SingleOrDefault((IReadOnlyList<PvfToken> t) => !equipment || PvfTokens.Sections(t, quotedLabels: false).Any((PvfSection s) => s.Name == "smart drop item")) ?? throw new InvalidDataException("Missing virtual reward pool: " + @group), quotedLabels: false)
				where s.Name == "smart drop item" || (!equipment && s.Name == "drop item")
				select s).ToArray();
			List<PvfBoosterTable.Candidate> list = new List<PvfBoosterTable.Candidate>();
			PvfSection[] array2 = array;
			foreach (PvfSection pvfSection in array2)
			{
				if (pvfSection.Values.Count % 2 != 0 || pvfSection.Values.Any((PvfToken t) => !t.IsInteger))
				{
					throw new InvalidDataException("Unweighted virtual reward pool: " + group);
				}
				foreach (int[] item in pvfSection.Integers.Chunk(2))
				{
					if (item[0] <= 0 || item[1] < 0)
					{
						throw new InvalidDataException("Invalid virtual reward candidate");
					}
					if (item[1] > 0)
					{
						list.Add(new PvfBoosterTable.Candidate(checked((uint)item[0]), item[1], 1u));
					}
				}
			}
			if (list.Count == 0 || ((IEnumerable<PvfBoosterTable.Candidate>)list).Sum((Func<PvfBoosterTable.Candidate, long>)((PvfBoosterTable.Candidate c) => c.Weight)) > int.MaxValue)
			{
				throw new InvalidDataException("Empty or excessive virtual reward pool: " + group);
			}
			value = (pools[(group, equipment)] = new PvfBoosterTable.Group(1, list.ToArray()));
		}
		return value;
	}
}
