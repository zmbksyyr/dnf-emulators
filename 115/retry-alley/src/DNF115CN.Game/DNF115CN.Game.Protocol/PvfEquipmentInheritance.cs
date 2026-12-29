using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

public sealed class PvfEquipmentInheritance
{
	public sealed record Range(int Minimum, int Maximum, int[] Rarities);

	public const string Script = "etc/equipmentupgradesystem.etc";

	private readonly Dictionary<string, byte> jobs;

	public IReadOnlyDictionary<uint, uint> Payments { get; }

	public Range[] Ranges { get; }

	public PvfEquipmentInheritance(JsonElement source, PvfSkillCatalog professions)
	{
		jobs = professions.Professions.ToDictionary((PvfSkillCatalog.Profession p) => p.JobToken, (PvfSkillCatalog.Profession p) => p.Job);
		JsonElement[] array = source.GetProperty("scripts").GetProperty("etc/equipmentupgradesystem.etc").GetProperty("tokens")
			.EnumerateArray()
			.ToArray();
		int num = Array.FindIndex(array, (JsonElement t) => t[0].GetInt32() == 3 && t[1].GetString() == "[equip inherit]");
		if (num < 0)
		{
			throw new InvalidDataException("Missing inheritance section");
		}
		int num2 = Array.FindIndex(array, num + 1, (JsonElement t) => t[0].GetInt32() == 3 && t[1].GetString() == "[/equip inherit]");
		if (num2 <= num)
		{
			throw new InvalidDataException("Missing inheritance section end");
		}
		JsonElement[] tokens = array[(num + 1)..num2];
		Dictionary<uint, uint> dictionary = new Dictionary<uint, uint>();
		List<Range> list = new List<Range>();
		for (int num3 = 0; num3 < tokens.Length; num3++)
		{
			if (tokens[num3][0].GetInt32() != 3)
			{
				continue;
			}
			string text = tokens[num3][1].GetString();
			if (text == "[material]")
			{
				int[] array2 = Values(num3);
				if (array2.Length == 0 || array2.Length % 2 != 0)
				{
					throw new InvalidDataException("Invalid inheritance prices");
				}
				for (int num4 = 0; num4 < array2.Length; num4 += 2)
				{
					if (array2[num4] < 0 || array2[num4 + 1] < 1 || !dictionary.TryAdd((uint)array2[num4], (uint)array2[num4 + 1]))
					{
						throw new InvalidDataException("Invalid inheritance payment");
					}
				}
			}
			if (!(text != "[level range]"))
			{
				if (++num3 >= tokens.Length || tokens[num3][1].GetString() != "[level]")
				{
					throw new InvalidDataException("Missing inheritance level");
				}
				int[] array3 = Values(num3);
				num3 += array3.Length + 1;
				if (num3 >= tokens.Length || tokens[num3][1].GetString() != "[rarity]")
				{
					throw new InvalidDataException("Missing inheritance rarity");
				}
				int[] array4 = Values(num3);
				num3 += array4.Length + 1;
				if (array3.Length != 2 || array3[0] < 1 || array3[1] < array3[0] || array4.Length == 0 || array4.Any((int r) => r < 0) || array4.Distinct().Count() != array4.Length || num3 + 1 >= tokens.Length || tokens[num3][1].GetString() != "[/rarity]" || tokens[++num3][1].GetString() != "[/level range]")
				{
					throw new InvalidDataException("Invalid inheritance range");
				}
				list.Add(new Range(array3[0], array3[1], array4));
			}
		}
		if (dictionary.Count == 0 || list.Count == 0)
		{
			throw new InvalidDataException("Empty inheritance catalog");
		}
		Payments = dictionary;
		Ranges = list.ToArray();
		int[] Values(int index)
		{
			return (from t in tokens.Skip(index + 1).TakeWhile((JsonElement t) => t[0].GetInt32() != 3)
				select t[1].GetInt32()).ToArray();
		}
	}

	public uint Price(uint item)
	{
		if (!Payments.TryGetValue(item, out var value))
		{
			throw new InvalidDataException("Payment is not an inheritance alternative in the current PVF");
		}
		return value;
	}

	public void RequirePair(PvfContentRecord a, PvfContentRecord b)
	{
		PvfEquipmentRules.Rule rule = Require(a);
		PvfEquipmentRules.Rule rule2 = Require(b);
		if (rule.Type != rule2.Type || (rule.Type == "[weapon]" && FirstJob(rule.Jobs) != FirstJob(rule2.Jobs)))
		{
			throw new InvalidDataException("Inheritance requires matching parts and weapon profession");
		}
	}

	private byte FirstJob(string[] allowed)
	{
		return (from p in jobs
			where allowed.Contains(p.Key)
			select p.Value).DefaultIfEmpty<byte>(18).Min();
	}

	private PvfEquipmentRules.Rule Require(PvfContentRecord item)
	{
		PvfEquipmentRules.Rule rule = PvfEquipmentRules.Read(item) ?? throw new InvalidDataException("Missing equipment rule");
		JsonElement[] rarity = PvfUpgradeTicket.Values(item, "[rarity]");
		if (rarity.Length != 1 || !Ranges.Any((Range r) => rule.MinimumLevel >= r.Minimum && rule.MinimumLevel <= r.Maximum && r.Rarities.Contains(rarity[0].GetInt32())) || !Enumerable.Range(12, 14).Where(delegate(int s)
		{
			bool flag3 = ((s == 13 || s == 24) ? true : false);
			return !flag3;
		}).Any((int s) => Cn115EquipmentSlots.Type((short)s) == rule.Type))
		{
			throw new InvalidDataException("Equipment is outside the current inheritance ranges");
		}
		JsonElement[] array = PvfUpgradeTicket.Values(item, "[attach type]");
		bool flag = array.Length != 1;
		if (!flag)
		{
			string text = array[0].GetString();
			bool flag2 = ((text == "[trade]" || text == "[sealing]") ? true : false);
			flag = !flag2;
		}
		if (flag)
		{
			throw new InvalidDataException("Tradable inheritance equipment is not supported");
		}
		if (PvfUpgradeTicket.Values(item, "[impossible contents]").Any(delegate(JsonElement v)
		{
			bool flag3 = v.ValueKind == JsonValueKind.String;
			if (flag3)
			{
				bool flag4;
				switch (v.GetString())
				{
				case "succession":
				case "upgrade":
				case "amplify upgrade":
				case "separate upgrade":
				case "enchant upgrade":
					flag4 = true;
					break;
				default:
					flag4 = false;
					break;
				}
				flag3 = flag4;
			}
			return flag3;
		}))
		{
			throw new InvalidDataException("PVF prohibits inheritance or its transferred enhancements");
		}
		return rule;
	}
}
