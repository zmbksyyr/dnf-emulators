using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

public sealed class PvfStorageRules
{
	public sealed record Tier(ushort Capacity, uint GoldLimit, int Material, uint MaterialCount, uint Cost, int Ticket);

	public int RequiredLevel { get; }

	public IReadOnlyList<Tier> Tiers { get; }

	public string SourceHash { get; }

	public PvfStorageRules(PvfGameContent content)
		: this(PvfDocuments.Sections(content.Documents.Tokens("etc/accountcargo.etc")), content.Source.ScriptSha256("etc/accountcargo.etc"))
	{
	}

	public PvfStorageRules(JsonElement sections, string hash)
	{
		SourceHash = hash;
		RequiredLevel = sections.GetProperty("[required level]")[0][0].GetInt32();
		long[] array = (from x in sections.GetProperty("[upgrade info]").EnumerateArray().SelectMany((JsonElement x) => x.EnumerateArray())
			select x.GetInt64()).ToArray();
		if (RequiredLevel < 1 || array.Length == 0 || array.Length % 6 != 0)
		{
			throw new InvalidDataException("Invalid accountcargo PVF");
		}
		Tiers = (from x in array.Chunk(6)
			select checked(new Tier((ushort)x[0], (uint)x[1], (int)x[2], (uint)x[3], (uint)x[4], (int)x[5]))).ToArray();
		if (Tiers.Any((Tier x) => x.Capacity == 0 || x.Capacity > 32767) || Tiers.Select((Tier x) => x.Capacity).Distinct().Count() != Tiers.Count)
		{
			throw new InvalidDataException("Invalid storage tiers");
		}
	}

	public uint GoldLimit(ushort capacity)
	{
		if (capacity != 0)
		{
			return (Tiers.SingleOrDefault((Tier x) => x.Capacity == capacity) ?? throw new InvalidDataException("Capacity absent from current CN PVF")).GoldLimit;
		}
		return 0u;
	}

	public static bool PersonalCapacity(int capacity)
	{
		if (capacity >= 8 && capacity <= 264)
		{
			return (capacity - 8) % 16 == 0;
		}
		return false;
	}
}
