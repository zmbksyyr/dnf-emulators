using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

public sealed class PvfPaidUpgrade
{
	public sealed record Quote(uint Material, uint Count, uint Gold, PvfPortableAmplification.Step Outcome, uint AlternativeMaterial = 0u, byte FailureIncrement = 0);

	private sealed record Table(JsonElement[][] Rows, float[] Type, uint[] Cost, uint[] HighCost, float[] Rarity, float[] HighRarity, Dictionary<int, float[]> LevelWeights, Dictionary<(int Level, bool Weapon), uint[]> SafeRows, int SafeMinimumLevel, HashSet<int> SafeRarities, uint SafeAlternative, uint BonusItem, int BonusMinimumLevel, int BonusLevelOffset, Dictionary<int, float> BonusRarity);

	private readonly Table[] tables;

	private static readonly string[] Types = new string[13]
	{
		"[weapon]", "", "[coat]", "[pants]", "[shoulder]", "[waist]", "[shoes]", "[amulet]", "[wrist]", "[ring]",
		"[support]", "[magic stone]", "[earring]"
	};

	public PvfPaidUpgrade(JsonElement reinforcement, JsonElement amplification)
	{
		tables = new Table[2]
		{
			Read(reinforcement, "etc/upgrade.etc", "normal"),
			Read(amplification, "etc/amplifyupgrade.etc", "amplify")
		};
	}

	public bool IsMaterial(byte mode, uint item, bool safe = false)
	{
		if (mode < tables.Length && item != 0)
		{
			if (!safe)
			{
				return tables[mode].Rows.Any((JsonElement[] r) => r[14].GetUInt32() == item);
			}
			if (item != tables[mode].SafeAlternative)
			{
				return tables[mode].SafeRows.Values.Any((uint[] r) => r[5] == item);
			}
			return true;
		}
		return false;
	}

