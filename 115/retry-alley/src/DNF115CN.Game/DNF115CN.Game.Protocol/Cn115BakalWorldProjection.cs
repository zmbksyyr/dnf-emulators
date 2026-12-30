using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DNF115CN.Game.SpecialDungeons;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

public static class Cn115BakalWorldProjection
{
	private static readonly IReadOnlyDictionary<string, int> kinds = new Dictionary<string, int>(StringComparer.Ordinal)
	{
		["bakal"] = 1,
		["sparazzi"] = 2,
		["skasa"] = 3,
		["hisma"] = 4,
		["basilisk"] = 5,
		["blona"] = 6,
		["gerda"] = 7,
		["nympha"] = 8,
		["swan"] = 9,
		["steich"] = 10,
		["eclair"] = 11,
		["brute"] = 12,
		["steel dragon"] = 13,
		["zamir"] = 14,
		["routund"] = 15,
		["normal monsters"] = 16
	};

	public static byte[] Parties(ModernRaidRun run)
	{
		if (run.RaidId != 8)
		{
			throw new InvalidDataException("Bakal party dialect belongs only to the current Bakal raid");
		}
		HashSet<byte> occupied = run.ActiveMembers.Select((ModernRaidRun.Member m) => m.Party).ToHashSet();
		return BakalWorldCn115.EncodeParties((from p in run.Parties
			where p.Location.HasValue && occupied.Contains(p.Party)
			select new BakalWorldCn115.Party(p.Party, p.Location.Value, run.RemainingCoins(p.Party) ?? throw new InvalidDataException("Missing authored Bakal coin limit"), run.BakalBuffs?.Effects.Where((BakalBuffState.Active b) => b.Party == p.Party && b.Until > run.RuntimePhase.Now).Select((BakalBuffState.Active b) => new BakalWorldCn115.Buff(Cn115BakalBuffProjection.Type(b.Name), checked((int)b.Until.ToUnixTimeSeconds()))).ToArray() ?? Array.Empty<BakalWorldCn115.Buff>())).ToArray());
	}

	public static IReadOnlyDictionary<int, BakalWorldCn115.Monster> Monsters(ModernRaidRun run)
	{
		if (run.RaidId != 8)
		{
			throw new InvalidDataException("Bakal portrait dialect belongs only to the current Bakal raid");
		}
		ModernRaidPhase runtimePhase = run.RuntimePhase;
		Dictionary<int, BakalWorldCn115.Monster> dictionary = new Dictionary<int, BakalWorldCn115.Monster>();
		Dictionary<int, long> worldGenerations = runtimePhase.Capture().WorldGenerations;
		foreach (var (num2, text2) in runtimePhase.WorldMonsters)
		{
			if (!kinds.TryGetValue(text2, out var value) || !runtimePhase.Symbols.TryGetValue("monster max hp", out var value2) || value2 <= 0)
			{
				throw new InvalidDataException("Unmapped current Bakal portrait or authored maximum HP");
			}
			int valueOrDefault = runtimePhase.Symbols.GetValueOrDefault(text2 + " hp", value2);
			byte[] array = (run.BakalBuffs?.RewardNames(worldGenerations[num2]) ?? Array.Empty<string>()).Select(Cn115BakalBuffProjection.Type).ToArray();
			dictionary.Add(num2, new BakalWorldCn115.Monster(value, num2, 0, valueOrDefault, (byte)((array.Length != 0) ? array[0] : 25), (byte)((array.Length > 1) ? array[1] : 25), (byte)((array.Length > 2) ? array[2] : 25)));
		}
		return dictionary;
	}

	public static byte[][] Changes(ModernRaidRun run, IReadOnlyDictionary<int, BakalWorldCn115.Monster>? previous)
	{
		IReadOnlyDictionary<int, BakalWorldCn115.Monster> current = Monsters(run);
		List<BakalWorldCn115.Monster> list = new List<BakalWorldCn115.Monster>();
		foreach (int item in ((previous == null) ? (from l in run.Phase.Locations
			select l.Index into i
			where i >= 1 && i <= 54
			select i) : previous.Keys).Where((int i) => !current.ContainsKey(i)).Distinct().Order())
		{
			list.Add(new BakalWorldCn115.Monster(0, item, 1, 0, 25, 25, 25));
			list.Add(new BakalWorldCn115.Monster(0, item, 3, 0, 25, 25, 25));
		}
		foreach (var (num2, monster2) in current.OrderBy<KeyValuePair<int, BakalWorldCn115.Monster>, int>((KeyValuePair<int, BakalWorldCn115.Monster> p) => p.Key))
		{
			if (previous == null || !previous.TryGetValue(num2, out BakalWorldCn115.Monster value) || value != monster2)
			{
				if (previous == null || !previous.TryGetValue(num2, out BakalWorldCn115.Monster value2) || value2.Type != monster2.Type)
				{
					list.Add(new BakalWorldCn115.Monster(0, num2, 1, 0, 25, 25, 25));
				}
				list.Add(monster2);
			}
		}
		return list.Chunk(255).Select(BakalWorldCn115.EncodeMonsters).ToArray();
	}
}
