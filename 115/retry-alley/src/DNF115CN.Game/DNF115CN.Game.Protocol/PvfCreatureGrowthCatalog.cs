using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using DNF115CN.Persistence;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

public sealed class PvfCreatureGrowthCatalog
{
	public sealed record Rule(uint Item, int Species, bool Egg, uint Output, byte StartLevel, byte MaximumLevel, uint InitialExperience, uint MaximumExperience, byte[] DefaultName);

	public const string Path = "creature/exptable.tbl";

	private readonly PvfDocuments documents;

	private readonly PvfContentStore items;

	private readonly PvfStringTable strings;

	private readonly ConcurrentDictionary<uint, Rule> rules = new ConcurrentDictionary<uint, Rule>();

	private readonly ConcurrentDictionary<uint, string> unavailable = new ConcurrentDictionary<uint, string>();

	public IReadOnlyList<uint> Thresholds { get; }

	public uint MaximumExperience
	{
		get
		{
			IReadOnlyList<uint> thresholds = Thresholds;
			return thresholds[thresholds.Count - 1];
		}
	}

	public byte MaximumLevel => checked((byte)Thresholds.Count);

	public IReadOnlyDictionary<uint, string> Unavailable => unavailable;

	public PvfCreatureGrowthCatalog(PvfContentSource source)
	{
		documents = new PvfDocuments(source);
		items = new PvfContentStore(documents);
		strings = new PvfStringTable(documents);
		uint[] array = (from t in documents.Tokens("creature/exptable.tbl").EnumerateArray().ToArray()
			where t[0].GetInt32() != 3
			select t[1].GetUInt32()).ToArray();
		int num = array.Length;
		if (((num < 1 || num > 255) ? true : false) || array[0] == 0 || array.Zip(array.Skip(1)).Any(((uint First, uint Second) p) => p.First >= p.Second))
		{
			throw new InvalidDataException("Invalid current creature experience table");
		}
		Thresholds = array;
	}

	public Rule? Find(uint item)
	{
		if (rules.TryGetValue(item, out Rule value))
		{
			return value;
		}
		if (unavailable.ContainsKey(item))
		{
			return null;
		}
		try
		{
			return Read(item);
		}
		catch (Exception ex) when (((ex is InvalidDataException || ex is KeyNotFoundException || ex is InvalidOperationException || ex is FileNotFoundException) ? 1 : 0) != 0)
		{
			unavailable.TryAdd(item, ex.Message);
			return null;
		}
	}

	private Rule? Read(uint item)
	{
		PvfContentRecord pvfContentRecord = items.FindEquipment(item);
		if ((object)pvfContentRecord == null || PvfEquipmentRules.Read(pvfContentRecord)?.Type != "[creature]")
		{
			return null;
		}
		int num = Number(pvfContentRecord.Sections, "[creature species]");
		int num2 = Number(pvfContentRecord.Sections, "[sub type]");
		bool flag = (uint)num2 <= 1u;
		if (!flag || !documents.Index("creature").TryGetValue(num, out string value))
		{
			throw new InvalidDataException("Unsupported creature species or subtype");
		}
		JsonElement s = PvfDocuments.Sections(documents.Tokens(documents.Resolve("creature", value)));
		int num3 = ((!s.TryGetProperty("[start level]", out var _)) ? 1 : Number(s, "[start level]"));
		int num4 = Number(s, "[max level]");
		if (num3 < 1 || num4 < num3 || num4 > MaximumLevel)
		{
			throw new InvalidDataException("Invalid species growth limits");
		}
		string text = strings.Expand(s.GetProperty("[name]")[0][0].GetString());
		Encoding encoding = CodePagesEncodingProvider.Instance.GetEncoding(936);
		while (encoding.GetByteCount(text) >= 30)
		{
			string text2 = text;
			text = text2.Substring(0, text2.Length - 1);
		}
		byte[] bytes = encoding.GetBytes(text);
		if (((ReadOnlySpan<byte>)bytes).Contains((byte)0))
		{
			throw new InvalidDataException("Invalid creature name");
		}
		Rule value3 = new Rule(item, num, num2 == 1, (num2 == 1) ? checked((uint)Number(pvfContentRecord.Sections, "[output index]")) : 0u, checked((byte)num3), checked((byte)num4), (num3 != 1) ? Thresholds[num3 - 2] : 0u, Thresholds[num4 - 1], bytes);
		return rules.GetOrAdd(item, value3);
		static int Number(JsonElement jsonElement, string key)
		{
			if (!jsonElement.TryGetProperty(key, out var value4) || value4.GetArrayLength() <= 0 || value4[0].GetArrayLength() != 1 || !value4[0][0].TryGetInt32(out var number) || !value4.EnumerateArray().All((JsonElement r) => r.GetArrayLength() == 1 && r[0].TryGetInt32(out var value5) && value5 == number))
			{
				throw new InvalidDataException("Missing or conflicting creature field " + key);
			}
			return number;
		}
	}

