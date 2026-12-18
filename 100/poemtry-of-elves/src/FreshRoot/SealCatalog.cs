using System;
using System.Collections.Generic;

namespace FreshRoot;

// DIAG fix-seal-roll: unseal (magic-seal) attribute rolls from the PVF seal
// tables (etc/randomoption/*.etc), following S100
// EquipmentSealCatalog.Plan/Resolve. Replaces the old hardcoded placeholder
// (id=15, w1=w2=10, count=1) which was WRONG for armor: id=15 is a WEAPON
// seal (Force, group 1000/1001); armor group 1002 has no id 15 at all
// (legal armor ids are 70/71/72/73/74/75/77/80/81). The client computes
// stats locally from equipment + PVF + seal, so an illegal id=15 on armor
// corrupted the contribution into a negative value and unequipping showed a
// green (increase) number.
//
// PVF sources (Script.pvf, extracted 2026-12-02):
// - optiongrouping.etc [option group]:
//   1000 (weapon) = 15 908, 16 908, 25 908, 27 908, 41 908, 42 908,
//     240 908, 241 908, 242 908, 243 908, 244 3, 245 3, 246 3, 247 3,
//     64 1, 21 908
//   1001 (weapon/dagger) = same as 1000 but 26 908 instead of 25 908
//   1002 (armor) = 70 1250, 71 1250, 72 1250, 73 1250, 74 1250, 75 1250,
//     77 1250, 80 625, 81 625
// - optiongroupselection.etc [choose option group], rarity=2, seal=1:
//   every armor group name (cl/ha/la/lt/mt coat/pants/shoulder/waist/shoes)
//   -> 1002 1002 1002; weapons (katana/claw/knuckle/...) -> 1000 1000 1000
//   (dagger -> 1001 1001 1001); magic stone -> 1004 (not embedded yet, TODO).
// - randomizedoptionoverall1.etc [option type], rarity=2:
//   level<=30 -> kind weights [7000, 7000, 3000];
//   level>=35 -> kind weights [7000, 7000, 2500].
// - randomizedoptionoverall2.etc [different weight], rarity=2:
//   kind1 [0,25], kind2 [10,30], kind3 [30,55]
//   (rarity=3: kind1 [10,35], kind2 [20,40], kind3 [40,65]).
// - optionquantity.etc [option quantity], rarity=2, seal=1:
//   count range [1,2] at every level; [common] count weights
//   [10000, 600, 0] (count 1/2/3). rarity=3: range [1,3],
//   [unique] weights [10000, 3000, 200].
// - randomizedoptionoverall2.etc [break seal cost], rarity=2, level=100,
//   seal=1 -> 3230 gold. NOTE: the server still charges the flat
//   UnsealFeeGold (150) per the standing instruction; the PVF cost is
//   recorded here only so a future fee change can use the true table.
//
// Roll rules (S100 Resolve): pick count by count-weights; per option pick a
// kind by kind-weights, pick an id from that kind's group by id-weights
// (no duplicate ids on one item), roll w1 and w2 uniformly in the kind's
// [min,max]. Level/rarity default to 100/2 (the magic-seal gear being
// unsealed); the only level-dependent input is the kind-3 weight
// (3000 vs 2500), so the default is safe for other levels too.
public static class SealCatalog
{
	private static readonly (byte Id, int Weight)[] Group1002 = new (byte, int)[]
	{
		(70, 1250), (71, 1250), (72, 1250), (73, 1250), (74, 1250),
		(75, 1250), (77, 1250), (80, 625), (81, 625),
	};

	private static readonly (byte Id, int Weight)[] Group1000 = new (byte, int)[]
	{
		(15, 908), (16, 908), (25, 908), (27, 908), (41, 908), (42, 908),
		(240, 908), (241, 908), (242, 908), (243, 908), (244, 3), (245, 3),
		(246, 3), (247, 3), (64, 1), (21, 908),
	};

	private static readonly (byte Id, int Weight)[] Group1001 = new (byte, int)[]
	{
		(15, 908), (16, 908), (26, 908), (27, 908), (41, 908), (42, 908),
		(240, 908), (241, 908), (242, 908), (243, 908), (244, 3), (245, 3),
		(246, 3), (247, 3), (64, 1), (21, 908),
	};

	// True if the item id is an armor piece (100xxxxxx). Weapon ids start
	// with 101/102/104/106/108/109. Anything else is treated as armor
	// (group 1002) as a safe fallback; magic stone (group 1004) is TODO.
	public static bool IsArmor(long itemId)
	{
		string s = itemId.ToString(System.Globalization.CultureInfo.InvariantCulture);
		return s.StartsWith("100", StringComparison.Ordinal);
	}

