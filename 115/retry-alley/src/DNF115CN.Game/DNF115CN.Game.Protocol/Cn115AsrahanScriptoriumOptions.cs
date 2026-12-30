using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using DNF115CN.Game.SpecialDungeons;

namespace DNF115CN.Game.Protocol;

public sealed class Cn115AsrahanScriptoriumOptions
{
	public sealed record Event(int Floor, int RareKind, bool Dreamy);

	public bool EnableLocalRules { get; set; }

	public int WeeklyEntries { get; set; } = 7;

	public string? Source { get; set; }

	public uint GateReserved { get; set; }

	public string GateReservedSource { get; set; } = "CN115 S2200/007E19F0 first u32; zero, semantics unverified";

	public void Validate()
	{
		if (WeeklyEntries <= 0 || WeeklyEntries > 100 || string.IsNullOrWhiteSpace(GateReservedSource) || (EnableLocalRules && string.IsNullOrWhiteSpace(Source)))
		{
			throw new InvalidDataException("Scriptorium local rules require explicit provenance and bounded weekly entries");
		}
	}

	public string Fingerprint()
	{
		Validate();
		return Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(this))).ToLowerInvariant();
	}

	public static string Week(DateTimeOffset now)
	{
		return DazzlementStash.Week(now);
	}

	public static Random Random(uint seed, string scope)
	{
		return new Random(BinaryPrimitives.ReadInt32LittleEndian(SHA256.HashData(Encoding.UTF8.GetBytes($"scriptorium-policy:{seed}:{scope}"))));
	}

	public Event[] Plan(PvfAsrahanScriptoriumCatalog rules, uint seed)
	{
		Validate();
		if (!EnableLocalRules)
		{
			throw new InvalidDataException("Scriptorium local test rules are disabled");
		}
		return rules.Floors.Select(delegate(PvfAsrahanScriptoriumCatalog.Floor floor, int i)
		{
			if (new int[4] { floor.BossRaw, floor.NamedRaw, floor.DreamyRaw, floor.FreePassRaw }.Any((int p) => p > 1000000))
			{
				throw new InvalidDataException("Scriptorium probability exceeds the authorized local domain");
			}
			Random random = Random(seed, "events:" + i);
			bool flag = random.Next(1000000) < floor.BossRaw;
			bool flag2 = random.Next(1000000) < floor.NamedRaw;
			bool dreamy = random.Next(1000000) < floor.DreamyRaw;
			return new Event(i, flag ? 2 : (flag2 ? 1 : 0), dreamy);
		}).ToArray();
	}
}
