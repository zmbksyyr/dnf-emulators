using System;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace DNF115CN.Game.Protocol;

public sealed record Cn115WeiyangLootOptions
{
	public sealed record Material(uint Item, int FirstFloor, int LastFloor, string TicketKind, int ChancePerMillion, int MinimumCount, int MaximumCount);

	public bool Enabled { get; init; }

	public string Policy { get; init; } = "approximate-v1";

	public int WeightDenominator { get; init; } = 100000;

	public int SealedChancePerMillion { get; init; }

	public uint Quality { get; init; } = 999999999u;

	public bool ApplyAdditionalDropEffects { get; init; } = true;

	public bool TrialBossGuaranteesJades { get; init; } = true;

	public string CompassTailHex { get; init; } = "0019000000000000";

	public Material[] BossMaterials { get; init; } = Array.Empty<Material>();

	public static Cn115WeiyangLootOptions Load(string path)
	{
		return (!File.Exists(path)) ? new Cn115WeiyangLootOptions() : (JsonSerializer.Deserialize<Cn115WeiyangLootOptions>(File.ReadAllText(path), new JsonSerializerOptions
		{
			PropertyNameCaseInsensitive = true,
			ReadCommentHandling = JsonCommentHandling.Skip,
			AllowTrailingCommas = true,
			UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
		}) ?? throw new InvalidDataException("Missing Weiyang loot configuration"));
	}
}