	public static bool IsWeapon(long itemId)
	{
		string s = itemId.ToString(System.Globalization.CultureInfo.InvariantCulture);
		return s.StartsWith("101", StringComparison.Ordinal)
			|| s.StartsWith("102", StringComparison.Ordinal)
			|| s.StartsWith("104", StringComparison.Ordinal)
			|| s.StartsWith("106", StringComparison.Ordinal)
			|| s.StartsWith("108", StringComparison.Ordinal)
			|| s.StartsWith("109", StringComparison.Ordinal);
	}

	// Roll seal attributes for one item. level/rarity default to 100/2
	// (Lv.100 magic-seal gear); only the kind-3 weight depends on level.
	public static (byte Count, byte[] Ids, byte[] W1, byte[] W2) Roll(long itemId, Random random)
	{
		return Roll(itemId, 100, 2, random);
	}

	public static (byte Count, byte[] Ids, byte[] W1, byte[] W2) Roll(long itemId, int level, int rarity, Random random)
	{
		(byte Id, int Weight)[] group;
		if (IsArmor(itemId))
		{
			group = Group1002;
		}
		else if (IsWeapon(itemId))
		{
			// Dagger uses group 1001; the server cannot tell a dagger from
			// its id alone, so weapons default to 1000 (katana etc.).
			// TODO: dagger -> 1001 once weapon sub-types are identifiable.
			group = Group1000;
		}
		else
		{
			group = Group1002;
		}

		// Count range + weights. rarity=2: [1,2], weights [10000, 600, 0].
		// rarity=3: [1,3], weights [10000, 3000, 200].
		int minCount, maxCount;
		int[] countWeights;
		if (rarity == 3)
		{
			minCount = 1; maxCount = 3;
			countWeights = new int[] { 10000, 3000, 200 };
		}
		else
		{
			minCount = 1; maxCount = 2;
			countWeights = new int[] { 10000, 600, 0 };
		}
		int count = PickCount(minCount, maxCount, countWeights, random);

		// Kind weights by level (rarity=2): <=30 -> [7000,7000,3000],
		// >=35 -> [7000,7000,2500].
		int[] kindWeights = level <= 30
			? new int[] { 7000, 7000, 3000 }
			: new int[] { 7000, 7000, 2500 };

		// Value ranges by rarity and kind: [min,max] inclusive.
		(int Min, int Max)[] valueRanges = rarity == 3
			? new (int, int)[] { (10, 35), (20, 40), (40, 65) }
			: new (int, int)[] { (0, 25), (10, 30), (30, 55) };

		byte[] ids = new byte[count];
		byte[] w1 = new byte[count];
		byte[] w2 = new byte[count];
		var used = new HashSet<byte>();
		for (int i = 0; i < count; i++)
		{
			int kind = PickIndex(kindWeights, random);
			byte id = PickId(group, used, random);
			used.Add(id);
			(int lo, int hi) = valueRanges[kind];
			ids[i] = id;
			w1[i] = (byte)(lo + random.Next(hi - lo + 1));
			w2[i] = (byte)(lo + random.Next(hi - lo + 1));
		}
		return ((byte)count, ids, w1, w2);
	}

	private static int PickCount(int min, int max, int[] weights, Random random)
	{
		// Weighted pick over counts min..max (weights indexed by count-1).
		int total = 0;
		for (int n = min; n <= max; n++) total += weights[n - 1];
		if (total <= 0) return min;
		int roll = random.Next(total);
		for (int n = min; n <= max; n++)
		{
			if (roll < weights[n - 1]) return n;
			roll -= weights[n - 1];
		}
		return max;
	}

	private static int PickIndex(int[] weights, Random random)
	{
		int total = 0;
		foreach (int w in weights) total += w;
		int roll = random.Next(total);
		for (int i = 0; i < weights.Length; i++)
		{
			if (roll < weights[i]) return i;
			roll -= weights[i];
		}
		return weights.Length - 1;
	}

	private static byte PickId((byte Id, int Weight)[] group, HashSet<byte> used, Random random)
	{
		int total = 0;
		foreach (var (id, w) in group)
		{
			if (!used.Contains(id)) total += w;
		}
		if (total <= 0) return group[0].Id;
		int roll = random.Next(total);
		foreach (var (id, w) in group)
		{
			if (used.Contains(id)) continue;
			if (roll < w) return id;
			roll -= w;
		}
		return group[0].Id;
	}
}