	private static Table Read(JsonElement source, string path, string kind)
	{
		JsonElement[] tokens = source.GetProperty("scripts").GetProperty(path).GetProperty("tokens")
			.EnumerateArray()
			.ToArray();
		int num = Array.FindIndex(tokens, (JsonElement t) => t[0].GetInt32() == 3 && t[1].GetString() == "[table type]");
		int num2 = Array.FindIndex(tokens, (JsonElement t) => t[0].GetInt32() == 3 && t[1].GetString() == "[/table]");
		if (num < 0 || num2 <= num + 2 || tokens[num + 1][1].GetString() != kind || (num2 - num - 2) % 24 != 0)
		{
			throw new InvalidDataException("Unsupported current paid-upgrade table");
		}
		JsonElement[][] rows = (from r in tokens[(num + 2)..num2].Chunk(24)
			select r.Select((JsonElement v) => v[1].Clone()).ToArray()).ToArray();
		JsonElement[] array = Section("[cost weight by upgrade level]");
		if (array.Length % 5 != 0)
		{
			throw new InvalidDataException("Invalid upgrade level cost weights");
		}
		Dictionary<int, float[]> dictionary = array.Chunk(5).ToDictionary((JsonElement[] r) => r[0].GetInt32(), (JsonElement[] r) => (from x in r.Skip(1)
			select x.GetSingle()).ToArray());
		uint[] array2 = Integers("[safe upgrade]");
		if (array2.Length == 0 || array2.Length % 8 != 0)
		{
			throw new InvalidDataException("Invalid safe-upgrade rows");
		}
		Dictionary<(int, bool), uint[]> dictionary2 = array2.Chunk(8).ToDictionary((uint[] r) => (checked((int)r[0]), r[1] == 1));
		if (dictionary2.Values.Any(delegate(uint[] r)
		{
			bool flag = r[1] > 1 || r[2] > 100000 || r[3] > 100000;
			if (!flag)
			{
				uint num4 = r[4];
				bool flag2 = ((num4 > 255 || num4 == 0) ? true : false);
				flag = flag2;
			}
			return flag || r[5] == 0 || r[6] == 0;
		}))
		{
			throw new InvalidDataException("Invalid safe-upgrade rule");
		}
		int num3 = Array.FindIndex(tokens, (JsonElement t) => t[0].GetInt32() == 3 && t[1].GetString() == "[safe upgrade item condition]");
		if (num3 < 0 || tokens[num3 + 1][1].GetString() != "[level]")
		{
			throw new InvalidDataException("Missing safe-upgrade equipment condition");
		}
		string[] rarityNames = new string[9] { "common", "uncommon", "rare", "unique", "epic", "chronicle", "legendary", "mythology", "primeval" };
		HashSet<int> hashSet = (from x in Section("[usable rarity]")
			select Array.IndexOf<string>(rarityNames, x.GetString())).ToHashSet();
		if (hashSet.Count == 0 || hashSet.Contains(-1))
		{
			throw new InvalidDataException("Invalid safe-upgrade rarities");
		}
		JsonElement[] array3 = Section("[upgrade failed bonus weight by rarity]");
		if (array3.Length % 2 != 0)
		{
			throw new InvalidDataException("Invalid destruction bonus weights");
		}
		Dictionary<int, float> dictionary3 = array3.Chunk(2).ToDictionary((JsonElement[] r) => Array.IndexOf<string>(rarityNames, r[0].GetString()), (JsonElement[] r) => r[1].GetSingle());
		if (dictionary3.ContainsKey(-1) || dictionary3.Values.Any((float x) => !float.IsFinite(x) || x < 0f))
		{
			throw new InvalidDataException("Invalid destruction bonus rarity");
		}
		Table table = new Table(rows, Floats("[type]"), Integers("[cost]"), Integers("[cost 100lv]"), Floats("[cost weights by rarity]"), Floats("[cost weights by rarity 100lv]"), dictionary, dictionary2, tokens[num3 + 2][1].GetInt32(), hashSet, Integers("[safe upgrade replace item]").Single(), Integers("[disjoint bonus item]").Single(), Section("[equip level const]").Single().GetInt32(), Section("[upgrade const for bonus item count]").Single().GetInt32(), dictionary3);
		if (table.Type.Length != 13 || table.Cost.Length < 96 || table.HighCost.Length != 20 || table.Rarity.Length != 9 || table.HighRarity.Length != 9 || table.Type.Concat(table.Rarity).Concat(table.HighRarity).Concat(dictionary.Values.SelectMany((float[] x) => x))
			.Any((float x) => !float.IsFinite(x) || x < 0f))
		{
			throw new InvalidDataException("Incomplete paid-upgrade price table");
		}
		return table;
		float[] Floats(string tag)
		{
			return (from x in Section(tag)
				select x.GetSingle()).ToArray();
		}
		uint[] Integers(string tag)
		{
			return (from x in Section(tag)
				select x.GetUInt32()).ToArray();
		}
		JsonElement[] Section(string tag)
		{
			(JsonElement, int)[] array4 = (from x in tokens.Select((JsonElement t, int i) => (t: t, i: i))
				where x.t[0].GetInt32() == 3 && x.t[1].GetString() == tag
				select x).ToArray();
			if (array4.Length > 1)
			{
				throw new InvalidDataException("Ambiguous paid-upgrade field " + tag);
			}
			if (array4.Length != 0)
			{
				return (from t in tokens.Skip(array4[0].Item2 + 1).TakeWhile((JsonElement t) => t[0].GetInt32() != 3)
					select t[1].Clone()).ToArray();
			}
			return Array.Empty<JsonElement>();
		}
	}

