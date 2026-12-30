using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DNF115CN.Game.Protocol;

namespace DNF115CN.Game.SpecialDungeons;

public sealed class BakalBuffState
{
	public sealed record Reward(long Generation, string Monster, string[] Names, bool Granted = false);

	public sealed record Active(byte Party, string Name, DateTimeOffset Until);

	public sealed record Cast(byte Party, string Name, DateTimeOffset Until);

	public sealed record Checkpoint(uint RandomState, Dictionary<string, string> Pairs, Reward[] Rewards, Active[] Active, Dictionary<string, int> Charges)
	{
		public Cast[] Cooldowns { get; init; } = Array.Empty<Cast>();

		public Dictionary<byte, DateTimeOffset> SharedCooldowns { get; init; } = new Dictionary<byte, DateTimeOffset>();

		public long CastSerial { get; init; }

		public string? LastUsed { get; init; }

		public byte LastParty { get; init; }
	}

	private readonly PvfBakalMonsterCatalog rules;

	private readonly bool hard;

	private uint random;

	private readonly Dictionary<string, string> pairs = new Dictionary<string, string>(StringComparer.Ordinal);

	private readonly Dictionary<long, Reward> rewards = new Dictionary<long, Reward>();

	private readonly Dictionary<(byte, string), Active> active = new Dictionary<(byte, string), Active>();

	private readonly Dictionary<string, int> charges = new Dictionary<string, int>(StringComparer.Ordinal);

	private readonly Dictionary<(byte, string), Cast> cooldowns = new Dictionary<(byte, string), Cast>();

	private readonly Dictionary<byte, DateTimeOffset> sharedCooldowns = new Dictionary<byte, DateTimeOffset>();

	public long CastSerial { get; private set; }

	public string? LastUsed { get; private set; }

	public byte LastParty { get; private set; }

	public IReadOnlyDictionary<string, int> Charges => charges.ToDictionary();

	public Active[] Effects => active.Values.OrderBy((Active a) => a.Party).ThenBy<Active, string>((Active a) => a.Name, StringComparer.Ordinal).ToArray();

	public BakalBuffState(PvfBakalMonsterCatalog rules, bool hard, uint seed)
	{
		this.rules = rules;
		this.hard = hard;
		random = ((seed == 0) ? 1u : seed);
		foreach (PvfBakalMonsterCatalog.Monster item in rules.Monsters.Values.Where((PvfBakalMonsterCatalog.Monster m) => m.Partner != "none").OrderBy<PvfBakalMonsterCatalog.Monster, string>((PvfBakalMonsterCatalog.Monster m) => m.Name, StringComparer.Ordinal))
		{
			if (!pairs.ContainsKey(item.Name))
			{
				PvfBakalMonsterCatalog.Monster monster = rules.Monsters[item.Partner];
				(int, PvfBakalMonsterCatalog.Choice[], PvfBakalMonsterCatalog.Choice[]) tuple = Pool(item);
				(int, PvfBakalMonsterCatalog.Choice[], PvfBakalMonsterCatalog.Choice[]) tuple2 = Pool(monster);
				if (tuple.Item1 != 1 || tuple2.Item1 != 1 || tuple.Item2.Length != 2 || !tuple.Item2.SequenceEqual(tuple2.Item2))
				{
					throw new InvalidDataException("Unauthored Bakal exclusive buff pair");
				}
				string selected = Pick(tuple.Item2);
				pairs.Add(item.Name, selected);
				pairs.Add(monster.Name, tuple.Item2.Single((PvfBakalMonsterCatalog.Choice c) => c.Name != selected).Name);
			}
		}
	}

	public Checkpoint Capture()
	{
		return new Checkpoint(random, pairs.ToDictionary(), (from r in rewards.Values
			orderby r.Generation
			select r with
			{
				Names = r.Names.ToArray()
			}).ToArray(), Effects, charges.ToDictionary())
		{
			Cooldowns = cooldowns.Values.OrderBy((Cast c) => c.Party).ThenBy<Cast, string>((Cast c) => c.Name, StringComparer.Ordinal).ToArray(),
			SharedCooldowns = sharedCooldowns.ToDictionary(),
			CastSerial = CastSerial,
			LastUsed = LastUsed,
			LastParty = LastParty
		};
	}

