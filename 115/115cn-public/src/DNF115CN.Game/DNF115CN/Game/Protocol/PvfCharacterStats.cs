using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

public sealed class PvfCharacterStats
{
	private sealed record Job(byte JobId, long[] Initial, Dictionary<int, long[]> Growth);

	private readonly IReadOnlyDictionary<byte, Job> jobs;

	private static readonly Lazy<PvfCharacterStats> Fixture = new Lazy<PvfCharacterStats>(() =>
	{
		using Stream json = PvfAuditFixtures.Open("character-stats.json");
		return new PvfCharacterStats(json);
	}, System.Threading.LazyThreadSafetyMode.PublicationOnly);

	public static PvfCharacterStats Default
	{
		get
		{
			PvfGameContent current = PvfGameContent.Current;
			if (current == null)
			{
				return Fixture.Value;
			}
			return current.GetPvfCharacterStats();
		}
	}

	public PvfCharacterStats(Stream json)
	{
		using JsonDocument jsonDocument = JsonDocument.Parse(json);
		JsonElement rootElement = jsonDocument.RootElement;
		if (rootElement.GetProperty("schema").GetInt32() != 1)
		{
			throw new InvalidDataException("Unknown character stats schema");
		}
		jobs = ((IEnumerable<JsonElement>)rootElement.GetProperty("jobs").EnumerateArray()).Select((Func<JsonElement, Job>)((JsonElement j) =>
		{
			return new Job(j.GetProperty("job").GetByte(), Vector(j.GetProperty("initial")), j.GetProperty("growth").EnumerateObject().ToDictionary((JsonProperty p) => int.Parse(p.Name, CultureInfo.InvariantCulture), (JsonProperty p) => Vector(p.Value)));
			static long[] Vector(JsonElement e)
			{
				long[] array = (from v in e.EnumerateArray()
					select v.GetInt64()).ToArray();
				if (array.Length != 19)
				{
					throw new InvalidDataException("Invalid character vector");
				}
				return array;
			}
		})).ToDictionary((Job j) => j.JobId);
		if (!jobs.Keys.Order().SequenceEqual(from i in Enumerable.Range(0, 18)
			select (byte)i) || jobs.Values.Any((Job j) => !j.Growth.ContainsKey(0)))
		{
			throw new InvalidDataException("Incomplete CN115 growth tables");
		}
	}

	public long[] Calculate(byte job, byte growth, byte level)
	{
		bool flag = ((level < 1 || level > 115) ? true : false);
		if (flag || !jobs.TryGetValue(job, out Job rules) || !rules.Growth.TryGetValue(growth, out long[] advanced))
		{
			throw new InvalidDataException("Character is outside CN115 PVF growth tables");
		}
		int early = Math.Min(level - 1, 14);
		int later = Math.Max(level - 15, 0);
		return rules.Initial.Select((long value, int i) => checked(value + rules.Growth[0][i] * early + advanced[i] * later)).ToArray();
	}

	public byte[] Build(CharacterRecord character, ReadOnlySpan<byte> template)
	{
		return CharacterCombatCn115.Build(Calculate(character.Job, character.Growth, character.Level), template);
	}

	public static long[] ApplyGuildBonus(ReadOnlySpan<long> baseStats, Cn110GuildCombatBonus bonus)
	{
		long[] result = baseStats.ToArray();
		if (!bonus.IsActive) return result;
		// CharacterCombatCn115 stores PVF stats scaled by 10x (0.1 precision); speed fields store 100 per 1%.
		result[2] = Math.Min(ushort.MaxValue, checked(result[2] + bonus.Strength * 10L));
		result[3] = Math.Min(ushort.MaxValue, checked(result[3] + bonus.Vitality * 10L));
		result[4] = Math.Min(ushort.MaxValue, checked(result[4] + bonus.Intelligence * 10L));
		result[5] = Math.Min(ushort.MaxValue, checked(result[5] + bonus.Spirit * 10L));
		result[13] = Math.Min(uint.MaxValue, checked(result[13] + bonus.MoveSpeedPercent * 100L));
		result[14] = Math.Min(ushort.MaxValue, checked(result[14] + bonus.AttackSpeedPercent * 100L));
		result[15] = Math.Min(ushort.MaxValue, checked(result[15] + bonus.CastSpeedPercent * 100L));
		return result;
	}

	public byte[] Build(CharacterRecord character, ReadOnlySpan<byte> template, Cn110GuildCombatBonus bonus)
	{
		long[] stats = Calculate(character.Job, character.Growth, character.Level);
		if (bonus.IsActive)
		{
			stats = ApplyGuildBonus(stats, bonus);
		}
		return CharacterCombatCn115.Build(stats, template);
	}
}