	public Quote Require(byte mode, byte level, PvfContentRecord target, bool protectedDestruction = false, bool safe = false, byte failures = 0)
	{
		PvfEquipmentRules.Rule rule = PvfEquipmentRules.Read(target) ?? throw new InvalidDataException("Invalid upgrade target definition");
		JsonElement value = PvfUpgradeTicket.Values(target, "[rarity]").Single();
		int @int = value.GetInt32();
		int num = Array.IndexOf(Types, rule.Type);
		bool flag = mode > 1 || level >= 31 || num < 0 || rule.Type.Length == 0;
		if (!flag)
		{
			bool flag2 = ((@int < 0 || @int > 8) ? true : false);
			flag = flag2;
		}
		bool flag3 = flag;
		int minimumLevel;
		if (!flag3)
		{
			minimumLevel = rule.MinimumLevel;
			bool flag2 = ((minimumLevel < 0 || minimumLevel > 115) ? true : false);
			flag3 = flag2;
		}
		if (flag3 || (mode == 1 && @int < 2))
		{
			throw new InvalidDataException("Unsupported paid-upgrade target");
		}
		string[] array = new string[3] { "[impossible upgrade]", "[impossible reinforce]", "[impossible amplification]" };
		foreach (string text in array)
		{
			if (target.Sections.TryGetProperty(text, out value) && (mode == 1 || text != "[impossible amplification]"))
			{
				throw new InvalidDataException("Target forbids upgrading");
			}
		}
		if (PvfUpgradeTicket.Values(target, "[impossible contents]").Any((JsonElement v) => v.GetString() == ((mode == 0) ? "upgrade" : "amplify upgrade") || (mode == 0 && v.GetString() == "reinforce")))
		{
			throw new InvalidDataException("Target forbids this upgrade method");
		}
		Table table = tables[mode];
		JsonElement[] array2 = table.Rows[level];
		bool flag4 = num == 0;
		if (safe)
		{
			if (rule.MinimumLevel < table.SafeMinimumLevel || !table.SafeRarities.Contains(@int) || !table.SafeRows.TryGetValue((level, flag4), out uint[] value2))
			{
				throw new InvalidDataException("Target is outside current safe-upgrade table");
			}
			long num2 = Math.Max(0L, value2[2] - (long)value2[3] * (long)failures);
			return checked(new Quote(value2[5], value2[6], value2[7], new PvfPortableAmplification.Step((int)num2, 1, 0), table.SafeAlternative, (byte)value2[4]));
		}
		int num3 = ((flag4 || mode == 1) ? 8 : 9);
		int num4 = ((flag4 || mode == 1) ? 10 : 12);
		PvfPortableAmplification.Step step = new PvfPortableAmplification.Step(array2[num3].GetInt32(), array2[num4].GetInt32(), array2[num4 + 1].GetInt32());
		minimumLevel = step.FailureWeight;
		flag3 = ((minimumLevel < 0 || minimumLevel > 100000) ? true : false);
		flag = flag3;
		if (!flag)
		{
			int penalty = step.Penalty;
			bool flag2 = ((penalty < 1 || penalty > 3) ? true : false);
			flag = flag2;
		}
		if (flag || step.Decrease < 0 || (step.Penalty == 3 && !protectedDestruction))
		{
			throw new InvalidDataException("Destruction compensation is not yet available");
		}
		bool flag5 = rule.MinimumLevel >= 96;
		uint num5 = Round((float)(flag5 ? table.HighCost[rule.MinimumLevel - 96] : table.Cost[rule.MinimumLevel]) * table.Type[num]);
		num5 = Round((float)num5 * (flag5 ? table.HighRarity : table.Rarity)[@int]);
		float[] valueOrDefault = table.LevelWeights.GetValueOrDefault(Math.Min(level, (byte)18));
		num5 = Round((float)num5 * ((valueOrDefault == null) ? 1f : valueOrDefault[(!flag4) ? 1u : 0u]));
		return new Quote(array2[14].GetUInt32(), array2[15].GetUInt32(), num5, step, 0u, 0);
	}

	private static uint Round(float value)
	{
		if (!float.IsFinite(value) || !(value >= 0f) || !(value < 4.2949673E+09f))
		{
			throw new InvalidDataException("Paid-upgrade price overflow");
		}
		return checked((uint)(value + 0.5f));
	}

	public (uint Item, uint Count) DestructionBonus(byte mode, byte level, PvfContentRecord target)
	{
		if (mode > 1)
		{
			throw new InvalidDataException("Invalid destruction mode");
		}
		Table table = tables[mode];
		PvfEquipmentRules.Rule? obj = PvfEquipmentRules.Read(target) ?? throw new InvalidDataException("Missing equipment definition");
		int @int = PvfUpgradeTicket.Values(target, "[rarity]").Single().GetInt32();
		int num = level - table.BonusLevelOffset;
		float num2 = ((obj.MinimumLevel >= table.BonusMinimumLevel && num > 0) ? ((float)(num * num) * table.BonusRarity.GetValueOrDefault(@int)) : 0f);
		bool flag = !float.IsFinite(num2) || num2 < 0f || num2 >= 4.2949673E+09f;
		if (!flag)
		{
			uint bonusItem = table.BonusItem;
			bool flag2 = ((bonusItem > int.MaxValue || bonusItem == 0) ? true : false);
			flag = flag2;
		}
		if (flag)
		{
			throw new InvalidDataException("Invalid destruction bonus");
		}
		return (Item: table.BonusItem, Count: checked((uint)num2));
	}
}
