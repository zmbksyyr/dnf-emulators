using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

public sealed class PvfMistRaidBuffCatalog
{
	public sealed record Buff(int Id, string Type, int Group, int? UsageLimit, int? Cooltime, int[] IntData);

	public const string Path = "contents/2024/asrahanraid/etc/asrahanbuff.cos";

	private static readonly IReadOnlyDictionary<string, int> NativeTypes = new Dictionary<string, int>(StringComparer.Ordinal)
	{
		["AddDamage"] = 1,
		["CooltimeRecovery"] = 2,
		["Invincible"] = 3,
		["HpRecovery"] = 4,
		["AddCoin"] = 5,
		["StackableReset"] = 6,
		["DivineBeastCharge"] = 7,
		["MuPower"] = 8,
		["HealCooltime"] = 101,
		["RecoveryStackableEffect"] = 102,
		["AttackStackableEffect"] = 103,
		["RecoveryStackableCount"] = 104,
		["DivineBeastAmplificationEffect"] = 105,
		["ElementalRotation"] = 106,
		["Phase_1_Effect"] = 107,
		["Phase_2_Effect"] = 108,
		["Phase_3_Effect"] = 109,
		["Shumu_SkillDamage"] = 301,
		["Shumu_AddCoin"] = 302,
		["Shumu_BerserkGauge"] = 303,
		["Shumu_PatternDamage"] = 304
	};

	public IReadOnlyDictionary<int, Buff> Active { get; }

	public IReadOnlyDictionary<int, Buff> Passive { get; }

	public IReadOnlyDictionary<int, Buff> Shumu { get; }

	public string Fingerprint { get; }

	public PvfMistRaidBuffCatalog(IReadOnlyList<PvfToken> tokens)
	{
		Active = Parse(tokens, "captain active buff");
		Passive = Parse(tokens, "captain passive buff");
		Shumu = Parse(tokens, "captain shumu buff");
		if (Active.Values.Any(delegate(Buff b)
		{
			int? usageLimit = b.UsageLimit;
			if (usageLimit.HasValue && usageLimit.GetValueOrDefault() > 0)
			{
				usageLimit = b.Cooltime;
				return !usageLimit.HasValue || usageLimit.GetValueOrDefault() <= 0;
			}
			return true;
		}) || Shumu.Count == 0 || Active.Keys.Concat(Passive.Keys).Concat(Shumu.Keys).Distinct()
			.Count() != Active.Count + Passive.Count + Shumu.Count)
		{
			throw new InvalidDataException("Invalid current Mist captain buff catalog");
		}
		Fingerprint = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(tokens.Select((PvfToken t) => new { t.Kind, t.Bits, t.Text })))).ToLowerInvariant();
	}

	private static IReadOnlyDictionary<int, Buff> Parse(IReadOnlyList<PvfToken> tokens, string section)
	{
		Dictionary<int, Buff> dictionary = new Dictionary<int, Buff>();
		foreach (IReadOnlyList<PvfToken> item in PvfSpecialFields.Blocks(PvfSpecialFields.Blocks(tokens, section).Single(), "buff info"))
		{
			string text = PvfSpecialFields.Text(item, "type");
			if (!NativeTypes.TryGetValue(text, out var value))
			{
				throw new InvalidDataException("Unverified Mist native buff type: " + text);
			}
			int[] intData = PvfSpecialFields.Field(item, "int data").Select(delegate(PvfToken t)
			{
				if (!t.IsInteger)
				{
					throw new InvalidDataException("Invalid Mist buff integer metadata");
				}
				return t.Bits;
			}).ToArray();
			if (!dictionary.TryAdd(value, new Buff(value, text, PvfSpecialFields.Integer(item, "group"), PvfSpecialFields.OptionalInteger(item, "usage limit"), PvfSpecialFields.OptionalInteger(item, "cooltime"), intData)))
			{
				throw new InvalidDataException("Duplicate Mist buff type");
			}
		}
		return dictionary;
	}
}
