using System;
using System.IO;
using System.Text.Json.Serialization;

namespace DNF115CN.Game.Protocol;

public sealed record QuestAdventureProfile(uint Id, ushort Quest, string SelectionHex, string RequestHex, string InfoHex, string LoadingAckHex, string LoadingResultHex, string ClearHex, string ResultHex, string RewardsHex, QuestAdventureRoom[] Rooms, uint Experience)
{
	public PvfBakalLayout? BakalLayout { get; init; }

	public byte MinimumLevel { get; init; } = 1;

	public byte BasisLevel { get; init; }

	/// <summary>The exact authored PVF [dungeon type], rebound from source for cached profiles.</summary>
	public string? DungeonType { get; init; }

	/// <summary>Only client-evidenced exact type mappings are eligible for kind-based activities.</summary>
	[JsonIgnore]
	public int? DungeonKind => Cn115DungeonKinds.FromPvfType(DungeonType);

	public decimal ExperienceWeight { get; init; }

	public uint? MazeWeight { get; init; }

	public QuestTerminalScene? TerminalScene { get; init; }

	public bool NoFatigue { get; init; }

	/// <summary>PVF [room use fatigue], when authored for this profile.</summary>
	public int? RoomFatigue { get; init; }

	/// <summary>PVF [use fatigue only start dungeon], charged once when this run is entered.</summary>
	public int? StartFatigue { get; init; }

	/// <summary>PVF [minimum enter fatigue] for a start-only run, when authored.</summary>
	public int? MinimumStartFatigue { get; init; }

	public bool NoClearGold { get; init; }

	public bool DisableDrop { get; init; }

	public bool ExcludeGoldDrop { get; init; }

	public bool DisableExperience { get; init; }

	public bool IsWeiyang { get; init; }

	public bool IsOdyssey { get; init; }

	public bool IsBoostUpTraining { get; init; }

	public bool IsTrainingRoom { get; init; }

	public bool FreeSkillMaterials { get; init; }

	public bool DisableCardReward { get; init; }

	public bool Graph { get; init; }

	public uint ObjectiveMap { get; init; }

	public uint ClearMap { get; init; }

	public uint HuntMonster { get; init; }

	public PvfQuestObjectives.CheckpointTarget[] CheckpointTargets { get; init; } = Array.Empty<PvfQuestObjectives.CheckpointTarget>();

	public QuestBossEntrance? BossEntrance { get; init; }

	public QuestTournament? Tournament { get; init; }

	public int CinematicScene { get; init; }

	public bool CinematicAutoExit { get; init; } = true;

	public byte[] EntryDifficulties { get; init; } = new byte[1];

	[JsonIgnore]
	public byte Difficulty => Convert.FromHexString(InfoHex)[4];

	public bool Ordinary => Quest == 0;

	public bool QuestOnlyEntry { get; init; }

	public bool UsesGraph
	{
		get
		{
			if (!Ordinary)
			{
				return Graph;
			}
			return true;
		}
	}

	public QuestAdventureProfile SelectDifficulty(byte difficulty)
	{
		if (!EntryDifficulties.Contains(difficulty))
		{
			throw new InvalidDataException("Difficulty is not supported by this dungeon profile");
		}
		byte[] array = Convert.FromHexString(InfoHex);
		byte[] array2 = Convert.FromHexString(RequestHex);
		array[4] = (array2[4] = difficulty);
		return this with
		{
			InfoHex = Convert.ToHexString(array),
			RequestHex = Convert.ToHexString(array2)
		};
	}
}