	public byte Level(uint experience, Rule rule)
	{
		return Math.Clamp(Level(experience), rule.StartLevel, rule.MaximumLevel);
	}

	public byte Level(uint experience)
	{
		int i;
		for (i = 1; i < Thresholds.Count && experience >= Thresholds[i - 1]; i++)
		{
		}
		return checked((byte)i);
	}

	/// <summary>Resolves the authored EQU output edge for a creature-evolution quest.</summary>
	public uint ResolveEvolutionOutput(PvfCreatureEvolutionRule evolution, uint sourceItem)
	{
		ArgumentNullException.ThrowIfNull(evolution);
		PvfContentRecord source = items.FindEquipment(sourceItem) ?? throw new InvalidDataException("Missing source creature EQU");
		if (EquipmentType(source.Sections) != "[creature]" || SingleInt(source.Sections, "[sub type]") != 0
			|| SingleInt(source.Sections, "[creature species]") != evolution.SourceSpecies)
		{
			throw new InvalidDataException("Source EQU is not the authored hatched species");
		}
		int output = SingleInt(source.Sections, "[output index]");
		if (output <= 0 || (uint)output == sourceItem)
		{
			throw new InvalidDataException("Invalid creature evolution output item");
		}
		PvfContentRecord outputRecord = items.FindEquipment(checked((uint)output)) ?? throw new InvalidDataException("Missing output creature EQU");
		int targetSpecies = SingleInt(outputRecord.Sections, "[creature species]");
		if (EquipmentType(outputRecord.Sections) != "[creature]" || SingleInt(outputRecord.Sections, "[sub type]") != 0 || targetSpecies != evolution.TargetSpecies)
		{
			throw new InvalidDataException("Output EQU does not match authored target species");
		}
		return checked((uint)output);

		static int SingleInt(JsonElement sections, string key)
		{
			if (!sections.TryGetProperty(key, out JsonElement groups) || groups.ValueKind != JsonValueKind.Array || groups.GetArrayLength() != 1
				|| groups[0].ValueKind != JsonValueKind.Array || groups[0].GetArrayLength() != 1 || !groups[0][0].TryGetInt32(out int value))
			{
				throw new InvalidDataException("Missing or ambiguous " + key);
			}
			return value;
		}

		static string EquipmentType(JsonElement sections)
		{
			if (!sections.TryGetProperty("[equipment type]", out JsonElement groups) || groups.ValueKind != JsonValueKind.Array || groups.GetArrayLength() != 1
				|| groups[0].ValueKind != JsonValueKind.Array || groups[0].GetArrayLength() < 1 || groups[0][0].ValueKind != JsonValueKind.String)
			{
				throw new InvalidDataException("Missing or ambiguous equipment type");
			}
			return groups[0][0].GetString() ?? throw new InvalidDataException("Missing equipment type");
		}
	}
}