	public static BakalBuffState Restore(PvfBakalMonsterCatalog rules, bool hard, Checkpoint saved, long serial, IReadOnlySet<byte> parties, DateTimeOffset now)
	{
		BakalBuffState result = new BakalBuffState(rules, hard, saved.RandomState);
		if (saved.RandomState == 0 || !saved.Pairs.Keys.ToHashSet().SetEquals(result.pairs.Keys) || saved.Pairs.Any<KeyValuePair<string, string>>((KeyValuePair<string, string> p) => !result.Pool(rules.Monsters[p.Key]).Choices.Any((PvfBakalMonsterCatalog.Choice c) => c.Name == p.Value) || saved.Pairs[rules.Monsters[p.Key].Partner] == p.Value) || saved.Rewards.Select((Reward r) => r.Generation).Distinct().Count() != saved.Rewards.Length || saved.Active.Select((Active a) => (Party: a.Party, Name: a.Name)).Distinct().Count() != saved.Active.Length || saved.Active.Any((Active a) => !parties.Contains(a.Party) || (!rules.Buffs.TryGetValue(a.Name, out PvfBakalMonsterCatalog.Buff value3) && !rules.RaidBuffs.TryGetValue(a.Name, out value3)) || value3.Duration <= 0 || a.Until.ToUnixTimeSeconds() <= 0 || a.Until.ToUnixTimeSeconds() > int.MaxValue || a.Until > now.AddSeconds(value3.Duration)) || saved.Charges.Any<KeyValuePair<string, int>>(delegate(KeyValuePair<string, int> c)
		{
			bool flag = !rules.RaidBuffs.ContainsKey(c.Key);
			if (!flag)
			{
				int value3 = c.Value;
				bool flag2 = ((value3 < 0 || value3 > 255) ? true : false);
				flag = flag2;
			}
			return flag;
		}))
		{
			throw new InvalidDataException("Invalid Bakal buff checkpoint");
		}
		if (saved.CastSerial < 0 || saved.CastSerial == 0 != (saved.LastUsed == null && saved.LastParty == 0) || (saved.CastSerial > 0 && (!parties.Contains(saved.LastParty) || saved.LastUsed == null || !rules.RaidBuffs.ContainsKey(saved.LastUsed))) || saved.Cooldowns.Select((Cast c) => (Party: c.Party, Name: c.Name)).Distinct().Count() != saved.Cooldowns.Length || saved.Cooldowns.Any((Cast c) => !parties.Contains(c.Party) || !rules.RaidBuffs.TryGetValue(c.Name, out PvfBakalMonsterCatalog.Buff value3) || c.Until.ToUnixTimeSeconds() <= 0 || c.Until > now.AddSeconds(value3.Cooldown)) || saved.SharedCooldowns.Any((KeyValuePair<byte, DateTimeOffset> c) => !parties.Contains(c.Key) || c.Value.ToUnixTimeSeconds() <= 0 || c.Value > now.AddMilliseconds(rules.RaidBuffCooldown)))
		{
			throw new InvalidDataException("Invalid Bakal skill cooldown checkpoint");
		}
		result.random = saved.RandomState;
		result.pairs.Clear();
		foreach (KeyValuePair<string, string> pair in saved.Pairs)
		{
			result.pairs.Add(pair.Key, pair.Value);
		}
		Reward[] array = saved.Rewards;
		foreach (Reward reward in array)
		{
			if (reward.Generation <= 0 || reward.Generation > serial || !rules.Monsters.TryGetValue(reward.Monster, out PvfBakalMonsterCatalog.Monster value))
			{
				throw new InvalidDataException("Invalid Bakal encounter reward owner");
			}
			(int Count, PvfBakalMonsterCatalog.Choice[] Choices, PvfBakalMonsterCatalog.Choice[] Additional) pool = result.Pool(value);
			if (reward.Names.Length != pool.Count + ((pool.Additional.Length != 0) ? 1 : 0) || reward.Names.Take(pool.Count).Distinct().Count() != pool.Count || reward.Names.Take(pool.Count).Any((string n) => !pool.Choices.Any((PvfBakalMonsterCatalog.Choice c) => c.Name == n)) || (pool.Additional.Length != 0 && !pool.Additional.Any((PvfBakalMonsterCatalog.Choice c) => c.Name == reward.Names[^1])) || (result.pairs.TryGetValue(value.Name, out string value2) && reward.Names[0] != value2))
			{
				throw new InvalidDataException("Bakal reward is outside its authored pool");
			}
			result.rewards.Add(reward.Generation, reward with
			{
				Names = reward.Names.ToArray()
			});
		}
		Active[] array2 = saved.Active;
		foreach (Active active in array2)
		{
			result.active.Add((active.Party, active.Name), active);
		}
		foreach (KeyValuePair<string, int> charge in saved.Charges)
		{
			result.charges.Add(charge.Key, charge.Value);
		}
		Cast[] array3 = saved.Cooldowns;
		foreach (Cast cast in array3)
		{
			result.cooldowns.Add((cast.Party, cast.Name), cast);
		}
		foreach (KeyValuePair<byte, DateTimeOffset> sharedCooldown in saved.SharedCooldowns)
		{
			result.sharedCooldowns.Add(sharedCooldown.Key, sharedCooldown.Value);
		}
		result.CastSerial = saved.CastSerial;
		result.LastUsed = saved.LastUsed;
		result.LastParty = saved.LastParty;
		return result;
	}

