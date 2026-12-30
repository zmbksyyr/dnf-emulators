using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

public static class PvfCompoundItemRules
{
	public sealed record Rule((uint Item, uint Count)[] Materials, (uint Item, uint Count)[] Outputs, byte MinimumLevel, string[] Jobs);

	public static Rule Read(PvfContentRecord source)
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
		if (flag || !Values(source, "[string data]").Any((JsonElement v) => v.ValueKind == JsonValueKind.String && v.GetString() == "[craftmanship]"))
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
		(uint, uint)[] outputs = Pairs(source, "[output item]", gold: false);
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
		return Enumerable.Range(0, values.Length / 2).Select(delegate(int i)
		{
			if (!values[i * 2].TryGetUInt32(out var value) || (!gold && value == 0) || !values[i * 2 + 1].TryGetUInt32(out var value2) || value2 == 0)
			{
				throw new InvalidDataException("Invalid recipe " + field + " pair");
			}
			return (item: value, count: value2);
		}).ToArray();
	}
}
