using System;
using System.IO;
using System.Text.Json.Serialization;

namespace DNF115CN.Game.Protocol;

public sealed record QuestAdventureProfile(uint Id, ushort Quest, string SelectionHex, string RequestHex, string InfoHex, string LoadingAckHex, string LoadingResultHex, string ClearHex, string ResultHex, string RewardsHex, QuestAdventureRoom[] Rooms, uint Experience)
{
	public PvfBakalLayout? BakalLayout { get; set; }

	public byte MinimumLevel { get; init; } = 1;

	public byte BasisLevel { get; init; }

	public decimal ExperienceWeight { get; set; }

	public uint? MazeWeight { get; init; }

	public QuestTerminalScene? TerminalScene { get; init; }

	public bool NoFatigue { get; set; }

	public bool NoClearGold { get; set; }

	public bool DisableDrop { get; init; }

	public bool ExcludeGoldDrop { get; init; }

	public bool DisableExperience { get; init; }

	public bool IsWeiyang { get; init; }

	public bool IsOdyssey { get; init; }

	public bool IsBoostUpTraining { get; init; }

	public bool IsTrainingRoom { get; init; }

	public bool FreeSkillMaterials { get; init; }

	public bool DisableCardReward { get; set; }

	public bool Graph { get; init; }

	public uint ObjectiveMap { get; init; }

	public uint ClearMap { get; set; }

	public uint HuntMonster { get; set; }

	public PvfQuestObjectives.CheckpointTarget[] CheckpointTargets { get; init; } = Array.Empty<PvfQuestObjectives.CheckpointTarget>();

	public QuestBossEntrance? BossEntrance { get; init; }

	public QuestTournament? Tournament { get; init; }

	public int CinematicScene { get; init; }

	public bool CinematicAutoExit { get; init; } = true;

	public byte[] EntryDifficulties { get; set; } = new byte[1];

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