	private (int Count, PvfBakalMonsterCatalog.Choice[] Choices, PvfBakalMonsterCatalog.Choice[] Additional) Pool(PvfBakalMonsterCatalog.Monster monster)
	{
		int num = (hard ? (monster.HardCount ?? throw new InvalidDataException("Missing hard Bakal buff count")) : monster.Count);
		PvfBakalMonsterCatalog.Choice[] array = (hard ? (monster.HardChoices ?? Array.Empty<PvfBakalMonsterCatalog.Choice>()) : monster.Choices);
		PvfBakalMonsterCatalog.Choice[] array2 = (hard ? (monster.HardAdditional ?? Array.Empty<PvfBakalMonsterCatalog.Choice>()) : monster.Additional);
		if (num > array.Length || num > 3 || num + ((array2.Length != 0) ? 1 : 0) > 3 || array.Select((PvfBakalMonsterCatalog.Choice c) => c.Name).Distinct().Count() != array.Length)
		{
			throw new InvalidDataException("Invalid Bakal buff pool size");
		}
		return (Count: num, Choices: array, Additional: array2);
	}

	private int Choose(int count)
	{
		if (count <= 0)
		{
			throw new InvalidDataException("Empty Bakal weighted pool");
		}
		random ^= random << 13;
		random ^= random >> 17;
		random ^= random << 5;
		return (int)(random % (uint)count);
	}

	private string Pick(IReadOnlyList<PvfBakalMonsterCatalog.Choice> pool)
	{
		int num = Choose(pool.Sum((PvfBakalMonsterCatalog.Choice c) => c.Weight));
		foreach (PvfBakalMonsterCatalog.Choice item in pool)
		{
			if (num < item.Weight)
			{
				return item.Name;
			}
			num -= item.Weight;
		}
		throw new InvalidDataException("Invalid Bakal weighted draw");
	}

