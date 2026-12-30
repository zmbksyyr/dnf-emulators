using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

public static class PvfCompoundItemRules
{
	public sealed record Rule((uint Item, uint Count)[] Materials, (uint Item, uint Count)[] Outputs, byte MinimumLevel, string[] Jobs);

	// C25 also carries plain [weaving] recipes. Opt in only the observed
	// metadata: a new cost, profession, inheritance or chance tag must fail closed.
	internal static bool SimpleWeaving(PvfContentRecord source)
	{
		return source.Sections.EnumerateObject().All(p => p.Name is
			"[name]" or "[explain]" or "[flavor text]" or "[grade]" or "[rarity]" or "[usable job]" or
			"[attach type]" or "[minimum level]" or "[icon]" or "[icon marks]" or "[field image]" or
			"[stackable type]" or "[move wav]" or "[string data]" or "[input item]" or "[output item]" or
			"[expiration date]" or "[bidding start price]" or "[action usable place]" or "[drop epic bim effect]" or
			"[hide booster info]") &&
			Values(source, "[action usable place]").All(v => v.ValueKind == JsonValueKind.String &&
				v.GetString() is "[village]" or "[seria room]" or "[dont use assult]");
	}

	public static Rule Read(PvfContentRecord source, Func<uint, PvfContentRecord?>? stackable = null)
	{
		PvfStackableInventoryRules.Rule rule = PvfStackableInventoryRules.Read(source);
		bool flag = rule.Type != "[recipe]";
		bool flag2;
		if (!flag)
		{
			int[] typeParameters = rule.TypeParameters;
			if (typeParameters != null && typeParameters.Length == 1)
			{
				int num = typeParameters[0];
				if ((uint)num <= 1u)
				{
					flag2 = true;
					goto IL_0043;
				}
			}
			flag2 = false;
			goto IL_0043;
		}
		goto IL_004a;
		IL_0043:
		flag = !flag2;
		goto IL_004a;
		IL_004a:
		JsonElement[] kinds = Values(source, "[string data]");
		bool weaving = rule.TypeParameters is [1] && kinds is [{ ValueKind: JsonValueKind.String }] &&
			kinds[0].GetString() == "[weaving]";
		if (flag || !(weaving ? SimpleWeaving(source) : kinds.Any(v => v.ValueKind == JsonValueKind.String && v.GetString() == "[craftmanship]")))
		{
			throw new InvalidDataException("Requires a different recipe interaction");
		}
		string[] array = new string[13]
		{
			"[need skill]", "[maintain ability]", "[int data]", "[default upgrade recipe]", "[need material]", "[success rate]", "[fail output]", "[creation rate]", "[maintain socket stat]", "[expertjob only]",
			"[remodel random]", "[max random option enchant]", "[use 2nd upgrade table]"
		};
		foreach (string text in array)
		{
			flag = Values(source, text).Length != 0;
			if (!flag)
			{
				flag2 = source.Sections.TryGetProperty(text, out var _);
				if (flag2)
				{
					bool flag3 = ((text == "[expertjob only]" || text == "[default upgrade recipe]") ? true : false);
					flag2 = flag3;
				}
				flag = flag2;
			}
			if (flag)
			{
				throw new InvalidDataException("Recipe requires additional rules: " + text);
			}
		}
		(uint Item, uint Count)[] materials = Pairs(source, "[input item]", gold: true);
		(uint Item, uint Count)[] outputs = Pairs(source, "[output item]", gold: false);
		if (weaving && (stackable == null || materials.Length != 1 || outputs.Length != 1 || outputs[0].Count != 1 ||
			materials[0].Item <= 2 || materials[0].Item == outputs[0].Item ||
			stackable(materials[0].Item) is not { } input || PvfStackableInventoryRules.Read(input).Type is not ("[material]" or "[waste]") ||
			stackable(outputs[0].Item) is not { } output || PvfStackableInventoryRules.Read(output).Type is not ("[booster]" or "[material]")))
		{
			throw new InvalidDataException("Expected a plain stack-to-stack weaving conversion");
		}
		JsonElement[] array2 = Values(source, "[minimum level]");
		int num2;
		if (array2.Length != 0)
		{
			if (array2.Length != 1 || !array2[0].TryGetByte(out var value2))
			{
				throw new InvalidDataException("Invalid recipe level");
			}
			num2 = value2;
		}
		else
		{
			num2 = 1;
		}
		byte minimumLevel = (byte)num2;
		string[] jobs = (from v in Values(source, "[usable job]")
			select v.GetString() ?? throw new InvalidDataException("Invalid recipe job")).ToArray();
		return new Rule(materials, outputs, minimumLevel, jobs);
	}

	public static JsonElement[] Values(PvfContentRecord source, string field)
	{
		if (!source.Sections.TryGetProperty(field, out var value))
		{
			return Array.Empty<JsonElement>();
		}
		if (value.ValueKind != JsonValueKind.Array || value.GetArrayLength() != 1 || value[0].ValueKind != JsonValueKind.Array)
		{
			throw new InvalidDataException("Ambiguous recipe field " + field);
		}
		return value[0].EnumerateArray().ToArray();
	}

	private static (uint Item, uint Count)[] Pairs(PvfContentRecord source, string field, bool gold)
	{
		JsonElement[] values = Values(source, field);
		if (values.Length == 0 || values.Length % 2 != 0)
		{
			throw new InvalidDataException("Invalid recipe " + field);
		}
		return Enumerable.Range(0, values.Length / 2).Select((int i) =>
		{
			if (!values[i * 2].TryGetUInt32(out var value) || (!gold && value == 0) || !values[i * 2 + 1].TryGetUInt32(out var value2) || value2 == 0)
			{
				throw new InvalidDataException("Invalid recipe " + field + " pair");
			}
			return (item: value, count: value2);
		}).ToArray();
	}
}
