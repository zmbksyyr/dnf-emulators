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

	private static readonly Lazy<PvfCharacterStats> Fixture = new Lazy<PvfCharacterStats>(delegate
	{
		using Stream json = PvfAuditFixtures.Open("character-stats.json");
		return new PvfCharacterStats(json);
	});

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
		jobs = ((IEnumerable<JsonElement>)rootElement.GetProperty("jobs").EnumerateArray()).Select((Func<JsonElement, Job>)delegate(JsonElement j)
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
		}).ToDictionary((Job j) => j.JobId);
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
}
