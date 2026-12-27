using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

public static class PvfAsrahanRecoveryItem
{
	public sealed record Rule(uint Action, string Counter, string Credit, int Amount, PvfConsumableRules.Rule Use);

	public static bool Handles(uint action)
	{
		if (action - 331 <= 1)
		{
			return true;
		}
		return false;
	}

	public static Rule Read(PvfContentRecord source, int dungeon, bool permanent)
	{
		PvfConsumableRules.Rule rule = PvfConsumableRules.Read(source, permanent);
		JsonElement[] array = Values("[action type]");
		if (array.Length == 0 || array[0].ValueKind != JsonValueKind.String || array.Skip(1).Any((JsonElement v) => v.ValueKind != JsonValueKind.Number || !v.TryGetInt32(out var _)))
		{
			throw new InvalidDataException("Invalid quota recovery action");
		}
		string text = array[0].GetString();
		Rule rule2;
		if (!(text == "[recover dungeon incount raid reward count]"))
		{
			if (!(text == "[recover raid play or reward count]") || array.Length != 4 || array[1].GetInt32() != 11 || array[2].GetInt32() != 2 || array[3].GetInt32() != 0)
			{
				goto IL_016b;
			}
			rule2 = new Rule(332u, "reward", "reward-refund", 1, rule);
		}
		else
		{
			int amount = array.Length == 6 ? array[2].GetInt32() : 0;
			if (array.Length != 6 || array[1].GetInt32() != dungeon || (amount <= 0 && amount != -1) || !array.Skip(3).All((JsonElement v) => v.GetInt32() == -1))
			{
				goto IL_016b;
			}
			rule2 = new Rule(331u, "entry", "refund", amount, rule);
		}
		Rule result = rule2;
		JsonElement[] array2 = Values("[action usable place]");
		if (rule.Type != "[waste]" || rule.Package.Length != 0 || (object)rule.Hp != null || (object)rule.Mp != null || (object)rule.Cure != null || (object)rule.Sanity != null || rule.Dungeons.Length != 0 || array2.Length == 0 || array2.Any((JsonElement v) =>
		{
			bool flag = v.ValueKind != JsonValueKind.String;
			if (!flag)
			{
				string text2 = v.GetString();
				bool flag2 = ((text2 == "[village]" || text2 == "[seria room]") ? true : false);
				flag = !flag2;
			}
			return flag;
		}) || Values("[action usable condition]").Any((JsonElement v) => v.ValueKind != JsonValueKind.String || v.GetString() != "[semiraid idle]") || Values("[use action packet]").Any((JsonElement v) => !v.TryGetInt32(out var value) || value != 1) || Values("[impossible contents]").Any((JsonElement v) => v.ValueKind != JsonValueKind.String || v.GetString() != "ban redeemitem") || Values("[weekly delete item]").Any((JsonElement v) =>
		{
			bool flag = !v.TryGetInt32(out var value);
			if (!flag)
			{
				bool flag2 = ((value < 0 || value > 23) ? true : false);
				flag = flag2;
			}
			return flag;
		}) || rule.UnhandledSections.Any((string s) =>
		{
			bool flag;
			switch (s)
			{
			case "[action usable place]":
			case "[impossible contents]":
			case "[action type]":
			case "[action usable condition]":
			case "[use action packet]":
			case "[icon marks]":
			case "[weekly delete item]":
				flag = true;
				break;
			default:
				flag = false;
				break;
			}
			return !flag;
		}))
		{
			throw new InvalidDataException("Unsupported quota recovery restrictions");
		}
		return result;
		IL_016b:
		throw new InvalidDataException("Recovery does not target the current Asrahan quota");
		JsonElement[] Values(string tag)
		{
			if (!source.Sections.TryGetProperty(tag, out var value))
			{
				return Array.Empty<JsonElement>();
			}
			if (value.ValueKind != JsonValueKind.Array || value.GetArrayLength() != 1 || value[0].ValueKind != JsonValueKind.Array)
			{
				throw new InvalidDataException("Ambiguous recovery item " + tag);
			}
			return value[0].EnumerateArray().ToArray();
		}
	}
}
