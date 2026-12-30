using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

public static class PvfAsrahanLibraryGaugeItem
{
	public sealed record Rule(PvfConsumableRules.Rule Use, int Amount);

	public const uint Action = 365u;

	public static Rule Read(PvfContentRecord source, bool permanentItems)
	{
		JsonElement[] array = Values("[action type]");
		PvfConsumableRules.Rule rule = PvfConsumableRules.Read(source, permanentItems);
		if (array.Length != 2 || array[0].ValueKind != JsonValueKind.String || array[0].GetString() != "[asrahan library gauge up]" || array[1].ValueKind != JsonValueKind.Number || !array[1].TryGetInt32(out var value) || value <= 0 || rule.Type != "[etc]" || rule.Package.Length != 0 || (object)rule.Hp != null || (object)rule.Mp != null || (object)rule.Cure != null || (object)rule.Sanity != null || rule.Dungeons.Length != 0 || Values("[action usable place]").Any(delegate(JsonElement v)
		{
			bool flag = v.ValueKind != JsonValueKind.String;
			if (!flag)
			{
				bool flag2;
				switch (v.GetString())
				{
				case "[village]":
				case "[seria room]":
				case "[dont use assult]":
					flag2 = true;
					break;
				default:
					flag2 = false;
					break;
				}
				flag = !flag2;
			}
			return flag;
		}) || Values("[impossible contents]").Any((JsonElement v) => v.ValueKind != JsonValueKind.String || v.GetString() != "ban redeemitem") || Values("[item category]").Any((JsonElement v) => v.ValueKind != JsonValueKind.String || v.GetString() != "event") || rule.UnhandledSections.Any(delegate(string s)
		{
			bool flag;
			switch (s)
			{
			case "[action usable place]":
			case "[impossible contents]":
			case "[item category]":
			case "[need material]":
			case "[action type]":
			case "[icon marks]":
			case "[purchase limit]":
				flag = true;
				break;
			default:
				flag = false;
				break;
			}
			return !flag;
		}))
		{
			throw new InvalidDataException("Unsupported AsrahanLibrary gauge item");
		}
		return new Rule(rule, value);
		JsonElement[] Values(string tag)
		{
			if (!source.Sections.TryGetProperty(tag, out var value2))
			{
				return Array.Empty<JsonElement>();
			}
			if (value2.ValueKind != JsonValueKind.Array || value2.GetArrayLength() != 1 || value2[0].ValueKind != JsonValueKind.Array)
			{
				throw new InvalidDataException("Ambiguous AsrahanLibrary item " + tag);
			}
			return value2[0].EnumerateArray().ToArray();
		}
	}
}
