using System;
using System.Collections.Frozen;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DNF115CN.Game.Protocol;

namespace DNF115CN.Game.SpecialDungeons;

public sealed class AsrahanPrePlan
{
	public sealed record Encounter(int Slot, int Boss, PvfAsrahanPreCatalog.Position Position, PvfAsrahanPreCatalog.Position Linked, int Map, int LinkedMap, int Monster, int Memory, bool Final);

	public sealed record Checkpoint(string RulesHash, int Mode, int FinalBoss, int[] BossOrder, int[] MemoryKeys, int[] OfferedBeasts);

	private readonly int[] offered;

	private readonly Encounter[] encounters;

	public string RulesHash { get; }

	public int Mode { get; }

	public int FinalBoss { get; }

	public int[] BossOrder => encounters.Select((Encounter e) => e.Boss).ToArray();

	public int[] MemoryKeys => encounters.Select((Encounter e) => e.Memory).ToArray();

	public IReadOnlyList<int> OfferedBeasts => Array.AsReadOnly(offered);

	public IReadOnlyList<Encounter> Encounters => Array.AsReadOnly(encounters);

	public FrozenDictionary<PvfAsrahanPreCatalog.Position, int> Maps { get; }

	public AsrahanPrePlan(PvfAsrahanPreCatalog rules, int mode, int finalBoss, int[] order, int[] memories, int[] beasts)
	{
		if (!rules.Modes.Any((PvfAsrahanPreCatalog.Mode m) => m.Id == mode) || !rules.Bosses.ContainsKey(finalBoss) || order.Length != rules.Bosses.Count || !order.ToHashSet().SetEquals(rules.Bosses.Keys) || memories.Length != order.Length || !memories.Order().SequenceEqual(new int[5] { 0, 1, 2, 3, 4 }) || beasts.Length != 3 || beasts.Distinct().Count() != 3 || beasts.Any((int id) => !rules.Beasts.ContainsKey(id)))
		{
			throw Bad("scenario identities");
		}
		RulesHash = rules.Fingerprint;
		Mode = mode;
		FinalBoss = finalBoss;
		offered = beasts.ToArray();
		List<Encounter> list = new List<Encounter>();
		Dictionary<PvfAsrahanPreCatalog.Position, int> dictionary = new Dictionary<PvfAsrahanPreCatalog.Position, int>();
		for (int num = 0; num < order.Length; num++)
		{
			PvfAsrahanPreCatalog.Boss boss = rules.Bosses[order[num]];
			PvfAsrahanPreCatalog.Position position = rules.BossPositions[num];
			bool flag = position == rules.Final;
			if (flag != (boss.Id == finalBoss) || flag != (memories[num] == 0))
			{
				throw Bad("final placement");
			}
			list.Add(new Encounter(num, boss.Id, position, rules.LinkedPositions[num], boss.Map, boss.LinkedMap, boss.Monsters[flag ? 1u : 0u], memories[num], flag));
			dictionary.Add(position, boss.Map);
			dictionary.Add(rules.LinkedPositions[num], boss.LinkedMap);
		}
		PvfAsrahanPreCatalog.Cell[] cells = rules.Cells;
		foreach (PvfAsrahanPreCatalog.Cell cell in cells)
		{
			if (dictionary.TryGetValue(cell.Position, out var value))
			{
				if (!cell.Maps.Contains(value))
				{
					throw Bad("map not authored at cell");
				}
				continue;
			}
			if (cell.Maps.Length == 1)
			{
				dictionary.Add(cell.Position, cell.Maps[0]);
				continue;
			}
			throw Bad("independent room choice");
		}
		if (dictionary.Count != rules.Cells.Length)
		{
			throw Bad("map extent");
		}
		encounters = list.ToArray();
		Maps = dictionary.ToFrozenDictionary();
	}

	public Checkpoint Capture()
	{
		return new Checkpoint(RulesHash, Mode, FinalBoss, BossOrder, MemoryKeys, offered.ToArray());
	}

	public static AsrahanPrePlan Restore(PvfAsrahanPreCatalog rules, Checkpoint stored)
	{
		if (!(stored.RulesHash == rules.Fingerprint))
		{
			throw Bad("source changed");
		}
		return new AsrahanPrePlan(rules, stored.Mode, stored.FinalBoss, stored.BossOrder, stored.MemoryKeys, stored.OfferedBeasts);
	}

	private static InvalidDataException Bad(string detail)
	{
		return new InvalidDataException("Invalid Asrahan Pre plan: " + detail);
	}
}
