using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DNF115CN.Game.SpecialDungeons;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

public static class Cn115BakalBuffProjection
{
	public static readonly IReadOnlyList<string> Names = Array.AsReadOnly(new string[25]
	{
		"RaidBuffAllImmune", "RaidBuffAddCoin", "RaidBuffAddDamage", "RaidBuffInvincible", "RaidBuffCampTeleport", "SparazziDragonImmune", "SkasaDragonImmune", "HismaDragonImmune", "SparazziDragonDamage", "SkasaDragonDamage",
		"HismaDragonDamage", "AllDragonImmune", "AddDefense", "CooltimeReduce", "StackablePotion", "AddRandomRaidBuff", "6MSparazziDragonImmune", "6MSkasaDragonImmune", "6MHismaDragonImmune", "4MSparazziDragonImmune",
		"4MSkasaDragonImmune", "4MHismaDragonImmune", "StrongSparazziDragonDamage", "StrongSkasaDragonDamage", "StrongHismaDragonDamage"
	});

	private static readonly IReadOnlyDictionary<string, byte> types = Names.Select((string n, int i) => (n: n, i: i)).ToDictionary<(string, int), string, byte>(((string n, int i) p) => p.n, ((string n, int i) p) => checked((byte)p.i), StringComparer.Ordinal);

	public static byte Type(string name)
	{
		if (!types.TryGetValue(name, out var value))
		{
			throw new InvalidDataException("Unmapped current Bakal buff");
		}
		return value;
	}

	public static byte[] Stock(ModernRaidRun run, bool cast = false)
	{
		byte[] counts = (from n in Names.Take(5)
			select checked((byte)(run.BakalBuffs?.Charges.GetValueOrDefault(n) ?? 0))).ToArray();
		int lastUsed;
		if (cast)
		{
			string text = run.BakalBuffs?.LastUsed;
			if (text != null)
			{
				lastUsed = Type(text);
				goto IL_0056;
			}
		}
		lastUsed = 25;
		goto IL_0056;
		IL_0056:
		return BakalBuffCn115.EncodeStock(new BakalBuffCn115.Inventory(counts, lastUsed, cast ? (run.BakalBuffs?.LastParty ?? 0) : 0));
	}
}
