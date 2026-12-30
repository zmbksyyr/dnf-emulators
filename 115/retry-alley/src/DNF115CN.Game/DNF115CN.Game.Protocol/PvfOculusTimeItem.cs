using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

public static class PvfOculusTimeItem
{
	public sealed record Rule(PvfConsumableRules.Rule Use, int Percentage);

	public const uint Action = 192u;

	public static Rule Read(PvfContentRecord source, bool permanentItems)
	{
		JsonElement[] array = Values("[action type]");
		PvfConsumableRules.Rule rule = PvfConsumableRules.Read(source, permanentItems);
		int value = default(int);
		bool flag = array.Length != 2 || array[0].ValueKind != JsonValueKind.String || array[0].GetString() != "[oculus time bonus]" || array[1].ValueKind != JsonValueKind.Number || !array[1].TryGetInt32(out value);
		if (!flag)
		{
			bool flag2 = ((value <= 0 || value > 100) ? true : false);
			flag = flag2;
		}
		if (flag || rule.Type != "[waste]" || (object)rule.Hp != null || (object)rule.Mp != null || (object)rule.Cure != null || (object)rule.Sanity != null || rule.Package.Length != 0 || rule.CooldownMilliseconds != 0 || rule.CooldownGroup.HasValue || rule.Dungeons.Length == 0 || !Equal("[total usable count]", new object[1] { 1 }) || !Equal("[action usable place]", new object[1] { "[dungeon]" }) || !Equal("[cooltime maintenance]", new object[3] { 1, 1, 1 }) || !Equal("[impossible contents]", new object[1] { "ban redeemitem" }) || !Equal("[purchase limit]", new object[3] { "character", "daily", 1 }) || rule.UnhandledSections.Any(delegate(string s)
		{
			bool flag3;
			switch (s)
			{
			case "[action type]":
			case "[total usable count]":
			case "[action usable place]":
			case "[cooltime maintenance]":
			case "[impossible contents]":
			case "[purchase limit]":
				flag3 = true;
				break;
			default:
				flag3 = false;
				break;
			}
			return !flag3;
		}))
		{
			throw new InvalidDataException("Unsupported Oculus time item effect/limit");
		}
		return new Rule(rule, value);
		bool Equal(string tag, params object[] expected)
		{
			return JsonElement.DeepEquals(JsonSerializer.SerializeToElement(expected), JsonSerializer.SerializeToElement(Values(tag)));
		}
		JsonElement[] Values(string tag)
		{
			if (!source.Sections.TryGetProperty(tag, out var value2))
			{
				return Array.Empty<JsonElement>();
			}
			if (value2.ValueKind != JsonValueKind.Array || value2.GetArrayLength() != 1 || value2[0].ValueKind != JsonValueKind.Array)
			{
				throw new InvalidDataException("Ambiguous Oculus time item " + tag);
			}
			return value2[0].EnumerateArray().ToArray();
		}
	}
}
