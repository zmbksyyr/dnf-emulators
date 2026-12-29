using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

/// <summary>
/// PVF-authored tournament values. This is a data model only; admission,
/// fatigue charging, persistence and client settlement remain separate gates.
/// </summary>
public sealed record PvfTournamentRule(
	int Dungeon,
	int[] RequiredItemTuple,
	byte RoundFatigue,
	IReadOnlyDictionary<byte, uint> ClearExperience,
	uint ClearGoldRate,
	TournamentItem[] Rewards,
	string Path);

public static class PvfTournamentRuleParser
{
	public static PvfTournamentRule Read(PvfDocuments documents, int dungeon)
	{
		if (!documents.Index("dungeon").TryGetValue(dungeon, out string? relative))
			throw new FileNotFoundException($"PVF dungeon id {dungeon} is not indexed");
		string path = documents.Resolve("dungeon", relative);
		JsonElement fields = PvfDocuments.Sections(documents.Tokens(path));

		RequireScalar(fields, "[tournament dungeon]", value => value == 1, "tournament dungeon marker");
		JsonElement[] ticket = Values(fields, "[required item]");
		if (ticket.Length != 3 || ticket.Any(value => value.ValueKind != JsonValueKind.Number || value.GetInt32() < 0))
			throw new InvalidDataException($"Invalid tournament ticket tuple in {path}");
		JsonElement[] fatigue = Values(fields, "[tournament round fatigue]");
		if (fatigue.Length != 1 || fatigue[0].ValueKind != JsonValueKind.Number || fatigue[0].GetInt32() < 0 || fatigue[0].GetInt32() > byte.MaxValue)
			throw new InvalidDataException($"Invalid tournament round fatigue in {path}");
		JsonElement[] experience = Values(fields, "[tournament clear reward exp]");
		if (experience.Length == 0 || experience.Length % 2 != 0)
			throw new InvalidDataException($"Invalid tournament clear experience table in {path}");
		var clearExperience = new Dictionary<byte, uint>();
		for (int i = 0; i < experience.Length; i += 2)
		{
			if (experience[i].ValueKind != JsonValueKind.Number || experience[i + 1].ValueKind != JsonValueKind.Number)
				throw new InvalidDataException($"Invalid tournament clear experience value in {path}");
			int round = experience[i].GetInt32();
			long amount = experience[i + 1].GetInt64();
			if (round < 0 || round > byte.MaxValue || amount < 0 || amount > uint.MaxValue || !clearExperience.TryAdd((byte)round, (uint)amount))
				throw new InvalidDataException($"Invalid or duplicate tournament clear experience round in {path}");
		}
		JsonElement[] gold = Values(fields, "[tournament clear reward gold rate]");
		if (gold.Length != 1 || gold[0].ValueKind != JsonValueKind.Number || gold[0].GetInt64() < 0 || gold[0].GetInt64() > uint.MaxValue)
			throw new InvalidDataException($"Invalid tournament clear gold rate in {path}");
		JsonElement[] rewards = Values(fields, "[reward item rate]");
		if (rewards.Length == 0 || rewards.Length % 3 != 0)
			throw new InvalidDataException($"Invalid tournament reward item table in {path}");
		var rewardItems = new List<TournamentItem>(rewards.Length / 3);
		for (int i = 0; i < rewards.Length; i += 3)
		{
			int item = Number(rewards[i]);
			int weight = Number(rewards[i + 1]);
			int count = Number(rewards[i + 2]);
			if (item <= 0 || weight <= 0 || count <= 0)
				throw new InvalidDataException($"Invalid tournament reward tuple in {path}");
			rewardItems.Add(new TournamentItem((uint)item, weight, (uint)count));
		}
		return new PvfTournamentRule(
			dungeon,
		ticket.Select(Number).ToArray(),
			(byte)Number(fatigue[0]),
			clearExperience,
			(uint)Number(gold[0]),
			rewardItems.ToArray(),
			path);
	}

	private static JsonElement[] Values(JsonElement fields, string key)
	{
		if (!fields.TryGetProperty(key, out JsonElement value))
			return Array.Empty<JsonElement>();
		if (value.ValueKind != JsonValueKind.Array || value.GetArrayLength() != 1 || value[0].ValueKind != JsonValueKind.Array)
			throw new InvalidDataException($"Ambiguous tournament PVF field {key}");
		return value[0].EnumerateArray().ToArray();
	}

	private static void RequireScalar(JsonElement fields, string key, Func<int, bool> predicate, string description)
	{
		JsonElement[] values = Values(fields, key);
		if (values.Length != 1 || values[0].ValueKind != JsonValueKind.Number || !predicate(values[0].GetInt32()))
			throw new InvalidDataException($"Invalid {description}");
	}

	private static int Number(JsonElement value)
	{
		if (value.ValueKind != JsonValueKind.Number)
			throw new InvalidDataException("Tournament value is not numeric");
		return value.GetInt32();
	}
}