	public void Observe(long generation, string monsterName)
	{
		if (rewards.TryGetValue(generation, out Reward value))
		{
			if (value.Monster != monsterName)
			{
				throw new InvalidDataException("Bakal reward generation changed");
			}
			return;
		}
		PvfBakalMonsterCatalog.Monster monster = rules.Monsters[monsterName];
		(int, PvfBakalMonsterCatalog.Choice[], PvfBakalMonsterCatalog.Choice[]) tuple = Pool(monster);
		List<string> list = new List<string>();
		if (pairs.TryGetValue(monsterName, out string value2))
		{
			list.Add(value2);
		}
		else
		{
			List<PvfBakalMonsterCatalog.Choice> list2 = tuple.Item2.ToList();
			for (int i = 0; i < tuple.Item1; i++)
			{
				string name = Pick(list2);
				list.Add(name);
				list2.RemoveAll((PvfBakalMonsterCatalog.Choice c) => c.Name == name);
			}
		}
		if (tuple.Item3.Length != 0)
		{
			list.Add(Pick(tuple.Item3));
		}
		rewards.Add(generation, new Reward(generation, monsterName, list.ToArray()));
	}

	public string[] RewardNames(long generation)
	{
		if (!rewards.TryGetValue(generation, out Reward value))
		{
			throw new InvalidDataException("Unfrozen Bakal reward");
		}
		return value.Names.ToArray();
	}

	public string[] Grant(long generation, byte party, DateTimeOffset now)
	{
		Reward reward = rewards[generation];
		if (reward.Granted)
		{
			return Array.Empty<string>();
		}
		rewards[generation] = reward with
		{
			Granted = true
		};
		List<string> list = new List<string>();
		string[] names = reward.Names;
		foreach (string text in names)
		{
			if (rules.RaidBuffs.ContainsKey(text))
			{
				AddCharge(text, 1);
			}
			else if (rules.Buffs[text].Duration > 0)
			{
				active[(party, text)] = new Active(party, text, now.AddSeconds(rules.Buffs[text].Duration));
			}
			else if (text == "AddRandomRaidBuff")
			{
				string[] array = rules.RaidBuffs.Keys.Order<string>(StringComparer.Ordinal).ToArray();
				for (int j = 0; j < rules.Buffs[text].ServerValue; j++)
				{
					AddCharge(array[Choose(array.Length)], 1);
				}
			}
			else
			{
				list.Add(text);
			}
		}
		return list.ToArray();
	}

	public void AddCharge(string name, int count)
	{
		int num = checked(charges.GetValueOrDefault(name) + count);
		if (!rules.RaidBuffs.ContainsKey(name) || count < 0 || num > 255)
		{
			throw new InvalidDataException("Invalid Bakal raid buff charge");
		}
		charges[name] = num;
	}

	public void Advance(DateTimeOffset now)
	{
		(byte, string)[] array = (from p in active
			where p.Value.Until <= now
			select p.Key).ToArray();
		foreach ((byte, string) key in array)
		{
			active.Remove(key);
		}
		array = (from p in cooldowns
			where p.Value.Until <= now
			select p.Key).ToArray();
		foreach ((byte, string) key2 in array)
		{
			cooldowns.Remove(key2);
		}
		byte[] array2 = (from p in sharedCooldowns
			where p.Value <= now
			select p.Key).ToArray();
		foreach (byte key3 in array2)
		{
			sharedCooldowns.Remove(key3);
		}
	}

	public bool Use(string name, byte party, DateTimeOffset now)
	{
		bool flag = ((party < 1 || party > 3) ? true : false);
		if (flag || !rules.RaidBuffs.TryGetValue(name, out PvfBakalMonsterCatalog.Buff value) || charges.GetValueOrDefault(name) <= 0 || sharedCooldowns.GetValueOrDefault(party) > now || (cooldowns.TryGetValue((party, name), out Cast value2) && value2.Until > now))
		{
			return false;
		}
		charges[name]--;
		sharedCooldowns[party] = now.AddMilliseconds(rules.RaidBuffCooldown);
		cooldowns[(party, name)] = new Cast(party, name, now.AddSeconds(value.Cooldown));
		if (value.Duration > 0)
		{
			active[(party, name)] = new Active(party, name, now.AddSeconds(value.Duration));
		}
		checked
		{
			CastSerial++;
			LastUsed = name;
			LastParty = party;
			return true;
		}
	}
}
